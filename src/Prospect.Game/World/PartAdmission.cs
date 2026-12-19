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

    /// <summary>Jump drives of more than one kind: a ship jumps one way, as a ship of blocks does.</summary>
    MixedDrives,

    /// <summary>The loose cargo record cannot name every tractor.</summary>
    TooManyTractors,

    /// <summary>More tractor beams and mining lasers together than a design has mounts for.</summary>
    TooManyLasers,

    /// <summary>More ore bins than the pilot is told of.</summary>
    TooManyBins,

    /// <summary>More ore hoppers than a design may have.</summary>
    TooManyHoppers,

    /// <summary>More drone bays than the pilot is told of.</summary>
    TooManyBays,

    /// <summary>Asteroid locators of both kinds: a ship carries basic ones or advanced ones, as a ship of blocks does.</summary>
    MixedLocators,

    /// <summary>
    /// A craft part (an escape drone or a work drone) in a tree of more than one part: such a part is a craft on its
    /// own, and a ship that carried one would fly by a drone's reactor, battery and jets.
    /// </summary>
    CraftPart,
}

/// <summary>
/// The one admission of a tree of parts as a ship in play. <see cref="PartRules.TryCreate"/> says a tree is a tree:
/// every join, the catalogue's limits, its canonical order. This says the tree may be a hull: no more parts, tanks
/// and nozzles than the wire and the flight step carry, jump drives of one kind, and no part inside another. Every way a part design is made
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
    public static PartRefusal Check(PartTree tree, out string problem, DesignLimits? limits = null) => Check(tree, out problem, out _, limits);

    /// <summary>
    /// As the other form, handing back the tree of boxes the overlap test built when it got that far, so the design
    /// made of an admitted tree takes it as its collision tree instead of building a second.
    /// </summary>
    internal static PartRefusal Check(PartTree tree, out string problem, out BoxCollision? solids, DesignLimits? blockLimits = null)
    {
        solids = null;
        var limits = tree.Catalog.Limits;
        var most = Math.Min(MaxParts, limits.MaxParts);
        if (tree.Parts.Length > most)
        {
            problem = $"a part ship has at most {most} parts";
            return PartRefusal.TooManyParts;
        }

        for (var i = 0; i < tree.Parts.Length && tree.Parts.Length > 1; i++)
            if (tree.Resolved[i].Definition.Craft)
            {
                problem = $"a {tree.Resolved[i].Definition.Role} part is a craft on its own and cannot be part of a ship";
                return PartRefusal.CraftPart;
            }

        int tanks = 0, nozzles = 0, tractors = 0, lasers = 0, bins = 0, hoppers = 0;
        int bays = 0, basicLocators = 0, advancedLocators = 0;
        var jump = FtlKind.None;
        var mixed = false;
        for (var i = 0; i < tree.Parts.Length; i++)
        {
            var definition = tree.Resolved[i].Definition;
            if (definition.Bay != null) bays++;
            if (definition.Scanner is { } scanner && PartScanner.FamilyOf(definition.Role) == ModuleFamily.AsteroidLocator)
            {
                if (scanner.Filter) advancedLocators++;
                else basicLocators++;
            }
            if (definition.Tractor != null) tractors++;
            if (definition.Laser != null) lasers++;
            if (definition.Hopper != null) hoppers++;
            if (definition.Role == "oreBin") bins++;
            if (definition.Role == "tank") tanks++;
            else if (definition.Role is "engine" or "thruster" || definition.Craft) nozzles += definition.Nozzles.Length;
            var kind = definition.Jump;
            if (kind == FtlKind.None) continue;
            mixed |= jump != FtlKind.None && jump != kind;
            jump = kind;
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

        // A rack is named by the part index, already bounded by MaxParts. A beam is a mount on the wire.
        if (blockLimits != null && tractors > blockLimits.MaxMounts)
        {
            problem = $"a part ship has at most {blockLimits.MaxMounts} tractor beams";
            return PartRefusal.TooManyTractors;
        }

        // A laser is a mount beside the beams, and a mount is what the wire names a beam by: together they stay
        // within the design's mounts. How many lasers fire and keep heat is the mining rules' own limit, as for blocks.
        if (blockLimits != null && tractors + lasers > blockLimits.MaxMounts)
        {
            problem = $"a part ship has at most {blockLimits.MaxMounts} tractor beams and mining lasers";
            return PartRefusal.TooManyLasers;
        }

        // The pilot is told of every bin in one message and scratch for them lives on the stack; the hoppers are
        // searched for every held chunk. The block limits may be tighter, and the stand-in design is held to them.
        var mostBins = Math.Min(OreBins.MaxBins, blockLimits?.MaxBins ?? OreBins.MaxBins);
        if (bins > mostBins)
        {
            problem = $"a part ship has at most {mostBins} ore bins";
            return PartRefusal.TooManyBins;
        }

        var mostHoppers = Math.Min(OreBins.MaxHoppers, blockLimits?.MaxHoppers ?? OreBins.MaxHoppers);
        if (hoppers > mostHoppers)
        {
            problem = $"a part ship has at most {mostHoppers} ore hoppers";
            return PartRefusal.TooManyHoppers;
        }

        if (mixed)
        {
            problem = "a ship has jump drives of one kind only";
            return PartRefusal.MixedDrives;
        }

        // The pilot is told of every bay in one message, and the server keeps a fixed page of records a hull. The
        // block limits may be tighter, and the stand-in design is held to them.
        var mostBays = Math.Min(DroneBayRules.MaxBays, blockLimits?.MaxBays ?? DroneBayRules.MaxBays);
        if (bays > mostBays)
        {
            problem = $"a part ship has at most {mostBays} drone bays";
            return PartRefusal.TooManyBays;
        }

        // One locator is the hull's equipment, and which kind it is decides whether a pulse may carry a filter: a
        // ship with both would change kind as parts were lost. Several of one kind stay allowed.
        if (basicLocators > 0 && advancedLocators > 0)
        {
            problem = "a ship has asteroid locators of one kind only";
            return PartRefusal.MixedLocators;
        }

        solids = new BoxCollision(HullCollider.Expand(tree), true);
        if (PartOverlap.First(tree, solids, out var self, out var other))
        {
            problem = $"part {self} ({tree.Parts[self].Type}) lies inside part {other} ({tree.Parts[other].Type})";
            return PartRefusal.Overlap;
        }

        problem = "";
        return PartRefusal.None;
    }
}

