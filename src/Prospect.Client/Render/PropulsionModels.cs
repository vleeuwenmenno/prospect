using System.Numerics;
using System.Text.Json;
using Brutal.Numerics;
using Prospect.Engine.IO;
using Prospect.Game.World;

namespace Prospect.Client.Render;

/// <summary>How one kind of plume looks and moves, from <c>content/visuals/propulsion.json</c>; lengths are in exit radii.</summary>
internal sealed class PlumeLook
{
    /// <summary>
    /// <c>flame</c>: hot exhaust, light of its own; <c>puff</c>: cold gas, lit only by the star; <c>ion</c>: a faint,
    /// steady glow of its own with a thin straight beam, never sparks, shock nodes or flicker.
    /// </summary>
    public string Kind { get; init; } = "";

    /// <summary>Colours of the core, the edge and ignition sparks.</summary>
    public float[] Core { get; init; } = [];
    public float[] Edge { get; init; } = [];
    public float[] Spark { get; init; } = [];

    /// <summary>The most scene light the plume reaches, however long the view runs through it: a flame never burns out to flat white.</summary>
    public float Brightness { get; init; }

    public RockExhaustLook Rock { get; init; } = new();

    public float ShieldStrength { get; init; }
    public float ShieldSpread { get; init; }
    public float[] ShieldColor { get; init; } = [];

    /// <summary>Length at full throttle in exit radii, and the share of it shown at the smallest throttle.</summary>
    public float Length { get; init; }
    public float MinLength { get; init; }

    /// <summary>How much wider than the exit the plume is at its end, in exit radii.</summary>
    public float Spread { get; init; }

    /// <summary>A flame's opening: the exit radii in which it reaches most of its spread. A vacuum plume opens at once.</summary>
    public float Opening { get; init; }

    /// <summary>How far the bright core reaches past the exit, in exit radii.</summary>
    public float CoreLength { get; init; }

    /// <summary>How much the brightness flickers, and how strongly the plume's body is broken up, both 0 to 1.</summary>
    public float Flicker { get; init; }
    public float Turbulence { get; init; }

    /// <summary>How fast the gas streams out along the plume, in exit radii a second.</summary>
    public float FlowSpeed { get; init; }

    /// <summary>How bright the first shock node is (0: none) and how far past the exit, in exit radii.</summary>
    public float Diamonds { get; init; }
    public float DiamondSpacing { get; init; }

    /// <summary>Seconds of ignition sparks, then seconds the plume takes to grow to its length.</summary>
    public float SparkSeconds { get; init; }
    public float GrowSeconds { get; init; }

    /// <summary>How many sparks an ignition throws, and how fast they fly in exit radii a second.</summary>
    public int Sparks { get; init; }
    public float SparkSpeed { get; init; }

    /// <summary>A puff's extra density the moment its valve opens, and the seconds it takes to settle to a steady jet.</summary>
    public float Burst { get; init; }
    public float BurstSeconds { get; init; }

    /// <summary>Seconds the last gas takes to clear once the part stops firing: it flies off down the plume.</summary>
    public float FadeSeconds { get; init; }

    /// <summary>True for a cold gas puff.</summary>
    public bool IsPuff => Kind == "puff";

    /// <summary>True for an ion part's glow and beam.</summary>
    public bool IsIon => Kind == "ion";

    /// <summary>What the plume shader is told the kind is: 0 a flame, 1 a puff, 2 an ion glow.</summary>
    public float ShaderKind => IsPuff ? 1f : IsIon ? 2f : 0f;

