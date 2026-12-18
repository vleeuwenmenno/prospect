using System.Numerics;

namespace Prospect.Game.World;

/// <summary>Why a tree of parts is no ship a hull in play may be made of.</summary>
public enum PartRefusal : byte
{
    /// <summary>The tree is admitted.</summary>
    None,

    /// <summary>More parts than a hull's record carries hit points for, or than the catalogue allows.</summary>
    TooManyParts,

    /// <summary>More tanks than the own hull's header tells kilograms for.</summary>
    TooManyTanks,

    /// <summary>More nozzles than part flight fires.</summary>
    TooManyNozzles,

    /// <summary>Two parts lie inside each other.</summary>
    Overlap,
}

/// <summary>
/// The one admission of a tree of parts as a ship in play. <see cref="PartRules.TryCreate"/> says a tree is a tree:
/// every join, the catalogue's limits, its canonical order. This says the tree may be a hull: no more parts, tanks
/// and nozzles than the wire and the flight step carry, and no part inside another. Every way a part design is made
/// passes it (<see cref="HullDesign.OfParts"/>): a file of the content, a server's catalogue as it is downloaded, a
/// saved world's and a player's upload. The Part workshop asks the same function before it sends anything.
/// </summary>
public static class PartAdmission
{
    /// <summary>
    /// The most parts a hull in play may have, whatever a catalogue says: a part's hit points travel in its hull's
    /// record, which carries at most this many (<c>HullRecord.MaxHealth</c>), and the collision tree, the alive bits
    /// and every per-part cache are sized by it.
    /// </summary>
    public const int MaxParts = GeometryAdmission.MaxBlocks;

    /// <summary>
    /// The most tanks: the own hull's kilograms go out as doubles in the snapshot header, which has room for this
    /// many (<see cref="TankFuel.MaxPartTanks"/>).
    /// </summary>
    public const int MaxTanks = TankFuel.MaxPartTanks;

    /// <summary>The most nozzles: part flight's allocator and the plume table are laid out for this many.</summary>
    public const int MaxNozzles = 128;

    /// <summary>
    /// Whether a hull may be made of the tree, and the reason in words when it may not. The counts are asked first
    /// and cost a pass over the parts; the overlap test comes last and is bounded by the catalogue's box limit: each
    /// hidden box asks the tree of boxes once, so at most <c>maxBoxes</c> squared pair tests whatever is sent.
    /// Allocates the tree of boxes; never call it from a tick or a frame.
    /// </summary>
    public static PartRefusal Check(PartTree tree, out string problem)
    {
        var limits = tree.Catalog.Limits;
        var most = Math.Min(MaxParts, limits.MaxParts);
        if (tree.Parts.Length > most)
        {
            problem = $"a part ship has at most {most} parts";
            return PartRefusal.TooManyParts;
        }

        int tanks = 0, nozzles = 0;
        for (var i = 0; i < tree.Parts.Length; i++)
        {
            var definition = tree.Resolved[i].Definition;
            if (definition.Role == "tank") tanks++;
            else if (definition.Role is "engine" or "thruster") nozzles += definition.Nozzles.Length;
        }

        if (tanks > MaxTanks)
        {
            problem = $"a part ship has at most {MaxTanks} tanks";
            return PartRefusal.TooManyTanks;
        }

        if (nozzles > MaxNozzles)
        {
            problem = $"a part ship has at most {MaxNozzles} nozzles";
            return PartRefusal.TooManyNozzles;
        }

        if (PartOverlap.First(tree, out var self, out var other))
        {
            problem = $"part {self} ({tree.Parts[self].Type}) lies inside part {other} ({tree.Parts[other].Type})";
            return PartRefusal.Overlap;
        }

        problem = "";
        return PartRefusal.None;
    }
}

/// <summary>
/// Whether parts lie inside each other: the one rule the Part workshop refuses a placement by and a server refuses
/// a design by. Solids are the parts' hidden boxes, turned as their parts are.
/// </summary>
public static class PartOverlap
{
    /// <summary>
    /// The first two parts of a tree that lie inside each other, in the tree's order. Builds the tree of boxes;
    /// a caller that has one asks <see cref="Clash"/>.
    /// </summary>
    public static bool First(PartTree tree, out int self, out int other)
    {
        var solids = new BoxCollision(HullCollider.Expand(tree), true);
        var alive = new ulong[BlockSet.WordCount(tree.Parts.Length)];
        BlockSet.Fill(alive, tree.Parts.Length);
        return Clash(solids, alive, tree.Parts, tree.Resolved, tree.Poses, 0, tree.Parts.Length, out self, out other);
    }

    /// <summary>
    /// Whether two solids overlap. The collision tree and the separating-axis test use floats, so a penetration of
    /// up to a tenth of a millimetre is none: parts that meet flush touch and do not overlap.
    /// </summary>
    internal static bool Overlap(in HullCollider a, in HullCollider b)
    {
        var turn = HullCollider.Compose(Quaternion.Conjugate(b.Orientation), a.Orientation);
        return BoxCollision.Contact<PartFrame>(b.Local(a.Center - b.Center), a.Half, turn, b.Half, out _, out float depth) && depth > 0.0001f;
    }

    /// <summary>
    /// The part a box runs into, or -1. A slot is inside the bay solid. A tilted surface foot may bite into its own
    /// pad only while the box centre remains outside. Neither exception extends to another part.
    /// </summary>
    internal static int Blocked(BoxCollision solids, ReadOnlySpan<ulong> alive, ReadOnlySpan<PartInstance> parts, in HullCollider box,
        int self, int parent, PartJoin kind, in PartPose joint, PartAngles angles)
    {
        var half = PartFrame.Bounds(box.Half, box.Orientation);
        int cursor = 0, visits = solids.NodeCount;
        while (solids.Next(ref cursor, box.Center - half, box.Center + half, alive, ref visits, out int id))
        {
            ref readonly var other = ref solids.Boxes[id];
            if (other.Owner == self) continue;
            // Internal pairs are checked from the child, which knows its pad or slot.
            if (self >= 0 && parts[other.Owner].Parent == self) continue;
            if (other.Owner == parent && (kind == PartJoin.Slot || kind == PartJoin.Surface &&
                (angles.X != 0 || angles.Y != 0) &&
                Vector3.Dot(box.Center - joint.Origin.RelativeTo(default), joint.Z.RelativeTo(default)) > 0)) continue;
            if (Overlap(box, other)) return other.Owner;
        }
        return -1;
    }

    /// <summary>The first two parts that overlap, of which the first lies between start and end.</summary>
    internal static bool Clash(BoxCollision solids, ReadOnlySpan<ulong> alive, ReadOnlySpan<PartInstance> parts,
        ReadOnlySpan<ResolvedPart> resolved, ReadOnlySpan<PartPose> poses, int start, int end, out int self, out int other)
    {
        for (self = start; self < end; self++)
        {
            var p = parts[self];
            var node = default(PartNode);
            var joint = default(PartPose);
            if (p.Parent >= 0)
            {
                var parent = resolved[p.Parent];
                node = parent.Node(parent.Definition.Index(p.Join.On));
                joint = poses[p.Parent].Compose(node.Frame(p.Join.U, p.Join.V));
            }
            var (first, last) = solids.Of(self);
            for (int j = first; j < last; j++)
                if ((other = Blocked(solids, alive, parts, solids.Boxes[j], self, p.Parent, node.Kind, joint, p.Join.Angles)) >= 0) return true;
        }
        other = -1;
        return false;
    }
}
