using System.Numerics;

namespace Prospect.Game.World;

/// <summary>
/// How the server steers a drone through the ordinary <see cref="Autopilot"/>, so a client predicts it with the same
/// code from the order's target alone. The autopilot flies to come to rest at its target in the world; a drone's place
/// usually moves with something (its hull, a carried body), so the server hands it a target worked out to make the
/// autopilot ask, this tick, for the velocity the drone should have: the frame's own plus closing on its place at the
/// speed it can still stop from, plus a push away from drones of its group that are too near. It also routes a drone
/// around its own hull's capsule (<see cref="KeepOut"/>) when the straight way would cross it. Takes no memory.
/// </summary>
public static class DroneSteering
{
    /// <summary>The share of the speed it can stop from that the autopilot asks for (<see cref="Autopilot.Steer"/>).</summary>
    private const float Margin = 0.8f;

    /// <summary>
    /// The velocity, in the world, a drone at <paramref name="position"/> should have to reach <paramref name="place"/>
    /// in a frame moving at <paramref name="frame"/>: the frame's velocity plus closing on the place at the speed the
    /// autopilot would fly toward a place at rest with a push of <paramref name="push"/>.
    /// </summary>
    public static Vector3 Wanted(Double3 position, Double3 place, Vector3 frame, float push)
    {
        var delta = place.RelativeTo(position);
        var distance = delta.Length();
        if (distance < 1e-4f || push <= 0) return frame;
        return frame + delta * (Margin * MathF.Sqrt(2f * push * distance) / distance);
    }

    /// <summary>
    /// The target that makes the autopilot of a hull at <paramref name="position"/> moving at <paramref name="velocity"/>
    /// with a weakest push of <paramref name="push"/> ask for <paramref name="wanted"/> this tick: along it, as far as
    /// the speed asked for is the speed the autopilot would fly from there (<c>0.8 * sqrt(2 a d)</c> solved for
    /// <c>d</c>). A slow hull is never handed a target so near that the autopilot would count it as arrived and stop
    /// steering (<see cref="Autopilot.ArrivalDistance"/>) while it is asked to move: it is given one just beyond.
    /// </summary>
    public static Double3 Target(Double3 position, Vector3 velocity, Vector3 wanted, float push)
    {
        var speed = wanted.Length();
        if (speed < 1e-4f || push <= 0) return position;
        var reach = speed * speed / (2f * Margin * Margin * push);
        if (speed >= Autopilot.ArrivalSpeed && velocity.LengthSquared() < Autopilot.ArrivalSpeed * Autopilot.ArrivalSpeed)
            reach = Math.Max(reach, Autopilot.ArrivalDistance * 1.1f);
        return position + wanted * (reach / speed);
    }

    /// <summary>
    /// A way point the autopilot passes rather than stops short of: <paramref name="waypoint"/> pushed out along the way
    /// from <paramref name="position"/> to at least twice <see cref="Autopilot.ArrivalDistance"/>, as the autopilot counts
    /// a slow hull nearer its target than that as arrived.
    /// </summary>
    public static Double3 Beyond(Double3 position, Double3 waypoint)
    {
        var way = waypoint.RelativeTo(position);
        var distance = way.Length();
        var least = 2f * Autopilot.ArrivalDistance;
        return distance >= least || distance < 1e-4f ? waypoint : position + way * (least / distance);
    }

