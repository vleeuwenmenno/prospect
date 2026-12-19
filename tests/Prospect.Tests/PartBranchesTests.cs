using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// What a ship of parts comes apart into (docs/roadmap/ships-rework.md, "P4 as built"): a lost part takes its
/// branch with it, by the part tree and never by what touches what. The rule is <see cref="PartBranches"/>; the
/// server, a predicting client and a loaded world all ask it.
/// </summary>
public class PartBranchesTests(ITestOutputHelper output)
{
    private static readonly GameContent Shipped = PartShipRig.Shipped;

    /// <summary>
    /// The example ship, in the tree's own order: 0 cockpit, 1 fuselage, 2 adapter, bays 3, 4 and 5 one behind the
    /// other, 6 tank and 7 engine behind the last; thrusters 8 and 9 and batteries 10 and 11 on bay 5, thrusters 12
    /// and 13 and gyro 14 on bay 4, thrusters 15 and 16 and reactor 17 on bay 3, thrusters 18 and 19 on the fuselage,
    /// and the jump drive 20 on the cockpit's back.
    /// </summary>
    private static PartTree Skiff => Shipped.PartShip!.Tree;

    /// <summary>Every example tree the shipped catalogue alone can read.</summary>
    private static IEnumerable<(string Name, PartTree Tree)> Trees()
    {
        yield return ("skiff", Skiff);
        foreach (var name in new[] { "modules", "prospector" })
        {
            var path = Path.Combine(AppContext.BaseDirectory, "content", "parts", name + ".json");
            Assert.True(PartBytes.TryJson(Shipped.Parts, File.ReadAllBytes(path), out var tree, out var error), $"{name}: {error}");
            yield return (name, tree!);
        }
    }

    private static int PartOf(PartTree tree, string role, int skip = 0)
    {
        for (var i = 0; i < tree.Parts.Length; i++)
            if (tree.Resolved[i].Definition.Role == role && skip-- == 0) return i;
        throw new InvalidOperationException($"no {role}");
    }

    private static ulong[] Alive(PartTree tree, params int[] lost)
    {
        var alive = new ulong[BlockSet.WordCount(tree.Parts.Length)];
        for (var i = 0; i < tree.Parts.Length; i++) BlockSet.Add(alive, i);
        foreach (var part in lost) BlockSet.Remove(alive, part);
        return alive;
    }

    /// <summary>The parts of each piece, in piece order.</summary>
    private static int[][] Pieces(PartBranches branches)
    {
        var pieces = new List<int>[branches.Count];
        for (var i = 0; i < pieces.Length; i++) pieces[i] = [];
        for (var part = 0; part < branches.Pieces.Length; part++)
            if (branches.Pieces[part] >= 0) pieces[branches.Pieces[part]].Add(part);
        return pieces.Select(piece => piece.ToArray()).ToArray();
    }

    [Fact]
    public void TheExampleShipIsTheTreeTheseTestsNameItsPartsBy()
    {
        var tree = Skiff;
        for (var i = 0; i < tree.Parts.Length; i++)
            output.WriteLine($"{i}: {tree.Resolved[i].Definition.Role} on {tree.Parts[i].Parent} at {tree.Parts[i].Join.On}, {tree.Branch(i).Length} in its branch");
        Assert.Equal(21, tree.Parts.Length);
        Assert.Equal("cockpit", tree.Resolved[0].Definition.Role);
        Assert.Equal("fuselage", tree.Resolved[1].Definition.Role);
        Assert.Equal("adapter", tree.Resolved[2].Definition.Role);
        Assert.Equal(6, PartOf(tree, "tank"));
        Assert.Equal(7, PartOf(tree, "engine"));
        Assert.Equal(6, tree.Parts[7].Parent);
        Assert.Equal(5, tree.Parts[6].Parent);
        Assert.Equal([3, 4, 5], Enumerable.Range(0, 21).Where(i => tree.Resolved[i].Definition.Role == "serviceBay"));
        Assert.Equal([2, 3, 4], new[] { tree.Parts[3].Parent, tree.Parts[4].Parent, tree.Parts[5].Parent });
        Assert.Equal((17, 3), (PartOf(tree, "reactor"), tree.Parts[17].Parent));
        Assert.Equal((14, 4), (PartOf(tree, "gyro"), tree.Parts[14].Parent));
        Assert.Equal(10, PartOf(tree, "battery"));
        Assert.Equal(11, PartOf(tree, "shield"));
        Assert.Equal([5, 5], new[] { tree.Parts[10].Parent, tree.Parts[11].Parent });
        Assert.Equal([1, 1], new[] { tree.Parts[18].Parent, tree.Parts[19].Parent });
        Assert.Equal((20, 0), (PartOf(tree, "ftl"), tree.Parts[20].Parent));
    }

