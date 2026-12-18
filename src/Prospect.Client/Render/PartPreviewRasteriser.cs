using System.Numerics;
using Prospect.Client.World;
using Prospect.Game.World;

namespace Prospect.Client.Render;

/// <summary>
/// Software rasteriser for static ship-part preview images. Renders CPU triangle meshes built by
/// <see cref="PropulsionModels.BuildShipPart"/> from a fixed three-quarter angle fitted to the cell margin,
/// decoding the same paint, bare-metal and emissive normal-length tags that <c>mesh.vert</c> and <c>mesh.frag</c>
/// read, and resolving supersampled straight-alpha RGBA8 pixels for Dear ImGui.
/// </summary>
internal static class PartPreviewRasteriser
{
    // Matches the neutral unselected instance tint ShipPartRenderer sends to mesh.frag.
    private static readonly Vector3 InstanceTint = new(0.5f, 0.5f, 0.5f);
    // Warm neutral key light and cool fill/rim colours matching mesh.frag's space lighting palette.
    private static readonly Vector3 KeyTint = new(1.05f, 1.02f, 0.96f);
    private static readonly Vector3 FillTint = new(0.74f, 0.85f, 1.0f);
    private static readonly Vector3 RimTint = new(0.70f, 0.84f, 1.0f);

    /// <summary>Reusable worker-thread buffers so baking an entire catalogue allocates once.</summary>
    internal sealed class Scratch
    {
        internal float[] Depth = [];
        internal float[] ColorR = [];
        internal float[] ColorG = [];
        internal float[] ColorB = [];
        internal Vector3[] Positions = [];
        internal Vector3[] Normals = [];
        internal Vector2[] Projected = [];
        internal float[] Depths = [];
        internal float[] InvDepths = [];
        internal byte[] Bleed = [];

        internal void PrepareRaster(int ssSize, int vertexCount)
        {
            var pixels = checked(ssSize * ssSize);
            if (Depth.Length < pixels)
            {
                Depth = new float[pixels];
                ColorR = new float[pixels];
                ColorG = new float[pixels];
                ColorB = new float[pixels];
            }
            Array.Fill(Depth, float.PositiveInfinity, 0, pixels);

            if (Positions.Length < vertexCount)
            {
                Positions = new Vector3[vertexCount];
                Normals = new Vector3[vertexCount];
                Projected = new Vector2[vertexCount];
                Depths = new float[vertexCount];
                InvDepths = new float[vertexCount];
            }
        }

        internal void PrepareBleed(int cellSize)
        {
            var bytes = checked(cellSize * cellSize * 4);
            if (Bleed.Length < bytes)
                Bleed = new byte[bytes];
        }
    }

    /// <summary>
    /// True for parts whose mounting base sits at local Z = 0 with their functional body rising along local +Z
    /// (modules and surface-mounted blocks such as thrusters), so the thumbnail stands them upright on their base.
    /// </summary>
    public static bool NeedsUpright(PartDefinition definition) =>
        definition.Module is not null || (definition.Nodes.Length == 1 && definition.Nodes[0].OnSurface);

    /// <summary>
    /// True for inline parts that read best viewed from their -Z end: nose-forward parts lying in Z &lt;= 0 (such as
    /// cockpits) or multi-section adapters whose narrow section sits at minZ and would be hidden behind a wider +Z end.
    /// </summary>
    public static bool NeedsFaceFlip(in ResolvedPart part)
    {
        var minZ = int.MaxValue;
        var maxZ = int.MinValue;
        var minEndArea = long.MaxValue;
        var maxEndArea = 0L;
        for (var i = 0; i < part.Definition.Boxes.Length; i++)
        {
            var b = part.Box(i);
            var area = (long)(b.Max.X - b.Min.X) * (b.Max.Y - b.Min.Y);
            if (b.Min.Z < minZ)
            {
                minZ = b.Min.Z;
                minEndArea = area;
            }
            else if (b.Min.Z == minZ)
            {
                minEndArea = Math.Min(minEndArea, area);
            }

            if (b.Max.Z > maxZ)
            {
                maxZ = b.Max.Z;
                maxEndArea = area;
            }
            else if (b.Max.Z == maxZ)
            {
                maxEndArea = Math.Max(maxEndArea, area);
            }
        }
        return (minZ < 0 && maxZ <= 0) || (part.Definition.Boxes.Length > 1 && minEndArea < maxEndArea);
    }

