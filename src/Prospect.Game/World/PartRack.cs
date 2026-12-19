using System.Numerics;

namespace Prospect.Game.World;

/// <summary>The clear space inside a rack in millimetres, inset from both end flanges.</summary>
public sealed record PartRack(int Width, int Height, int Inset, BlockFacing Face)
{
    public const float Cell = .001f;
    public GridSize Size(in ResolvedPart part)
    {
        var box = part.Box(0);
        return new(Width, Height, box.Max.Z - box.Min.Z - 2 * Inset);
    }

    internal bool Valid(in ResolvedPart part)
    {
        if (part.Definition.Boxes.Length != 1 || Inset < 0 || !Enum.IsDefined(Face)) return false;
        var box = part.Box(0);
        return Width > 0 && Height > 0 && Width <= box.Max.X - box.Min.X && Height <= box.Max.Y - box.Min.Y
            && 2L * Inset < box.Max.Z - box.Min.Z;
    }

    internal int Capacity(in ResolvedPart part, CargoCatalog? cargo) =>
        CargoPacking.Capacity(cargo ?? throw new InvalidDataException("A live rack requires cargo rules."), Size(part), Cell);

    internal static Vector3 Local(HullDesign design, CargoCatalog cargo, int rack, int size, GridSize at)
    {
        var shape = cargo.Sizes[size].Shape;
        var cells = design.RackSize(rack);
        return new Vector3(at.X + shape.X * .5f, at.Y + shape.Y * .5f, at.Z + shape.Z * .5f) * cargo.UnitSize
            - new Vector3(cells.X, cells.Y, cells.Z) * (.5f * Cell);
    }

    /// <summary>Rotation of a packed container relative to its hull.</summary>
    public static Quaternion Turn(HullDesign design, int rack) =>
        design.Parts is null ? Quaternion.Identity : design.CargoSolids[rack].Orientation;

    /// <summary>The slot, optionally slid out of the open face by the given margin.</summary>
    public static Vector3 Point(HullDesign design, CargoCatalog cargo, int rack, int size, GridSize at, float? margin = null)
    {
        var box = design.CargoSolids[rack];
        var p = Local(design, cargo, rack, size, at);
        if (margin is { } gap)
        {
            var face = design.RackFace(rack);
            var axis = Facings.Axis(face);
            p[axis] = Facings.Sign(face) * (box.Half[axis] + FreeContainers.Half(cargo, size)[axis] + gap);
        }
        return box.Center + Vector3.Transform(p, box.Orientation);
    }

    internal static bool ClearExit(HullDesign design, CargoCatalog cargo, ReadOnlySpan<ulong> alive, in HoldContainer held)
    {
        var rack = design.CargoSolids[held.Rack];
        // Sweep the whole gap from the opening to the release point, even for a thin obstruction.
        var gap = cargo.UnitSize * .1f;
        var exit = Point(design, cargo, held.Rack, held.Size, held.At, gap * .5f);
        var half = FreeContainers.Half(cargo, held.Size);
        half[Facings.Axis(design.RackFace(held.Rack))] += gap * .5f;
        static Double3 D(Vector3 v) => new(v.X, v.Y, v.Z);
        static PartSolid Box(Vector3 center, Vector3 half, Quaternion turn) => new(0, D(center),
            D(Vector3.Transform(Vector3.UnitX, turn)), D(Vector3.Transform(Vector3.UnitY, turn)),
            D(Vector3.Transform(Vector3.UnitZ, turn)), D(half));
        var body = Box(exit, half, rack.Orientation);
        foreach (ref readonly var other in design.Collision.Boxes.AsSpan())
        {
            if (other.Owner == held.Rack || !alive.IsEmpty && !BlockSet.Has(alive, other.Owner)) continue;
            if (PartOverlap.Overlap(body, Box(other.Center, other.Half, other.Orientation))) return false;
        }
        return true;
    }
}
