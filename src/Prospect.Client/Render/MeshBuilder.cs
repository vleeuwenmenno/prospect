using System.Numerics;
using Brutal.Numerics;
using Prospect.Game.World;

namespace Prospect.Client.Render;

internal struct MeshVertex
{
    public float3 Position;
    public float3 Normal;
}

/// <summary>Where one mesh sits inside the shared vertex and index buffers.</summary>
internal readonly record struct MeshRange(int FirstIndex, int IndexCount, int VertexOffset);

/// <summary>Geometry built on the CPU, ready to upload.</summary>
internal sealed class MeshData
{
    public readonly List<MeshVertex> Vertices = [];
    public readonly List<uint> Indices = [];

    /// <summary>Radius of the sphere around the origin that contains the mesh.</summary>
    public float BoundingRadius;

    /// <summary>The nozzles of a hull's thrust parts, in the hull's frame, in block order; empty for every other mesh.</summary>
    public ThrustNozzle[] Nozzles = [];

    /// <summary>Where each fuel tank of a hull vents once it is cracked, in tank order; empty for every other mesh.</summary>
    public TankVent[] Vents = [];
}

internal static class MeshBuilder
{
    /// <summary>The plume a jet that burns nothing leaves: the ion parts' (<c>plumes.ion</c> in <c>propulsion.json</c>).</summary>
    public const string IonPlume = "ion";

    /// <summary>
    /// The catalogue entry of a ship: no geometry, as its parts are drawn each as its own model
    /// (<see cref="ShipPartRenderer"/>), and its nozzles for the plumes, one a nozzle of its engines and thrusters in
    /// the order flight fires them. A nozzle's exit and width are the ones the part's model is built with
    /// (<see cref="PropulsionModels.BuildShipPart"/>); a plume leaves along the hull axis nearest the nozzle's own.
    /// </summary>
    public static MeshData PartHull(HullDesign design, PropulsionLook? look = null, ShipPartLook? parts = null)
    {
        look ??= PropulsionLook.Shared;
        parts ??= ShipPartLook.Current;
        var tree = design.Parts;
        var mesh = new MeshData { BoundingRadius = design.Flight.Radius };
        var engine = look.Plumes.ContainsKey(parts.EnginePlume) ? look.PlumeIndex(parts.EnginePlume) : -1;
        var thruster = look.Plumes.ContainsKey(parts.ThrusterPlume) ? look.PlumeIndex(parts.ThrusterPlume) : -1;
        // A jet that burns nothing runs on power alone, and leaves the ion plume.
        var ion = look.Plumes.ContainsKey(IonPlume) ? look.PlumeIndex(IonPlume) : thruster;
        var nozzles = new ThrustNozzle[design.PartNozzles.Length];
        for (var i = 0; i < nozzles.Length; i++)
        {
            var nozzle = design.PartNozzles[i];
            ref readonly var part = ref tree.Resolved[nozzle.Part];
            var facing = BlockFacing.Back;
            var best = float.NegativeInfinity;
            for (var f = 0; f < 6; f++)
            {
                var along = Vector3.Dot(Facings.Vector((BlockFacing)f), nozzle.Out);
                if (along > best) (best, facing) = (along, (BlockFacing)f);
            }

            float radius;
            var main = part.Definition.MainEngine;
            if (part.Definition.Craft && PropulsionModels.CraftLook(part.Definition.Role) is { } craft)
                radius = PropulsionModels.CraftNozzle(part, craft);
            else if (main)
                radius = 0.5f * nozzle.ClassWidth * parts.BellExit;
            else
            {
                // A thruster's nozzles are shares of its own box; the one along the part's axis is the wide one.
                var own = tree.Poses[nozzle.Part].Z;
                var axial = Math.Abs(own.X * nozzle.Out.X + own.Y * nozzle.Out.Y + own.Z * nozzle.Out.Z) > 0.9;
                radius = part.Box(0).Max.X / 1000f * parts.ThrusterNozzle * (axial ? parts.ThrusterAxialNozzle : 1f);
            }

            nozzles[i] = new ThrustNozzle(nozzle.Part, nozzle.Fuel, facing, nozzle.Exit, radius, radius,
                main ? engine : nozzle.Fuel == FuelKind.None ? ion : thruster, i);
        }

        mesh.Nozzles = nozzles;
        mesh.Vents = Vents(design, look, parts);
        return mesh;
    }

    // Where the cracked tanks of a design vent. The four sides of a tank's largest box are tried a few places along its
    // length, beginning at a side its number picks, and the first whose way out no other box stands in is taken: the
    // gas must be seen to leave the ship, not blow into the part beside it. It hangs on the design alone, so every
    // player sees a tank leak at the same place. A tank walled in on every side vents at the first place all the same.
    private static TankVent[] Vents(HullDesign design, PropulsionLook look, ShipPartLook parts)
    {
        if (!look.Plumes.ContainsKey(parts.Cracks.Vent) || design.Tanks.Length == 0)
            return [];
        var tree = design.Parts;
        var plume = look.PlumeIndex(parts.Cracks.Vent);
        var solids = PartSolid.Expand(tree);
        var vents = new TankVent[design.Tanks.Length];
        ReadOnlySpan<double> along = [0.35, -0.35, 0, 0.7, -0.7];
        ReadOnlySpan<double> out_ = [0.05, 0.25, 0.5, 1, 1.5];
        for (var i = 0; i < vents.Length; i++)
        {
            var part = design.Tanks[i].Block;
            var box = default(PartSolid);
            var room = -1d;
            foreach (ref readonly var solid in solids.AsSpan())
                if (solid.Owner == part && solid.Half.X * solid.Half.Y * solid.Half.Z > room)
                    (box, room) = (solid, solid.Half.X * solid.Half.Y * solid.Half.Z);
            var radius = parts.Cracks.VentRadius * tree.Catalog.Sizes[tree.Resolved[part].Definition.Size].WidthMm / 2000f;
            var best = -1;
            for (var place = 0; place < 4 * along.Length && best < out_.Length; place++)
            {
                var side = (place + part) % 4;
                var way = (side < 2 ? box.X : box.Y) * (side % 2 == 0 ? 1 : -1);
                var skin = box.Center + way * (side < 2 ? box.Half.X : box.Half.Y) + box.Z * (box.Half.Z * along[place / 4]);
                var clear = 0;
                while (clear < out_.Length && !Inside(solids, skin + way * out_[clear]))
                    clear++;
                if (clear <= best)
                    continue;
                best = clear;
                vents[i] = new TankVent(part, new((float)skin.X, (float)skin.Y, (float)skin.Z), new((float)way.X, (float)way.Y, (float)way.Z), radius, plume);
            }
        }

        return vents;
    }

