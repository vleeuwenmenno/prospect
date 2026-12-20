using System.Numerics;

namespace Prospect.Game.World;

/// <summary>
/// Where a mining laser sits on its hull and which way it may fire. Shared by the server, which fires, and the client,
/// which draws the beam from the same point: the emitter is the middle of the laser part's outer face, the outward
/// direction that face's normal.
/// </summary>
public static class LaserAim
{
    /// <summary>
    /// The emitting point of mount <paramref name="mount"/> in the hull's frame about the command pivot, and its
    /// outward normal: a laser part fires from the middle of its outer face, along its own outward axis.
    /// </summary>
    public static void Local(HullDesign design, int mount, out Vector3 grid, out Vector3 outward)
    {
        grid = design.MountOffsets[mount];
        outward = PartMining.Outward(design, mount);
    }

    /// <summary>
    /// Whether the hull's own live parts leave the beam's first <paramref name="clear"/> metres along
    /// <paramref name="direction"/> free, from the emitting point <paramref name="grid"/> of mount
    /// <paramref name="mount"/>. The laser itself is left out, since the beam starts on its face, and every other part
    /// is asked as the turned solid it is. One rule for the server's plan and for the tests of
    /// a ship's lasers.
    /// </summary>
    public static bool Clear(HullDesign design, ReadOnlySpan<ulong> alive, int mount, Vector3 grid, Vector3 direction, float clear) =>
        TractorReach.Clear(design, alive, grid, grid + direction * clear, emitter: design.Mounts[mount].Parent);

    /// <summary>
    /// How far along its beam a laser is asked about its own hull: the hull across, and a metre over.
    /// </summary>
    public static float OwnSpan(float radius) => radius * 2 + 1f;

    /// <summary>The emitting point and outward normal in the world, for a hull at <paramref name="position"/> turned by <paramref name="orientation"/>.</summary>
    public static void World(HullDesign design, int mount, Double3 position, Quaternion orientation, out Double3 point, out Vector3 outward)
    {
        Local(design, mount, out var grid, out var normal);
        point = position + HullRotation.Rotate(grid, orientation);
        outward = HullRotation.Rotate(normal, orientation);
    }
}

/// <summary>Finds the first rock surface along a ray, among the generated rocks of the sectors the ray crosses, scrapes included.</summary>
public static class RockRay
{
    /// <summary>
    /// The first rock that <paramref name="direction"/> (unit) from <paramref name="origin"/> meets within
    /// <paramref name="length"/> metres, and how far along it is. Ice shards and rocks too far off the line are
    /// ruled out on their bounding spheres before any surface is sampled. Takes no memory; may generate a sector the
    /// field has not cached, as contact does.
    /// </summary>
    public static bool First(RockField rocks, Double3 origin, Vector3 direction, float length, double tick, out RockRef rock, out float distance)
    {
        rock = default;
        distance = float.PositiveInfinity;
        if (!(length > 0) || !float.IsFinite(length)) return false;
        var galaxy = rocks.Galaxy;
        var end = origin + direction * length;
        var low = galaxy.SectorOf(new Double3(Math.Min(origin.X, end.X), Math.Min(origin.Y, end.Y), Math.Min(origin.Z, end.Z)));
        var high = galaxy.SectorOf(new Double3(Math.Max(origin.X, end.X), Math.Max(origin.Y, end.Y), Math.Max(origin.Z, end.Z)));
        if (high.X - low.X is < 0 or > 1 || high.Y - low.Y is < 0 or > 1 || high.Z - low.Z is < 0 or > 1) return false;
        var half = length * 0.5f;
        for (var x = low.X; x <= high.X; x++)
            for (var y = low.Y; y <= high.Y; y++)
                for (var z = low.Z; z <= high.Z; z++)
                {
                    var coord = new SectorCoord(x, y, z);
                    var content = rocks.Sector(coord);
                    if (content.AsteroidCount == 0) continue;
                    var centre = galaxy.CenterOf(coord);
                    var start = origin.RelativeTo(centre);
                    var middle = start + direction * half;
                    var moved = rocks.MovedIn(coord);
                    var near = content.Rocks.Near(middle, half);
                    while (near.Next(out var i))
                    {
                        if (moved is not null && moved.EntryOf(i) > 0) continue;
                        Test(rocks, coord, i, content.Asteroids[i], start, direction, default, ref rock, ref distance);
                    }

                    if (moved is null) continue;
                    for (var entry = moved.First; entry >= 0; entry = moved.Next(entry))
                    {
                        var i = rocks.DeltaAt(entry).Rock.Index;
                        if (i >= content.AsteroidCount) continue;
                        ref readonly var candidate = ref content.Asteroids[i];
                        var bound = candidate.Radius + half + rocks.ReachAt(entry);
                        if ((middle - candidate.LocalPosition).LengthSquared() >= bound * bound) continue;
                        rocks.DeltaAt(entry).Evaluate(tick, galaxy.DriftDecay, out var offset, out _);
                        Test(rocks, coord, i, candidate, start, direction, offset, ref rock, ref distance);
                    }
                }

        if (distance > length) return false;
        return distance < float.PositiveInfinity;

        static void Test(RockField rocks, SectorCoord coord, int index, in Asteroid candidate, Vector3 start, Vector3 direction, Vector3 offset,
            ref RockRef rock, ref float distance)
        {
            if (!RockEditing.RockEditRules.Scrapable(candidate.Shape) && candidate.Shape != AsteroidShape.Icicle) return;
            var relative = candidate.LocalPosition + offset - start;
            var ahead = Vector3.Dot(relative, direction);
            if (ahead < -candidate.Radius || ahead - candidate.Radius > distance) return;
            if (Vector3.Cross(relative, direction).LengthSquared() > candidate.Radius * candidate.Radius * 1.05f) return;
            var name = new RockRef(coord, index);
            var cut = rocks.Edits is { } edits ? edits.CutOf(name) : default;
            if (!RockPicking.Hit(direction, relative, candidate, cut, distance < float.PositiveInfinity ? distance : ahead + candidate.Radius * 1.05f, out var hit) || hit >= distance) return;
            distance = hit;
            rock = name;
        }
    }
}
