using System.Numerics;

namespace Prospect.Game.World;

/// <summary>
/// A worker's reusable shield builder for the oriented boxes of a part design. Units are metres, as for
/// <see cref="PartHull"/>'s one-metre carrier. The pivot anchors the grid even when a whole end is lost.
/// Only the client draws and queries the triangles. Collision continues to read the solids.
/// </summary>
public sealed class PartShieldSurface
{
    // Four cells to a tile. Keep samples, including the shared boundary, for the last design on this worker.
    // Bound both storage and sampling work even if every box of a tree lies over the same point.
    private const int Side = 4, Row = Side + 1, Layer = Row * Row;
    private const int TileLimit = 4096, ReferenceLimit = 24576;
    private static readonly float[] Steps = [1f / ShieldSurface.Resolution, 0.5f, 2f / 3];
    private sealed class Tile
    {
        public readonly List<int> Boxes = [];
        public readonly float[] Values = new float[Layer * Row];
    }

    private readonly record struct Point(int X, int Y, int Z)
    {
        public Point Corner(int bits) => new(X + (bits & 1), Y + (bits >> 1 & 1), Z + (bits >> 2 & 1));
        public Vector3 At(float step) => new(X * step, Y * step, Z * step);
    }

    private readonly Dictionary<Point, Tile> _tiles = [];
    private readonly Dictionary<(Point Low, int Direction), int> _edges = [];
    private HullCollider[] _boxes = [];
    private Vector3[] _offsets = [];
    private ulong[] _previous = [];
    private ShellShape _shape;
    private bool _complete;

    /// <summary>Grid spacing used by the last attempt, in metres.</summary>
    public float Step { get; private set; }

    /// <summary>The last attempt's work, including the reason for a refusal.</summary>
    public ShellWork Work => _work;
    private ShellWork _work;

    /// <summary>Bounds in the hull's frame, zero on refusal or an empty result.</summary>
    public (Vector3 Low, Vector3 High) Bounds { get; private set; }

    /// <summary>
    /// As for <see cref="ShieldSurface.Build"/>, returns a vertex count or -1 with zero indices on refusal.
    /// Only use the spans on success. Supply the intact step as the minimum for damage to retain its sampling
    /// grid and reuse unchanged tiles. One bit per owner, including owners with more than one box.
    /// </summary>
    public int Build(ReadOnlySpan<HullCollider> solids, ReadOnlySpan<ulong> alive, ShellShape shape,
        Span<ShellVertex> vertices, Span<ushort> indices, out int indexCount, float minimumStep = 0)
    {
        if (!shape.IsValid) throw new ArgumentOutOfRangeException(nameof(shape));
        indexCount = 0;
        Bounds = default;
        _work = default;
        foreach (ref readonly var box in solids)
            if (box.Shape != BlockShape.Box || (uint)box.Owner / 64 >= alive.Length)
                throw new ArgumentException("Expected boxes and an alive bit for every owner.");

        foreach (var step in Steps)
        {
            if (step < minimumStep) continue;
            _work = default;
            bool reuse = _complete && Step == step && _shape == shape && solids.SequenceEqual(_boxes);
            _complete = false;
            Step = step;
            _shape = shape;
            var square = GeometryAdmission.Margin * (1 - shape.Roundness);
            var radius = GeometryAdmission.Margin * shape.Roundness + shape.Blend;
            // The interpolation of distance to the original boxes exceeds that distance by at most
            // sqrt(3) h/2 (weighted RMS distance to the corners). Include its sublevel too, so even a
            // millimetre tip stays inside on coarse grids. At full detail this lies inside the 0.3 m offset.
            var guard = 0.87f * step + 0.008f;
            var clamp = 1.74f * step;
            if (!reuse)
            {
                _tiles.Clear();
                _work.Overflow = Index(solids, square, Math.Max(radius + shape.Blend, guard) + clamp + 0.001f);
                if (_work.Overflow != null) continue;
                _boxes = solids.ToArray();
                _offsets = new Vector3[solids.Length * Ball.Length];
                for (int i = 0; i < solids.Length; i++)
                    for (int j = 1; j < Ball.Length; j++)
                        _offsets[i * Ball.Length + j] = solids[i].Local(Ball[j] * shape.Blend);
            }

            _edges.Clear();
            var mesh = new Mesh(vertices[..Math.Min(vertices.Length, GeometryAdmission.MaxVertices)],
                indices[..Math.Min(indices.Length, GeometryAdmission.MaxIndices)], _edges, step);
            foreach (var (origin, tile) in _tiles)
            {
                if (!reuse || Changed(tile, alive))
                    Sample(tile, origin, alive, square, radius, guard, clamp);
                if (!mesh.Emit(tile.Values, origin))
                {
                    _work.Overflow = mesh.Error;
                    break;
                }
            }
            if (_work.Overflow != null) continue;
            if (mesh.Count > 0)
            {
                Bounds = mesh.Finish();
                if (mesh.Error != null)
                {
                    _work.Overflow = mesh.Error;
                    continue;
                }
            }
            if (_previous.Length != alive.Length) _previous = new ulong[alive.Length];
            alive.CopyTo(_previous);
            _complete = true;
            indexCount = _work.Indices = mesh.Indices;
            _work.Vertices = mesh.Count;
            return mesh.Count;
        }
        _work.Overflow ??= "grid spacing";
        return -1;
    }

