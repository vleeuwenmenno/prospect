using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using Prospect.Engine.IO;
using Prospect.Game.World;
using Xunit;
using Link = Prospect.Game.World.PartDraft.Link;

namespace Prospect.Tests;

/// <summary>Seeded random building. What must hold after every edit is checked after every edit.</summary>
public sealed class PartDraftRandomTests
{
    private readonly record struct Piece(string Type, string Size, int Steps, PartPose Pose);

    // Everything history brings back.
    private sealed record State(byte[] Ship, Link[] Links, (Piece, Link)[] Loose)
    {
        internal void Same(State other)
        {
            Assert.Equal(Ship, other.Ship);
            Assert.Equal(Links, other.Links);
            Assert.Equal(Loose, other.Loose);
        }
    }

    private static Piece Of(ResolvedPart part, PartPose pose) => new(part.Definition.Id, part.Definition.Size, part.Steps, pose);

    private static List<Piece> Ship(PartDraft d)
    {
        List<Piece> pieces = [];
        for (int i = 0; i < d.Count; i++) pieces.Add(Of(d.Tree.Resolved[i], d.Tree.Poses[i]));
        return pieces;
    }

    private static State Read(PartDraft d)
    {
        List<(Piece, Link)> loose = [];
        for (int i = 0; i < d.LooseCount; i++)
            for (int m = 0; m < d.LooseMembers(i); m++)
                for (int j = 0; j < d.LooseParts(i, m).Length; j++)
                    loose.Add((Of(d.LooseParts(i, m)[j], d.LoosePoses(i, m)[j]), d.LooseLinks(i, m)[j]));
        return new(PartBytes.Encode(d.Tree, out _), d.Links.ToArray(), [.. loose]);
    }

    private static HashSet<int> Ids(PartDraft d)
    {
        var state = Read(d);
        int[] all = [.. state.Links.Select(l => l.Id), .. state.Loose.Select(l => l.Item2.Id)];
        var ids = all.ToHashSet();
        Assert.Equal(all.Length, ids.Count);
        return ids;
    }

    private static HashSet<int> Chosen(PartDraft d) =>
        Enumerable.Range(0, d.Count).Where(i => d.Selection[i]).Select(i => d.Links[i].Id).ToHashSet();

    // A group has two members or more, all on the ship or all parked together, none in the branch of another, each with
    // an ordinal of its own in the one mode.
    private static void Linked(PartDraft d)
    {
        HashSet<int> seen = [];
        Group(d.Links.ToArray(), Array.ConvertAll(d.Tree.Parts.ToArray(), p => p.Parent), seen);
        for (int i = 0; i < d.LooseCount; i++)
        {
            List<Link> links = [];
            List<int> parents = [];
            for (int m = 0; m < d.LooseMembers(i); m++)
            {
                int at = parents.Count;
                links.AddRange(d.LooseLinks(i, m));
                foreach (var p in d.LooseInstances(i, m)) parents.Add(p.Parent < 0 ? -1 : at + p.Parent);
            }
            Group([.. links], [.. parents], seen);
        }
    }

    private static void Group(Link[] links, int[] parents, HashSet<int> seen)
    {
        foreach (var single in links.Where(l => l.Group == 0)) Assert.Equal(new Link(single.Id), single);
        foreach (var group in links.Index().Where(l => l.Item.Group != 0).GroupBy(l => l.Item.Group))
        {
            Assert.True(seen.Add(group.Key), "A group is in two places.");
            var first = group.First().Item;
            Assert.True(group.Count() > 1, "A group of one.");
            Assert.All(group, l => Assert.Equal((first.Mode, first.Up), (l.Item.Mode, l.Item.Up)));
            Assert.Equal(group.Count(), group.Select(l => l.Item.Ordinal).Distinct().Count());
            Assert.All(group, l => Assert.InRange(l.Item.Ordinal, 0, first.Mode.Count - 1));
            foreach (var (i, _) in group)
                for (int up = parents[i]; up >= 0; up = parents[up])
                    Assert.True(links[up].Group != group.Key, "A member is inside another's branch.");
        }
    }

    // No two parts in one place, whatever edit put them there. A bay holds its modules and a tilted foot bites its pad.
    private static void Apart(PartTree tree)
    {
        var boxes = HullCollider.Expand(tree);
        bool Joined(int child, int parent)
        {
            var p = tree.Parts[child];
            if (p.Parent != parent) return false;
            return p.Join.Using == null || p.Join.Angles.X != 0 || p.Join.Angles.Y != 0;
        }
        for (int i = 0; i < boxes.Length; i++)
            for (int j = 0; j < i; j++)
            {
                ref readonly var a = ref boxes[i];
                ref readonly var b = ref boxes[j];
                if (a.Owner == b.Owner || Joined(a.Owner, b.Owner) || Joined(b.Owner, a.Owner)) continue;
                var turn = HullCollider.Compose(Quaternion.Conjugate(b.Orientation), a.Orientation);
                Assert.False(BoxCollision.Contact<PartFrame>(b.Local(a.Center - b.Center), a.Half, turn, b.Half, out _, out float depth) &&
                    depth > 0.0002f, $"Parts {a.Owner} and {b.Owner} overlap by {depth} m.");
            }
    }

