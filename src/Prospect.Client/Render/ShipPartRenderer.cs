using System.Numerics;
using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Prospect.Client.World;
using Prospect.Engine.Jobs;
using Prospect.Game.World;

namespace Prospect.Client.Render;

/// <summary>Indexed part models persist across edits. Only the camera-relative instances change every frame.</summary>
internal sealed unsafe class ShipPartRenderer : IDisposable
{
    private const int Limit = 8192;
    private readonly GraphicsDevice _gpu;
    private readonly ShipPartMeshes _cache;
    private readonly PartCatalog _catalog;
    private readonly ShipPartLook _look;
    private readonly GpuBuffer[] _instances = new GpuBuffer[FrameRenderer.FramesInFlight];
    private readonly GpuBuffer[] _models = new GpuBuffer[ShipPartMeshes.Capacity];
    private readonly int[] _counts = new int[ShipPartMeshes.Capacity];
    private readonly MeshInstance[] _pending = new MeshInstance[Limit];
    private readonly int[] _slots = new int[Limit];
    private readonly int[] _ends = new int[ShipPartMeshes.Capacity];
    private int _frame, _count;

    internal ShipPartRenderer(GraphicsDevice gpu, JobSystem jobs, PartCatalog catalog, ShipPartLook look)
    {
        _gpu = gpu;
        _catalog = catalog;
        _look = look;
        _cache = new(jobs, catalog, look, Upload);
        try
        {
            for (int i = 0; i < _instances.Length; i++)
                _instances[i] = GpuBuffer.CreateMapped(gpu, VkBufferUsageFlags.VertexBufferBit, Limit * sizeof(MeshInstance));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal bool Matches(PartCatalog catalog, ShipPartLook look) => ReferenceEquals(_catalog, catalog) && ReferenceEquals(_look, look);

    private void Upload(int slot, MeshData mesh)
    {
        // Indices first, so the vertex binding offset is always a multiple of four.
        var indices = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(mesh.Indices));
        var vertices = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(mesh.Vertices));
        _models[slot].Destroy(_gpu);
        int bytes = checked(indices.Length + vertices.Length);
        var model = _models[slot] = GpuBuffer.CreateMapped(_gpu, VkBufferUsageFlags.VertexBufferBit | VkBufferUsageFlags.IndexBufferBit, bytes);
        var target = new Span<byte>((void*)model.Mapped, bytes);
        indices.CopyTo(target);
        vertices.CopyTo(target[indices.Length..]);
        _counts[slot] = mesh.Indices.Count;
    }

    internal void Begin(int frame)
    {
        _frame = frame;
        _count = 0;
        // A frame that was drawn but never recorded must not leave counts behind: they would push the next frame's
        // instances past the end of the mapped buffer.
        Array.Clear(_ends);
        _cache.Begin(frame);
    }

    /// <summary>
    /// Asks for the models of <paramref name="parts"/> before anything draws them, so their build (which takes memory
    /// on a worker) runs while a catalogue is installed rather than in the middle of play. A model is otherwise built
    /// the first time a hull is drawn with it: a drone first launched minutes into a session took 133 KB then. Only
    /// as many as one build takes at once are asked for; the rest are built when first drawn, as before.
    /// </summary>
    internal void Want(ReadOnlySpan<ShipPartDraw> parts)
    {
        for (int i = 0; i < parts.Length; i++)
            if (!parts[i].Covered) _cache.Find(parts[i].Part);
    }

