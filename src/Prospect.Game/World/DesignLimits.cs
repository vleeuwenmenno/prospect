using System.Text.Json;

namespace Prospect.Game.World;

/// <summary>Whole extents in packing cells: a rack's width, height and depth in the containers' unit.</summary>
public readonly record struct GridSize(int X, int Y, int Z);

/// <summary>Content-owned bounds on what a ship's shell, beams and racks may cost (<c>content/rules/ships.json</c>).</summary>
public sealed record DesignLimits
{
    /// <summary>
    /// The longest side of a rack in packing cells that a server's packing scratch is sized for: a rack whose grid
    /// is longer packs nothing.
    /// </summary>
    public int MaxRackSide { get; init; } = 64;
    /// <summary>Damage-safe shell vertices per design.</summary>
    public int SurfaceVertices { get; init; } = GeometryAdmission.MaxVertices;
    /// <summary>Damage-safe shell indices per design, three a triangle.</summary>
    public int SurfaceIndices { get; init; } = GeometryAdmission.MaxIndices;
    /// <summary>Maximum face-neighbour checks during admission.</summary>
    public int GeometryPairTests { get; init; } = 6000000;
    /// <summary>The shape every shield shell takes, shared so that a server and its clients admit the same designs.</summary>
    public ShellShape Shield { get; init; } = ShellShape.Default;
    /// <summary>The most tractor beams and mining lasers a design may have.</summary>
    public int MaxMounts { get; init; } = 1024;

    internal static DesignLimits Read(JsonElement e, string source)
    {
        var limits = new DesignLimits
        {
            MaxRackSide = e.GetProperty("maxRackSide"u8).GetInt32(),
            SurfaceVertices = e.GetProperty("surfaceVertices"u8).GetInt32(),
            SurfaceIndices = e.GetProperty("surfaceIndices"u8).GetInt32(),
            GeometryPairTests = e.GetProperty("geometryPairTests"u8).GetInt32(),
            Shield = new ShellShape(e.GetProperty("shieldRoundness"u8).GetSingle(), e.GetProperty("shieldBlend"u8).GetSingle()),
            MaxMounts = e.GetProperty("maxMounts"u8).GetInt32(),
        };
        if (limits.MaxMounts is < 0 or > 65535)
            throw new InvalidDataException($"{source}: maxMounts must be from 0 to 65535");
        if (limits.MaxRackSide is < 1 or > 256 || limits.SurfaceVertices is < 36 or > GeometryAdmission.MaxVertices || limits.SurfaceIndices is < 36 or > GeometryAdmission.MaxIndices || limits.GeometryPairTests is < 6 or > 6000000 || !limits.Shield.IsValid)
            throw new InvalidDataException($"{source}: invalid design limits");
        return limits;
    }
}