    private static PartDraft Start(bool shipped)
    {
        JsonNode data;
        if (shipped)
        {
            data = JsonNode.Parse(File.ReadAllText(AppPaths.Content("parts", "industrial.json")))!;
            var parts = data["parts"]!.AsArray();
            foreach (var p in parts.ToArray())
            {
                if (p!["id"]!.GetValue<string>() is not ("truss" or "thruster")) continue;
                foreach (string variant in new[] { "bare", "handed" })
                {
                    var other = p.DeepClone();
                    other["id"] = variant + p["id"]!.GetValue<string>();
                    other["variant"] = variant;
                    if (variant == "handed") other["handed"] = true;
                    else if (other["nodes"]!.AsArray() is { Count: > 1 } nodes) nodes.RemoveAt(1);
                    parts.Add(other);
                }
            }
        }
        else
        {
            // Joints all round a part, so rings stand on rings.
            data = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures/part-catalog.json")))!;
            foreach (int part in new[] { 0, 4 })
                foreach (var (name, x, y, ax, ay) in new[] { ("east", 1, 0, 0, 90), ("north", 0, 1, 270, 0), ("west", -1, 0, 0, 270), ("south", 0, -1, 90, 0) })
                    data["parts"]![part]!["nodes"]!.AsArray().Add(new JsonObject
                    {
                        ["id"] = name,
                        ["kind"] = "stack",
                        ["size"] = "S",
                        ["angles"] = new JsonObject { ["x"] = ax, ["y"] = ay },
                        ["at"] = new JsonObject { ["x"] = 1000 * x, ["y"] = 1000 * y, ["z"] = 500 }
                    });
            foreach (string side in new[] { "min", "max" })
                foreach (string axis in new[] { "x", "y" })
                    data["parts"]![4]!["boxes"]![0]![side]![axis] = side == "min" ? -450 : 450;
            foreach (var node in data["parts"]![4]!["nodes"]!.AsArray())
                foreach (string axis in new[] { "x", "y" })
                    if (node!["at"]![axis] is { } at) node["at"]![axis] = at.GetValue<int>() * 45 / 100;
        }
        var catalog = PartCatalog.Load(data.ToJsonString());
        Assert.True(PartRules.TryCreate(catalog, [new(shipped ? "cockpit" : "cab", shipped ? "M" : "S")], out var tree, out var error), error);
        return new(tree!, 100000);
    }

    /// <summary>
    /// Links keep their rules, no part is lost or doubled, refusals change nothing, a drop is what its ghosts showed,
    /// history is exact, and the design comes back from its files the same.
    /// </summary>
    [Theory]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    [InlineData(true, 3)]
    [InlineData(false, 4)]
    [InlineData(false, 5)]
    [InlineData(false, 6)]
    public void Build(bool shipped, int seed)
    {
        int more = int.TryParse(Environment.GetEnvironmentVariable("PROSPECT_DRAFT_SEEDS"), CultureInfo.InvariantCulture, out int n) ? n : 1;
        for (int i = 0; i < more; i++)
            try { new Run(Start(shipped), seed + i * 100).Go(400); }
            catch (Exception e) when (more > 1) { throw new InvalidOperationException($"Seed {seed + i * 100}", e); }
    }

    private sealed class Run(PartDraft d, int seed)
    {
        private readonly Random _random = new(seed);
        private readonly List<State> _states = [];
        private readonly PartFreeNode[] _nodes = new PartFreeNode[512];
        private PartTree? _told;

        private bool Chance(int percent) => _random.Next(100) < percent;
        private T Any<T>(params ReadOnlySpan<T> from) => from[_random.Next(from.Length)];
        private int Part() => _random.Next(Chance(3) ? -1 : 0, d.Count + (Chance(3) ? 1 : 0));
        private PartAngles Turn() => Chance(40) ? default : Chance(60) ? new(Z: 15 * _random.Next(24)) :
            new(Any(0, 10, 345), Any(0, 5, 350), _random.Next(360));
        private PartSymmetry Mode() => Any<PartSymmetry>(default, default, PartSymmetry.Mirror(), PartSymmetry.Mirror(),
            PartSymmetry.Mirror(MirrorAxes.Y), PartSymmetry.Mirror(MirrorAxes.Z), new(Radial: 2), new(Radial: 3), new(Radial: 4), new(Radial: 8), new(Radial: 5));

