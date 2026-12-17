using System.Numerics;
using System.Runtime.InteropServices;
using Brutal;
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

    internal bool Draw(ReadOnlySpan<ShipPartDraw> parts, Double3 origin, Quaternion turn, Double3 camera,
        int selected = -1, int hovered = -1, bool ghost = false, bool refused = false, ReadOnlySpan<bool> selection = default, float[]? loose = null)
    {
        var at = origin.RelativeTo(camera);
        bool complete = true;
        for (int i = 0; i < parts.Length; i++)
        {
            ref readonly var part = ref parts[i];
            int slot = _cache.Find(part.Part);
            if (slot < 0)
            {
                complete = false;
                slot = _cache.Nearest(part.Part);
                if (slot < 0) continue;
            }
            var color = loose != null ? loose : ghost ? (refused ? _look.Refused : _look.Ghost) : selected == i || (!selection.IsEmpty && selection[i]) ? _look.Selected : hovered == i ? _look.Hovered : null;
            var tint = color is null ? new Vector3(.5f) : new Vector3(color) * _look.TintGain;
            complete &= Add(slot, at + Vector3.Transform(part.Position, turn), turn * part.Rotation, tint, loose != null);
        }
        return complete;
    }

    private bool Add(int slot, Vector3 position, Quaternion turn, Vector3 tint, bool loose)
    {
        if (_count >= Limit) return false;
        _ends[slot]++;
        _pending[_count] = WorldView.MeshTransform(position, turn, Vector3.One, tint, loose ? 1.25f : WorldView.Material(false, -1), 1);
        _slots[_count++] = slot;
        return true;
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
