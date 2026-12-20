using System.Numerics;
using System.Runtime.InteropServices;

namespace Prospect.Game.World;

/// <summary>A shield shell vertex in the hull's own frame and metres, laid out as the client's mesh vertex.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct ShellVertex
{
    /// <summary>Where the vertex is.</summary>
    public Vector3 Position;

    /// <summary>The shell's outward unit normal there.</summary>
    public Vector3 Normal;
}

/// <summary>
/// The shape of every shield shell, as shares of the block size. Shared content (the block limits), so a server and
/// its clients build and admit the same shells.
/// </summary>
/// <param name="Roundness">The share of the margin grown round rather than square, above 0 up to 1.</param>
/// <param name="Blend">The radius gaps and creases are closed with: gaps under about four times it close.</param>
public readonly record struct ShellShape(float Roundness, float Blend)
{
    /// <summary>A round shell that closes gaps of about a cell.</summary>
    public static readonly ShellShape Default = new(1f, 0.3f);

    /// <summary>Whether the figures are ones the builder accepts.</summary>
    public bool IsValid => Roundness is >= 0.1f and <= 1f && Blend is >= 0f and <= 0.5f;
}

/// <summary>What one shell build took, against the room the builder has.</summary>
public struct ShellWork
{
    /// <summary>Cells looked at near the blocks, and how many of them the surface passes through.</summary>
    public int Cells, SurfaceCells;

    /// <summary>Field samples taken, and block distances worked out for them.</summary>
    public int Samples;
    public long Distances;

    /// <summary>Tree nodes visited finding the blocks near a sample.</summary>
    public long Visits;

    /// <summary>Cells drawn one by one, runs drawn whole, and the cells those runs stand for.</summary>
    public int LoneCells, Runs, RunCells;

    /// <summary>Vertices and indices written, and the distinct crossings found (some fall on no triangle).</summary>
    public int Vertices, Indices, Unique;

    /// <summary>Separate box-shaped parts triangulated with exact rounded-surface vertices and analytic normals.</summary>
    public int RoundedBoxes;

    /// <summary>Why the build stopped short, or null when it finished.</summary>
    public string? Overflow;
}