    /// <summary>
    /// Velocity added to keep a drone at <paramref name="offset"/> from another (from it to this drone), moving at
    /// <paramref name="relative"/> to it, at least <paramref name="spacing"/> apart: up to <paramref name="speed"/>, none at
    /// the spacing. It looks <paramref name="ahead"/> seconds on and acts on the nearest the two will come in that time,
    /// pushing to the side they would pass on, so two drones closing fast part before they meet, not after.
    /// </summary>
    public static Vector3 Apart(Vector3 offset, Vector3 relative, float spacing, float speed, float ahead)
    {
        if (spacing <= 0) return Vector3.Zero;
        var closing = relative.LengthSquared();
        var t = closing > 1e-8f ? Math.Clamp(-Vector3.Dot(offset, relative) / closing, 0, ahead) : 0;
        var nearest = offset + relative * t;
        var distance = nearest.Length();
        if (distance >= spacing) return Vector3.Zero;
        // Two drones meeting dead centre part along their present offset, else along a fixed axis, the same everywhere.
        var length = offset.Length();
        var away = distance > 1e-3f ? nearest / distance : length > 1e-4f ? offset / length : Vector3.UnitY;
        return away * (speed * (1f - distance / spacing));
    }

    /// <summary>
    /// A way point around <paramref name="keep"/> (a hull's capsule, padded) for something at <paramref name="position"/>
    /// going to <paramref name="target"/>, when the straight way would cross it. Distances and sides are measured from
    /// the capsule's core, the segment along its axis, so "out" from a long hull is out from its side, not along it.
    /// <list type="bullet">
    /// <item>A target inside the capsule (a hatch, a hand-over point) is come at from its own side: within the cone over
    /// it the way is straight, whether the mover is inside or out; otherwise the mover heads for the surface over it.</item>
    /// <item>From inside, any other way starts straight out from the core.</item>
    /// <item>From outside, a way that crosses goes round: toward the side the way passes on (or the side of an inside
    /// target), at the capsule's surface, turned at most to the tangent from where the mover is and never less than
    /// <see cref="TurnCosine"/> of a step, so the leg to the way point never dips into the capsule.</item>
    /// </list>
    /// Fixed work and no memory. False when the way is clear.
    /// </summary>
    public static bool Around(Double3 position, Double3 target, in KeepOut keep, out Double3 waypoint)
    {
        waypoint = target;
        var radius = keep.Radius;
        var outside = radius * 1.1f;
        var axis = keep.Axis;
        var half = keep.Half;
        var from = position.RelativeTo(keep.Centre);
        var to = target.RelativeTo(keep.Centre);
        var fromAlong = Math.Clamp(Vector3.Dot(from, axis), -half, half);
        var fromOut = from - axis * fromAlong;
        var fromLength = fromOut.Length();
        var toAlong = Math.Clamp(Vector3.Dot(to, axis), -half, half);
        var toOut = to - axis * toAlong;
        var toLength = toOut.Length();
        var goal = to;
        var entry = false;
        if (toLength < radius)
        {
            // Within the cone over the target: straight in, from inside or out.
            if (toLength < 1e-3f || (fromLength >= 1e-3f && Vector3.Dot(fromOut, toOut) > EntryCone * fromLength * toLength)) return false;
            goal = axis * toAlong + toOut * (outside / toLength);
            entry = true;
        }

        if (fromLength < radius)
        {
            var away = fromLength >= 1e-3f ? fromOut / fromLength : entry ? toOut / toLength : Across(axis, axis);
            waypoint = keep.Centre + (axis * fromAlong + away * outside);
            return true;
        }

        var way = goal - from;
        var gap = Gap(from, way, axis, half, out var onWay, out var onCore);
        if (gap >= radius)
        {
            if (!entry) return false;
            waypoint = keep.Centre + goal;
            return true;
        }

        Vector3 side;
        float along;
        if (entry)
        {
            side = toOut / toLength;
            along = toAlong;
        }
        else
        {
            along = Vector3.Dot(onCore, axis);
            side = gap > 1e-3f ? (onWay - onCore) / gap : Across(way, axis);
        }

        // From beyond the surface the turn may reach the tangent: that leg grazes the surface and never enters.
        var cosine = fromLength > outside ? MathF.Min(TurnCosine, outside / fromLength) : TurnCosine;
        var turned = Turn(fromOut / fromLength, side, cosine, axis);
        var point = axis * along + turned * outside;
        // Back onto the surface: a direction with some of the axis in it, past an end of the core, leans off it.
        var pointAlong = Math.Clamp(Vector3.Dot(point, axis), -half, half);
        var pointOut = point - axis * pointAlong;
        var pointLength = pointOut.Length();
        if (pointLength > 1e-3f) point = axis * pointAlong + pointOut * (outside / pointLength);
        waypoint = keep.Centre + point;
        return true;
    }

