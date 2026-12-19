using System.Numerics;

namespace Prospect.Game.World;

/// <summary>Shared tractor visibility and cargo fit rules. Coordinates are grid-origin metres.</summary>
public static class TractorReach
{
    /// <summary>The emitting point on the outside of the mount's box.</summary>
    public static Vector3 Emitter(ReadOnlySpan<DesignBox> boxes, in DesignMount mount, float cell)
    {
        Span<int> low = stackalloc int[3]; Span<int> high = stackalloc int[3];
        FaceMounts.Box(boxes[mount.Parent], mount, low, high);
        // The mount's box is in twentieths of a cell (FaceMounts.Fine); the middle is half the sum of two edges.
        var p = new Vector3(low[0] + high[0], low[1] + high[1], low[2] + high[2]) * (cell / (2 * FaceMounts.Fine));
        var axis = Facings.Axis(mount.Face);
        p[axis] = (Facings.Sign(mount.Face) > 0 ? high[axis] : low[axis]) * (cell / FaceMounts.Fine);
        return p;
    }

    /// <summary>
    /// A rack is in view through its one open face, the block's facing (<see cref="OpenFaces"/>), by the rule of
    /// <see cref="Opening"/>: its other five sides are closed walls, so a container goes in and comes out there only.
    /// <paramref name="side"/> is that face; <paramref name="nearest"/> says the aim is the face's point nearest the
    /// emitter rather than the middle of its visible part.
    /// </summary>
    public static bool Rack(ReadOnlySpan<DesignBox> boxes, ReadOnlySpan<DesignMount> mounts, ReadOnlySpan<ulong> alive,
        float cell, int tractor, int rack, out Vector3 point, out BlockFacing side, out bool nearest)
    {
        point = default; side = default; nearest = false;
        if ((uint)rack >= (uint)boxes.Length || boxes[rack].Type.Cargo <= 0) return false;
        side = boxes[rack].Facing;
        return Opening(boxes, mounts, alive, cell, tractor, rack, out point, out nearest);
    }

    /// <summary>
    /// An ore hopper's intake is in view by the same one-face rule as a rack's opening (<see cref="Opening"/>), asked
    /// of its intake face, the block's facing.
    /// </summary>
    public static bool Intake(ReadOnlySpan<DesignBox> boxes, ReadOnlySpan<DesignMount> mounts, ReadOnlySpan<ulong> alive,
        float cell, int tractor, int hopper, out Vector3 point)
    {
        point = default;
        if ((uint)hopper >= (uint)boxes.Length || !boxes[hopper].Type.Hopper) return false;
        return Opening(boxes, mounts, alive, cell, tractor, hopper, out point, out _);
    }

    /// <summary>
    /// The one rule for a block's open face (its facing) being in view of a tractor mount: the emitter is on the face's
    /// outer side, the face carries no mount, its part in the mount's outward half-space (the plane of the face of the
    /// block the mount sits on, and everything beyond it) is within range, has a clear line, and the aim point does
    /// not lie against a neighbouring live box (<see cref="Covered"/>: a container led there would have to pass through
    /// it). The aim is the middle of that visible part, else its point nearest the emitter (<paramref name="nearest"/>).
    /// The block itself is ignored on the way, since the line ends in its opening; every other live block blocks, the
    /// block the mount sits on included, which is why nothing behind the mount's face plane is in view.
    /// </summary>
    private static bool Opening(ReadOnlySpan<DesignBox> boxes, ReadOnlySpan<DesignMount> mounts, ReadOnlySpan<ulong> alive,
        float cell, int tractor, int block, out Vector3 point, out bool nearest)
    {
        point = default; nearest = false;
        if ((uint)tractor >= (uint)mounts.Length || mounts[tractor].Type.Tractor is not { } spec
            || !Live(alive, block) || !Live(alive, mounts[tractor].Parent)) return false;
        var facing = boxes[block].Facing;
        var start = Emitter(boxes, mounts[tractor], cell);
        if (!Visible(boxes, mounts[tractor], cell, start, block, facing, out var low, out var high)
            || Mounted(mounts, block, facing)) return false;
        for (var k = 0; k < 2; k++)
        {
            var aim = k == 0 ? (low + high) * .5f : Vector3.Clamp(start, low, high);
            if (Vector3.DistanceSquared(start, aim) > spec.Range * spec.Range || Covered(boxes, alive, cell, block, facing, aim)
                || !Clear(boxes, alive, cell, start, aim, block)) continue;
            point = aim; nearest = k == 1;
            return true;
        }
        return false;
    }

