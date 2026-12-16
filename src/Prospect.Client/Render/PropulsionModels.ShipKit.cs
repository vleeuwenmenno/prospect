using System.Numerics;
using Prospect.Game.World;

namespace Prospect.Client.Render;

// The shared pieces of the industrial ship parts (ShipPartLook): the family's chamfered-square outline, joint flanges,
// panelled bodies, raised plates, hazard stripes, bars, pipes and the pads that carry surface-mounted parts. Everything
// is built in the part's own space, in metres: +Z runs from its nose face toward its tail, +Y is up.
internal static partial class PropulsionModels
{
    /// <summary>The paints, shades and lights of one look, as normal lengths, and the measures of one size class.</summary>
    private sealed class ShipKit
    {
        public readonly List<MeshVertex> V;
        public readonly List<uint> I;
        public readonly ShipPartLook L;

        /// <summary>Half the width of the size class, in metres.</summary>
        public readonly float H;

        public readonly float Hull, Alt, Dark, Frame, FrameDark, Accent, Stripe, Glass, Tank, TankBand, Port, Starboard, Lamp, LampDim, Window, Throat, ThroatHot;

        public ShipKit(List<MeshVertex> vertices, List<uint> indices, ShipPartLook look, float half)
        {
            V = vertices;
            I = indices;
            L = look;
            H = half;
            Hull = Paint(look.Hull);
            Alt = Paint(look.HullAlt);
            Dark = Paint(look.Dark);
            Frame = Tag(look.Frame);
            FrameDark = Tag(0.45f * look.Frame);
            Accent = Paint(look.Accent);
            Stripe = Paint(look.Stripe);
            Glass = Tag(MathF.Max(look.Glass, 0.001f));
            Tank = Paint(look.Tank);
            TankBand = Paint(look.TankBand);
            Port = Glow(look.NavPort, 1f);
            Starboard = Glow(look.NavStarboard, 1f);
            Lamp = Glow(look.Lamp, 1f);
            LampDim = Glow(look.Lamp, 0.45f);
            Window = Glow(look.Window, 0.55f);
            Throat = Glow(look.Throat, 0.75f);
            ThroatHot = Glow(look.Throat, 1f);
        }

        /// <summary>The same look for another size class (an adapter's other end).</summary>
        public ShipKit Sized(float half) => new(V, I, L, half);

        /// <summary>How far the corners of an outline of half width <paramref name="half"/> are cut.</summary>
        public float Cut(float half) => half * L.Chamfer;

        /// <summary>The body's half width: the class's outline less the inset.</summary>
        public float Body => H * (1f - L.Inset);

        public float Lift => H * L.PanelLift;

        public Geometry Space => new(V, I, new Frame(Vector3.Zero, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, 0f));

        /// <summary>The family's outline: a square of half width <paramref name="half"/> with its corners cut, about the axis.</summary>
        public void Outline(Span<Vector2> points, float half) => Octagon(points, half, half, Cut(half));

        /// <summary>An outline of its own width, spanning <paramref name="low"/> to <paramref name="high"/> up.</summary>
        public void Outline(Span<Vector2> points, float hu, float low, float high, float cut)
        {
            Octagon(points, hu, 0.5f * (high - low), cut);
            var mid = 0.5f * (high + low);
            for (var k = 0; k < points.Length; k++)
                points[k].Y += mid;
        }

        /// <summary>One flat four-sided facet facing away from <paramref name="outward"/>'s side.</summary>
        public void Face(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 outward, float tag)
        {
            var n = Vector3.Cross(b - a, d - a);
            if (n.LengthSquared() < 1e-14f)
                n = Vector3.Cross(c - b, a - b);
            if (n.LengthSquared() < 1e-14f)
                return;
            if (Vector3.Dot(n, outward) < 0)
                n = -n;
            Space.Quad(a, b, c, d, n, tag);
        }

        /// <summary>
        /// A raised plate on the quad a b c d (a loop), standing <paramref name="lift"/> off it along
        /// <paramref name="normal"/>, its top bevelled in by <paramref name="bevel"/>. No bottom: it stands on a surface.
        /// </summary>
        public void Plate(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal, float lift, float bevel, float tag, float sideTag = 0f)
        {
            Span<Vector3> p = [a, b, c, d];
            Span<Vector3> t = stackalloc Vector3[4];
            var centre = 0.25f * (a + b + c + d);
            for (var k = 0; k < 4; k++)
            {
                var next = p[(k + 1) % 4] - p[k];
                var prev = p[(k + 3) % 4] - p[k];
                var inward = bevel * (Vector3.Normalize(next) + Vector3.Normalize(prev));
                t[k] = p[k] + inward + normal * lift;
            }
            Face(t[0], t[1], t[2], t[3], normal, tag);
            var side = sideTag == 0f ? tag : sideTag;
            for (var k = 0; k < 4; k++)
            {
                var k1 = (k + 1) % 4;
                Face(p[k], p[k1], t[k1], t[k], 0.5f * (p[k] + p[k1]) - centre + normal * (0.2f * lift), side);
            }
        }