    internal void Check(string path, string id)
    {
        Rock.Check(Kind);
        static bool Colour(float[] c) => c.Length == 3 && c[0] is >= 0 and <= 4 && c[1] is >= 0 and <= 4 && c[2] is >= 0 and <= 4;
        if (!(ShieldSpread is >= 1 and <= 4) || !Colour(ShieldColor) || !(ShieldStrength is >= 0 and <= 4)
            || Kind is not ("flame" or "puff" or "ion") || !Colour(Core) || !Colour(Edge) || !Colour(Spark)
            || !(Brightness is > 0 and <= 40) || !(Length is > 0 and <= 80) || !(MinLength is > 0 and <= 1) || !(Spread is >= 0 and <= 30)
            || !(Opening is > 0 and <= 20) || !(CoreLength is > 0 and <= 10) || !(FlowSpeed is >= 0 and <= 200)
            || !(Flicker is >= 0 and <= 1) || !(Turbulence is >= 0 and <= 1) || !(Diamonds is >= 0 and <= 4) || !(DiamondSpacing is > 0 and <= 10)
            || !(SparkSeconds is >= 0 and <= 1) || !(GrowSeconds is > 0 and <= 2) || Sparks is < 0 or > PropulsionLook.MaxSparks
            || !(SparkSpeed is >= 0 and <= 200) || (Sparks > 0 && !(SparkSeconds > 0 && SparkSpeed > 0))
            || !(Burst is >= 0 and <= 10) || !(BurstSeconds is > 0 and <= 2) || !(FadeSeconds is >= 0 and <= 2))
            throw new InvalidDataException($"{path}: plume {id} is out of range");
        // An ion glow is steady: no sparks, no shock node, no flicker, no burst.
        if (IsIon && (Sparks != 0 || Diamonds != 0 || Flicker != 0 || Burst != 0))
            throw new InvalidDataException($"{path}: plume {id} is an ion glow and has no sparks, shock nodes, flicker or burst");
    }
}

/// <summary>
/// The plumes, containers, turrets, drones and rock effects of <c>content/visuals/propulsion.json</c>.
/// </summary>
internal sealed class PropulsionLook
{
    /// <summary>The most sparks one ignition throws: the plume shader's loop bound.</summary>
    public const int MaxSparks = 16;

    /// <summary>The most plumes drawn in a frame: the size of the renderer's instance buffers.</summary>
    public const int PlumeCapacity = 256;

    /// <summary>How the tractor beam's turret and its beam are drawn.</summary>
    public TractorLook? Tractor { get; init; }

    /// <summary>How the mining laser's turret and its beam are drawn.</summary>
    public LaserLook? Laser { get; init; }

    /// <summary>How each module scanner's head is drawn, keyed by the part's role.</summary>
    public Dictionary<string, ScannerLook> Scanners { get; init; } = [];
    public Dictionary<string, PlumeLook> Plumes { get; init; } = [];

    /// <summary>How cargo containers and their clamps are drawn.</summary>
    public RackLook? Rack { get; init; }

    /// <summary>How a work drone is drawn; null draws its one part as nothing, as any part without a model.</summary>
    public WorkDroneLook? WorkDrone { get; init; }

