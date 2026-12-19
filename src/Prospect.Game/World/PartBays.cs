using System.Numerics;

namespace Prospect.Game.World;

/// <summary>
/// A drone bay part's figures, named as a block's <c>"bay"</c> entry names them and held to the same bounds
/// (<see cref="BaySpec.Read"/>), with the one face of its box drones leave and dock through, in the part's own
/// frame. No tier scales a part's: each size is written out in the catalogue.
/// </summary>
public sealed record PartBay(int Capacity, int LaunchRate, float RebuildSeconds, float CarryKg, BlockFacing Face,
    ModuleQuality Quality = ModuleQuality.Common)
{
    /// <summary>Whether every figure is inside the bounds a block's bay is held to; a value that is no number fails.</summary>
    internal bool Valid(PartDefinition part) => part.Boxes.Length == 1 && Enum.IsDefined(Face) && Enum.IsDefined(Quality)
        && Capacity is >= 1 and <= DroneBayRules.MaxCapacity && LaunchRate >= 1 && LaunchRate <= Capacity
        && RebuildSeconds is > 0 and <= 86400f && CarryKg is > 0 and <= 1e7f;

    /// <summary>The figures as every bay rule reads them (the server's records, the wire, the Ship window).</summary>
    public BaySpec Spec() => new(Capacity, LaunchRate, RebuildSeconds, Quality, CarryKg);
}

/// <summary>
/// A module scanner part's figures, named as a block's <c>"module"</c> entry names them and held to the same bounds
/// (<see cref="ModuleSpec.Read"/>). The part's role says which family it is; <paramref name="Filter"/> marks the
/// advanced locator, whose pulse carries a <see cref="LocatorFilter"/>. No tier scales a part's.
/// </summary>
public sealed record PartScanner(int Mark, double Range, double Accuracy, double ScanSeconds, double PowerDraw,
    double CooldownSeconds, bool Filter = false, ModuleQuality Quality = ModuleQuality.Common)
{
    /// <summary>The role of the part whose pulse carries a filter: the one thing that tells the two locator kinds apart.</summary>
    public const string AdvancedRole = "advancedLocator";

    /// <summary>The family a part of this role scans as; none for a role that is no module scanner.</summary>
    public static ModuleFamily FamilyOf(string role) => role switch
    {
        "gasScanner" => ModuleFamily.GasScanner,
        "asteroidScanner" => ModuleFamily.AsteroidScanner,
        "asteroidLocator" or AdvancedRole => ModuleFamily.AsteroidLocator,
        _ => ModuleFamily.None,
    };

    /// <summary>
    /// Whether every figure is inside the bounds a block's scanner is held to, and the filter is on the advanced
    /// locator and on nothing else; a value that is no number fails.
    /// </summary>
    internal bool Valid(PartDefinition part) => part.Boxes.Length == 1 && Enum.IsDefined(Quality) && Mark is >= 1 and <= 255
        && Rated(Range) && Accuracy is > 0 and <= 1 && Rated(ScanSeconds) && Rated(PowerDraw) && Rated(CooldownSeconds)
        && Filter == (part.Role == AdvancedRole);

    private static bool Rated(double value) => value is > 0 and <= 1000000;

    /// <summary>The figures as every scan rule reads them (<see cref="ModuleScanRules"/>, the server's scans, the module strip).</summary>
    public ModuleSpec Spec(PartDefinition part) =>
        new(FamilyOf(part.Role), Quality, Mark, part.Variant, Range, Accuracy, ScanSeconds, PowerDraw, CooldownSeconds, Filter);
}