    /// <summary>
    /// The least distance between the way <paramref name="from"/> to <paramref name="from"/> + <paramref name="way"/>
    /// and the core, <paramref name="axis"/> times -<paramref name="half"/> to <paramref name="half"/>, with the nearest
    /// point on each: the closest points of two segments, clamped in a fixed order.
    /// </summary>
    private static float Gap(Vector3 from, Vector3 way, Vector3 axis, float half, out Vector3 onWay, out Vector3 onCore)
    {
        var a = way.LengthSquared();
        var b = Vector3.Dot(way, axis);
        var f = Vector3.Dot(from, axis);
        var g = Vector3.Dot(from, way);
        var s = 0f;
        var denominator = a - b * b;
        if (denominator > 1e-8f * Math.Max(a, 1f)) s = Math.Clamp((b * f - g) / denominator, 0, 1);
        var c = Math.Clamp(b * s + f, -half, half);
        if (a > 1e-8f) s = Math.Clamp((c * b - g) / a, 0, 1);
        onWay = from + way * s;
        onCore = axis * c;
        return (onWay - onCore).Length();
    }

    /// <summary>
    /// The unit <paramref name="from"/> turned toward the unit <paramref name="to"/> by the angle whose cosine is
    /// <paramref name="cosine"/>, or <paramref name="to"/> itself when it lies within that. Straight back, it turns
    /// round <paramref name="axis"/>'s side, the same on every machine.
    /// </summary>
    private static Vector3 Turn(Vector3 from, Vector3 to, float cosine, Vector3 axis)
    {
        var dot = Vector3.Dot(from, to);
        if (dot >= cosine) return to;
        var across = to - from * dot;
        var length = across.Length();
        across = length > 1e-3f ? across / length : Across(from, axis);
        return from * cosine + across * MathF.Sqrt(Math.Max(0, 1 - cosine * cosine));
    }

    /// <summary>A unit vector across <paramref name="way"/> and <paramref name="axis"/>; a fixed one where they are parallel.</summary>
    private static Vector3 Across(Vector3 way, Vector3 axis)
    {
        var cross = Vector3.Cross(way, axis);
        var length = cross.Length();
        if (length > 1e-3f * way.Length()) return cross / length;
        cross = Vector3.Cross(way, MathF.Abs(way.Y) < 0.9f * way.Length() ? Vector3.UnitY : Vector3.UnitX);
        length = cross.Length();
        return length > 1e-6f ? cross / length : Vector3.UnitX;
    }

    /// <summary>
    /// The cosine of the least turn round a keep-out a way point makes from where the mover is (20 degrees): small
    /// enough that a leg from the surface to the next way point, a tenth of the radius out, does not dip back in.
    /// </summary>
    public const float TurnCosine = 0.9396926f;

    /// <summary>The cosine of the cone over a target inside a keep-out within which the way in is straight.</summary>
    public const float EntryCone = 0.7f;
}