    /// <summary>
    /// Renders one triangle mesh into a single square cell of <paramref name="atlasRgba"/>. Pure: identical meshes and
    /// look figures yield identical bytes, and no byte outside the cell rectangle is modified.
    /// </summary>
    public static void RenderCell(
        IReadOnlyList<MeshVertex> vertices,
        IReadOnlyList<uint> indices,
        WorkshopPreviewLook look,
        bool upright,
        bool flipYaw,
        byte[] atlasRgba,
        int atlasWidth,
        int cellX,
        int cellY,
        int cellSize,
        Scratch? scratch = null)
    {
        if (cellSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(cellSize));
        var ssSize = checked(cellSize * look.Supersample);
        var buf = scratch ?? new Scratch();
        Rasterise(vertices, indices, look, upright, flipYaw, ssSize, buf);
        Resolve(buf, ssSize, atlasRgba, atlasWidth, cellX, cellY, cellSize);
    }

    /// <summary>
    /// Rasterises a mesh once at the hover supersampled resolution and resolves both its hover cell and its smaller
    /// card cell from that same supersampled buffer.
    /// </summary>
    internal static void RenderPair(
        IReadOnlyList<MeshVertex> vertices,
        IReadOnlyList<uint> indices,
        WorkshopPreviewLook look,
        bool upright,
        bool flipYaw,
        byte[] atlasRgba,
        int atlasWidth,
        int hoverX,
        int hoverY,
        int hoverSize,
        int cardX,
        int cardY,
        int cardSize,
        Scratch scratch)
    {
        var ssSize = checked(Math.Max(hoverSize, cardSize) * look.Supersample);
        Rasterise(vertices, indices, look, upright, flipYaw, ssSize, scratch);
        Resolve(scratch, ssSize, atlasRgba, atlasWidth, hoverX, hoverY, hoverSize);
        Resolve(scratch, ssSize, atlasRgba, atlasWidth, cardX, cardY, cardSize);
    }