/// <summary>
/// A hidden box of a part in exact figures: its middle, axes and half size in doubles, worked out from the
/// catalogue's whole millimetres and the part's pose (whole degrees through <see cref="PartPose"/>) by plain
/// arithmetic in a fixed order. It is what admission decides by, so a design is refused or admitted the same way on
/// every machine; <see cref="HullCollider"/> is the same box rounded to single precision for flight.
/// </summary>
/// <param name="Owner">The part, in the tree's (or the branch's) order.</param>
/// <param name="Center">The box's middle.</param>
/// <param name="X">Its first axis, of unit length to within rounding.</param>
/// <param name="Y">Its second axis.</param>
/// <param name="Z">Its third axis.</param>
/// <param name="Half">Half its size along its own axes.</param>
public readonly record struct PartSolid(int Owner, Double3 Center, Double3 X, Double3 Y, Double3 Z, Double3 Half)
{
    /// <summary>
    /// Every hidden box of a tree, in the order <see cref="HullCollider.Expand(PartTree)"/> gives them, so the two
    /// arrays name a box by one index.
    /// </summary>
    public static PartSolid[] Expand(PartTree tree)
    {
        var solids = new PartSolid[tree.BoxCount];
        var next = 0;
        for (var i = 0; i < tree.Parts.Length; i++)
            next += Expand(tree.Resolved[i], tree.Poses[i], i, solids.AsSpan(next));
        return solids;
    }

    internal static int Expand(in ResolvedPart part, in PartPose pose, int owner, Span<PartSolid> solids)
    {
        for (var j = 0; j < part.Definition.Boxes.Length; j++)
        {
            var box = part.Box(j);
            var low = box.Min.Metres;
            var high = box.Max.Metres;
            solids[j] = new(owner, pose.Point((low + high) * 0.5), pose.X, pose.Y, pose.Z, (high - low) * 0.5);
        }
        return part.Definition.Boxes.Length;
    }

    /// <summary>Half the size of the axis-aligned box that holds this one, in exact figures.</summary>
    internal Double3 Bounds() => new(
        Math.Abs(X.X) * Half.X + Math.Abs(Y.X) * Half.Y + Math.Abs(Z.X) * Half.Z,
        Math.Abs(X.Y) * Half.X + Math.Abs(Y.Y) * Half.Y + Math.Abs(Z.Y) * Half.Z,
        Math.Abs(X.Z) * Half.X + Math.Abs(Y.Z) * Half.Y + Math.Abs(Z.Z) * Half.Z);

    internal static double Dot(Double3 a, Double3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
}

/// <summary>
/// Whether parts lie inside each other: the one rule the Part workshop refuses a placement by and a server refuses
/// a design by. Solids are the parts' hidden boxes, turned as their parts are. Every choice it makes is worked out in
/// doubles, in a fixed order, from <see cref="PartSolid"/>s and the exact poses, with <see cref="Margin"/> on each:
/// the tree of boxes in single precision only finds candidates, and finds every pair the exact test could call an
/// overlap, so it never decides.
/// </summary>
public static class PartOverlap
{
    /// <summary>
    /// Metres two solids must reach into each other to overlap, and a tilted surface part's box middle must stand
    /// outside its pad's plane for the part to bite into its pad: a tenth of a millimetre. Parts that meet flush touch
    /// and do not overlap, and a middle on the plane is not outside it, whatever the rounding.
    /// </summary>
    public const double Margin = 0.0001;

    /// <summary>
    /// The first two parts of a tree that lie inside each other, in the tree's order. Builds the tree of boxes;
    /// a caller that has one asks <see cref="Clash"/>.
    /// </summary>
    public static bool First(PartTree tree, out int self, out int other) =>
        First(tree, new BoxCollision(HullCollider.Expand(tree), true), out self, out other);

    /// <summary>As the other form, with the tree of boxes the caller built of the tree's solids.</summary>
    internal static bool First(PartTree tree, BoxCollision solids, out int self, out int other)
    {
        var alive = new ulong[BlockSet.WordCount(tree.Parts.Length)];
        BlockSet.Fill(alive, tree.Parts.Length);
        return Clash(solids, PartSolid.Expand(tree), alive, tree.Parts, tree.Resolved, tree.Poses, 0, tree.Parts.Length, out self, out other);
    }

    /// <summary>
    /// Whether two solids reach into each other by more than <see cref="Margin"/> along every one of the fifteen
    /// separating axes: each box's three, then the nine cross products, in that order. A cross axis of two nearly
    /// parallel edges (squared length under 1e-12) is passed over, as the face axes already hold that case.
    /// </summary>
    internal static bool Overlap(in PartSolid a, in PartSolid b)
    {
        // The second box's axes in the first's frame, and the way between their middles in it.
        Span<double> r = stackalloc double[9];
        r[0] = PartSolid.Dot(a.X, b.X); r[1] = PartSolid.Dot(a.X, b.Y); r[2] = PartSolid.Dot(a.X, b.Z);
        r[3] = PartSolid.Dot(a.Y, b.X); r[4] = PartSolid.Dot(a.Y, b.Y); r[5] = PartSolid.Dot(a.Y, b.Z);
        r[6] = PartSolid.Dot(a.Z, b.X); r[7] = PartSolid.Dot(a.Z, b.Y); r[8] = PartSolid.Dot(a.Z, b.Z);
        var between = b.Center - a.Center;
        Span<double> t = [PartSolid.Dot(between, a.X), PartSolid.Dot(between, a.Y), PartSolid.Dot(between, a.Z)];
        Span<double> ha = [a.Half.X, a.Half.Y, a.Half.Z];
        Span<double> hb = [b.Half.X, b.Half.Y, b.Half.Z];

        for (var i = 0; i < 3; i++)
        {
            var reach = ha[i] + hb[0] * Math.Abs(r[3 * i]) + hb[1] * Math.Abs(r[3 * i + 1]) + hb[2] * Math.Abs(r[3 * i + 2]);
            if (reach - Math.Abs(t[i]) <= Margin) return false;
        }

        for (var j = 0; j < 3; j++)
        {
            var along = t[0] * r[j] + t[1] * r[3 + j] + t[2] * r[6 + j];
            var reach = ha[0] * Math.Abs(r[j]) + ha[1] * Math.Abs(r[3 + j]) + ha[2] * Math.Abs(r[6 + j]) + hb[j];
            if (reach - Math.Abs(along) <= Margin) return false;
        }

        for (var i = 0; i < 3; i++)
        {
            int i1 = (i + 1) % 3, i2 = (i + 2) % 3;
            for (var j = 0; j < 3; j++)
            {
                int j1 = (j + 1) % 3, j2 = (j + 2) % 3;
                var squared = r[3 * i1 + j] * r[3 * i1 + j] + r[3 * i2 + j] * r[3 * i2 + j];
                if (squared < 1e-12) continue;
                var along = t[i2] * r[3 * i1 + j] - t[i1] * r[3 * i2 + j];
                var reach = ha[i1] * Math.Abs(r[3 * i2 + j]) + ha[i2] * Math.Abs(r[3 * i1 + j]) +
                    hb[j1] * Math.Abs(r[3 * i + j2]) + hb[j2] * Math.Abs(r[3 * i + j1]);
                // The axis is not of unit length: the margin is measured along it as it is.
                if (reach - Math.Abs(along) <= Margin * Math.Sqrt(squared)) return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The part a box runs into, or -1. A slot is inside the bay solid. A tilted surface foot may bite into its own
    /// pad only while the box's middle stands outside the pad's plane by more than <see cref="Margin"/>. Neither
    /// exception extends to another part. <paramref name="exact"/> holds the tree's solids in the order of
    /// <paramref name="solids"/>' boxes.
    /// </summary>
    internal static int Blocked(BoxCollision solids, ReadOnlySpan<PartSolid> exact, ReadOnlySpan<ulong> alive, ReadOnlySpan<PartInstance> parts,
        in PartSolid box, int self, int parent, PartJoin kind, in PartPose joint, PartAngles angles)
    {
        // The single-precision tree only finds candidates. Its bounds are rounded outward from boxes whose middles
        // are rounded by at most a few parts in ten million of the tree's reach; the query is widened by ten times
        // that, so every box the exact test could find reaching into this one is visited.
        var half = box.Bounds();
        var slack = 1e-6 * solids.Radius + Margin;
        var low = new Vector3(Down(box.Center.X - half.X - slack), Down(box.Center.Y - half.Y - slack), Down(box.Center.Z - half.Z - slack));
        var high = new Vector3(Up(box.Center.X + half.X + slack), Up(box.Center.Y + half.Y + slack), Up(box.Center.Z + half.Z + slack));
        var outside = kind == PartJoin.Surface && (angles.X != 0 || angles.Y != 0) &&
            PartSolid.Dot(box.Center - joint.Origin, joint.Z) > Margin;
        int cursor = 0, visits = solids.NodeCount;
        while (solids.Next(ref cursor, low, high, alive, ref visits, out int id))
        {
            var owner = solids.Boxes[id].Owner;
            if (owner == self) continue;
            // Internal pairs are checked from the child, which knows its pad or slot.
            if (self >= 0 && parts[owner].Parent == self) continue;
            if (owner == parent && (kind == PartJoin.Slot || outside)) continue;
            if (Overlap(box, exact[id])) return owner;
        }
        return -1;

        static float Down(double v) => MathF.BitDecrement((float)v);
        static float Up(double v) => MathF.BitIncrement((float)v);
    }

    /// <summary>The first two parts that overlap, of which the first lies between start and end.</summary>
    internal static bool Clash(BoxCollision solids, ReadOnlySpan<PartSolid> exact, ReadOnlySpan<ulong> alive, ReadOnlySpan<PartInstance> parts,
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
                node = parent.Node(parent.Definition.TargetIndex(p.Join.On));
                joint = poses[p.Parent].Compose(node.Frame(p.Join.U, p.Join.V));
            }
            var (first, last) = solids.Of(self);
            for (int j = first; j < last; j++)
                if ((other = Blocked(solids, exact, alive, parts, exact[j], self, p.Parent, node.Kind, joint, p.Join.Angles)) >= 0) return true;
        }
        other = -1;
        return false;
    }
}