/// <summary>
/// The capsule a hull keeps clear round itself, in its own frame (metres from its pivot): every point within
/// <see cref="Radius"/> of the core, the segment <see cref="Half"/> either way of <see cref="Centre"/> along
/// <see cref="Axis"/>. Worked out once a design from the box that holds every block or part and mount.
/// </summary>
public readonly struct KeepOutShape(Vector3 centre, Vector3 axis, float half, float radius)
{
    /// <summary>The middle of the box.</summary>
    public Vector3 Centre { get; } = centre;

    /// <summary>The box's longest axis, a unit vector along one of the hull's own.</summary>
    public Vector3 Axis { get; } = axis;

    /// <summary>How far the core reaches either way of the centre, in metres; zero for a sphere.</summary>
    public float Half { get; } = half;

    /// <summary>How far round the core the capsule reaches, in metres.</summary>
    public float Radius { get; } = radius;

    /// <summary>
    /// The capsule round the boxes given by centres and half extents (blocks or parts, then mounts). With the box's
    /// half extents <c>h</c> sorted so the longest is <c>a</c> and the others <c>b</c> and <c>c</c>, the core ends
    /// <c>k = min(a, max(b, c))</c> short of the box's ends and the radius is <c>sqrt(k² + b² + c²)</c>: just enough
    /// to hold the box's corners. A box no longer than it is wide is the sphere through its corners; a long one is a
    /// capsule only as thick as the box's cross-section and the step back from its ends.
    /// </summary>
    public static KeepOutShape Holding(ReadOnlySpan<Vector3> centres, ReadOnlySpan<Vector3> halves,
        ReadOnlySpan<Vector3> mountCentres, ReadOnlySpan<Vector3> mountHalves)
    {
        var low = new Vector3(float.PositiveInfinity);
        var high = new Vector3(float.NegativeInfinity);
        for (var i = 0; i < centres.Length; i++)
        {
            low = Vector3.Min(low, centres[i] - halves[i]);
            high = Vector3.Max(high, centres[i] + halves[i]);
        }

        for (var i = 0; i < mountCentres.Length; i++)
        {
            low = Vector3.Min(low, mountCentres[i] - mountHalves[i]);
            high = Vector3.Max(high, mountCentres[i] + mountHalves[i]);
        }

        if (!(low.X <= high.X)) return default;
        var centre = (low + high) * 0.5f;
        var h = (high - low) * 0.5f;
        var longest = h.X >= h.Y && h.X >= h.Z ? 0 : h.Y >= h.Z ? 1 : 2;
        var a = longest == 0 ? h.X : longest == 1 ? h.Y : h.Z;
        var b = longest == 0 ? h.Y : h.X;
        var c = longest == 2 ? h.Y : h.Z;
        var k = Math.Min(a, Math.Max(b, c));
        var axis = longest == 0 ? Vector3.UnitX : longest == 1 ? Vector3.UnitY : Vector3.UnitZ;
        return new KeepOutShape(centre, axis, a - k, MathF.Sqrt(k * k + b * b + c * c));
    }

    /// <summary>This capsule in the world, for a hull at <paramref name="position"/> turned by <paramref name="orientation"/>, padded by <paramref name="pad"/> metres.</summary>
    public KeepOut At(Double3 position, Quaternion orientation, float pad) =>
        new(position + HullRotation.Rotate(Centre, orientation), HullRotation.Rotate(Axis, orientation), Half, Radius + pad);
}

/// <summary>
/// A capsule in the world that something keeps out of: every point within <see cref="Radius"/> of the segment
/// <see cref="Half"/> either way of <see cref="Centre"/> along the unit <see cref="Axis"/>. A sphere has no half.
/// </summary>
public readonly struct KeepOut(Double3 centre, Vector3 axis, float half, float radius)
{
    /// <summary>The middle of the core.</summary>
    public Double3 Centre { get; } = centre;

    /// <summary>The direction of the core, a unit vector.</summary>
    public Vector3 Axis { get; } = axis;

    /// <summary>How far the core reaches either way of the centre, in metres.</summary>
    public float Half { get; } = half;

    /// <summary>How far round the core the capsule reaches, in metres.</summary>
    public float Radius { get; } = radius;

    /// <summary>A sphere of <paramref name="radius"/> about <paramref name="centre"/>.</summary>
    public static KeepOut Sphere(Double3 centre, float radius) => new(centre, Vector3.UnitY, 0, radius);

    /// <summary>The same capsule <paramref name="pad"/> metres thicker.</summary>
    public KeepOut Padded(float pad) => new(Centre, Axis, Half, Radius + pad);
}