    private static bool Inside(ReadOnlySpan<PartSolid> solids, Double3 point)
    {
        foreach (ref readonly var solid in solids)
        {
            var d = point - solid.Center;
            if (Math.Abs(d.X * solid.X.X + d.Y * solid.X.Y + d.Z * solid.X.Z) < solid.Half.X + 0.02
                && Math.Abs(d.X * solid.Y.X + d.Y * solid.Y.Y + d.Z * solid.Y.Z) < solid.Half.Y + 0.02
                && Math.Abs(d.X * solid.Z.X + d.Y * solid.Z.Y + d.Z * solid.Z.Z) < solid.Half.Z + 0.02)
                return true;
        }

        return false;
    }

    /// <summary>
    /// A rock of unit size, sampled from the shared shape function the simulation collides against.
    /// <paramref name="subdivisions"/> sets the level of detail.
    /// </summary>
    public static MeshData Asteroid(int shape, int subdivisions)
    {
        if (shape == AsteroidShape.Icicle)
            return Icicle();
        var sphere = AsteroidMesh.Sphere(subdivisions);
        var positions = new Vector3[sphere.Points.Length];
        for (var i = 0; i < positions.Length; i++)
            positions[i] = AsteroidShape.Point(shape, sphere.Points[i]);

        var normals = new Vector3[positions.Length];
        var indices = sphere.Indices;
        for (var i = 0; i < indices.Length; i += 3)
        {
            var (a, b, c) = ((int)indices[i], (int)indices[i + 1], (int)indices[i + 2]);
            var face = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
            normals[a] += face;
            normals[b] += face;
            normals[c] += face;
        }

        for (var i = 0; i < normals.Length; i++)
            normals[i] = Vector3.Normalize(normals[i]);

        // The patches of scraped rocks are meshed against exactly these values.
        if (subdivisions == AsteroidMesh.Subdivisions)
            RockBaseMesh.Adopt(shape, positions, normals);

        var mesh = new MeshData { BoundingRadius = 1f };
        mesh.Vertices.Capacity = positions.Length;
        for (var i = 0; i < positions.Length; i++)
            mesh.Vertices.Add(new MeshVertex { Position = ToFloat3(positions[i]), Normal = ToFloat3(normals[i]) });
        mesh.Indices.AddRange(indices);
        return mesh;
    }

    /// <summary>
    /// The ice shard exactly as the simulation collides with it (<see cref="AsteroidShape.RadiusAlong"/>): an
    /// octahedron with its tips on the axes, at 1 along x and 1/6 along y and z. Eight flat faces with their own
    /// normals, so the edges stay sharp; sampling a sphere would cut the tips off. One mesh for every level of
    /// detail: it is already cheaper than the coarsest rock.
    /// </summary>
    public static MeshData Icicle()
    {
        const float Thin = 1f / 6f;
        var mesh = new MeshData { BoundingRadius = 1f };
        for (var face = 0; face < 8; face++)
        {
            var sx = (face & 1) == 0 ? 1f : -1f;
            var sy = (face & 2) == 0 ? 1f : -1f;
            var sz = (face & 4) == 0 ? 1f : -1f;
            var a = new Vector3(sx, 0, 0);
            var b = new Vector3(0, sy * Thin, 0);
            var c = new Vector3(0, 0, sz * Thin);
            var normal = Vector3.Normalize(Vector3.Cross(b - a, c - a));
            // Wind every face outward, whatever the signs did to its order.
            if (Vector3.Dot(normal, a) < 0)
            {
                (b, c) = (c, b);
                normal = -normal;
            }
            var first = (uint)mesh.Vertices.Count;
            mesh.Vertices.Add(new MeshVertex { Position = ToFloat3(a), Normal = ToFloat3(normal) });
            mesh.Vertices.Add(new MeshVertex { Position = ToFloat3(b), Normal = ToFloat3(normal) });
            mesh.Vertices.Add(new MeshVertex { Position = ToFloat3(c), Normal = ToFloat3(normal) });
            mesh.Indices.AddRange([first, first + 1, first + 2]);
        }
        return mesh;
    }

    private static void AddVertex(MeshData mesh, Vector3 position, Vector3 normal)
    {
        mesh.Vertices.Add(new MeshVertex { Position = ToFloat3(position), Normal = ToFloat3(normal) });
        mesh.BoundingRadius = Math.Max(mesh.BoundingRadius, position.Length());
    }

    private static float3 ToFloat3(Vector3 v) => new(v.X, v.Y, v.Z);
}
