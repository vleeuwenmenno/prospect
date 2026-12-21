using System.Numerics;
using System.Runtime.InteropServices;
using Brutal.Numerics;
using Prospect.Game.World;

namespace Prospect.Client.Render;

/// <summary>
/// One dent as <c>mesh.vert</c> reads it (its <c>DentRecord</c>), in the frame of the part it bends. A part's records
/// lie one after another. The first record of a frame's buffer holds no dent but the look's figures (<see cref="Look"/>), so a
/// part's first record is never 0 and 0 says it has none.
/// </summary>
/// <param name="CentreRadius">The struck place, and how far the dent reaches across the blow; below zero when the part has another record after this one.</param>
/// <param name="IntoDepth">The way of the blow, a unit vector, and how deep it goes, in metres.</param>
/// <param name="AcrossSeed">A unit vector across the blow; then a whole number that seeds the creases, plus how hard the blow was, 0 to under 1.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct DentRecord(float4 CentreRadius, float4 IntoDepth, float4 AcrossSeed)
{
    /// <summary>Records a frame may hold, the look's among them. A part that finds no room is drawn unbent.</summary>
    internal const int Limit = 4096;

    /// <summary>The figures every dent is drawn by.</summary>
    internal static DentRecord Look(DentLook look) => new(new float4(look.Crumple, look.Crease, look.Scrape, 0f), default, default);
}

/// <summary>
/// A dent in the ship's frame, worked out once a hull and frame, ready to be turned into the frame of each part it
/// reaches. Every part takes the same place, way and creases, so parts that meet are bent as one.
/// </summary>
internal readonly record struct DentShape(Vector3 Point, float Radius, Vector3 Into, float Depth, Vector3 Across, float Seed)
{
    // Details stand a little past a part's boxes; a dent beside them bends them too.
    private const float Slack = 0.1f;

    /// <summary>The dent of a design. <paramref name="share"/> takes from its depth, for one too small on screen to see whole.</summary>
    internal static DentShape Of(HullDesign design, Dent dent, float share = 1f)
    {
        var into = dent.Direction;
        var across = Vector3.Normalize(Vector3.Cross(into, Math.Abs(into.Y) < 0.8f ? Vector3.UnitY : Vector3.UnitX));
        var seed = (uint)(dent.Word * 0x9E3779B97F4A7C15ul >> 57);
        return new DentShape(dent.Point(design), dent.Radius(design), into, dent.Depth(design) * share, across,
            seed + dent.Strength / 256f * share);
    }

    /// <summary>Whether it bends anything of a part of the design.</summary>
    internal bool Reaches(HullDesign design, int part)
    {
        var away = Vector3.Max(Vector3.Abs(Point - design.BlockOffsets[part]) - design.BlockHalfExtents[part], Vector3.Zero);
        var reach = Radius * Dent.Length + design.PartWidths[part] * Slack;
        return away.LengthSquared() < reach * reach;
    }

    /// <summary>The same dent in the frame of a part that stands at <paramref name="place"/>, turned so, in the ship.</summary>
    internal DentRecord For(Vector3 place, Quaternion rotation, bool more)
    {
        var back = Quaternion.Conjugate(rotation);
        var at = Vector3.Transform(Point - place, back);
        var into = Vector3.Transform(Into, back);
        var across = Vector3.Transform(Across, back);
        return new DentRecord(new float4(at.X, at.Y, at.Z, more ? -Radius : Radius), new float4(into.X, into.Y, into.Z, Depth), new float4(across.X, across.Y, across.Z, Seed));
    }
}