        /// <summary>
        /// Hazard stripes on the quad a b c d (a to b along the band, d to c its far edge), lifted off it: slanted bands of
        /// the accent and the stripe paint, the band's ends slanted with them.
        /// </summary>
        public void Stripes(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal, float lift, int count)
        {
            count = Math.Clamp(count, 1, MaxHazardStripes);
            var slant = MathF.Min(0.35f, 0.8f / count);
            var width = (1f - slant) / count;
            var up = normal * lift;
            Vector3 At(float u, float v) => Vector3.Lerp(Vector3.Lerp(a, b, u), Vector3.Lerp(d, c, u), v) + up;
            for (var k = 0; k < count; k++)
            {
                var u0 = k * width;
                var u1 = u0 + width;
                Face(At(u0, 0f), At(u1, 0f), At(u1 + slant, 1f), At(u0 + slant, 1f), normal, (k & 1) == 0 ? Accent : Stripe);
            }
        }

        /// <summary>A straight prism of <paramref name="section"/> from one point to another, its section's y toward <paramref name="up"/>.</summary>
        public void Prism(Vector3 from, Vector3 to, Vector3 up, ReadOnlySpan<Vector2> a, ReadOnlySpan<Vector2> b, float tag, bool capFrom, bool capTo)
        {
            var along = to - from;
            var length = along.Length();
            if (length < 1e-5f)
                return;
            var n = along / length;
            var u = Vector3.Cross(up, n);
            if (u.LengthSquared() < 1e-8f)
                u = Vector3.Cross(MathF.Abs(n.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY, n);
            u = Vector3.Normalize(u);
            var v = Vector3.Cross(n, u);
            var g = new Geometry(V, I, new Frame(0.5f * (from + to), n, u, v, 0.5f * length));
            g.Loft(a, 0f, b, length, Vector2.Zero, tag, 1f);
            if (capFrom)
                g.Cap(a, Vector2.Zero, 0f, -1f, tag);
            if (capTo)
                g.Cap(b, Vector2.Zero, length, 1f, tag);
        }

        /// <summary>A square bar of half widths <paramref name="hw"/> and <paramref name="hh"/>, both ends capped.</summary>
        public void Bar(Vector3 from, Vector3 to, Vector3 up, float hw, float hh, float tag, bool caps = true)
        {
            Span<Vector2> rect = stackalloc Vector2[4];
            Rectangle(rect, hw, hh);
            Prism(from, to, up, rect, rect, tag, caps, caps);
        }

        /// <summary>A round pipe of <paramref name="sides"/> facets, its ends open unless asked.</summary>
        public void Pipe(Vector3 from, Vector3 to, float radius, float tag, int sides = 6, bool caps = false)
        {
            Span<Vector2> ring = stackalloc Vector2[sides];
            Polygon(ring, Vector2.Zero, radius, MathF.PI / sides);
            Prism(from, to, Vector3.UnitY, ring, ring, tag, caps, caps);
        }

        /// <summary>A small light standing out of a surface: a square of half side <paramref name="half"/>.</summary>
        public void Light(Vector3 at, Vector3 normal, float half, float tag) =>
            Bar(at - normal * half, at + normal * (0.6f * half), MathF.Abs(normal.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitZ, half, half, tag);

        /// <summary>A hexagonal bolt head standing on a surface.</summary>
        public void Bolt(Vector3 at, Vector3 normal, float radius, float tag)
        {
            Span<Vector2> head = stackalloc Vector2[6];
            Polygon(head, Vector2.Zero, radius, 0f);
            Prism(at - normal * (0.3f * radius), at + normal * (0.7f * radius), MathF.Abs(normal.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitZ, head, head, tag, false, true);
        }

        /// <summary>
        /// The flange at a joining face: the class's whole outline from <paramref name="z0"/> to <paramref name="z1"/>,
        /// its face at <paramref name="face"/> (one of the two), which another part of the class meets flush. Behind it
        /// either a ring down to the body with bolt heads round it, or a whole plate closing an open frame.
        /// </summary>
        public void Flange(float z0, float z1, float face, bool plate)
        {
            Span<Vector2> outer = stackalloc Vector2[8];
            Span<Vector2> inner = stackalloc Vector2[8];
            Outline(outer, H);
            Outline(inner, Body);
            var g = Space;
            var side = face == z0 ? -1f : 1f;
            var back = face == z0 ? z1 : z0;
            g.Loft(outer, z0, outer, z1, Vector2.Zero, Frame, 1f);
            JointFace(face, side, MathF.Abs(z1 - z0));
            if (plate)
                g.Cap(outer, Vector2.Zero, back, -side, FrameDark);
            else
                g.Annulus(outer, inner, Vector2.Zero, back, -side, Frame);
            if (L.BoltsPerFace == 0)
                return;
            var normal = new Vector3(0f, 0f, -side);
            var radius = 0.32f * (H - Body);
            for (var k = 0; k < 8; k++)
            {
                for (var b = 0; b < L.BoltsPerFace; b++)
                {
                    var w = (b + 0.5f) / L.BoltsPerFace;
                    var o = Vector2.Lerp(outer[k], outer[(k + 1) % 8], w);
                    var i = Vector2.Lerp(inner[k], inner[(k + 1) % 8], w);
                    var at = 0.5f * (o + i);
                    // A plate's bolts stand on its back face across the whole outline's rim.
                    Bolt(new Vector3(at, back), normal, radius, FrameDark);
                }
            }
        }

        /// <summary>
        /// The joining face itself: a rim of the class's outline in the joint's plane, which a part of the same class meets
        /// rim to rim, round a recess no deeper than <paramref name="depth"/> share of the flange: a dark floor with a
        /// docking collar and four guide pins, all below the plane, so a face left free reads as a port and a joined one
        /// shows nothing between the two parts.
        /// </summary>
        public void JointFace(float face, float side, float thickness)
        {
            Span<Vector2> outer = stackalloc Vector2[8];
            Span<Vector2> rim = stackalloc Vector2[8];
            Span<Vector2> collar = stackalloc Vector2[8];
            Span<Vector2> bore = stackalloc Vector2[8];
            Outline(outer, H);
            Outline(rim, 0.8f * H);
            Outline(collar, 0.5f * H);
            Outline(bore, 0.36f * H);
            var g = Space;
            var depth = 0.55f * thickness;
            var floor = face - side * depth;
            var collarTop = face - side * (0.3f * depth);
            g.Annulus(outer, rim, Vector2.Zero, face, side, Frame);
            g.Loft(rim, face, rim, floor, Vector2.Zero, FrameDark, -1f);
            g.Annulus(rim, collar, Vector2.Zero, floor, side, Dark);
            g.Loft(collar, floor, collar, collarTop, Vector2.Zero, Frame, 1f);
            g.Annulus(collar, bore, Vector2.Zero, collarTop, side, Frame);
            g.Loft(bore, collarTop, bore, floor, Vector2.Zero, FrameDark, -1f);
            g.Cap(bore, Vector2.Zero, floor, side, Dark);
            // Guide pins on the diagonals, between the collar and the rim's wall, their tips short of the plane.
            var normal = new Vector3(0f, 0f, side);
            var pin = 0.045f * H;
            for (var k = 0; k < 4; k++)
            {
                var angle = MathF.PI * (0.25f + 0.5f * k);
                var at = new Vector3(0.6f * H * MathF.Cos(angle), 0.6f * H * MathF.Sin(angle), floor);
                Bar(at, at + normal * (0.6f * depth), Vector3.UnitY, pin, pin, k == 0 ? Accent : Frame);
            }
        }

        /// <summary>
        /// A body lofted between two outlines of eight points, covered in raised panels: each face split into
        /// <paramref name="segments"/> along the axis, the darker body showing in the seams. A face whose base tag is 0
        /// is left open; one whose panel tag is 0 is plain. Some panels of the hull paint take the second colour.
        /// </summary>
        public void Panels(ReadOnlySpan<Vector2> a, float za, ReadOnlySpan<Vector2> b, float zb, int segments,
            ReadOnlySpan<float> bases, ReadOnlySpan<float> panels, int salt, float side = 1f)
        {
            var centre = Vector2.Zero;
            for (var k = 0; k < 8; k++)
                centre += a[k] + b[k];
            centre /= 16f;
            var seam = H * L.Seam;
            var lift = Lift;
            var bevel = H * L.PanelBevel;
            for (var k = 0; k < 8; k++)
            {
                var k1 = (k + 1) % 8;
                var p0 = new Vector3(a[k], za);
                var p1 = new Vector3(a[k1], za);
                var p2 = new Vector3(b[k1], zb);
                var p3 = new Vector3(b[k], zb);
                var mid = 0.25f * (p0 + p1 + p2 + p3);
                var outward = side * new Vector3(mid.X - centre.X, mid.Y - centre.Y, 0f);
                if (bases[k] != 0f)
                    Face(p0, p1, p2, p3, outward, bases[k]);
                if (panels[k] == 0f)
                    continue;
                var normal = Vector3.Cross(p1 - p0, p3 - p0);
                if (normal.LengthSquared() < 1e-12f)
                    continue;
                normal = Vector3.Normalize(normal);
                if (Vector3.Dot(normal, outward) < 0)
                    normal = -normal;
                var edge = 0.5f * (Vector3.Distance(p0, p1) + Vector3.Distance(p3, p2));
                var run = 0.5f * (Vector3.Distance(p0, p3) + Vector3.Distance(p1, p2)) / segments;
                if (edge < 4f * seam || run < 4f * seam)
                    continue;
                var sw = seam / edge;
                for (var s = 0; s < segments; s++)
                {
                    var t0 = (float)s / segments + seam / (run * segments);
                    var t1 = (float)(s + 1) / segments - seam / (run * segments);
                    Vector3 At(float t, float w) => Vector3.Lerp(Vector3.Lerp(p0, p1, w), Vector3.Lerp(p3, p2, w), t);
                    var tag = panels[k] == Hull && ((k * 7 + s * 3 + salt) % 5 == 0) ? Alt : panels[k];
                    Plate(At(t0, sw), At(t0, 1f - sw), At(t1, 1f - sw), At(t1, sw), normal, lift, bevel, tag, Dark);
                }
            }
        }

        /// <summary>A ring standing proud of a body of outline <paramref name="half"/> round the axis, from z0 to z1.</summary>
        public void Rib(float half, float z0, float z1, float tag)
        {
            Span<Vector2> outer = stackalloc Vector2[8];
            Span<Vector2> inner = stackalloc Vector2[8];
            Outline(outer, half + 1.8f * Lift);
            Outline(inner, half - Lift);
            var g = Space;
            g.Loft(outer, z0, outer, z1, Vector2.Zero, tag, 1f);
            g.Annulus(outer, inner, Vector2.Zero, z0, -1f, tag);
            g.Annulus(outer, inner, Vector2.Zero, z1, 1f, tag);
        }

        /// <summary>
        /// The pad under every surface node of a part: a block from inside the body out to the node's plane, its
        /// size the node's patch, with hazard stripes along its two long edges, so a part set on it sits flush.
        /// </summary>
        public void Pads(in ResolvedPart part)
        {
            Span<Vector2> rect = stackalloc Vector2[8];
            for (var i = 0; i < part.Definition.Nodes.Length; i++)
            {
                var node = part.Node(i);
                if (node.Kind != PartJoin.Surface)
                    continue;
                NodeFrame(node, out var at, out var x, out var y, out var z);
                var hu = node.HalfU / 1000f;
                var hv = node.HalfV / 1000f;
                var depth = H - Body + 2f * Lift;
                Octagon(rect, hu, hv, 0.18f * MathF.Min(hu, hv));
                Prism(at - z * depth, at, y, rect, rect, Alt, false, true);
                // The stripes lie on the pad's face along its two edges across U, inside a margin of the patch.
                var band = 0.16f * MathF.Min(hu, hv);
                var count = Math.Max(3, (int)MathF.Round(2f * hu / (2.2f * band)));
                for (var e = -1; e <= 1; e += 2)
                {
                    var v0 = e * (hv - 0.12f * hv);
                    var v1 = v0 - e * band;
                    var u0 = -hu + 0.2f * hu;
                    var u1 = hu - 0.2f * hu;
                    Stripes(at + x * u0 + y * v0, at + x * u1 + y * v0, at + x * u1 + y * v1, at + x * u0 + y * v1, z, 0.25f * Lift, count);
                }
            }
        }
    }

    /// <summary>
    /// A node's frame in its part's space: where it is, its two tangents and the way out of it, from its whole-degree
    /// angles applied as the part format applies them (local X tilt, then Y tilt, then Z twist).
    /// </summary>
    internal static void NodeFrame(in PartNode node, out Vector3 at, out Vector3 x, out Vector3 y, out Vector3 z)
    {
        static (float S, float C) Turn(int degrees)
        {
            var r = degrees * (MathF.PI / 180f);
            return (MathF.Round(MathF.Sin(r) * 1e6f) / 1e6f, MathF.Round(MathF.Cos(r) * 1e6f) / 1e6f);
        }
        var (sx, cx) = Turn(node.Angles.X);
        var (sy, cy) = Turn(node.Angles.Y);
        var (sz, cz) = Turn(node.Angles.Z);
        at = new Vector3(node.At.X, node.At.Y, node.At.Z) / 1000f;
        x = new Vector3(cz * cy, sz * cy, -sy);
        y = new Vector3(cz * sy * sx - sz * cx, sz * sy * sx + cz * cx, cy * sx);
        z = new Vector3(cz * sy * cx + sz * sx, sz * sy * cx - cz * sx, cy * cx);
    }
}
