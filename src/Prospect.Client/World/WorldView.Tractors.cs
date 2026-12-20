using System.Numerics;
using Brutal.Numerics;
using Prospect.Client.Render;
using Prospect.Game.Client;
using Prospect.Game.World;

namespace Prospect.Client.World;

internal sealed partial class WorldView
{
    public TractorLook TractorLook => PropulsionLook.Shared.Tractor!;

    /// <summary>Beam endpoints use the same rendered hull and interpolated container poses as their models.</summary>
    public bool TractorBeam(in FreeContainer container, out Double3 from, out Double3 to) =>
        TractorBeam(container, out from, out to, out _);

    private bool TractorBeam(in FreeContainer container, out Double3 from, out Double3 to, out FreeContainer pose)
    {
        from = to = default;
        pose = default;
        if (!container.TractorPowered || !TractorEmitter(container.TractorHull, container.TractorMount, out from)
            || !TryGetContainer(container.Id, out pose)) return false;
        to = pose.Position;
        return true;
    }

    /// <summary>Where the beam of a drawn hull's tractor mount leaves it, on the hull's rendered pose. False for a hull or mount not drawn.</summary>
    private bool TractorEmitter(uint hullId, int tractor, out Double3 from)
    {
        from = default;
        if (hullId == 0 || _snapshot is null) return false;
        for (var i = 0; i < _snapshot.HullCount && i < _visuals.Hulls.Length; i++)
        {
            ref var hull = ref _snapshot.Hulls[i];
            if (hull.Id != hullId || hull.Design >= InstalledDesigns || hull.Design >= _designs.Length) continue;
            var design = _designs[hull.Design];
            if ((uint)tractor >= (uint)design.Mounts.Length) return false;
            var mount = design.Mounts[tractor];
            if (mount.Type.Tractor is null || !BlockSet.Has(hull.Blocks.Span, mount.Parent)) return false;
            ref readonly var visual = ref _visuals.Hulls[i];
            from = DrawnPosition(visual) + HullRotation.Rotate(design.MountOffsets[tractor], visual.Orientation);
            return true;
        }
        return false;
    }

    private void DrawTractorBeams(int frameIndex, SessionSnapshot snapshot, Double3 camera)
    {
        var output = _scene.Tractors(frameIndex);
        var count = 0;
        var cargo = snapshot.Content.Cargo;
        for (var i = 0; i < snapshot.FreeContainerCount && count < output.Length; i++)
        {
            ref readonly var item = ref snapshot.FreeContainers[i];
            if (!TractorBeam(item, out var from, out var to, out var pose)) continue;
            var fromRel = from.RelativeTo(camera);
            var toRel = to.RelativeTo(camera);
            var len = (toRel - fromRel).Length();
            if (len < 1e-4f) continue;

            var half = FreeContainers.Half(cargo, item.Size);
            var q = pose.Orientation;
            var seed = ((item.Id * 0x9E3779B9u) & 0xFFFFu) / 65536f;
            output[count++] = new TractorInstance
            {
                FromSeed = new float4(fromRel.X, fromRel.Y, fromRel.Z, seed),
                ToLength = new float4(toRel.X, toRel.Y, toRel.Z, len),
                ContainerQuat = new float4(q.X, q.Y, q.Z, q.W),
                ContainerHalf = new float4(half.X, half.Y, half.Z, half.Length()),
            };
        }

        // Ore chunks a beam holds: the same beam, ending on the chunk where it is drawn.
        var chunks = _oreVisuals.Items;
        var tick = OreChunkVisuals.ShownTick(snapshot.Hulls.AsSpan(0, snapshot.HullCount), snapshot.OwnHull, snapshot.ServerTickPrecise, _frameAlpha);
        for (var i = 0; i < chunks.Length && count < output.Length; i++)
        {
            ref readonly var item = ref chunks[i];
            if (!item.TractorPowered || !TractorEmitter(item.TractorHull, item.TractorMount, out var from)) continue;
            var fromRel = from.RelativeTo(camera);
            var pose = _oreVisuals.Pose(i, tick);
            var toRel = pose.Position.RelativeTo(camera);
            var len = (toRel - fromRel).Length();
            if (len < 1e-4f) continue;
            var half = OreChunks.Half(snapshot.Content.Mining, item.Mass);
            var q = pose.Orientation;
            var seed = ((item.Id * 0x85EBCA6Bu) & 0xFFFFu) / 65536f;
            output[count++] = new TractorInstance
            {
                FromSeed = new float4(fromRel.X, fromRel.Y, fromRel.Z, seed),
                ToLength = new float4(toRel.X, toRel.Y, toRel.Z, len),
                ContainerQuat = new float4(q.X, q.Y, q.Z, q.W),
                ContainerHalf = new float4(half, half, half, half * 1.7320508f),
            };
        }
        // A carrying drone pulls a body with the array under its nose: the same beam, from the drone to where the body
        // is drawn. Only the drones the server names as carriers show one.
        if (snapshot.DroneCarryCount > 0 && count < output.Length && PropulsionLook.Shared.WorkDrone is { } drone)
            count += DroneCarryBeams.Fill(snapshot, _visuals.Hulls.Slice(0, snapshot.HullCount), _designs, drone,
                _freeVisuals, _oreVisuals, _frameAlpha, camera, output[count..]);

        _scene.QueueTractors(count, TractorLook.Constants);
    }
}