    private static void Rasterise(
        IReadOnlyList<MeshVertex> vertices,
        IReadOnlyList<uint> indices,
        WorkshopPreviewLook look,
        bool upright,
        bool flipYaw,
        int ssSize,
        Scratch scratch)
    {
        var vertexCount = vertices.Count;
        scratch.PrepareRaster(ssSize, vertexCount);
        if (vertexCount == 0 || indices.Count < 3)
            return;

        // Orient vertices into thumbnail display space while preserving right-handed triangle winding.
        var minP = new Vector3(float.PositiveInfinity);
        var maxP = new Vector3(float.NegativeInfinity);
        for (var i = 0; i < vertexCount; i++)
        {
            var v = vertices[i];
            var p = Orient(new Vector3(v.Position.X, v.Position.Y, v.Position.Z), upright, flipYaw);
            var n = Orient(new Vector3(v.Normal.X, v.Normal.Y, v.Normal.Z), upright, flipYaw);
            scratch.Positions[i] = p;
            scratch.Normals[i] = n;
            minP = Vector3.Min(minP, p);
            maxP = Vector3.Max(maxP, p);
        }

        var centre = 0.5f * (minP + maxP);
        var radius = 0f;
        for (var i = 0; i < vertexCount; i++)
            radius = MathF.Max(radius, (scratch.Positions[i] - centre).LengthSquared());
        radius = MathF.Sqrt(radius);
        if (!float.IsFinite(radius) || radius < 1e-6f)
            return;

        // Camera basis from configured yaw and pitch (direction points from part centre toward the camera).
        var (sinY, cosY) = MathF.SinCos(look.Yaw * (MathF.PI / 180f));
        var (sinP, cosP) = MathF.SinCos(look.Pitch * (MathF.PI / 180f));
        var camDir = Vector3.Normalize(new Vector3(sinY * cosP, sinP, cosY * cosP));
        var forward = -camDir;
        var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        var up = Vector3.Cross(right, forward);

        var perspective = look.Fov > 0.01f;
        var camDist = perspective
            ? MathF.Max(radius / MathF.Sin(look.Fov * 0.5f * (MathF.PI / 180f)), radius * 1.5f)
            : 0f;

        // Project every vertex and measure the exact projected span so the part fills the frame to the exact margin.
        var minUx = float.PositiveInfinity;
        var maxUx = float.NegativeInfinity;
        var minUy = float.PositiveInfinity;
        var maxUy = float.NegativeInfinity;
        for (var i = 0; i < vertexCount; i++)
        {
            var rel = scratch.Positions[i] - centre;
            var vx = Vector3.Dot(rel, right);
            var vy = Vector3.Dot(rel, up);
            var vz = Vector3.Dot(rel, forward);
            float ux, uy, depth, invDepth;
            if (perspective)
            {
                depth = camDist + vz;
                invDepth = 1f / depth;
                ux = vx * invDepth;
                uy = vy * invDepth;
            }
            else
            {
                depth = vz;
                invDepth = 1f;
                ux = vx;
                uy = vy;
            }
            scratch.Projected[i] = new Vector2(ux, uy);
            scratch.Depths[i] = depth;
            scratch.InvDepths[i] = invDepth;
            if (ux < minUx) minUx = ux;
            if (ux > maxUx) maxUx = ux;
            if (uy < minUy) minUy = uy;
            if (uy > maxUy) maxUy = uy;
        }

        var span = MathF.Max(maxUx - minUx, maxUy - minUy);
        if (!float.IsFinite(span) || span < 1e-6f)
            return;

        var usable = ssSize * (1f - 2f * look.Margin);
        var scale = usable / span;
        var midUx = 0.5f * (minUx + maxUx);
        var midUy = 0.5f * (minUy + maxUy);
        var halfSs = 0.5f * ssSize;
        for (var i = 0; i < vertexCount; i++)
        {
            var u = scratch.Projected[i];
            scratch.Projected[i] = new Vector2(halfSs + (u.X - midUx) * scale, halfSs - (u.Y - midUy) * scale);
        }

        // Studio lighting defined in view space so every part is lit consistently from the same screen direction.
        var (lsy, lcy) = MathF.SinCos(look.LightYaw * (MathF.PI / 180f));
        var (lsp, lcp) = MathF.SinCos(look.LightPitch * (MathF.PI / 180f));
        var lightDir = Vector3.Normalize(right * (lsy * lcp) + up * lsp + camDir * (lcy * lcp));
        var halfDir = Vector3.Normalize(lightDir + camDir);

        var depthBuf = scratch.Depth;
        var colR = scratch.ColorR;
        var colG = scratch.ColorG;
        var colB = scratch.ColorB;

        for (var t = 0; t + 2 < indices.Count; t += 3)
        {
            var i0 = (int)indices[t];
            var i1 = (int)indices[t + 1];
            var i2 = (int)indices[t + 2];
            if ((uint)i0 >= (uint)vertexCount || (uint)i1 >= (uint)vertexCount || (uint)i2 >= (uint)vertexCount)
                continue;

            var p0 = scratch.Projected[i0];
            var p1 = scratch.Projected[i1];
            var p2 = scratch.Projected[i2];

            // Front-facing CCW triangles in 3D wind negatively in top-down (x right, y down) pixel space.
            var area = (p1.X - p0.X) * (p2.Y - p0.Y) - (p1.Y - p0.Y) * (p2.X - p0.X);
            if (area >= -1e-6f)
                continue;

            var minX = Math.Clamp((int)MathF.Floor(MathF.Min(p0.X, MathF.Min(p1.X, p2.X)) - 0.5f), 0, ssSize - 1);
            var maxX = Math.Clamp((int)MathF.Ceiling(MathF.Max(p0.X, MathF.Max(p1.X, p2.X)) - 0.5f), 0, ssSize - 1);
            var minY = Math.Clamp((int)MathF.Floor(MathF.Min(p0.Y, MathF.Min(p1.Y, p2.Y)) - 0.5f), 0, ssSize - 1);
            var maxY = Math.Clamp((int)MathF.Ceiling(MathF.Max(p0.Y, MathF.Max(p1.Y, p2.Y)) - 0.5f), 0, ssSize - 1);
            if (minX > maxX || minY > maxY)
                continue;

            var rawN0 = scratch.Normals[i0];
            var rawN1 = scratch.Normals[i1];
            var rawN2 = scratch.Normals[i2];
            var tag = rawN0.Length();
            var n0 = tag > 1e-6f ? rawN0 / tag : Vector3.UnitY;
            var len1 = rawN1.Length();
            var n1 = len1 > 1e-6f ? rawN1 / len1 : n0;
            var len2 = rawN2.Length();
            var n2 = len2 > 1e-6f ? rawN2 / len2 : n0;

            DecodeMaterial(tag, out var emissive, out var albedo, out var specPow, out var specGain);
            var flat = emissive || (Vector3.DistanceSquared(n0, n1) < 1e-6f && Vector3.DistanceSquared(n0, n2) < 1e-6f);
            var flatColor = flat
                ? (emissive ? ToneMap(albedo) : Shade(n0, albedo, specPow, specGain, lightDir, camDir, halfDir, look))
                : Vector3.Zero;

            var invArea = -1f / area;
            var d0 = scratch.Depths[i0];
            var d1 = scratch.Depths[i1];
            var d2 = scratch.Depths[i2];
            var invD0 = scratch.InvDepths[i0];
            var invD1 = scratch.InvDepths[i1];
            var invD2 = scratch.InvDepths[i2];

            // Edge equations evaluated incrementally across the triangle's clipped bounding box.
            var e0dx = (p2.Y - p1.Y) * invArea;
            var e0dy = -(p2.X - p1.X) * invArea;
            var e1dx = (p0.Y - p2.Y) * invArea;
            var e1dy = -(p0.X - p2.X) * invArea;
            var e2dx = (p1.Y - p0.Y) * invArea;
            var e2dy = -(p1.X - p0.X) * invArea;

            var startX = minX + 0.5f;
            var startY = minY + 0.5f;
            var rowW0 = -((p2.X - p1.X) * (startY - p1.Y) - (p2.Y - p1.Y) * (startX - p1.X)) * invArea;
            var rowW1 = -((p0.X - p2.X) * (startY - p2.Y) - (p0.Y - p2.Y) * (startX - p2.X)) * invArea;
            var rowW2 = -((p1.X - p0.X) * (startY - p0.Y) - (p1.Y - p0.Y) * (startX - p0.X)) * invArea;

            for (var y = minY; y <= maxY; y++)
            {
                var w0 = rowW0;
                var w1 = rowW1;
                var w2 = rowW2;
                var rowOffset = y * ssSize;
                for (var x = minX; x <= maxX; x++)
                {
                    if (w0 >= -1e-5f && w1 >= -1e-5f && w2 >= -1e-5f)
                    {
                        var z = perspective
                            ? 1f / (w0 * invD0 + w1 * invD1 + w2 * invD2)
                            : w0 * d0 + w1 * d1 + w2 * d2;
                        var idx = rowOffset + x;
                        if (z < depthBuf[idx])
                        {
                            depthBuf[idx] = z;
                            if (flat)
                            {
                                colR[idx] = flatColor.X;
                                colG[idx] = flatColor.Y;
                                colB[idx] = flatColor.Z;
                            }
                            else
                            {
                                var n = n0 * w0 + n1 * w1 + n2 * w2;
                                var nLen = n.Length();
                                n = nLen > 1e-6f ? n / nLen : n0;
                                var c = Shade(n, albedo, specPow, specGain, lightDir, camDir, halfDir, look);
                                colR[idx] = c.X;
                                colG[idx] = c.Y;
                                colB[idx] = c.Z;
                            }
                        }
                    }
                    w0 += e0dx;
                    w1 += e1dx;
                    w2 += e2dx;
                }
                rowW0 += e0dy;
                rowW1 += e1dy;
                rowW2 += e2dy;
            }
        }
    }

