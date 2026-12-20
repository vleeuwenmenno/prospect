using System.Numerics;
using Brutal.Numerics;
using Prospect.Client.Render;
using Prospect.Game.Client;
using Prospect.Game.Protocol;
using Prospect.Game.World;

namespace Prospect.Client.World;

// The mining laser's beams, drawn from what the snapshot says: each starts at LaserAim's emitter on the drawn hull,
// the point the server fires from, and ends where the server found the end, relative to the hull. All the light is made in laser.vert and laser.frag from one instance a beam, so a frame takes
// no memory; the cut's glow and sparks are in the same draw and only a cutting beam has them.
internal sealed partial class WorldView
{
    /// <summary>Beams written for the scene this frame.</summary>
    public int DrawnLaserBeams { get; private set; }

    private void DrawLaserBeams(int frameIndex, SessionSnapshot snapshot, Double3 camera)
    {
        DrawnLaserBeams = 0;
        if (snapshot.LaserBeamCount == 0 || PropulsionLook.Shared.Laser is not { } look)
            return;
        var output = _scene.Lasers(frameIndex);
        var count = 0;
        var visuals = _visuals.Hulls;
        for (var b = 0; b < snapshot.LaserBeamCount && count < output.Length; b++)
        {
            ref readonly var beam = ref snapshot.LaserBeams[b];
            for (var i = 0; i < snapshot.HullCount && i < visuals.Length; i++)
            {
                ref readonly var hull = ref snapshot.Hulls[i];
                if (hull.Id != beam.Hull)
                    continue;
                if (hull.Design >= InstalledDesigns || hull.Design >= _designs.Length)
                    break;
                var design = _designs[hull.Design];
                if (beam.Part >= design.Lasers.Length)
                    break;
                var mount = design.Lasers[beam.Part];
                // A laser lost with its part shows no beam, whatever the server last said.
                if (!BlockSet.Has(hull.Blocks.Span, design.Mounts[mount].Parent))
                    break;
                ref readonly var visual = ref visuals[i];
                var place = DrawnPosition(visual);
                LaserAim.World(design, mount, place, visual.Orientation, out var emitter, out _);
                var from = emitter.RelativeTo(camera);
                var to = place.RelativeTo(camera) + beam.End;
                if ((to - from).LengthSquared() < 1e-6f)
                    break;
                var seed = ((beam.Hull * 0x9E3779B9u + beam.Part * 0x85EBCA6Bu) & 0xFFFFu) / 65536f;
                output[count++] = look.Beam.Instance(new float3(from.X, from.Y, from.Z), new float3(to.X, to.Y, to.Z), beam.State == LaserBeamState.Cutting, seed);
                break;
            }
        }
        DrawnLaserBeams = count;
        _scene.QueueLasers(count);
    }

    // A laser capture leaves the command plane's mark out: it would cross the turret it looks at.
    private bool _laserCapture;

    /// <summary>
    /// Muted capture harness hook (<c>--laser-camera</c>): holds the command camera on the flown hull's first mining
    /// laser, where it is drawn, <paramref name="distance"/> metres off (closer than the command view lets a player
    /// come). The angles are radians in the hull's own frame, so a yaw of half a turn looks at the nose from ahead
    /// however the hull lies. False, changing nothing, for a hull without one. Never called from ordinary input.
    /// </summary>
    internal bool SetLaserCapturePose(float distance, float yaw, float pitch)
    {
        if (!_devices.Muted || _snapshot is not { OwnHull: >= 0 } snapshot || snapshot.OwnHull >= _visuals.Hulls.Length)
            return false;
        ref readonly var hull = ref snapshot.Hulls[snapshot.OwnHull];
        if (hull.Design >= InstalledDesigns || hull.Design >= _designs.Length || _designs[hull.Design].Lasers.Length == 0)
            return false;
        var design = _designs[hull.Design];
        var mount = design.Lasers[0];
        ref readonly var visual = ref _visuals.Hulls[snapshot.OwnHull];
        var at = design.MountOffsets[mount] + PartMining.Outward(design, mount) * (3f * design.MountHalfExtents[mount].Z);
        var away = HullRotation.Rotate(Vector3.Transform(Vector3.UnitZ, Quaternion.CreateFromYawPitchRoll(yaw, pitch, 0f)), visual.Orientation);
        SetCommandCapturePose(DrawnPosition(visual) + HullRotation.Rotate(at, visual.Orientation), distance, MathF.Atan2(away.X, away.Z), 0f);
        _commandDistance = distance;
        _commandPitch = -MathF.Asin(Math.Clamp(away.Y, -1f, 1f));
        _laserCapture = true;
        return true;
    }
}
