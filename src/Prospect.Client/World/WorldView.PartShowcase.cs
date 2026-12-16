using System.Numerics;
using Prospect.Client.Render;
using Prospect.Engine.Jobs;
using Prospect.Game.World;

namespace Prospect.Client.World;

// The ship rework's parts in a capture (PartShowcase): built on a worker once, drawn in place of hulls and rocks.
internal sealed partial class WorldView
{
    private JobHandle _partsHandle;
    private bool _partsReady;

    /// <summary>The part showcase capture fixture, or null: drawn instead of hulls and rocks.</summary>
    public PartShowcase? Parts { get; private set; }

    /// <summary>Whether the showcase's models are built and drawn.</summary>
    public bool PartsDrawn => _partsReady;

    /// <summary>
    /// Muted capture harness hook (<c>--part-sheet</c>, <c>--part-ship</c>): shows <paramref name="showcase"/> at
    /// <paramref name="anchor"/> and starts building its models on a worker. Never called from ordinary input.
    /// </summary>
    internal bool ShowParts(PartShowcase showcase, Double3 anchor)
    {
        if (!_devices.Muted || Parts is not null)
            return false;
        showcase.Anchor = anchor;
        Parts = showcase;
        _partsHandle = _jobs.Schedule(showcase, 2);
        return true;
    }

    /// <summary>
    /// Muted capture harness hook (<c>--part-camera</c>): holds the command camera on the showcase's middle,
    /// <paramref name="distance"/> metres off (nearer than the command view lets a player come) and from any pitch;
    /// angles are radians. False while nothing is shown.
    /// </summary>
    internal bool SetPartCapturePose(float distance, float yaw, float pitch)
    {
        if (Parts is not { } parts || !SetCommandCapturePose(parts.Anchor + new Double3(parts.Centre.X, parts.Centre.Y, parts.Centre.Z), distance, yaw, pitch))
            return false;
        _commandDistance = distance;
        _commandPitch = pitch;
        return true;
    }

    private void DrawPartShowcase(int frameIndex, Double3 camera)
    {
        if (Parts is not { } parts)
            return;
        if (!_partsReady)
        {
            if (!_jobs.IsComplete(_partsHandle))
                return;
            _partsReady = true;
        }
        var at = parts.Anchor.RelativeTo(camera);
        var tint = new Vector3(0.5f);
        var material = Material(false, -1);
        foreach (ref readonly var item in parts.Items.AsSpan())
            _scene.AddTriangles(frameIndex, item.Vertices, MeshTransform(at + item.Position, item.Rotation, Vector3.One, tint, material, 1f));
    }
}