    private static Vector3 Orient(Vector3 v, bool upright, bool flipYaw)
    {
        if (upright)
            v = new Vector3(v.X, v.Z, -v.Y);
        if (flipYaw)
            v = new Vector3(-v.X, v.Y, -v.Z);
        return v;
    }

    // Mirrors mesh.vert and mesh.frag's normal-length material encoding so preview colours match the 3D scene.
    private static void DecodeMaterial(float tag, out bool emissive, out Vector3 albedo, out float specPow, out float specGain)
    {
        if (tag >= 4.5f)
        {
            var baseTag = tag >= 5.5f ? 5.5f : 4.5f;
            var paint = Unpack5BitRgb(tag - baseTag);
            emissive = true;
            albedo = Vector3.Lerp(paint, InstanceTint, 0.08f) * 1.9f;
            specPow = 0f;
            specGain = 0f;
            return;
        }
        emissive = false;
        if (tag >= 3.25f)
        {
            var paint = Unpack5BitRgb(tag - 3.5f);
            albedo = Vector3.Lerp(paint, InstanceTint, 0.12f);
            specPow = 32f;
            specGain = 0.2f;
            return;
        }
        if (tag > 1.5f)
        {
            var metal = tag - 2f;
            albedo = Vector3.Lerp(new Vector3(metal), InstanceTint * (metal * 1.6f), 0.2f);
            specPow = 40f;
            specGain = 0.3f * (0.15f + metal);
            return;
        }
        albedo = InstanceTint;
        specPow = 48f;
        specGain = 0.35f;
    }

