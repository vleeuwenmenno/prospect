namespace Prospect.Game.World;

/// <summary>
/// Retains cargo by block type and grid anchor, or on a ship of parts by the same part (<see cref="PartFuel.Match"/>:
/// the same attachments under the same kinds of part), and repacks before any hull is replaced.
/// </summary>
public static class CargoTransfer
{
    /// <summary>Finds a surviving rack. Moving or replacing an occupied rack requires unloading it first.</summary>
    public static int Rack(in DesignBox source, ReadOnlySpan<DesignBox> target)
    {
        for (var i = 0; i < target.Length; i++)
            if (target[i].Type == source.Type && target[i].At == source.At) return i;
        return -1;
    }

    /// <summary>Plans the whole transfer without mutating either hull; false means Apply must be refused.</summary>
    public static bool TryPlan(GameContent content, HullDesign from, HullDesign to, ReadOnlySpan<HoldContainer> hold,
        Span<HoldContainer> output, Span<byte> occupied)
    {
        if ((from.Parts is null) != (to.Parts is null)) return false;
        return Plan(content, from, to, to.Parts, hold, output, occupied);
    }

    /// <summary>Checks the workshop's tree with the same packing as the server, before an upload.</summary>
    public static bool Fits(GameContent content, HullDesign from, PartTree tree, ReadOnlySpan<HoldContainer> hold)
    {
        if (hold.IsEmpty) return true;
        var room = 0;
        foreach (ref readonly var part in tree.Resolved)
            if (part.Definition.Rack is { } rack) room = Math.Max(room, rack.Capacity(part, content.Cargo));
        Span<HoldContainer> planned = stackalloc HoldContainer[BlockStateStore.MaxContainers];
        // Only asked on Apply, after admission. Ordinary racks fit on the stack.
        Span<byte> occupied = room <= 4096 ? stackalloc byte[room] : new byte[room];
        return from.Parts != null && Plan(content, from, null, tree, hold, planned, occupied);
    }

    private static bool Plan(GameContent content, HullDesign from, HullDesign? to, PartTree? tree, ReadOnlySpan<HoldContainer> hold,
        Span<HoldContainer> output, Span<byte> occupied)
    {
        if (hold.Length > BlockStateStore.MaxContainers || output.Length < hold.Length) return false;
        Span<int> same = stackalloc int[tree is null ? 0 : from.BlockCount];
        if (tree != null) PartFuel.Match(tree, from.Parts!, same);
        for (var i = 0; i < hold.Length; i++)
        {
            if ((uint)hold[i].Rack >= (uint)from.BlockCount) return false;
            var rack = from.Parts is null ? Rack(from.Boxes[hold[i].Rack], to!.Boxes) : same[hold[i].Rack];
            if (rack < 0 || (tree is null ? to!.Types[rack].Cargo <= 0 : tree.Resolved[rack].Definition.Rack is null)) return false;
            output[i] = hold[i] with { Rack = rack };
        }
        Span<int> sizes = stackalloc int[BlockStateStore.MaxContainers];
        Span<int> indices = stackalloc int[BlockStateStore.MaxContainers];
        Span<CargoPlacement> placements = stackalloc CargoPlacement[BlockStateStore.MaxContainers];
        for (var group = 0; group < hold.Length; group++)
        {
            var rack = output[group].Rack;
            var seen = false;
            for (var i = 0; i < group; i++) if (output[i].Rack == rack) { seen = true; break; }
            if (seen) continue;
            var count = 0;
            for (var size = content.Cargo.Sizes.Length - 1; size >= 0; size--)
                for (var i = 0; i < hold.Length; i++)
                    if (output[i].Rack == rack && output[i].Size == size) { sizes[count] = size; indices[count++] = i; }
            var cells = tree is null ? to!.Boxes[rack].Size : tree.Resolved[rack].Definition.Rack!.Size(tree.Resolved[rack]);
            if (!CargoPacking.TryPack(content.Cargo, cells, tree is null ? to!.BlockSize : PartRack.Cell, sizes[..count], occupied, placements)) return false;
            for (var i = 0; i < count; i++) output[indices[i]] = output[indices[i]] with { At = placements[i].At };
        }
        return true;
    }
}