/// <summary>
/// Where the drone bays of a ship of parts open, in the hull's frame and metres about the command pivot: the frame the
/// turned solids are in (<see cref="HullDesign.CargoSolids"/>). <see cref="DroneBayRules"/> asks here for a part
/// design, so launch, hold, recall and dock are one rule for both kinds of ship. Takes no memory.
/// </summary>
public static class PartBays
{
    /// <summary>
    /// A bay part's hatch: its middle, the unit normal out of it and the two unit axes across it, all turned as the
    /// part is. The axes are the part's own, in the order a block's hatch takes the hull's
    /// (<see cref="DroneBayRules.HoldSlot(Vector3, BlockFacing, int, float)"/>).
    /// </summary>
    internal static void Hatch(HullDesign design, int bay, out Vector3 middle, out Vector3 normal, out Vector3 u, out Vector3 v)
    {
        var box = design.CargoSolids[bay];
        var face = design.BayFace(bay);
        var axis = Facings.Axis(face);
        var local = Facings.Vector(face);
        Vector3 across = default, along = default;
        across[(axis + 1) % 3] = 1;
        along[(axis + 2) % 3] = 1;
        normal = Vector3.Transform(local, box.Orientation);
        middle = box.Center + Vector3.Transform(local * box.Half, box.Orientation);
        u = Vector3.Transform(across, box.Orientation);
        v = Vector3.Transform(along, box.Orientation);
    }

    /// <summary>
    /// Whether nothing of the hull it still has stands in the box that runs <paramref name="clearance"/> metres out
    /// from a bay part's hatch, as wide as the hatch and turned as the part is. Other parts count by their turned
    /// solids, by the test admission refuses an overlap by (<see cref="PartOverlap.Overlap"/>): a part that only
    /// touches the way does not block it. The tree of solids finds the candidates; false once
    /// <paramref name="visits"/> of its nodes have been looked at without an answer.
    /// </summary>
    internal static bool HatchClear(HullDesign design, ReadOnlySpan<ulong> alive, int bay, float clearance, int visits)
    {
        if (clearance <= 0) return true;
        var box = design.CargoSolids[bay];
        var face = design.BayFace(bay);
        var axis = Facings.Axis(face);
        var half = box.Half;
        half[axis] = clearance * 0.5f;
        var centre = box.Center + Vector3.Transform(Facings.Vector(face) * (box.Half[axis] + clearance * 0.5f), box.Orientation);
        var way = Solid(centre, half, box.Orientation);
        var reach = BoxCollision.OrientedBounds(half, box.Orientation);
        var solids = design.Collision;
        var cursor = 0;
        while (solids.Next(ref cursor, centre - reach, centre + reach, alive, ref visits, out var id))
        {
            ref readonly var other = ref solids.Boxes[id];
            if (other.Owner == bay) continue;
            if (PartOverlap.Overlap(way, Solid(other.Center, other.Half, other.Orientation))) return false;
        }

        return visits > 0;
    }

    private static PartSolid Solid(Vector3 center, Vector3 half, Quaternion turn) => new(0, Wide(center),
        Wide(Vector3.Transform(Vector3.UnitX, turn)), Wide(Vector3.Transform(Vector3.UnitY, turn)),
        Wide(Vector3.Transform(Vector3.UnitZ, turn)), Wide(half));

    private static Double3 Wide(Vector3 v) => new(v.X, v.Y, v.Z);

    /// <summary>
    /// Drones kept through an edit or a repair of a ship of parts, bay to bay: for each bay of
    /// <paramref name="to"/>, the bay of <paramref name="from"/> it is, or -1. A bay is the same bay when it sits at
    /// the same place in the tree (<see cref="PartFuel.Match"/>: the same path of attachments from the command part)
    /// and is the same part, by type and size: a bay swapped for another kind on the same node is a new bay, built
    /// from nothing. Takes no memory.
    /// </summary>
    public static void Match(HullDesign from, HullDesign to, Span<int> same)
    {
        var before = from.Parts!;
        var after = to.Parts!;
        Span<int> parts = stackalloc int[after.Parts.Length];
        PartFuel.Match(before, after, parts);
        for (var b = 0; b < to.Bays.Length; b++)
        {
            same[b] = -1;
            var part = parts[to.Bays[b]];
            if (part < 0) continue;
            var old = before.Resolved[part].Definition;
            var now = after.Resolved[to.Bays[b]].Definition;
            if (old.Id != now.Id || old.Size != now.Size) continue;
            // By hand: this runs on the tick that applies an edit.
            for (var n = 0; n < from.Bays.Length; n++)
                if (from.Bays[n] == part) same[b] = n;
        }
    }
}
