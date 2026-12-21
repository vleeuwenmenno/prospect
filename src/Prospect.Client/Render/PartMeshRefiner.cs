using System.Numerics;
using Brutal.Numerics;

namespace Prospect.Client.Render;

/// <summary>
/// Cuts a part's model finer, so that a flat panel of two triangles can bend. The shape stays exactly the model's: new
/// corners lie on its own facets. Whether an edge is cut, and where, hangs on its two ends alone, so facets that share
/// an edge cut it alike and no gap opens between them once they are bent.
/// </summary>
internal sealed class PartMeshRefiner
{
    private readonly Dictionary<ulong, uint> _middles = [];
    private readonly List<uint> _next = [];

    /// <summary>
    /// Cuts every edge longer than <paramref name="edge"/> metres. A model that would take more than
    /// <paramref name="triangles"/> is cut less fine, never in part.
    /// </summary>
    internal void Refine(MeshData mesh, float edge, int triangles)
    {
        var vertices = mesh.Vertices.Count;
        uint[] whole = [.. mesh.Indices];
        while (!Try(mesh, edge * edge, triangles))
        {
            edge *= 1.25f;
            mesh.Vertices.RemoveRange(vertices, mesh.Vertices.Count - vertices);
            mesh.Indices.Clear();
            mesh.Indices.AddRange(whole);
        }
    }

    private bool Try(MeshData mesh, float longest, int triangles)
    {
        while (true)
        {
            var cut = false;
            _middles.Clear();
            _next.Clear();
            for (var i = 0; i < mesh.Indices.Count; i += 3)
            {
                uint a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
                bool ab = Long(mesh, a, b, longest), bc = Long(mesh, b, c, longest), ca = Long(mesh, c, a, longest);
                var count = (ab ? 1 : 0) + (bc ? 1 : 0) + (ca ? 1 : 0);
                cut |= count > 0;
                if (count == 0)
                    Add(a, b, c);
                else if (count == 3)
                {
                    uint p = Middle(mesh, a, b), q = Middle(mesh, b, c), r = Middle(mesh, c, a);
                    Add(a, p, r);
                    Add(p, b, q);
                    Add(r, q, c);
                    Add(p, q, r);
                }
                else
                {
                    // Turned so that the cut edge (one), or the edge left whole (two), is the first.
                    while (count == 1 ? !ab : ab)
                        (a, b, c, ab, bc, ca) = (b, c, a, bc, ca, ab);
                    if (count == 1)
                    {
                        var p = Middle(mesh, a, b);
                        Add(a, p, c);
                        Add(p, b, c);
                    }
                    else
                    {
                        uint q = Middle(mesh, b, c), r = Middle(mesh, c, a);
                        Add(r, q, c);
                        if (Squared(mesh, a, q) <= Squared(mesh, b, r))
                        {
                            Add(a, b, q);
                            Add(a, q, r);
                        }
                        else
                        {
                            Add(a, b, r);
                            Add(b, q, r);
                        }
                    }
                }

                if (_next.Count > triangles * 3 && cut)
                    return false;
            }

            if (!cut)
                return true;
            mesh.Indices.Clear();
            mesh.Indices.AddRange(_next);
        }
    }

    private void Add(uint a, uint b, uint c)
    {
        _next.Add(a);
        _next.Add(b);
        _next.Add(c);
    }

    private static bool Long(MeshData mesh, uint a, uint b, float longest) => Squared(mesh, a, b) > longest;

    private static float Squared(MeshData mesh, uint a, uint b) => Vector3.DistanceSquared(At(mesh.Vertices[(int)a].Position), At(mesh.Vertices[(int)b].Position));

    private static Vector3 At(float3 v) => new(v.X, v.Y, v.Z);

    private uint Middle(MeshData mesh, uint a, uint b)
    {
        var key = (ulong)Math.Min(a, b) << 32 | Math.Max(a, b);
        if (_middles.TryGetValue(key, out var index))
            return index;
        Vector3 p = At(mesh.Vertices[(int)a].Normal), q = At(mesh.Vertices[(int)b].Normal);
        // The length of a normal is the paint (PropulsionModels.Paint): a flat facet's is copied, and between two that
        // turn it is put back after turning.
        var normal = p;
        if (p != q)
        {
            float m = p.Length(), n = q.Length();
            var middle = p / m + q / n;
            if (middle.LengthSquared() > 1e-6f)
                normal = Vector3.Normalize(middle) * (0.5f * (m + n));
        }

        var at = 0.5f * (At(mesh.Vertices[(int)a].Position) + At(mesh.Vertices[(int)b].Position));

        index = (uint)mesh.Vertices.Count;
        mesh.Vertices.Add(new MeshVertex { Position = new float3(at.X, at.Y, at.Z), Normal = new float3(normal.X, normal.Y, normal.Z) });
        _middles.Add(key, index);
        return index;
    }
}