    /// <summary>
    /// The first live hopper of <paramref name="hoppers"/> (block indices, in design order) whose intake the mount
    /// sees, or -1.
    /// </summary>
    public static int ChooseHopper(ReadOnlySpan<DesignBox> boxes, ReadOnlySpan<DesignMount> mounts, ReadOnlySpan<ulong> alive,
        float cell, int tractor, ReadOnlySpan<int> hoppers)
    {
        foreach (var hopper in hoppers)
            if (Intake(boxes, mounts, alive, cell, tractor, hopper, out _)) return hopper;
        return -1;
    }

    /// <summary>The same as the full overload, without the aim kind.</summary>
    public static bool Rack(ReadOnlySpan<DesignBox> boxes, ReadOnlySpan<DesignMount> mounts, ReadOnlySpan<ulong> alive,
        float cell, int tractor, int rack, out Vector3 point, out BlockFacing side) =>
        Rack(boxes, mounts, alive, cell, tractor, rack, out point, out side, out _);

    /// <summary>The aim point <c>Rack</c> chose, worked out again from its face and aim kind (the editor draws to it).</summary>
    public static Vector3 Aim(ReadOnlySpan<DesignBox> boxes, in DesignMount mount, float cell, int rack, BlockFacing side, bool nearest)
    {
        var start = Emitter(boxes, mount, cell);
        if (!Visible(boxes, mount, cell, start, rack, side, out var low, out var high)) return Middle(boxes[rack], cell);
        return nearest ? Vector3.Clamp(start, low, high) : (low + high) * .5f;
    }

    /// <summary>
    /// The part of one rack face the emitter can face: a box in grid metres, flat along the face's axis. False when the
    /// emitter is behind that face or the whole face lies behind the mount's face plane.
    /// </summary>
    private static bool Visible(ReadOnlySpan<DesignBox> boxes, in DesignMount mount, float cell, Vector3 start,
        int rack, BlockFacing facing, out Vector3 low, out Vector3 high)
    {
        var center = Middle(boxes[rack], cell); var half = Half(boxes[rack], cell);
        var axis = Facings.Axis(facing); var sign = Facings.Sign(facing);
        var mountAxis = Facings.Axis(mount.Face);
        var plane = center[axis] + sign * half[axis];
        low = center - half; high = center + half;
        low[axis] = high[axis] = plane;
        if ((start[axis] - plane) * sign < -Epsilon) return false;
        // The half-space starts at the face of the block the mount sits on, not at the emitter above it.
        var parent = boxes[mount.Parent];
        var edge = Middle(parent, cell)[mountAxis] + Facings.Sign(mount.Face) * Half(parent, cell)[mountAxis];
        if (Facings.Sign(mount.Face) > 0) low[mountAxis] = Math.Max(low[mountAxis], edge);
        else high[mountAxis] = Math.Min(high[mountAxis], edge);
        return low[mountAxis] <= high[mountAxis] + Epsilon;
    }

    /// <summary>Range and line of sight to a free container from the emitting point.</summary>
    public static bool Container(ReadOnlySpan<DesignBox> boxes, ReadOnlySpan<ulong> alive, float cell,
        in DesignMount mount, Vector3 point) => Container(boxes, alive, cell, mount, point, 0);

    /// <summary>
    /// The same for a container the beam already holds, whose range is extended by <paramref name="slack"/>: the path to
    /// a slot runs deeper into the rack than the face the range was measured to.
    /// </summary>
    public static bool Container(ReadOnlySpan<DesignBox> boxes, ReadOnlySpan<ulong> alive, float cell,
        in DesignMount mount, Vector3 point, float slack) =>
        InRange(boxes, alive, cell, mount, point, slack) && Clear(boxes, alive, cell, Emitter(boxes, mount, cell), point);

    /// <summary>Range alone, from the emitting point. A container on its final glide is held by it: the rack's face was in view.</summary>
    public static bool InRange(ReadOnlySpan<DesignBox> boxes, ReadOnlySpan<ulong> alive, float cell,
        in DesignMount mount, Vector3 point, float slack)
    {
        if (mount.Type.Tractor is not { } spec || !Live(alive, mount.Parent)) return false;
        var range = spec.Range + slack;
        return Vector3.DistanceSquared(Emitter(boxes, mount, cell), point) <= range * range;
    }