    [Fact]
    public void AWholeShipIsOnePieceAndAPartWithNothingBelowItIsLostAlone()
    {
        var branches = new PartBranches();
        var tree = Skiff;
        branches.Find(tree, Alive(tree), wreck: false);
        Assert.Equal((1, 0), (branches.Count, branches.Kept));
        Assert.All(branches.Pieces.ToArray(), piece => Assert.Equal(0, piece));
        Assert.True(branches.Whole(tree, Alive(tree), wreck: false));

        // The engine, a thruster and a module in its bay have nothing below them: the ship stays one piece.
        foreach (var part in new[] { 7, 18, 17, 14, 10 })
        {
            Assert.Equal(1, tree.Branch(part).Length);
            branches.Find(tree, Alive(tree, part), wreck: false);
            Assert.Equal((1, 0), (branches.Count, branches.Kept));
            Assert.Equal(-1, branches.Pieces[part]);
            Assert.True(branches.Whole(tree, Alive(tree, part), wreck: false));
        }
    }

    [Fact]
    public void ALostPartTakesItsBranchAndTheBranchLeavesAsOnePiece()
    {
        var branches = new PartBranches();
        var tree = Skiff;

        // The tank goes: the engine hung on it and leaves, alone. The ship keeps everything else.
        branches.Find(tree, Alive(tree, 6), wreck: false);
        Assert.Equal((2, 0), (branches.Count, branches.Kept));
        Assert.Equal([7], Pieces(branches)[1]);
        Assert.Equal(19, Pieces(branches)[0].Length);
        Assert.False(branches.Whole(tree, Alive(tree, 6), wreck: false));

        // The adapter goes: everything aft of it is one branch and leaves as one piece, bays and modules and all.
        branches.Find(tree, Alive(tree, 2), wreck: false);
        Assert.Equal((2, 0), (branches.Count, branches.Kept));
        Assert.Equal([0, 1, 18, 19, 20], Pieces(branches)[0]);
        Assert.Equal(Enumerable.Range(3, 15), Pieces(branches)[1]);

        // The fuselage goes: the cockpit with the drive on its back is the ship, and each thing that hung on the
        // fuselage is a piece of its own.
        branches.Find(tree, Alive(tree, 1), wreck: false);
        Assert.Equal((4, 0), (branches.Count, branches.Kept));
        Assert.Equal([[0, 20], Enumerable.Range(2, 16).ToArray(), [18], [19]], Pieces(branches));

        // Parts lost inside a branch that has left go their own way: the adapter and the last bay.
        branches.Find(tree, Alive(tree, 2, 5), wreck: false);
        Assert.Equal(7, branches.Count);
        Assert.Equal([[0, 1, 18, 19, 20], [3, 4, 12, 13, 14, 15, 16, 17], [6, 7], [8], [9], [10], [11]], Pieces(branches));
    }

    [Fact]
    public void ALostBayTakesItsModulesAndALostModuleTakesOnlyItself()
    {
        var branches = new PartBranches();
        var tree = Skiff;
        Assert.Equal(("S1", "S2"), (tree.Parts[10].Join.On, tree.Parts[11].Join.On));

        // A module is a child of its bay. Lost, nothing leaves with it.
        branches.Find(tree, Alive(tree, 10), wreck: false);
        Assert.Equal((1, 0), (branches.Count, branches.Kept));

        // The middle bay goes: the bay behind it, its two thrusters and its gyro, each a piece; the last bay's piece
        // keeps its own modules, thrusters, tank and engine.
        branches.Find(tree, Alive(tree, 4), wreck: false);
        Assert.Equal([[0, 1, 2, 3, 15, 16, 17, 18, 19, 20], [5, 6, 7, 8, 9, 10, 11], [12], [13], [14]], Pieces(branches));
    }

