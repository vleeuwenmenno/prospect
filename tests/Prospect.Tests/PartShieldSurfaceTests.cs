using System.Numerics;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

public sealed class PartShieldSurfaceTests(ITestOutputHelper output)
{
    private readonly PartShieldSurface _builder = new();
    private readonly ShellVertex[] _vertices = new ShellVertex[GeometryAdmission.MaxVertices];
    private readonly ushort[] _indices = new ushort[GeometryAdmission.MaxIndices];

    private static HullCollider Box(int owner, Vector3 center, Vector3 half, float angle = 0) =>
        new(owner, 0, center, half, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle), BlockShape.Box);

    private static float Distance(Vector3 p, HullCollider box) =>
        Vector3.Max(Vector3.Abs(box.Local(p - box.Center)) - box.Half, Vector3.Zero).Length();

    private readonly record struct Shell(ShellVertex[] Vertices, ushort[] Indices)
    {
        public Vector3 this[int i] => Vertices[Indices[i]].Position;

        public double Volume()
        {
            double sum = 0;
            for (int i = 0; i < Indices.Length; i += 3)
                sum += Vector3.Dot(this[i], Vector3.Cross(this[i + 1], this[i + 2]));
            return sum / 6;
        }

        public double Winding(Vector3 point)
        {
            double sum = 0;
            for (int i = 0; i < Indices.Length; i += 3)
            {
                var a = this[i] - point;
                var b = this[i + 1] - point;
                var c = this[i + 2] - point;
                double x = a.Length(), y = b.Length(), z = c.Length();
                sum += Math.Atan2(Vector3.Dot(a, Vector3.Cross(b, c)),
                    x * y * z + x * Vector3.Dot(b, c) + y * Vector3.Dot(a, c) + z * Vector3.Dot(a, b));
            }
            return sum / (2 * Math.PI);
        }

        // A sampled symmetric Hausdorff distance: vertices and triangle centres against whole triangles.
        public float Gap(Shell other) => Math.Max(Directed(other), other.Directed(this));

        private float Directed(Shell other)
        {
            float worst = 0;
            foreach (var v in Vertices) worst = Math.Max(worst, other.Nearest(v.Position));
            for (int i = 0; i < Indices.Length; i += 3)
                worst = Math.Max(worst, other.Nearest((this[i] + this[i + 1] + this[i + 2]) / 3));
            return worst;
        }

        private float Nearest(Vector3 p)
        {
            float best = float.PositiveInfinity;
            for (int i = 0; i < Indices.Length; i += 3)
            {
                var a = this[i];
                var b = this[i + 1];
                var c = this[i + 2];
                var low = Vector3.Min(a, Vector3.Min(b, c));
                var high = Vector3.Max(a, Vector3.Max(b, c));
                if (Vector3.DistanceSquared(p, Vector3.Clamp(p, low, high)) >= best) continue;
                var n = Vector3.Cross(b - a, c - a);
                if (Vector3.Dot(n, Vector3.Cross(b - a, p - a)) >= 0 &&
                    Vector3.Dot(n, Vector3.Cross(c - b, p - b)) >= 0 &&
                    Vector3.Dot(n, Vector3.Cross(a - c, p - c)) >= 0)
                {
                    var h = Vector3.Dot(p - a, n);
                    best = Math.Min(best, h * h / n.LengthSquared());
                }
                else best = Math.Min(best, Math.Min(Edge(p, a, b), Math.Min(Edge(p, b, c), Edge(p, c, a))));
            }
            return MathF.Sqrt(best);
        }

        private static float Edge(Vector3 p, Vector3 a, Vector3 b) =>
            Vector3.DistanceSquared(p, a + (b - a) * Math.Clamp(Vector3.Dot(p - a, b - a) / (b - a).LengthSquared(), 0, 1));
    }

    private Shell Build(HullCollider[] boxes, ulong[] alive, ShellShape? shape = null, float step = 0)
    {
        int n = _builder.Build(boxes, alive, shape ?? ShellShape.Default, _vertices, _indices, out int m, step);
        Assert.True(n > 0 && m > 0, _builder.Work.Overflow);
        var shell = new Shell(_vertices[..n], _indices[..m]);
        var edges = new HashSet<(int, int)>();
        var live = boxes.Where(box => BlockSet.Has(alive, box.Owner)).ToArray();
        foreach (var box in live) Assert.Equal(1, shell.Winding(box.Center), 3);
        Assert.Equal(n, shell.Vertices.Select(v => v.Position).Distinct().Count());
        foreach (var v in shell.Vertices)
        {
            Assert.Equal(1, v.Normal.Length(), 4);
            Assert.Equal(v.Position, Vector3.Clamp(v.Position, _builder.Bounds.Low, _builder.Bounds.High));
        }
        for (int i = 0; i < m; i += 3)
        {
            Vector3 normal = default;
            for (int j = 0; j < 3; j++)
            {
                int a = _indices[i + j], b = _indices[i + (j + 1) % 3];
                Assert.True(edges.Add((a, b)));
                normal += _vertices[a].Normal;
            }
            var face = Vector3.Cross(shell[i + 1] - shell[i], shell[i + 2] - shell[i]);
            Assert.True(Vector3.Dot(face, normal) > 0, $"triangle at {shell[i]}");
            Clear(shell[i], shell[i + 1], shell[i + 2], live);
        }
        foreach (var (a, b) in edges) Assert.Contains((b, a), edges);
        return shell;
    }

    // Distance to the union is 1-Lipschitz. Certify the entire triangle from its centre, subdividing if needed.
    private static void Clear(Vector3 a, Vector3 b, Vector3 c, HullCollider[] live)
    {
        var p = (a + b + c) / 3;
        float reach = Math.Max((a - p).Length(), Math.Max((b - p).Length(), (c - p).Length()));
        float d = float.PositiveInfinity;
        foreach (var box in live) d = Math.Min(d, Distance(p, box));
        Assert.InRange(d, 0.005f, 1.2f);
        if (d - reach >= 0.005f && d + reach <= 1.2f) return;
        Assert.True(reach > 0.00001f);
        var ab = (a + b) / 2;
        var ac = (a + c) / 2;
        var bc = (b + c) / 2;
        Clear(a, ab, ac, live);
        Clear(b, bc, ab, live);
        Clear(c, ac, bc, live);
        Clear(ab, ac, bc, live);
    }

    [Theory]
    [InlineData("skiff")]
    [InlineData("prospector")]
    [InlineData("modules")]
    public void Example(string name)
    {
        var tree = PartShieldCostProbe.Example(name);
        var boxes = HullCollider.Expand(tree);
        Build(boxes, [ulong.MaxValue]);
        Build(boxes, [0x6db6db6d]);
    }

    [Fact]
    public void TinyPartTrussAndSeparatedBubbles()
    {
        Build([Box(0, new(0.16f), new(0.001f), 1.5f)], [1]);
        Build([Box(0, default, new(40, 0.04f, 0.05f), 0.37f)], [1]);
        HullCollider[] pair = [Box(0, new(-90, 0, 0), new(0.2f)), Box(1, new(90, 0, 0), new(0.2f), 1)];
        Assert.Equal(0, Build(pair, [3]).Winding(default), 4);
        pair[0] = Box(0, new(-1, 0, 0), new(0.5f, 2, 2));
        pair[1] = Box(1, new(1, 0, 0), new(0.5f, 2, 2));
        Assert.Equal(1, Build(pair, [3]).Winding(default), 4);
        Assert.Equal(0, Build(pair, [3], new(0.1f, 0)).Winding(default), 4);
    }

    [Fact]
    public void DamageIsLocalAndInvalidatesEveryBoxOfAnOwner()
    {
        HullCollider[] boxes = [Box(0, default, new(5, 1, 1)), Box(1, new(6, 0, 0), new(1), 0.5f),
            Box(1, new(7, 0, 0), new(1), 0.8f) with { Box = 1 }];
        var full = Build(boxes, [3]);
        int samples = _builder.Work.Samples;
        var damaged = Build(boxes, [1]);
        Assert.InRange(_builder.Work.Samples, 1, samples - 1);
        Assert.Equal(0, damaged.Winding(boxes[1].Center), 4);
        Assert.True(_builder.Bounds.High.X < 5.4f);
        // At default spacing the furthest probe reaches 1.48 m, plus two cell diagonals for the normal.
        ShellVertex[] Far(Shell s) => s.Vertices.Where(v => boxes.Skip(1).All(b => Distance(v.Position, b) > 2.7f)).ToArray();
        Assert.NotEmpty(Far(full));
        Assert.Equal(Far(full), Far(damaged));
        Assert.Equal(full.Vertices, Build(boxes, [3]).Vertices);
        Assert.Equal(0, _builder.Build(boxes, [0], ShellShape.Default, _vertices, _indices, out int empty));
        Assert.Equal(0, empty);
    }

    [Fact]
    public void CompareBlockAndRotatedCopies()
    {
        var blocks = TestDesigns.Content.Blocks;
        var design = TestDesigns.Of(new(default, new(1, 1, 1), blocks.Get("core")),
            new(new(0, 0, 1), new(1, 1, 2), blocks.Get("hull")), new(new(-1, 0, 3), new(3, 1, 1), blocks.Get("hull")));
        GeometryAdmission.Validate(design);
        var block = new Shell(design.IntactShell.ToArray(), design.IntactIndices.ToArray());
        var boxes = design.Colliders.ToArray();
        var part = Build(boxes, [7]);
        float gap = part.Gap(block);
        output.WriteLine($"block {block.Vertices.Length} v {block.Volume():F4} m3, part {part.Vertices.Length} v {part.Volume():F4} m3, gap {gap:F4} m");
        Assert.InRange(gap, 0, 0.16f);
        Assert.InRange(part.Volume() / block.Volume(), 0.95, 1.05);
        var q = Quaternion.CreateFromYawPitchRoll(0.7f, 0.33f, 1.1f);
        var turned = Build(boxes.Select(b => b with { Center = Vector3.Transform(b.Center, q), Orientation = q }).ToArray(), [7]);
        foreach (ref var v in part.Vertices.AsSpan()) v.Position = Vector3.Transform(v.Position, q);
        float rotation = part.Gap(turned);
        output.WriteLine($"rotation gap {rotation:F4} m");
        Assert.InRange(rotation, 0, 0.2f);
    }

    [Fact]
    public void ALongWideTreeCanExceedTheMeshLimitEvenAtTheLastLevel()
    {
        var parts = new List<PartInstance> { new("cockpit", "M") };
        int parent = 0;
        for (int i = 0; i < 24; i++)
        {
            int id = parts.Count;
            parts.Add(new("fuselage", "M", 4, parent, new("tail", "nose", new(Z: 90))));
            parts.Add(new("ftl", "M", 0, id, new("portFore", "base")));
            parts.Add(new("ftl", "M", 0, id, new("starboardFore", "base")));
            parts.Add(new("ftl", "M", 0, id, new("portAft", "base")));
            parts.Add(new("ftl", "M", 0, id, new("starboardAft", "base")));
            parent = id;
        }
        Assert.True(PartRules.TryCreate(TestDesigns.Content.Parts, parts.ToArray(), out var tree, out var error), error);
        Assert.Equal(-1, _builder.Build(HullCollider.Expand(tree!), [ulong.MaxValue, (1UL << 57) - 1], ShellShape.Default,
            _vertices, _indices, out int m));
        Assert.Equal(0, m);
        Assert.Equal("vertices", _builder.Work.Overflow);
    }

    [Fact]
    public void BudgetsAndWarmReads()
    {
        HullCollider[] boxes = [Box(0, default, new(1), 0.3f)];
        ulong[] alive = [1];
        var shape = ShellShape.Default;
        Assert.Equal(-1, _builder.Build(boxes, alive, shape, _vertices, _indices.AsSpan(0, 6), out var m));
        Assert.Equal(0, m);
        Assert.Equal("indices", _builder.Work.Overflow);
        Assert.Equal(-1, _builder.Build(boxes, alive, shape, _vertices.AsSpan(0, 2), _indices, out m));
        Assert.Equal(0, m);
        Assert.Equal("vertices", _builder.Work.Overflow);
        var coarse = Build(boxes, alive, step: 0.5f);
        int n = _builder.Build(boxes, alive, shape, _vertices.AsSpan(0, coarse.Vertices.Length), _indices, out m);
        Assert.Equal(0.5f, _builder.Step);
        Assert.Equal(coarse.Vertices.Length, n);
        _builder.Build(boxes, alive, shape, _vertices, _indices, out m, _builder.Step);
        var probe = new AllocationProbe();
        while (probe.Measuring())
            n = _builder.Build(boxes, alive, shape, _vertices, _indices, out m, _builder.Step);
        Assert.Equal(0, probe.Bytes);
        Assert.Equal(0, _builder.Work.Samples);
        Assert.Equal(coarse.Vertices.Length, n);
    }
}