    /// <summary>
    /// Draws the parts of one ship at its pose. <paramref name="material"/> is the hull's own as <c>mesh.vert</c>
    /// reads it (<see cref="WorldView.Material"/>: the pilot's own hull inside its jump, or the opening that cuts a
    /// hull seen jumping), zero for an ordinary hull; <paramref name="stretch"/> draws the whole ship out along its
    /// own length, as a jump does, so every part is stretched about the ship's origin, not its own.
    /// </summary>
    internal bool Draw(ReadOnlySpan<ShipPartDraw> parts, Double3 origin, Quaternion turn, Double3 camera,
        int selected = -1, int hovered = -1, bool ghost = false, bool refused = false, ReadOnlySpan<bool> selection = default, float[]? loose = null,
        float material = 0f, float stretch = 1f)
    {
        var at = origin.RelativeTo(camera);
        if (material == 0f) material = WorldView.Material(false, -1);
        bool complete = true;
        for (int i = 0; i < parts.Length; i++)
        {
            ref readonly var part = ref parts[i];
            // Under a closed bay's cover: on the ship, and not drawn.
            if (part.Covered) continue;
            int slot = _cache.Find(part.Part);
            if (slot < 0)
            {
                complete = false;
                slot = _cache.Nearest(part.Part);
                if (slot < 0) continue;
            }
            var color = loose != null ? loose : ghost ? (refused ? _look.Refused : _look.Ghost) : selected == i || (!selection.IsEmpty && selection[i]) ? _look.Selected : hovered == i ? _look.Hovered : null;
            var tint = color is null ? new Vector3(.5f) : new Vector3(color) * _look.TintGain;
            if (_count >= Limit)
            {
                complete = false;
                continue;
            }

            _ends[slot]++;
            _pending[_count] = Instance(at, turn, part.Position, part.Rotation, tint, loose != null ? 1.25f : material, stretch);
            if (part.Crack > 0f) _pending[_count].RockMarks = _look.Cracks.Figures(_catalog.Sizes[part.Part.Definition.Size].WidthMm / 2000f, part.Crack);
            _slots[_count++] = slot;
        }
        return complete;
    }

    /// <summary>
    /// One part's instance: the part's own place and turn in its ship, then the ship's stretch along its own length
    /// and its turn, at <paramref name="at"/> from the camera. With no stretch it is the part's pose and nothing
    /// else, to the bit what an unstretched ship has always been drawn by.
    /// </summary>
    internal static MeshInstance Instance(Vector3 at, Quaternion turn, Vector3 place, Quaternion rotation, Vector3 tint, float material, float stretch)
    {
        if (stretch == 1f)
            return WorldView.MeshTransform(at + Vector3.Transform(place, turn), turn * rotation, Vector3.One, tint, material, 1);

        // The rows mesh.vert reads are the columns of the product, as in WorldView.MeshTransform.
        var hull = Matrix4x4.CreateScale(1f, 1f, stretch) * Matrix4x4.CreateFromQuaternion(turn);
        var m = Matrix4x4.CreateFromQuaternion(rotation) * hull;
        var position = at + Vector3.Transform(place, hull);
        return new MeshInstance
        {
            Row0 = new float4(m.M11, m.M21, m.M31, position.X),
            Row1 = new float4(m.M12, m.M22, m.M32, position.Y),
            Row2 = new float4(m.M13, m.M23, m.M33, position.Z),
            Tint = new float4(tint.X, tint.Y, tint.Z, material),
        };
    }

    internal void Record(CommandBuffer commands, VkPipeline pipeline)
    {
        _cache.Flush();
        if (_count == 0) return;
        // Counting sort by model. A mirrored branch and every ship using the same part share one indexed draw.
        int start = 0;
        for (int i = 0; i < _ends.Length; i++)
        {
            var count = _ends[i];
            _ends[i] = start;
            start += count;
        }
        var instances = (MeshInstance*)_instances[_frame].Mapped;
        for (int i = 0; i < _count; i++) instances[_ends[_slots[i]]++] = _pending[i];
        commands.BindPipeline(VkPipelineBindPoint.Graphics, pipeline);
        var zero = new ByteSize64(0);
        Span<VkBuffer> buffers = [default, _instances[_frame].Buffer];
        Span<ByteSize64> offsets = [zero, zero];
        start = 0;
        for (int slot = 0; slot < _ends.Length; slot++)
        {
            int end = _ends[slot];
            _ends[slot] = 0;
            if (end == start) continue;
            buffers[0] = _models[slot].Buffer;
            offsets[0] = new ByteSize64((ulong)_counts[slot] * sizeof(uint));
            commands.BindVertexBuffers(0, buffers, offsets);
            commands.BindIndexBuffer(buffers[0], zero, VkIndexType.UInt32);
            commands.DrawIndexed(_counts[slot], end - start, 0, 0, start);
            start = end;
        }
    }

    public void Dispose()
    {
        foreach (ref var buffer in _models.AsSpan()) buffer.Destroy(_gpu);
        foreach (ref var buffer in _instances.AsSpan()) buffer.Destroy(_gpu);
    }
}