        internal void Go(int steps)
        {
            d.TreeChanged += t => _told = t;
            _told = d.Tree;
            _states.Add(Read(d));
            int edits = 0, refused = 0;
            for (int n = 0; n < steps; n++)
            {
                var before = Read(d);
                var ids = Ids(d);
                var chosen = Chosen(d);
                var old = (d.UndoDepth, d.RedoDepth, d.Dirty);
                bool history = false;
                PartEdit result;
                switch (_random.Next(Actions(d)))
                {
                    case 0: history = d.Undo(); result = PartEdit.Unchanged; break;
                    case 1: history = d.Redo(); result = PartEdit.Unchanged; break;
                    case 2: result = Delete(ids); break;
                    case 3: result = d.Rotate(Part(), Turn()); Kept(ids); break;
                    case 4: result = d.Resize(Part(), _random.Next(0, 8)); Kept(ids); break;
                    case 5: result = Adjust(); Kept(ids); break;
                    case 6: result = Replace(); Kept(ids); break;
                    case 7: result = Choose(ref chosen); break;
                    case 8: result = d.LooseCount == 0 ? PartEdit.Empty : d.DeleteLoose(_random.Next(d.LooseCount)); break;
                    default: result = Drag(ids); break;
                }
                var now = Read(d);
                if (history) _states[d.UndoDepth].Same(now);
                else if (result == PartEdit.Done)
                {
                    Assert.Equal((old.UndoDepth + 1, 0, true), (d.UndoDepth, d.RedoDepth, d.Dirty));
                    _states.RemoveRange(d.UndoDepth, _states.Count - d.UndoDepth);
                    _states.Add(now);
                    edits++;
                }
                else
                {
                    before.Same(now);
                    Assert.Equal(old, (d.UndoDepth, d.RedoDepth, d.Dirty));
                    refused++;
                }
                Assert.False(d.Holding);
                Assert.Equal(-1, d.Adjusting);
                Assert.Same(d.Tree, _told);
                chosen.IntersectWith(d.Links.ToArray().Select(l => l.Id));
                Assert.Equal(chosen, Chosen(d));
                Ids(d);
                Linked(d);
                Apart(d.Tree);
                Files();
            }
            Assert.True(edits > steps / 5 && refused > 0, $"{edits} edits, {refused} refused");
            while (d.Undo()) _states[d.UndoDepth].Same(Read(d));
            _states[0].Same(Read(d));
            Assert.False(d.Dirty);
            while (d.Redo()) _states[d.UndoDepth].Same(Read(d));
            _states[^1].Same(Read(d));
        }

        // A large ship is cut down more often than it grows.
        private static int Actions(PartDraft d) => d.Count > 30 ? 10 : 18;

        private void Files()
        {
            Assert.True(PartBytes.TryDecode(d.Tree.Catalog, PartBytes.Encode(d.Tree, out var hash), hash, out var tree, out var error), error);
            Assert.Equal(d.Tree.Parts, tree!.Parts);
            Assert.Equal(d.Tree.Poses, tree.Poses);
            Assert.True(PartBytes.TryJson(d.Tree.Catalog, PartBytes.ToJson(d.Tree), out tree, out error), error);
            Assert.Equal(d.Tree.Parts, tree!.Parts);
        }

        private void Kept(HashSet<int> ids) => Assert.Equal(ids, Ids(d));

        private PartEdit Delete(HashSet<int> ids)
        {
            int i = Part();
            if ((uint)i < (uint)d.Count)
            {
                var links = d.Links.ToArray();
                for (int j = 0; j < links.Length; j++)
                    if (j == i || links[j].Group != 0 && links[j].Group == links[i].Group)
                        ids.ExceptWith(links.Skip(j).Take(d.Tree.Branch(j).Length).Select(l => l.Id));
            }
            var result = d.Delete(i);
            if (result == PartEdit.Done) Kept(ids);
            return result;
        }

        private PartEdit Adjust()
        {
            int i = Part();
            if (d.BeginAdjust(i) != PartEdit.Done) return PartEdit.UnknownPart;
            for (int n = _random.Next(4); n >= 0; n--)
            {
                var shown = Read(d);
                var result = d.Adjust(Chance(50) ? Turn() : null, Chance(30) ? _random.Next(0, 8) : null,
                    Chance(30) ? _random.Next(-500, 500) : null, Chance(30) ? _random.Next(-500, 500) : null);
                if (result is not (PartEdit.Done or PartEdit.Unchanged)) shown.Same(Read(d));
                Assert.Equal(d.Links[d.Adjusting].Id, shown.Links[i].Id);
                i = d.Adjusting;
            }
            if (Chance(80)) return d.EndAdjust();
            d.Cancel();
            return PartEdit.Unchanged;
        }

