using System.Numerics;
using Prospect.Client.Render;
using Prospect.Game.Client;
using Prospect.Game.World;

namespace Prospect.Client.World;

// Ships built of parts as hulls in play (docs/roadmap/ships-rework.md, "Into play: stages"): drawn from their parts.
internal sealed partial class WorldView
{
    // What each part design draws, by design number: every part of its tree where the tree has it, in the tree's
    // order, which is the order of the hull's alive bits. Null for a block ship.
    private ShipPartDraw[]?[] _partHulls = [];

    // The parts a damaged part ship still has, gathered for one draw; as long as the longest design's list.
    private ShipPartDraw[] _partsLeft = [];

    /// <summary>Part ships drawn in the last frame, and the parts drawn for them.</summary>
    public int DrawnPartHulls { get; private set; }

    /// <inheritdoc cref="DrawnPartHulls" />
    public int DrawnParts { get; private set; }

    /// <summary>Whether every part of every part ship drawn in the last frame had its model built.</summary>
    public bool PartHullsBuilt { get; private set; }

    /// <summary>
    /// Readies the drawing of the part ships among <paramref name="designs"/>: what each draws, and the part
    /// renderer under the catalogue their trees were read with. Called where a catalogue's meshes are installed,
    /// never from a frame's drawing: it takes memory, and a renderer made anew waits for the frames in flight.
    /// </summary>
    internal void InstallPartHulls(HullDesign[] designs)
    {
        _partHulls = ListPartHulls(designs, out var catalog, out var longest);
        if (_partsLeft.Length < longest)
            _partsLeft = new ShipPartDraw[longest];
        if (catalog is not null)
            _scene?.PrepareShipParts(_jobs, catalog, ShipPartLook.Current);
    }

    /// <summary>
    /// What each part design among <paramref name="designs"/> draws, by design number, and the one catalogue the
    /// part renderer must be made under: the first part design's own (<see cref="PartTree.Catalog"/>), never a
    /// copy read again from the file. The renderer finds a model by its definition, which is an object of the
    /// tree's catalogue, and builds it from that catalogue's sizes; given another copy it would build a session's
    /// parts from figures the session's designs were not read with. A session's designs all come from one
    /// content, so they share a catalogue; a design read with another is left out (a null list, nothing drawn of
    /// its parts) rather than built from the wrong one. <paramref name="longest"/> is the longest list.
    /// </summary>
    internal static ShipPartDraw[]?[] ListPartHulls(HullDesign[] designs, out PartCatalog? catalog, out int longest)
    {
        var lists = new ShipPartDraw[]?[designs.Length];
        longest = 0;
        catalog = null;
        for (var i = 0; i < designs.Length; i++)
        {
            if (designs[i].Parts is not { } tree)
                continue;
            catalog ??= tree.Catalog;
            if (!ReferenceEquals(catalog, tree.Catalog))
                continue;
            var list = lists[i] = new ShipPartDraw[tree.Parts.Length];
            for (var part = 0; part < list.Length; part++)
                list[part] = ShipPartDraw.From(tree, part);
            longest = Math.Max(longest, list.Length);
        }

        return lists;
    }

    // One part ship: the parts its alive bits name, at the hull's drawn pose. A part's model that is not built yet
    // is left out until it is, as in the workshop. The material and the stretch are the hull's own, as a ship of
    // blocks' mesh takes them: without them a ship of parts was a dark shell in its own jump's tunnel, and neither
    // cut by a jump's opening nor drawn out into one.
    private void DrawPartHull(in HullView hull, Double3 origin, Quaternion orientation, Double3 camera, float material, float stretch)
    {
        if (_scene.ShipParts is not { } renderer || hull.Design >= _partHulls.Length || _partHulls[hull.Design] is not { } parts)
            return;
        var alive = hull.Blocks.Span;
        var left = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            if (BlockSet.Has(alive, i))
                _partsLeft[left++] = parts[i];
        }

        PartHullsBuilt &= renderer.Draw(_partsLeft.AsSpan(0, left), origin, orientation, camera, material: material, stretch: stretch);
        DrawnPartHulls++;
        DrawnParts += left;
    }
}
