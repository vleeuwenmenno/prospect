using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Brutal.VulkanApi.Vma;

namespace Prospect.Client.Render;

/// <summary>
/// The far galaxy on the GPU: two cube maps, so that a new bake can fade in over the one shown, and the mapped
/// memory a bake is written into and copied from. Renderer-owned and independent of the window's size: a resize or
/// a new swapchain leaves it alone.
///
/// A cube map rather than one stretched rectangle: a direction reads it with one filtered fetch and no
/// trigonometry, its texels are nearly the same size all over the sky, and it has neither a seam nor pinched poles.
/// Half floats, because the sky is dim light that the tone mapper scales: eight bits would band.
/// </summary>
internal sealed unsafe class SkyCubes : IDisposable
{
    public const int Count = 2;
    private const int Faces = 6;
    private const VkFormat Format = VkFormat.R16G16B16A16SFloat;

    private readonly GraphicsDevice _gpu;
    private readonly VkImage[] _images = new VkImage[Count];
    private readonly VmaAllocation[] _allocations = new VmaAllocation[Count];
    private readonly VkImageView[] _views = new VkImageView[Count];
    private GpuBuffer _staging;
    private VkSampler _sampler;

    private SkyCubes(GraphicsDevice gpu, int faceSize)
    {
        _gpu = gpu;
        FaceSize = faceSize;
    }

    /// <summary>Texels along a face's side.</summary>
    public int FaceSize { get; }

    /// <summary>Bytes of one face: four half floats a texel.</summary>
    public int FaceBytes => FaceSize * FaceSize * 8;

    /// <summary>
    /// Where a bake is written: six faces in cube map order, each <see cref="FaceBytes"/> long. A worker may write
    /// it only while no submitted frame copies from it (<see cref="World.SkyDome"/> keeps to that).
    /// </summary>
    public nint Staging => _staging.Mapped;

    /// <summary>A cube map's view, always in the layout shaders read when a draw uses it.</summary>
    public VkImageView View(int cube) => _views[cube];

    /// <summary>Linear, with no mip levels: the sky is always magnified.</summary>
    public VkSampler Sampler => _sampler;