    /// <summary>
    /// How the escape drone a pilot is put in is drawn: the work drone's model in its own proportions and paint, with
    /// no tractor array. Null draws its one part as nothing, as any part without a model.
    /// </summary>
    public WorkDroneLook? EscapeDrone { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public CargoCatalog Cargo { get; private set; } = null!;

    /// <summary>How much longer and brighter boost makes a flame; the brightness still stays under the plume's cap times this.</summary>
    public float BoostLength { get; init; }
    public float BoostBrightness { get; init; }

    /// <summary>The most plumes drawn in a frame; past it the largest on screen are kept.</summary>
    public int MaxPlumes { get; init; }

    /// <summary>Plumes smaller on screen than this, in pixels of exit radius, are left out.</summary>
    public float MinPixels { get; init; }

    /// <summary>The plumes in a fixed order, so a nozzle can name its plume by index (<see cref="ThrustNozzle.Plume"/>).</summary>
    public PlumeLook[] PlumeOrder { get; private set; } = [];

    private static PropulsionLook? _shared;

    /// <summary>The look the game loads once; read by mesh workers and the frame alike, never changed.</summary>
    public static PropulsionLook Shared => _shared ??= Load();

    public static PropulsionLook Load() => Load(AppPaths.Content("visuals", "propulsion.json"));

    /// <summary>Reads and checks a look; anything out of range is refused.</summary>
    public static PropulsionLook Load(string path)
    {
        var look = JsonSerializer.Deserialize<PropulsionLook>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException($"{path}: empty");
        foreach (var (id, plume) in look.Plumes)
            plume.Check(path, id);
        look.PlumeOrder = [.. look.Plumes.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Value)];
        foreach (var (id, scanner) in look.Scanners)
            scanner.Check(path, id);
        look.Rack?.Check();
        look.WorkDrone?.Check(path, "work drone", tray: true);
        look.EscapeDrone?.Check(path, "escape drone", tray: false);
        if (look.Tractor is null) throw new InvalidDataException($"{path}: missing tractor appearance");
        look.Tractor.Check();
        look.Laser?.Check(path);
        look.Cargo = CargoCatalog.Parse(File.ReadAllBytes(AppPaths.Content("rules", "cargo.json")));
        look.Rack?.Attach(Galaxy.Load(AppPaths.Content("galaxy", "galaxy.json")).Resources, look.Cargo);
        if (!(look.BoostLength is >= 1 and <= 4) || !(look.BoostBrightness is >= 1 and <= 4)
            || look.MaxPlumes is < 1 or > PlumeCapacity || !(look.MinPixels is >= 0 and <= 64))
            throw new InvalidDataException($"{path}: boost is 1 to 4, maxPlumes 1 to {PlumeCapacity}, minPixels 0 to 64");
        return look;
    }

    /// <summary>The index of a plume in <see cref="PlumeOrder"/>.</summary>
    public int PlumeIndex(string id)
    {
        var at = 0;
        foreach (var key in Plumes.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            if (key == id) return at;
            at++;
        }
        return -1;
    }
}

/// <summary>
/// One nozzle of a design: where its exit is in the hull's frame and what it fires. Built with the mesh. A jet that
/// runs on power alone is a nozzle whose fuel is <see cref="FuelKind.None"/>.
/// </summary>
internal readonly record struct ThrustNozzle(
    int Block,
    FuelKind Fuel,
    BlockFacing Facing,
    Vector3 Exit,
    float ExitRadius,
    float Depth,
    int Plume,
    int Index
);

/// <summary>
/// Where a design's tank vents once it is cracked (<see cref="Prospect.Game.Client.HullView.Leaking"/>): on the skin of
/// the tank's box, in the hull's frame, and the way the gas goes. Built with the mesh.
/// </summary>
internal readonly record struct TankVent(int Part, Vector3 Exit, Vector3 Out, float Radius, int Plume);

/// <summary>
/// The box a model fills (a container, a turret's base): its centre and half extents in its own frame, the way it
/// faces and the size of one unit.
/// </summary>
internal readonly record struct PartBox(Vector3 Center, Vector3 Half, BlockFacing Facing, float CellSize);

/// <summary>
/// Builds the low-poly models of ship parts, containers, ore chunks and drones. Every facet is flat shaded: it has
/// vertices of its own. Runs on workers, never in a frame.
/// </summary>
internal static partial class PropulsionModels
{
    /// <summary>
    /// The length a normal is given to carry a shade to the mesh shader: 1 is ordinary plating, 2 plus a shade below
    /// 1 is bare metal at that brightness. Every other mesh has unit normals.
    /// </summary>
    public static float Tag(float shade) => shade <= 0 ? 1f : 2f + shade;

    private static void Rectangle(Span<Vector2> points, float hu, float hv)
    {
        points[0] = new(hu, hv);
        points[1] = new(-hu, hv);
        points[2] = new(-hu, -hv);
        points[3] = new(hu, -hv);
    }