    /// <summary>Tests the open segment against live box and wedge solids; touching a face alone is not a blockage.</summary>
    public static bool Clear(ReadOnlySpan<DesignBox> boxes, ReadOnlySpan<ulong> alive, float cell,
        Vector3 start, Vector3 end, int except = -1)
    {
        for (var i = 0; i < boxes.Length; i++)
        {
            if (i == except || !Live(alive, i)) continue;
            var box = boxes[i]; var half = Half(box, cell);
            var origin = start - Middle(box, cell); var direction = end - start;
            if (Crosses(origin, direction, half, box.Shape)) return false;
        }
        return true;
    }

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
        if (design.Parts is null) return Clear(design.Boxes, alive, design.BlockSize, start, end, except);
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
        if (design.Parts is null) return final
            ? InRange(design.Boxes, alive, design.BlockSize, mount, point, slack)
            : Container(design.Boxes, alive, design.BlockSize, mount, point, slack);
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
    /// The first live hopper of the design, in design order, whose intake the mount sees, or -1: a block's by
    /// <see cref="Intake"/>, a part's by <see cref="PartIntake"/>.
    /// </summary>
    internal static int ChooseHopper(HullDesign design, ReadOnlySpan<ulong> alive, int tractor)
    {
        if (design.Parts is null) return ChooseHopper(design.Boxes, design.Mounts, alive, design.BlockSize, tractor, design.Hoppers);
        foreach (var hopper in design.Hoppers)
            if (PartIntake(design, alive, tractor, hopper)) return hopper;
        return -1;
    }

    /// <summary>Chooses the first reachable rack that can repack existing and reserved cargo with the new size.</summary>
    public static int ChooseRack(CargoCatalog cargo, ReadOnlySpan<DesignBox> boxes, ReadOnlySpan<DesignMount> mounts,
        ReadOnlySpan<ulong> alive, float cell, int tractor, ReadOnlySpan<HoldContainer> held,
        ReadOnlySpan<HoldContainer> reserved, int size, Span<byte> occupied, HullDesign? parts = null)
    {
        if ((uint)size >= (uint)cargo.Sizes.Length || held.Length + reserved.Length >= BlockStateStore.MaxContainers) return -1;
        Span<int> sizes = stackalloc int[BlockStateStore.MaxContainers];
        Span<CargoPlacement> placements = stackalloc CargoPlacement[BlockStateStore.MaxContainers];
        for (var rack = 0; rack < (parts?.BlockCount ?? boxes.Length); rack++)
        {
            if (parts is null ? !Rack(boxes, mounts, alive, cell, tractor, rack, out _, out _) : !PartOpening(parts, alive, tractor, rack)) continue;
            var count = 0;
            foreach (var c in held) if (c.Rack == rack) sizes[count++] = c.Size;
            foreach (var c in reserved) if (c.Rack == rack) sizes[count++] = c.Size;
            sizes[count++] = size;
            if (CargoPacking.TryPack(cargo, parts?.RackSize(rack) ?? boxes[rack].Size, parts?.RackCell ?? cell, sizes[..count], occupied, placements)) return rack;
        }
        return -1;
    }

    private const float Epsilon = 1e-5f;

    /// <summary>
    /// True when the point <paramref name="aim"/> on the rack's face lies against a live box (its edge included): the
    /// face is that box's deck there, and a container led to it would have to pass through the box.
    /// </summary>
    private static bool Covered(ReadOnlySpan<DesignBox> boxes, ReadOnlySpan<ulong> alive, float cell, int rack,
        BlockFacing face, Vector3 aim)
    {
        var self = boxes[rack]; var axis = Facings.Axis(face); var sign = Facings.Sign(face);
        // Planes in quarter cells, exact: a neighbour a quarter cell off the face is not against it.
        var plane = sign > 0 ? self.High4(axis) : self.Low4(axis);
        var quarter = cell / GridPoint.PerCell;
        for (var j = 0; j < boxes.Length; j++)
        {
            if (j == rack || boxes[j].Shape != BlockShape.Box || !Live(alive, j)) continue;
            var other = boxes[j];
            if ((sign > 0 ? other.Low4(axis) : other.High4(axis)) != plane) continue;
            var against = true;
            for (var a = 0; a < 3 && against; a++)
            {
                if (a == axis) continue;
                var low = other.Low4(a) * quarter; var high = other.High4(a) * quarter;
                against = aim[a] >= low - Epsilon && aim[a] <= high + Epsilon;
            }
            if (against) return true;
        }
        return false;
    }

    private static bool Mounted(ReadOnlySpan<DesignMount> mounts, int rack, BlockFacing face)
    {
        foreach (var mount in mounts) if (mount.Parent == rack && mount.Face == face) return true;
        return false;
    }

    private static bool Live(ReadOnlySpan<ulong> alive, int block) => alive.IsEmpty || BlockSet.Has(alive, block);
    internal static Vector3 Middle(in DesignBox box, float cell) =>
        new Vector3(box.At.X + box.Size.X * .5f, box.At.Y + box.Size.Y * .5f, box.At.Z + box.Size.Z * .5f) * cell;
    internal static Vector3 Half(in DesignBox box, float cell) => new Vector3(box.Size.X, box.Size.Y, box.Size.Z) * (cell * .5f);
}