    /// <summary>Makes both cube maps, black, and waits for that before returning. Load time only.</summary>
    public static SkyCubes Create(GraphicsDevice gpu, int faceSize)
    {
        var required = VkFormatFeatureFlags.SampledImageBit | VkFormatFeatureFlags.SampledImageFilterLinearBit | VkFormatFeatureFlags.TransferDstBit;
        if ((gpu.PhysicalDevice.GetFormatProperties(Format).OptimalTilingFeatures & required) != required)
            throw new NotSupportedException("The sky needs a linearly sampled RGBA16F image.");

        var cubes = new SkyCubes(gpu, faceSize);
        var device = gpu.Device;
        var pool = VkCommandPool.NullHandle;
        var submitted = false;
        var ready = false;
        try
        {
            cubes._staging = GpuBuffer.CreateMapped(gpu, VkBufferUsageFlags.TransferSrcBit, cubes.FaceBytes * Faces);
            new Span<byte>((void*)cubes._staging.Mapped, cubes.FaceBytes * Faces).Clear();
            var range = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = Faces };
            for (var i = 0; i < Count; i++)
            {
                var result = gpu.Allocator.CreateImage(
                    new VkImageCreateInfo
                    {
                        Flags = VkImageCreateFlags.CubeCompatibleBit,
                        ImageType = VkImageType._2D,
                        Format = Format,
                        Extent = new VkExtent3D(faceSize, faceSize, 1),
                        MipLevels = 1,
                        ArrayLayers = Faces,
                        Samples = VkSampleCountFlags._1Bit,
                        Tiling = VkImageTiling.Optimal,
                        Usage = VkImageUsageFlags.SampledBit | VkImageUsageFlags.TransferDstBit,
                        SharingMode = VkSharingMode.Exclusive,
                        InitialLayout = VkImageLayout.Undefined,
                    },
                    new VmaAllocationCreateInfo { Usage = VmaMemoryUsage.Auto },
                    out var image, out var allocation, out _
                );
                if (result != VkResult.Success)
                    throw new VkResultError(result, "Could not allocate a sky cube map.");
                cubes._images[i] = image;
                cubes._allocations[i] = allocation;
                cubes._views[i] = device.CreateImageView(new VkImageViewCreateInfo
                {
                    Image = image,
                    ViewType = VkImageViewType.Cube,
                    Format = Format,
                    SubresourceRange = range,
                }, null);
            }

            cubes._sampler = device.CreateSampler(new VkSamplerCreateInfo
            {
                MagFilter = VkFilter.Linear,
                MinFilter = VkFilter.Linear,
                MipmapMode = VkSamplerMipmapMode.Nearest,
                AddressModeU = VkSamplerAddressMode.ClampToEdge,
                AddressModeV = VkSamplerAddressMode.ClampToEdge,
                AddressModeW = VkSamplerAddressMode.ClampToEdge,
                MinLod = 0,
                MaxLod = 0,
            }, null);

            pool = device.CreateCommandPool(new VkCommandPoolCreateInfo { QueueFamilyIndex = gpu.QueueFamily, Flags = VkCommandPoolCreateFlags.TransientBit }, null);
            var commands = device.AllocateCommandBuffer(new VkCommandBufferAllocateInfo { CommandPool = pool, Level = VkCommandBufferLevel.Primary });
            commands.Begin(VkCommandBufferUsageFlags.OneTimeSubmitBit);
            for (var i = 0; i < Count; i++)
                for (var face = 0; face < Faces; face++)
                    cubes.Copy(commands, i, face, VkImageLayout.Undefined);
            commands.End();
            gpu.Queue.Submit([], [], [commands], [], VkFence.NullHandle);
            submitted = true;
            gpu.Queue.WaitIdle();
            submitted = false;
            ready = true;
            return cubes;
        }
        catch (VkResultError error) when (error.Result == VkResult.ErrorDeviceLost)
        {
            submitted = false;
            throw;
        }
        finally
        {
            // Submitted commands must finish before anything they use is released.
            if (submitted)
            {
                try { gpu.Queue.WaitIdle(); }
                catch (VkResultError error) when (error.Result == VkResult.ErrorDeviceLost) { }
            }
            if (!pool.IsNull()) device.DestroyCommandPool(pool, null);
            if (!ready) cubes.Dispose();
        }
    }

    /// <summary>
    /// Records the copy of one face from <see cref="Staging"/> into a cube map, outside any render pass and before
    /// the draws of the frame that read it. Earlier frames' reads of the face finish first; the face is back in the
    /// layout shaders read when this returns. Runs in the frame loop: it takes no managed memory.
    /// </summary>
    public void Upload(CommandBuffer commands, int cube, int face) => Copy(commands, cube, face, VkImageLayout.ShaderReadOnlyOptimal);

    private void Copy(CommandBuffer commands, int cube, int face, VkImageLayout from)
    {
        var barrier = new VkImageMemoryBarrier
        {
            SrcAccessMask = from == VkImageLayout.Undefined ? VkAccessFlags.None : VkAccessFlags.ShaderReadBit,
            DstAccessMask = VkAccessFlags.TransferWriteBit,
            OldLayout = from,
            NewLayout = VkImageLayout.TransferDstOptimal,
            SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
            DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
            Image = _images[cube],
            SubresourceRange = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, BaseArrayLayer = face, LayerCount = 1 },
        };
        commands.PipelineBarrier(
            from == VkImageLayout.Undefined ? VkPipelineStageFlags.TopOfPipeBit : VkPipelineStageFlags.FragmentShaderBit,
            VkPipelineStageFlags.TransferBit, VkDependencyFlags.None, [], [], new ReadOnlySpan<VkImageMemoryBarrier>(in barrier));
        var copy = new VkBufferImageCopy
        {
            BufferOffset = new ByteSize64((ulong)(face * FaceBytes)),
            ImageSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, BaseArrayLayer = face, LayerCount = 1 },
            ImageExtent = new VkExtent3D(FaceSize, FaceSize, 1),
        };
        commands.CopyBufferToImage(_staging.Buffer, _images[cube], VkImageLayout.TransferDstOptimal, new ReadOnlySpan<VkBufferImageCopy>(in copy));
        barrier.SrcAccessMask = VkAccessFlags.TransferWriteBit;
        barrier.DstAccessMask = VkAccessFlags.ShaderReadBit;
        barrier.OldLayout = VkImageLayout.TransferDstOptimal;
        barrier.NewLayout = VkImageLayout.ShaderReadOnlyOptimal;
        commands.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.FragmentShaderBit, VkDependencyFlags.None, [], [], new ReadOnlySpan<VkImageMemoryBarrier>(in barrier));
    }

    /// <summary>Releases everything, once the owning renderer has waited for all frame work.</summary>
    public void Dispose()
    {
        if (!_sampler.IsNull()) _gpu.Device.DestroySampler(_sampler, null);
        for (var i = 0; i < Count; i++)
        {
            if (!_views[i].IsNull()) _gpu.Device.DestroyImageView(_views[i], null);
            if (!_images[i].IsNull()) _gpu.Allocator.DestroyImage(_images[i], _allocations[i]);
            _views[i] = default;
            _images[i] = default;
        }

        _staging.Destroy(_gpu);
        _sampler = default;
    }
}