    // An octagon: a rectangle with its corners cut by c, counter-clockwise from the right side's top.
    private static void Octagon(Span<Vector2> points, float hu, float hv, float c)
    {
        points[0] = new(hu, hv - c);
        points[1] = new(hu - c, hv);
        points[2] = new(-hu + c, hv);
        points[3] = new(-hu, hv - c);
        points[4] = new(-hu, -hv + c);
        points[5] = new(-hu + c, -hv);
        points[6] = new(hu - c, -hv);
        points[7] = new(hu, -hv + c);
    }

    private static void Polygon(Span<Vector2> points, Vector2 centre, float radius, float turn)
    {
        for (var s = 0; s < points.Length; s++)
        {
            var angle = turn + s * (MathF.Tau / points.Length);
            points[s] = centre + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;
        }
    }

    private static Vector3 Unit(int axis)
    {
        var vector = Vector3.Zero;
        vector[axis] = 1f;
        return vector;
    }

    /// <summary>A part's own frame: x and y across its nozzle face, z from its back face (0) out along its facing.</summary>
    private readonly struct Frame(Vector3 center, Vector3 n, Vector3 u, Vector3 v, float halfDepth)
    {
        public readonly Vector3 N = n, U = u, V = v;
        public Vector3 At(float x, float y, float z) => center + U * x + V * y + N * (z - halfDepth);
        public Vector3 Dir(float x, float y, float z) => U * x + V * y + N * z;
    }

    // Flat-shaded triangles in a part's frame: every facet has vertices of its own and the facet's normal.
    private struct Geometry(List<MeshVertex> vertices, List<uint> indices, Frame frame)
    {
        public readonly Frame F = frame;

        // The side walls between two outlines of the same count, at za and zb: outward (side 1) or toward the
        // centre line (side -1).
        public readonly void Loft(ReadOnlySpan<Vector2> a, float za, ReadOnlySpan<Vector2> b, float zb, Vector2 centre, float tag, float side)
        {
            var n = a.Length;
            for (var k = 0; k < n; k++)
            {
                var k1 = (k + 1) % n;
                var p0 = new Vector3(a[k], za);
                var p1 = new Vector3(a[k1], za);
                var p2 = new Vector3(b[k1], zb);
                var p3 = new Vector3(b[k], zb);
                var normal = Vector3.Cross(p1 - p0, p3 - p0);
                if (normal.LengthSquared() < 1e-14f)
                    normal = Vector3.Cross(p2 - p3, p2 - p1);
                if (normal.LengthSquared() < 1e-14f)
                    continue;
                var middle = 0.25f * (p0 + p1 + p2 + p3);
                var radial = new Vector2(middle.X - centre.X, middle.Y - centre.Y);
                if ((normal.X * radial.X + normal.Y * radial.Y) * side < 0)
                    normal = -normal;
                Quad(p0, p1, p2, p3, normal, tag);
            }
        }

        // The same walls with a tag of its own for every face: face k runs from point k to point k + 1.
        public readonly void Loft(ReadOnlySpan<Vector2> a, float za, ReadOnlySpan<Vector2> b, float zb, Vector2 centre, ReadOnlySpan<float> tags, float side)
        {
            var n = a.Length;
            for (var k = 0; k < n; k++)
            {
                var k1 = (k + 1) % n;
                var p0 = new Vector3(a[k], za);
                var p1 = new Vector3(a[k1], za);
                var p2 = new Vector3(b[k1], zb);
                var p3 = new Vector3(b[k], zb);
                var normal = Vector3.Cross(p1 - p0, p3 - p0);
                if (normal.LengthSquared() < 1e-14f)
                    normal = Vector3.Cross(p2 - p3, p2 - p1);
                if (normal.LengthSquared() < 1e-14f)
                    continue;
                var middle = 0.25f * (p0 + p1 + p2 + p3);
                var radial = new Vector2(middle.X - centre.X, middle.Y - centre.Y);
                if ((normal.X * radial.X + normal.Y * radial.Y) * side < 0)
                    normal = -normal;
                Quad(p0, p1, p2, p3, normal, tags[k]);
            }
        }

