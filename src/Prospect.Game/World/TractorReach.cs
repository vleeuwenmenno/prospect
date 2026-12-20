using System.Numerics;

namespace Prospect.Game.World;

/// <summary>Shared tractor visibility and cargo fit rules, in the hull's frame and metres about the command pivot.</summary>
public static class TractorReach
{
    private static bool Crosses(Vector3 origin, Vector3 direction, Vector3 half, BlockShape shape)
    {
        var near = 0f; var far = 1f; var hit = true;
        for (var axis = 0; axis < 3 && hit; axis++)
        {
            if (Math.Abs(direction[axis]) < 1e-9f)
            { if (Math.Abs(origin[axis]) >= half[axis] - 1e-5f) hit = false; }
            else
            {
                var a = (-half[axis] - origin[axis]) / direction[axis];
                var b = (half[axis] - origin[axis]) / direction[axis];
                near = Math.Max(near, Math.Min(a, b)); far = Math.Min(far, Math.Max(a, b));
                if (near >= far) hit = false;
            }
        }
        if (hit && shape != BlockShape.Box)
        {
            var normal = BlockShapes.Slant(shape, half);
            var o = Vector3.Dot(normal, origin); var d = Vector3.Dot(normal, direction);
            if (Math.Abs(d) < 1e-9f) { if (o >= 0) hit = false; }
            else if (d < 0) near = Math.Max(near, -o / d);
            else far = Math.Min(far, -o / d);
        }
        return hit && near < far - 1e-6f && far > 1e-6f && near < 1 - 1e-6f;
    }

    internal static bool Clear(HullDesign design, ReadOnlySpan<ulong> alive, Vector3 start, Vector3 end, int except = -1, int emitter = -1)
    {
        foreach (ref readonly var box in design.Collision.Boxes.AsSpan())
        {
            if (box.Owner == except || box.Owner == emitter || !Live(alive, box.Owner)) continue;
            var inverse = Quaternion.Conjugate(box.Orientation);
            if (Crosses(Vector3.Transform(start - box.Center, inverse), Vector3.Transform(end - start, inverse), box.Half, box.Shape)) return false;
        }
        return true;
    }

    internal static bool Sees(HullDesign design, ReadOnlySpan<ulong> alive, int tractor, Vector3 point, float slack = 0, bool final = false)
    {
        var mount = design.Mounts[tractor];
        var start = design.MountOffsets[tractor];
        var range = mount.Type.Tractor!.Range + slack;
        return Live(alive, mount.Parent) && Vector3.DistanceSquared(start, point) <= range * range
            && (final || Clear(design, alive, start, point, emitter: mount.Parent));
    }

    internal static bool PartOpening(HullDesign design, ReadOnlySpan<ulong> alive, int tractor, int rack)
    {
        if ((uint)tractor >= (uint)design.Mounts.Length || (uint)rack >= (uint)design.BlockCount
            || design.Types[rack].Cargo <= 0 || !Live(alive, rack)) return false;
        var cells = design.RackSize(rack);
        return PartFace(design, alive, tractor, rack, design.RackFace(rack), new Vector3(cells.X, cells.Y, cells.Z) * (PartRack.Cell * .5f));
    }

    /// <summary>
    /// A hopper part's intake is in view by the rule of a rack part's opening (<see cref="PartFace"/>), asked of its
    /// intake face (<see cref="HullDesign.HopperFace"/>): the whole face of the hopper's solid, as a hopper block's
    /// intake is the whole face of its box.
    /// </summary>
    internal static bool PartIntake(HullDesign design, ReadOnlySpan<ulong> alive, int tractor, int hopper)
    {
        if ((uint)tractor >= (uint)design.Mounts.Length || (uint)hopper >= (uint)design.BlockCount
            || !design.Types[hopper].Hopper || !Live(alive, hopper)) return false;
        return PartFace(design, alive, tractor, hopper, design.HopperFace(hopper), design.CargoSolids[hopper].Half);
    }

    /// <summary>
    /// The one rule for an open face of a part being in view of a beam part: the beam's part is there and is a
    /// tractor, the emitter is on the face's outer side, and the face's middle, else the point of the opening nearest
    /// the emitter, lies in front of the beam's own base plane, within range, with a clear line past every other
    /// live part. <paramref name="opening"/> is the opening's half extents in the part's frame; the face's own axis
    /// is ignored. The part itself and the beam's are left out on the way: the line starts on one and ends in the other.
    /// </summary>
    private static bool PartFace(HullDesign design, ReadOnlySpan<ulong> alive, int tractor, int part, BlockFacing face, Vector3 opening)
    {
        var mount = design.Mounts[tractor];
        if (mount.Type.Tractor is not { } spec || !Live(alive, mount.Parent)) return false;
        var box = design.CargoSolids[part];
        var beam = design.CargoSolids[mount.Parent];
        var start = design.MountOffsets[tractor];
        var local = Vector3.Transform(start - box.Center, Quaternion.Conjugate(box.Orientation));
        var normal = Facings.Vector(face);
        var middle = normal * box.Half;
        opening[Facings.Axis(face)] = 0;
        if (Vector3.Dot(local - middle, normal) < -Epsilon) return false;
        var forward = Vector3.Transform(Vector3.UnitZ, beam.Orientation);
        var range = spec.Range;
        for (var k = 0; k < 2; k++)
        {
            var target = k == 0 ? middle : Vector3.Clamp(local, middle - opening, middle + opening);
            var aim = box.Center + Vector3.Transform(target, box.Orientation);
            if (Vector3.Dot(aim - beam.Center, forward) < -beam.Half.Z - Epsilon
                || Vector3.DistanceSquared(start, aim) > range * range) continue;
            if (Clear(design, alive, start, aim, part, mount.Parent)) return true;
        }
        return false;
    }

    /// <summary>
    /// The first live hopper of the design, in design order, whose intake the mount sees (<see cref="PartIntake"/>), or -1.
    /// </summary>
    internal static int ChooseHopper(HullDesign design, ReadOnlySpan<ulong> alive, int tractor)
    {
        foreach (var hopper in design.Hoppers)
            if (PartIntake(design, alive, tractor, hopper)) return hopper;
        return -1;
    }

    /// <summary>Chooses the first rack in view of the beam that can repack existing and reserved cargo with the new size.</summary>
    public static int ChooseRack(CargoCatalog cargo, HullDesign design, ReadOnlySpan<ulong> alive, int tractor, ReadOnlySpan<HoldContainer> held,
        ReadOnlySpan<HoldContainer> reserved, int size, Span<byte> occupied)
    {
        if ((uint)size >= (uint)cargo.Sizes.Length || held.Length + reserved.Length >= BlockStateStore.MaxContainers) return -1;
        Span<int> sizes = stackalloc int[BlockStateStore.MaxContainers];
        Span<CargoPlacement> placements = stackalloc CargoPlacement[BlockStateStore.MaxContainers];
        for (var rack = 0; rack < design.BlockCount; rack++)
        {
            if (!PartOpening(design, alive, tractor, rack)) continue;
            var count = 0;
            foreach (var c in held) if (c.Rack == rack) sizes[count++] = c.Size;
            foreach (var c in reserved) if (c.Rack == rack) sizes[count++] = c.Size;
            sizes[count++] = size;
            if (CargoPacking.TryPack(cargo, design.RackSize(rack), design.RackCell, sizes[..count], occupied, placements)) return rack;
        }
        return -1;
    }

    private const float Epsilon = 1e-5f;

    private static bool Live(ReadOnlySpan<ulong> alive, int block) => alive.IsEmpty || BlockSet.Has(alive, block);
}
