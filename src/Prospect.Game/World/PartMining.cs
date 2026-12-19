using System.Numerics;

namespace Prospect.Game.World;

/// <summary>
/// A mining laser part's figures, named as a block's <c>"laser"</c> entry names them and held to the same bounds
/// (<see cref="LaserSpec.Read"/>). No tier scales a part's: each size is written out in the catalogue. The beam
/// leaves the middle of the part's outer face, local +Z, which is also the axis its gimbal is measured from.
/// </summary>
public sealed record PartLaser(float Range, float CutRadius, float CutRate, float Power, float GimbalDegrees,
    float HeatSeconds, float CoolSeconds, float UnlockHeat, ModuleQuality Quality = ModuleQuality.Common)
{
    /// <summary>Whether every figure is inside the bounds a block's laser is held to; a value that is no number fails.</summary>
    internal bool Valid => Range is > 0 and <= 1000 && CutRadius is > 0 and <= 2 && CutRate is > 0 and <= 10
        && Power is > 0 and <= 10000 && GimbalDegrees is > 0 and < 90 && HeatSeconds is >= .5f and <= 3600
        && CoolSeconds is >= .5f and <= 3600 && UnlockHeat is > 0 and < 1 && Enum.IsDefined(Quality);

    /// <summary>The figures as every laser rule reads them (<see cref="LaserHeat"/>, the server's plan, prediction).</summary>
    public LaserSpec Spec() => new(Range, CutRadius, CutRate, Power, GimbalDegrees, Quality)
    {
        HeatRate = 1f / HeatSeconds,
        CoolRate = 1f / CoolSeconds,
        UnlockHeat = UnlockHeat,
    };
}

/// <summary>
/// An ore hopper part's intake: the one face of its box a chunk goes in through, in the part's own frame. The other
/// five sides are closed, as a rack's are (<see cref="PartRack"/>).
/// </summary>
public sealed record PartHopper(BlockFacing Face)
{
    internal bool Valid(PartDefinition part) => part.Boxes.Length == 1 && Enum.IsDefined(Face);
}

/// <summary>
/// Where the mining parts of a ship of parts are, in the hull's frame and metres about the command pivot: the frame
/// <see cref="HullDesign.MountOffsets"/> and the turned solids are in. One place, so the server's plan, the tractor's
/// path and what a client draws cannot differ.
/// </summary>
public static class PartMining
{
    /// <summary>The <c>ore</c> figure: tonnes of raw ore a bin part holds when full. Only an <c>oreBin</c> has one.</summary>
    public const string OreFigure = "ore";

    /// <summary>The most a single bin part may hold, in tonnes: its kilograms stay far inside what a float of mass carries exactly enough.</summary>
    public const double MaxOreTonnes = 1_000_000;

    /// <summary>The way a mount of a part design points: the outward axis of the part it is, local +Z turned into the hull's frame.</summary>
    public static Vector3 Outward(HullDesign design, int mount) =>
        Vector3.Transform(Vector3.UnitZ, design.CargoSolids[design.Mounts[mount].Parent].Orientation);

    /// <summary>
    /// A hopper part's intake face: its middle, the unit normal out of it and the face's half extents along the
    /// part's own axes (zero along the normal), with the turn that takes those axes into the hull's frame.
    /// </summary>
    internal static void Intake(HullDesign design, int hopper, out Vector3 middle, out Vector3 normal, out Vector3 half, out Quaternion turn)
    {
        var box = design.CargoSolids[hopper];
        var face = design.HopperFace(hopper);
        var axis = Facings.Axis(face);
        var local = Facings.Vector(face);
        turn = box.Orientation;
        normal = Vector3.Transform(local, turn);
        middle = box.Center + Vector3.Transform(local * box.Half, turn);
        half = box.Half;
        half[axis] = 0;
    }
}

/// <summary>
/// Ore kept through an edit or a repair of a ship of parts, bin to bin. A bin of the new tree keeps what the same
/// part of the old tree held (<see cref="PartFuel.Match"/>: the same attachments from the command part under the
/// same kinds of part), up to what it holds; what does not fit there, and what bins that are gone or are another
/// part now held, goes into the other new bins by <see cref="OreBins.Add"/>, and only what finds no room is dumped.
/// Plain arithmetic in bin order. Never allocates.
/// </summary>
public static class PartOre
{
    /// <summary>
    /// Fills <paramref name="after"/>, one record a bin of <paramref name="to"/>, from <paramref name="before"/>, what
    /// each bin of <paramref name="from"/> held, and returns the kilograms dumped. Both designs are ships of parts.
    /// </summary>
    public static double Transfer(HullDesign from, ReadOnlySpan<OreBin> before, HullDesign to, Span<OreBin> after)
    {
        after.Fill(OreBin.Empty);
        var old = from.Bins;
        var next = to.Bins;
        Span<int> same = stackalloc int[to.Parts!.Parts.Length];
        PartFuel.Match(from.Parts!, to.Parts, same);

        // What each old bin still has to give once the bin in its place took its share.
        Span<double> left = stackalloc double[OreBins.MaxBins];
        for (var i = 0; i < old.Length; i++)
            left[i] = i < before.Length && !before[i].IsEmpty && before[i].Resource >= 0 ? Math.Min(before[i].Kg, old[i].Capacity) : 0;

        for (var j = 0; j < next.Length && j < after.Length; j++)
        {
            var part = same[next[j].Block];
            var bin = part < 0 ? -1 : from.BinOf(part);
            if (bin < 0 || !(left[bin] > 0)) continue;
            var take = Math.Min(left[bin], next[j].Capacity);
            after[j] = new OreBin { Kg = take, Resource = before[bin].Resource, Grade = before[bin].Grade };
            left[bin] -= take;
        }

        var dumped = 0.0;
        for (var i = 0; i < old.Length; i++)
        {
            if (!(left[i] > 0)) continue;
            dumped += left[i] - OreBins.Add(after, next, to.FullSet, before[i].Resource, left[i], before[i].Grade);
        }

        return dumped;
    }
}