    [Fact]
    public void AShipThatLostItsCommandPartKeepsNothingAndAWreckKeepsThePieceWithItsLowestPart()
    {
        var branches = new PartBranches();
        var tree = Skiff;

        // The cockpit goes: what hung on its tail hangs together, the drive on its back is a piece alone, and none
        // of it is the ship.
        branches.Find(tree, Alive(tree, 0), wreck: false);
        Assert.Equal((2, -1), (branches.Count, branches.Kept));
        Assert.Equal([Enumerable.Range(1, 19).ToArray(), [20]], Pieces(branches));
        Assert.False(branches.Whole(tree, Alive(tree, 0), wreck: false));

        // With the drive gone too, what is left is one piece and still no ship.
        branches.Find(tree, Alive(tree, 0, 20), wreck: false);
        Assert.Equal((1, -1), (branches.Count, branches.Kept));
        Assert.False(branches.Whole(tree, Alive(tree, 0, 20), wreck: false));

        // The same parts as a wreck: a wreck has no command part to lose, and it is whole.
        branches.Find(tree, Alive(tree, 0, 20), wreck: true);
        Assert.Equal((1, 0), (branches.Count, branches.Kept));
        Assert.True(branches.Whole(tree, Alive(tree, 0, 20), wreck: true));

        // A wreck that loses a part splits by the same rule, and keeps the piece with its lowest part.
        branches.Find(tree, Alive(tree, 0, 1, 2, 18, 19, 20, 4), wreck: true);
        Assert.Equal(0, branches.Kept);
        Assert.Equal([[3, 15, 16, 17], [5, 6, 7, 8, 9, 10, 11], [12], [13], [14]], Pieces(branches));

        // No part left: no piece, and nothing kept, wreck or ship.
        var none = new ulong[BlockSet.WordCount(tree.Parts.Length)];
        branches.Find(tree, none, wreck: true);
        Assert.Equal((0, -1), (branches.Count, branches.Kept));
        branches.Find(tree, none, wreck: false);
        Assert.Equal((0, -1), (branches.Count, branches.Kept));
        Assert.False(branches.Whole(tree, none, wreck: true));
    }

    [Fact]
    public void EveryLivePartOfAnyAliveSetIsInExactlyOnePieceAndAPieceIsOneBranch()
    {
        var branches = new PartBranches();
        var sets = 0;
        var most = 0;
        foreach (var (name, tree) in Trees())
        {
            var parts = tree.Parts;
            var random = new Random(4104 + parts.Length);
            for (var round = 0; round < 4000; round++)
            {
                // From a single part lost to nearly all of them.
                var alive = Alive(tree);
                var share = random.NextDouble();
                for (var i = 0; i < parts.Length; i++)
                    if (random.NextDouble() < share * share) BlockSet.Remove(alive, i);
                var wreck = random.Next(2) == 0;
                branches.Find(tree, alive, wreck);
                var pieces = branches.Pieces.ToArray();
                Assert.Equal(parts.Length, pieces.Length);

                // Told from the definition: a part's piece is named by the highest live part it reaches through
                // live parents. Two parts are in one piece exactly when they reach the same one.
                var top = new int[parts.Length];
                var tops = new List<int>();
                for (var i = 0; i < parts.Length; i++)
                {
                    if (!BlockSet.Has(alive, i))
                    {
                        top[i] = -1;
                        Assert.Equal(-1, pieces[i]);
                        continue;
                    }

                    var at = i;
                    while (parts[at].Parent >= 0 && BlockSet.Has(alive, parts[at].Parent)) at = parts[at].Parent;
                    top[i] = at;
                    if (at == i) tops.Add(i);
                    Assert.InRange(pieces[i], 0, branches.Count - 1);
                }

                // No piece without a live part, and pieces are numbered by their top part, lowest first.
                Assert.Equal(tops.Count, branches.Count);
                for (var i = 0; i < parts.Length; i++)
                    if (top[i] >= 0) Assert.Equal(tops.IndexOf(top[i]), pieces[i]);

                // A piece is one branch of the tree less what was lost in it: every part of it but its top hangs on
                // a part of the same piece, and it lies wholly inside its top's branch.
                for (var i = 0; i < parts.Length; i++)
                {
                    if (top[i] < 0 || top[i] == i) continue;
                    Assert.Equal(pieces[i], pieces[parts[i].Parent]);
                    Assert.InRange(i, top[i], top[i] + tree.Branch(top[i]).Length - 1);
                }

                var kept = tops.Count > 0 && (wreck || BlockSet.Has(alive, 0)) ? 0 : -1;
                Assert.Equal(kept, branches.Kept);
                Assert.Equal(tops.Count == 1 && kept == 0, branches.Whole(tree, alive, wreck));
                most = Math.Max(most, tops.Count);
                sets++;
            }

            output.WriteLine($"{name}: {parts.Length} parts");
        }

        output.WriteLine($"{sets} alive sets, {most} pieces at most");
    }