        // A flat panel lying on the quad p0 p1 p2 p3 (p0 to p1 its lower edge, p3 to p2 its upper one), covering the
        // shares u0..u1 along and v0..v1 up it, lifted off it by lift on the side away from the point inside.
        public readonly void Panel(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float u0, float u1, float v0, float v1, Vector3 inside, float lift, float tag)
        {
            var normal = Vector3.Cross(p1 - p0, p3 - p0);
            if (normal.LengthSquared() < 1e-14f)
                return;
            normal = Vector3.Normalize(normal);
            if (Vector3.Dot(normal, 0.25f * (p0 + p1 + p2 + p3) - inside) < 0)
                normal = -normal;
            var up = normal * lift;
            Vector3 At(float u, float v) => Vector3.Lerp(Vector3.Lerp(p0, p1, u), Vector3.Lerp(p3, p2, u), v) + up;
            Quad(At(u0, v0), At(u1, v0), At(u1, v1), At(u0, v1), normal, tag);
        }

        // A flat outline across the axis at z, as a fan from its centre, facing +z (side 1) or -z.
        public readonly void Cap(ReadOnlySpan<Vector2> outline, Vector2 centre, float z, float side, float tag)
        {
            var normal = F.Dir(0, 0, side);
            var first = (uint)vertices.Count;
            Put(F.At(centre.X, centre.Y, z), normal, tag);
            foreach (var p in outline)
                Put(F.At(p.X, p.Y, z), normal, tag);
            var n = (uint)outline.Length;
            for (uint k = 0; k < n; k++)
                Triangle(first, first + 1 + k, first + 1 + (k + 1) % n, normal);
        }

        // The flat ring between two outlines of the same count at z, facing +z (side 1) or -z.
        public readonly void Annulus(ReadOnlySpan<Vector2> outer, ReadOnlySpan<Vector2> inner, Vector2 centre, float z, float side, float tag)
        {
            var n = outer.Length;
            for (var k = 0; k < n; k++)
            {
                var k1 = (k + 1) % n;
                Quad(new Vector3(outer[k], z), new Vector3(outer[k1], z), new Vector3(inner[k1], z), new Vector3(inner[k], z), new Vector3(0, 0, side), tag);
            }
        }

        // One flat four-sided facet in the part's frame, facing along `normal` (part frame, any length).
        public readonly void Quad(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3 normal, float tag)
        {
            var n = F.Dir(normal.X, normal.Y, normal.Z);
            var first = (uint)vertices.Count;
            Put(F.At(p0.X, p0.Y, p0.Z), n, tag);
            Put(F.At(p1.X, p1.Y, p1.Z), n, tag);
            Put(F.At(p2.X, p2.Y, p2.Z), n, tag);
            Put(F.At(p3.X, p3.Y, p3.Z), n, tag);
            Triangle(first, first + 1, first + 2, n);
            Triangle(first, first + 2, first + 3, n);
        }

        private readonly void Put(Vector3 position, Vector3 normal, float tag)
        {
            var n = Vector3.Normalize(normal) * tag;
            vertices.Add(new MeshVertex { Position = new float3(position.X, position.Y, position.Z), Normal = new float3(n.X, n.Y, n.Z) });
        }

        // Winds every triangle counter-clockwise seen from the side its normal points to, whichever way the part's
        // frame turns: a facing against its axis mirrors the frame, which would otherwise turn half the faces inside out.
        private readonly void Triangle(uint a, uint b, uint c, Vector3 normal)
        {
            var pa = vertices[(int)a].Position;
            var pb = vertices[(int)b].Position;
            var pc = vertices[(int)c].Position;
            var cross = Vector3.Cross(new Vector3(pb.X - pa.X, pb.Y - pa.Y, pb.Z - pa.Z), new Vector3(pc.X - pa.X, pc.Y - pa.Y, pc.Z - pa.Z));
            if (cross.LengthSquared() < 1e-14f)
                return;
            if (Vector3.Dot(cross, normal) < 0)
                (b, c) = (c, b);
            indices.Add(a);
            indices.Add(b);
            indices.Add(c);
        }
    }
}