        private PartEdit Replace()
        {
            int i = Part();
            if ((uint)i >= (uint)d.Count) return d.Replace(i, "truss");
            string type = d.Tree.Parts[i].Type;
            string plain = type.Replace("bare", "", StringComparison.Ordinal).Replace("handed", "", StringComparison.Ordinal);
            return d.Replace(i, Any("", "", "bare", "handed") + plain);
        }

        private PartEdit Choose(ref HashSet<int> chosen)
        {
            int i = Part();
            if (Chance(30)) d.ClearSelection();
            if (Chance(50)) d.SelectBranch(i);
            else d.Select(i, Chance(70));
            chosen = Chosen(d);
            return PartEdit.Unchanged;
        }

        private PartEdit Drag(HashSet<int> ids)
        {
            var types = d.Tree.Catalog.Parts;
            int action = _random.Next(10);
            PartEdit result;
            if (action < 5)
            {
                var type = types[_random.Next(types.Length)];
                result = d.Hold(type.Id, type.Size, _random.Next(1, 4));
                if (result == PartEdit.BadLength) result = d.Hold(type.Id, type.Size);
            }
            else if (action < 8) result = d.Grab(Part());
            else if (action < 9 && d.LooseCount > 0) result = d.TakeLoose(_random.Next(d.LooseCount));
            else if ((result = d.Copy(Part())) == PartEdit.Done) result = d.Paste();
            if (result != PartEdit.Done) return result;
            if (Chance(60)) d.SetSymmetry(Mode());
            if (Chance(40)) d.HeldAngles = Turn();
            if (Chance(20)) d.CycleFace();
            if (Chance(10)) d.ResizeHeld(_random.Next(1, 6));
            if (Chance(10)) d.ReplaceHeld(Any("truss", "baretruss", "thruster", "barethruster"));

            Vector3 space = new(_random.Next(-30, 30), _random.Next(-30, 30), _random.Next(-30, 30));
            d.Snap(space, Vector3.UnitX, 0, space);
            int free = Math.Min(d.FreeNodes(_nodes), _nodes.Length);
            PartSnap snap = new(PartEdit.Miss, -1, default, default, default);
            for (int tries = 0; tries < 4 && free > 0 && snap.Result != PartEdit.Done; tries++)
            {
                var node = _nodes[_random.Next(free)];
                int u = node.Node.HalfU == 0 ? 0 : _random.Next(-node.Node.HalfU, node.Node.HalfU + 1);
                var at = node.Frame.Point(new(u / 1000d, 0, 0)).RelativeTo(default);
                var normal = node.Frame.Z.RelativeTo(default);
                snap = d.Snap(at + normal * 12 + new Vector3(0.5f, 0.3f, 0.2f), -normal * 12 - new Vector3(0.5f, 0.3f, 0.2f), 0.02f, at);
                Ghosts(snap);
            }

            var rest = Ids(d);
            for (int i = 0; i < d.GhostCount; i++)
                foreach (var link in d.GhostLinks(i))
                    if (ids.Contains(link.Id)) rest.Add(link.Id);
            if (Chance(8))
            {
                d.Cancel();
                return PartEdit.Unchanged;
            }
            if (Chance(5)) return d.Discard();
            if (snap.Parent < 0 || Chance(10))
            {
                if (Chance(50)) d.Snap(space, Vector3.UnitX, 0, space with { X = 25 });
                result = d.Park();
                if (result == PartEdit.Done) Assert.True(Ids(d).IsSupersetOf(rest));
                return result;
            }
            var shown = Ship(d);
            int skipped = 0;
            for (int i = 0; i < d.GhostCount; i++)
            {
                if (d.GhostResult(i) != PartEdit.Done) skipped++;
                else
                    for (int j = 0; j < d.GhostParts(i).Length; j++) shown.Add(Of(d.GhostParts(i)[j], d.GhostPoses(i)[j]));
            }
            result = d.Drop(snap.Parent, snap.Join);
            if (result is not (PartEdit.Done or PartEdit.Unchanged))
            {
                Assert.Equal(snap.Result, result);
                Assert.True(d.Holding);
                d.Cancel();
                return result;
            }
            Assert.Equal(skipped, d.Skipped);
            Assert.Equal(shown.Count, d.Count);
            Assert.Equal(shown.ToHashSet(), Ship(d).ToHashSet());
            Assert.True(Ids(d).IsSupersetOf(rest));
            return result;
        }

        private void Ghosts(PartSnap snap)
        {
            Assert.Equal(snap.Result, d.GhostResult());
            Assert.Equal(snap.Pose, d.GhostPoses()[0]);
            for (int i = 0; i < d.GhostCount; i++)
                foreach (var pose in d.GhostPoses(i))
                    Assert.True(Math.Abs(pose.X.Length - 1) < 1e-6 && Math.Abs(pose.Z.Length - 1) < 1e-6, "A ghost without a pose.");
        }
    }
}