    [Fact]
    public void TheSameAliveBitsAreLabelledTheSameWhateverWasAskedBefore()
    {
        // The server, a client and a loaded world each ask with working memory another hull has used.
        var tree = Skiff;
        var fresh = new PartBranches();
        var used = new PartBranches();
        var random = new Random(77);
        foreach (var (_, other) in Trees())
        {
            for (var round = 0; round < 200; round++)
            {
                var noise = Alive(other);
                for (var i = 0; i < other.Parts.Length; i++)
                    if (random.Next(3) == 0) BlockSet.Remove(noise, i);
                used.Find(other, noise, random.Next(2) == 0);

                var alive = Alive(tree);
                for (var i = 0; i < tree.Parts.Length; i++)
                    if (random.Next(4) == 0) BlockSet.Remove(alive, i);
                var wreck = random.Next(2) == 0;
                used.Find(tree, alive, wreck);
                fresh = new PartBranches(tree.Parts.Length);
                fresh.Find(tree, alive, wreck);
                Assert.Equal(fresh.Pieces.ToArray(), used.Pieces.ToArray());
                Assert.Equal((fresh.Count, fresh.Kept), (used.Count, used.Kept));
            }
        }
    }

    [Fact]
    public void TheRuleRefusesASetOfPartsThatIsNotTheTreesAndATreeItHasNoRoomFor()
    {
        var tree = Skiff;
        Assert.Throws<ArgumentException>(() => new PartBranches().Find(tree, new ulong[2], wreck: false));
        Assert.Throws<ArgumentException>(() => new PartBranches(tree.Parts.Length - 1).Find(tree, Alive(tree), wreck: false));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PartBranches(-1));
    }

    [Fact]
    public void LabellingTakesNoMemory()
    {
        var branches = new PartBranches();
        var trees = Trees().Select(entry => entry.Tree).ToArray();
        var sets = new List<(PartTree Tree, ulong[] Alive)>();
        var random = new Random(9);
        foreach (var tree in trees)
        {
            for (var round = 0; round < 64; round++)
            {
                var alive = Alive(tree);
                for (var i = 0; i < tree.Parts.Length; i++)
                    if (random.Next(5) == 0) BlockSet.Remove(alive, i);
                sets.Add((tree, alive));
            }
        }

        var found = 0;
        foreach (var (tree, alive) in sets) branches.Find(tree, alive, wreck: false);
        var probe = new AllocationProbe();
        foreach (var (tree, alive) in sets)
        {
            while (probe.Measuring())
            {
                branches.Find(tree, alive, wreck: false);
                found += branches.Count + (branches.Whole(tree, alive, wreck: true) ? 1 : 0);
            }
        }

        Assert.True(found > 0);
        Assert.Equal(0, probe.Bytes);
    }
}
