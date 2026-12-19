using System.Numerics;
using Prospect.Client.Render;
using Prospect.Game.World;

namespace Prospect.Client.World;

internal sealed class PartPreview
{
    internal int Selected = -1, Hovered = -1;
    internal bool Nodes, Mirror, Refused, Mass;
    internal string? Ghost, Target;
    internal bool Active => Selected >= 0 || Hovered >= 0 || Nodes || Mirror || Refused || Mass || Ghost is not null || Target is not null;
}

/// <summary>A compatible, free attachment supplied by the caller, in ship space. X and Y span its face.</summary>
internal readonly record struct PartMark(PartJoin Kind, Vector3 Position, Vector3 X, Vector3 Y, bool Target, float HalfU = 0, float HalfV = 0, bool Refused = false);

internal sealed partial class PartShowcase
{
    internal int Selected = -1, Hovered = -1;
    internal bool Refused;
    internal ShipPartDraw[] Ghosts = [];
    internal PartMark[] Marks = [];
    internal Vector3? Mass;

    // Scripted setup only. Ask the real attachment rule for each candidate, including bay occupancy and the
    // child's pose. An editor can instead submit its already filtered mark list and branch poses directly.
    internal void Preview(PartTree tree, PartPreview options)
    {
        Selected = options.Selected;
        Hovered = options.Hovered;
        Refused = options.Refused;
        if (Selected >= Items.Length || Hovered >= Items.Length) throw new InvalidDataException("Part index outside this tree.");
        if (options.Mass)
        {
            var sums = new PartMassSums(tree);
            var alive = new ulong[(Items.Length + 63) / 64];
            Array.Fill(alive, ulong.MaxValue);
            Mass = sums.Refresh(alive, new double[sums.TankCount]).Center.RelativeTo(default);
        }
        if (!options.Nodes && options.Ghost is null) return;
        var key = (options.Ghost ?? "thruster:S").Split(':');
        var held = Catalog.Parts.ToArray().FirstOrDefault(d => d.Id == key[0] && d.Size == (key.Length == 1 ? "S" : key[1]));
        if (held is null || key.Length > 2) throw new InvalidDataException("Expected a catalogue id[:size].");
        var child = new PartInstance(held.Id, held.Size, held.Length?.MinSteps ?? 0);
        var mounting = Join(held).Using;
        var marks = new List<PartMark>();
        for (int parent = 0; parent < Items.Length; parent++)
        {
            var item = Items[parent];
            for (int n = 0; n < item.Part.Definition.Nodes.Length; n++)
            {
                var node = item.Part.Node(n);
                if (node.Kind == PartJoin.Slot ? held.Module is null || held.Size != node.Size : !held.Nodes.Any(f => f.Kind == PartJoin.Stack && f.Size == node.Size))
                    continue;
                var face = node.Kind == PartJoin.Slot ? null : mounting;
                if (!tree.TryAttach(parent, new(node.Id, face), [child], out var attached, out _)) continue;
                PropulsionModels.NodeFrame(node, out var at, out var x, out var y, out var z);
                Vector3 Turn(Vector3 v) => Vector3.Transform(v, item.Rotation);
                bool target = options.Ghost is not null && Ghosts.Length == 0 && (options.Target is null || options.Target == $"{parent}.{node.Id}");
                if (options.Nodes) marks.Add(new(node.Kind, item.Position + Turn(at), Turn(x), Turn(y), target));
                if (!target) continue;
                int index = parent + 1;
                while (attached!.Parts[index].Parent != parent || attached.Parts[index].Join.On != node.Id ||
                    attached.Parts[index].Join.U != 0 || attached.Parts[index].Join.V != 0) index++;
                var ghost = ShipPartDraw.From(attached, index);
                ghost = ghost with { Position = ghost.Position + Turn(z) * Look.GhostGap };
                Ghosts = options.Mirror ? [ghost, Mirror(ghost)] : [ghost];
            }
        }
        Marks = marks.ToArray();
        if (options.Ghost is not null && Ghosts.Length == 0) throw new InvalidDataException("No free compatible node for this part.");
    }

    private static ShipPartDraw Mirror(ShipPartDraw ghost)
    {
        // Reflect across the ship's centre plane and compensate in model space to keep a right-handed frame.
        var axis = MathF.Abs(ghost.Position.X) > .001f ? Vector3.UnitX : Vector3.UnitY;
        var rotation = ghost.Rotation;
        var v = -Vector3.Reflect(new(rotation.X, rotation.Y, rotation.Z), axis);
        return ghost with { Position = Vector3.Reflect(ghost.Position, axis), Rotation = new Quaternion(v, rotation.W) };
    }
}
