using System.Numerics;

namespace Prospect.Game.World;

/// <summary>
/// Shared placement and deterministic release motion for containers leaving a rack. A rack part is a closed box with one
/// open face (<see cref="HullDesign.RackFace"/>): a released container leaves through it, in line with its slot.
/// </summary>
public static class CargoEjection
{
    /// <summary>
    /// The rack's open face in its own frame, or -1 when the part is no rack. A neighbour in the way is asked per
    /// container (<see cref="MayLeave"/>).
    /// </summary>
    public static int OpenSide(HullDesign design, int rack) =>
        (uint)rack >= (uint)design.Types.Length || design.Types[rack].Cargo <= 0 ? -1 : (int)design.RackFace(rack);

    /// <summary>
    /// True when <paramref name="held"/> can leave through its rack's open face: the face is open
    /// (<see cref="OpenSide"/>) and no live part of <paramref name="alive"/> (all of them when empty) stands in its way
    /// out (<see cref="PartRack.ClearExit"/>), so the body never appears inside a part.
    /// </summary>
    public static bool MayLeave(CargoCatalog cargo, HullDesign design, ReadOnlySpan<ulong> alive, in HoldContainer held)
    {
        var face = OpenSide(design, held.Rack);
        if (face < 0 || (uint)held.Size >= (uint)cargo.Sizes.Length) return false;
        return PartRack.ClearExit(design, cargo, alive, held);
    }

    /// <summary>
    /// Releases a container with the hull's point velocity. A jettisoned one starts just outside the rack's open face, in
    /// line with its slot, and is pushed out along the face's normal. One thrown out by a destroyed rack
    /// (<paramref name="destroyed"/>) starts in its slot, whose walls went with the rack, and gets a seeded kick out of
    /// the open face and to the sides.
    /// </summary>
    public static FreeContainer Make(CargoCatalog cargo, HullDesign design, in HoldContainer held,
        in HullState hull, Vector3 centerOfMass, long tick, uint seed, bool destroyed)
    {
        var face = (int)design.RackFace(held.Rack);
        var axis = face / 2;
        var sign = face % 2 == 0 ? 1 : -1;
        var normal = Vector3.Zero; normal[axis] = sign;
        var offset = PartRack.Point(design, cargo, held.Rack, held.Size, held.At, destroyed ? null : cargo.UnitSize * .1f);
        var kick = normal * cargo.JettisonSpeed;
        if (destroyed)
        {
            var random = seed == 0 ? 1u : seed;
            kick = normal * cargo.EjectionSpeed;
            kick[(axis + 1) % 3] = Signed(ref random) * cargo.EjectionSpeed;
            kick[(axis + 2) % 3] = Signed(ref random) * cargo.EjectionSpeed;
        }
        var turn = PartRack.Turn(design, held.Rack);
        kick = Vector3.Transform(kick, turn);
        var orientation = hull.Orientation * turn;
        var spin = Vector3.Transform(hull.AngularVelocity, Quaternion.Conjugate(turn));
        return new FreeContainer
        {
            Position = hull.Position + HullRotation.Rotate(offset, hull.Orientation),
            Orientation = orientation,
            Velocity = hull.Velocity + HullRotation.Rotate(Vector3.Cross(hull.AngularVelocity, offset - centerOfMass) + kick, hull.Orientation),
            AngularVelocity = spin,
            Size = held.Size,
            Resource = held.Resource,
            Amount = held.Amount,
            Hull = held.Hull,
            Born = tick,
            PickupReadyTick = tick + (long)Math.Ceiling(cargo.PickupDelaySeconds * Prospect.Engine.Time.TickLoop.SimulationHz)
        };
    }

    private static float Signed(ref uint state)
    {
        state ^= state << 13; state ^= state >> 17; state ^= state << 5;
        return (state & 65535) / 32767.5f - 1;
    }
}