    private static Vector3 Unpack5BitRgb(float fraction)
    {
        var code = Math.Clamp((int)MathF.Floor(fraction * 32768f), 0, 32767);
        return new Vector3((code >> 10) & 31, (code >> 5) & 31, code & 31) / 31f;
    }

    private static Vector3 Shade(
        Vector3 n,
        Vector3 albedo,
        float specPow,
        float specGain,
        Vector3 lightDir,
        Vector3 viewDir,
        Vector3 halfDir,
        WorkshopPreviewLook look)
    {
        var diffuse = MathF.Max(Vector3.Dot(n, lightDir), 0f);
        var backFill = 0.5f + 0.5f * Vector3.Dot(n, -lightDir);
        var ndotv = MathF.Max(Vector3.Dot(n, viewDir), 0f);
        var specular = diffuse > 0f
            ? MathF.Pow(MathF.Max(Vector3.Dot(n, halfDir), 0f), specPow) * specGain * diffuse
            : 0f;
        var rim = MathF.Pow(1f - ndotv, 3f);

        var light = KeyTint * (diffuse * look.KeyLight)
            + FillTint * (look.FillLight * (0.35f + 0.65f * backFill * backFill));
        var hdr = albedo * light
            + KeyTint * (specular * look.KeyLight)
            + RimTint * (rim * look.RimLight);
        return ToneMap(hdr);
    }

    // ACES filmic curve (Narkowicz fit), identical to tonemap.frag.
    private static Vector3 ToneMap(Vector3 hdr) =>
        new(Filmic(hdr.X), Filmic(hdr.Y), Filmic(hdr.Z));

    private static float Filmic(float x) =>
        Math.Clamp(x * (2.51f * x + 0.03f) / (x * (2.43f * x + 0.59f) + 0.14f), 0f, 1f);

    private static byte LinearToSrgbByte(float linear)
    {
        var encoded = MathF.Pow(Math.Clamp(linear, 0f, 1f), 1f / 2.2f);
        return (byte)Math.Clamp((int)(encoded * 255f + 0.5f), 0, 255);
    }