    // Beyond this band a box cannot lower even the clamped distance at any point of the blend ball.
    // Thus neighbouring tiles compute identical shared samples, regardless of their other boxes.
    private string? Index(ReadOnlySpan<HullCollider> solids, float square, float reach)
    {
        int references = 0;
        int TileAt(float x) => Side * (int)MathF.Floor(x / (Side * Step));
        for (int i = 0; i < solids.Length; i++)
        {
            ref readonly var box = ref solids[i];
            var half = BoxCollision.OrientedBounds(box.Half + new Vector3(square), box.Orientation) + new Vector3(reach);
            var lo = box.Center - half;
            var hi = box.Center + half;
            for (int z = TileAt(lo.Z); z <= TileAt(hi.Z); z += Side)
                for (int y = TileAt(lo.Y); y <= TileAt(hi.Y); y += Side)
                    for (int x = TileAt(lo.X); x <= TileAt(hi.X); x += Side)
                    {
                        if (++references > ReferenceLimit) return "box references";
                        var key = new Point(x, y, z);
                        if (!_tiles.TryGetValue(key, out var tile))
                        {
                            if (_tiles.Count == TileLimit) return "tiles";
                            _tiles.Add(key, tile = new Tile());
                        }
                        tile.Boxes.Add(i);
                    }
        }
        return null;
    }

    private bool Changed(Tile tile, ReadOnlySpan<ulong> alive)
    {
        foreach (var i in tile.Boxes)
        {
            int owner = _boxes[i].Owner;
            if (BlockSet.Has(_previous, owner) != BlockSet.Has(alive, owner)) return true;
        }
        return false;
    }

    // ShieldSurface's 53-point cover, in hull space. Max of minimum distances gives a closing independent
    // of box order and overlap, unlike a pairwise smooth minimum. Square growth follows each box's own axes.
    private static readonly Vector3[] Ball = Cover();
    private static Vector3[] Cover()
    {
        var offsets = new Vector3[53];
        int n = 1;
        for (int layer = 1; layer <= 2; layer++)
            for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                    for (int z = -1; z <= 1; z++)
                        if (x != 0 || y != 0 || z != 0)
                            offsets[n++] = Vector3.Normalize(new(x, y, z)) / layer;
        return offsets;
    }

    private void Sample(Tile tile, Point origin, ReadOnlySpan<ulong> alive, float square, float radius, float guard, float clamp)
    {
        _work.Samples += tile.Values.Length;
        // Work in each solid's frame. Minima commute with squaring, so only take roots at the end.
        Span<float> nearest = stackalloc float[Ball.Length];
        int probes = _shape.Blend == 0 ? 1 : Ball.Length;
        var cap = radius + clamp;
        int slot = 0;
        for (int z = 0; z < Row; z++)
            for (int y = 0; y < Row; y++)
                for (int x = 0; x < Row; x++)
                {
                    var p = new Point(origin.X + x, origin.Y + y, origin.Z + z).At(Step);
                    nearest[..probes].Fill(cap * cap);
                    float original = (guard + clamp) * (guard + clamp);
                    foreach (var i in tile.Boxes)
                    {
                        ref readonly var box = ref _boxes[i];
                        if (!BlockSet.Has(alive, box.Owner)) continue;
                        var local = box.Local(p - box.Center);
                        original = Math.Min(original, DistanceSquared(local, box.Half));
                        var grown = box.Half + new Vector3(square);
                        var d = DistanceSquared(local, grown);
                        _work.Distances += 2;
                        if (d > (cap + _shape.Blend) * (cap + _shape.Blend)) continue;
                        nearest[0] = Math.Min(nearest[0], d);
                        for (int j = 1; j < probes; j++)
                            nearest[j] = Math.Min(nearest[j], DistanceSquared(local + _offsets[i * Ball.Length + j], grown));
                        _work.Distances += probes - 1;
                    }

                    float worst = nearest[0];
                    for (int j = 1; j < probes; j++) worst = Math.Max(worst, nearest[j]);
                    float value = Math.Min(MathF.Sqrt(worst) - radius, MathF.Sqrt(original) - guard);
                    // Perturb samples, not crossings: every cut of a tetrahedron stays planar and off its corners.
                    tile.Values[slot++] = MathF.CopySign(Math.Max(0.001f, Math.Abs(value)), value);
                }
    }

    private static float DistanceSquared(Vector3 p, Vector3 half) => Vector3.Max(Vector3.Abs(p) - half, Vector3.Zero).LengthSquared();