    // Area-weighted box resolve from the supersampled buffer into straight-alpha RGBA8 pixels inside the cell.
    private static void Resolve(
        Scratch scratch,
        int ssSize,
        byte[] atlasRgba,
        int atlasWidth,
        int cellX,
        int cellY,
        int cellSize)
    {
        var depthBuf = scratch.Depth;
        var colR = scratch.ColorR;
        var colG = scratch.ColorG;
        var colB = scratch.ColorB;
        var ratio = (float)ssSize / cellSize;

        for (var oy = 0; oy < cellSize; oy++)
        {
            var fy0 = oy * ratio;
            var fy1 = (oy + 1) * ratio;
            var sy0 = Math.Clamp((int)MathF.Floor(fy0), 0, ssSize - 1);
            var sy1 = Math.Clamp((int)MathF.Ceiling(fy1) - 1, 0, ssSize - 1);
            var dstRow = (cellY + oy) * atlasWidth + cellX;

            for (var ox = 0; ox < cellSize; ox++)
            {
                var fx0 = ox * ratio;
                var fx1 = (ox + 1) * ratio;
                var sx0 = Math.Clamp((int)MathF.Floor(fx0), 0, ssSize - 1);
                var sx1 = Math.Clamp((int)MathF.Ceiling(fx1) - 1, 0, ssSize - 1);

                var totalW = 0f;
                var hitW = 0f;
                var sumR = 0f;
                var sumG = 0f;
                var sumB = 0f;

                for (var sy = sy0; sy <= sy1; sy++)
                {
                    var wy = MathF.Min(fy1, sy + 1) - MathF.Max(fy0, sy);
                    var srcRow = sy * ssSize;
                    for (var sx = sx0; sx <= sx1; sx++)
                    {
                        var wx = MathF.Min(fx1, sx + 1) - MathF.Max(fx0, sx);
                        var w = wx * wy;
                        totalW += w;
                        var idx = srcRow + sx;
                        if (float.IsFinite(depthBuf[idx]))
                        {
                            hitW += w;
                            sumR += colR[idx] * w;
                            sumG += colG[idx] * w;
                            sumB += colB[idx] * w;
                        }
                    }
                }

                var dst = (dstRow + ox) * 4;
                if (hitW <= 0f)
                {
                    atlasRgba[dst] = 0;
                    atlasRgba[dst + 1] = 0;
                    atlasRgba[dst + 2] = 0;
                    atlasRgba[dst + 3] = 0;
                }
                else
                {
                    // Straight alpha: divide RGB by covered weight so linear blending against the card never darkens edges.
                    var invHit = 1f / hitW;
                    atlasRgba[dst] = LinearToSrgbByte(sumR * invHit);
                    atlasRgba[dst + 1] = LinearToSrgbByte(sumG * invHit);
                    atlasRgba[dst + 2] = LinearToSrgbByte(sumB * invHit);
                    atlasRgba[dst + 3] = (byte)Math.Clamp((int)(hitW / totalW * 255f + 0.5f), 0, 255);
                }
            }
        }

        BleedEdges(scratch, atlasRgba, atlasWidth, cellX, cellY, cellSize);
    }

    // Dilates RGB one pixel into transparent silhouette neighbours (keeping alpha = 0) so linear GPU filtering
    // samples edge colours rather than black, eliminating dark fringes without touching the cell's border or corners.
    private static void BleedEdges(Scratch scratch, byte[] atlasRgba, int atlasWidth, int cellX, int cellY, int cellSize)
    {
        if (cellSize < 3)
            return;
        scratch.PrepareBleed(cellSize);
        var copy = scratch.Bleed;
        for (var oy = 0; oy < cellSize; oy++)
        {
            var src = ((cellY + oy) * atlasWidth + cellX) * 4;
            Buffer.BlockCopy(atlasRgba, src, copy, oy * cellSize * 4, cellSize * 4);
        }

        for (var oy = 1; oy < cellSize - 1; oy++)
        {
            for (var ox = 1; ox < cellSize - 1; ox++)
            {
                var c = (oy * cellSize + ox) * 4;
                if (copy[c + 3] != 0)
                    continue;
                int sr = 0, sg = 0, sb = 0, count = 0;
                for (var dy = -1; dy <= 1; dy++)
                {
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0)
                            continue;
                        var n = ((oy + dy) * cellSize + (ox + dx)) * 4;
                        if (copy[n + 3] == 0)
                            continue;
                        sr += copy[n];
                        sg += copy[n + 1];
                        sb += copy[n + 2];
                        count++;
                    }
                }
                if (count == 0)
                    continue;
                var dst = ((cellY + oy) * atlasWidth + (cellX + ox)) * 4;
                atlasRgba[dst] = (byte)((sr + count / 2) / count);
                atlasRgba[dst + 1] = (byte)((sg + count / 2) / count);
                atlasRgba[dst + 2] = (byte)((sb + count / 2) / count);
            }
        }
    }
}