    // Six Kuhn tetrahedra about the low-high diagonal. All neighbours split their common face the same way.
    private ref struct Mesh(Span<ShellVertex> output, Span<ushort> triangles,
        Dictionary<(Point Low, int Direction), int> edges, float step)
    {
        private readonly Span<ShellVertex> vertices = output;
        private readonly Span<ushort> indices = triangles;
        public int Count, Indices;
        public string? Error;
        private static ReadOnlySpan<byte> Tets => [0, 1, 3, 7, 0, 3, 2, 7, 0, 2, 6, 7, 0, 6, 4, 7, 0, 4, 5, 7, 0, 5, 1, 7];

        public bool Emit(float[] samples, Point origin)
        {
            Span<float> value = stackalloc float[8];
            Span<int> order = stackalloc int[4];
            for (int z = 0; z < Side; z++)
                for (int y = 0; y < Side; y++)
                    for (int x = 0; x < Side; x++)
                    {
                        int start = x + y * Row + z * Layer;
                        int mask = 0;
                        for (int i = 0; i < 8; i++)
                        {
                            value[i] = samples[start + (i & 1) + (i >> 1 & 1) * Row + (i >> 2) * Layer];
                            if (value[i] < 0) mask |= 1 << i;
                        }
                        if (mask is 0 or 255) continue;
                        var cell = new Point(origin.X + x, origin.Y + y, origin.Z + z);
                        for (int t = 0; t < Tets.Length; t += 4)
                        {
                            int inside = 0, outside = 4;
                            for (int k = 0; k < 4; k++)
                            {
                                int corner = Tets[t + k];
                                order[value[corner] < 0 ? inside++ : --outside] = corner;
                            }
                            if (inside is 0 or 4) continue;
                            // Any edge from an inside corner to an outside corner points through the plane.
                            int a = order[0], b = order[1], c = order[2], d = order[3];
                            var outward = default(Point).Corner(d).At(1) - default(Point).Corner(a).At(1);
                            int ad = Vertex(cell, a, d, value);
                            if (inside == 2)
                            {
                                int ac = Vertex(cell, a, c, value), bc = Vertex(cell, b, c, value), bd = Vertex(cell, b, d, value);
                                if (!Triangle(ad, ac, bc, outward) || !Triangle(ad, bc, bd, outward)) return false;
                            }
                            else
                            {
                                int lone = inside == 1 ? a : d;
                                if (!Triangle(ad, Vertex(cell, lone, b, value), Vertex(cell, lone, c, value), outward)) return false;
                            }
                        }
                    }
            return true;
        }

        private int Vertex(Point cell, int a, int b, scoped ReadOnlySpan<float> value)
        {
            if (b < a) (a, b) = (b, a);
            var low = cell.Corner(a);
            var key = (low, b ^ a);
            if (edges.TryGetValue(key, out int index)) return index;
            if (Count == vertices.Length)
            {
                Error = "vertices";
                return -1;
            }
            float t = value[a] / (value[a] - value[b]);
            edges.Add(key, Count);
            vertices[Count] = new ShellVertex { Position = low.At(step) + default(Point).Corner(b ^ a).At(step * t) };
            return Count++;
        }

        private bool Triangle(int a, int b, int c, Vector3 outward)
        {
            if (Error != null) return false;
            if (Indices + 3 > indices.Length)
            {
                Error = "indices";
                return false;
            }
            var ab = vertices[b].Position - vertices[a].Position;
            var ac = vertices[c].Position - vertices[a].Position;
            var bc = vertices[c].Position - vertices[b].Position;
            var face = Vector3.Cross(ab, ac);
            var dot = Vector3.Dot(face, outward);
            if (dot == 0)
            {
                Error = "degenerate triangle";
                return false;
            }
            var normal = Vector3.Normalize(dot < 0 ? -face : face);
            vertices[a].Normal += normal * Angle(ab, ac);
            vertices[b].Normal += normal * Angle(-ab, bc);
            vertices[c].Normal += normal * Angle(-ac, -bc);
            indices[Indices++] = (ushort)a;
            indices[Indices++] = (ushort)(dot < 0 ? c : b);
            indices[Indices++] = (ushort)(dot < 0 ? b : c);
            return true;
        }

        private static float Angle(Vector3 a, Vector3 b) => MathF.Atan2(Vector3.Cross(a, b).Length(), Vector3.Dot(a, b));

        public (Vector3, Vector3) Finish()
        {
            var low = vertices[0].Position;
            var high = low;
            foreach (ref var vertex in vertices[..Count])
            {
                low = Vector3.Min(low, vertex.Position);
                high = Vector3.Max(high, vertex.Position);
                if (!(vertex.Normal.LengthSquared() > 0))
                {
                    Error = "undefined normal";
                    return default;
                }
                vertex.Normal = Vector3.Normalize(vertex.Normal);
            }
            return (low, high);
        }
    }
}
