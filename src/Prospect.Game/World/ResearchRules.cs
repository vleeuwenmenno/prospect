using System.Text.Json;

namespace Prospect.Game.World;

public readonly record struct ResearchState(int Points, ulong Held)
{
    public bool Has(int index) => (Held & (1UL << index)) != 0;
}

public enum ResearchReply : byte { None, Granted, AlreadyHeld, MissingPrerequisite, InsufficientPoints, TooSoon }

public sealed record ResearchNode(string Name, int Cost, ulong Requires, int[] Parts);

/// <summary>Node order is the bit order on disk and on the wire. The shared identity fixes that order.</summary>
public sealed class ResearchRules
{
    private sealed record FileData(int StartingPoints, int RequestTicks, Entry[] Nodes);
    private sealed record Entry(string Name, int Cost, string[] Requires, string[] Parts);

    private readonly PartCatalog _catalog;
    private readonly int[] _byPart;
    private readonly ResearchNode[] _nodes;
    public ReadOnlySpan<ResearchNode> Nodes => _nodes;
    public int RequestTicks { get; }
    public ResearchState Start { get; }
    public ResearchState Complete { get; }
    public ResearchNode? Locked(ResearchState state, PartDefinition part)
    {
        var index = NodeFor(_catalog.Index(part.Id, part.Size));
        return index >= 0 && !state.Has(index) ? Nodes[index] : null;
    }

    public int NodeFor(int part) => _byPart[part];

    internal static ResearchRules Parse(byte[] bytes, PartCatalog parts)
    {
        try
        {
            return new(JsonSerializer.Deserialize<FileData>(bytes, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })
                ?? throw new InvalidDataException("Missing research rules."), parts);
        }
        catch (JsonException e) { throw new InvalidDataException("Invalid research.json.", e); }
    }

    private ResearchRules(FileData file, PartCatalog parts)
    {
        if (file.Nodes is not { Length: > 0 and <= 64 } || file.RequestTicks <= 0)
            throw new InvalidDataException("Invalid research limits.");
        _catalog = parts;
        RequestTicks = file.RequestTicks;
        _nodes = new ResearchNode[file.Nodes.Length];
        _byPart = new int[parts.Parts.Length];
        Array.Fill(_byPart, -1);
        var names = new Dictionary<string, int>();
        long total = 0;
        ulong free = 0;
        for (var i = 0; i < _nodes.Length; i++)
        {
            var entry = file.Nodes[i];
            if (entry is null || string.IsNullOrWhiteSpace(entry.Name) || !names.TryAdd(entry.Name, i)
                || entry.Requires is null || entry.Parts is not { Length: > 0 } || entry.Cost < 0)
                throw new InvalidDataException("Invalid research node.");
            ulong requires = 0;
            foreach (var name in entry.Requires)
            {
                // Require a topological order so the list can be read and bought from top to bottom.
                if (name is null || !names.TryGetValue(name, out var earlier) || earlier >= i || (requires & (1UL << earlier)) != 0)
                    throw new InvalidDataException($"Invalid prerequisite for {entry.Name}.");
                requires |= 1UL << earlier;
            }
            if (entry.Cost == 0)
            {
                if (requires != 0) throw new InvalidDataException("Starting research cannot have prerequisites.");
                free |= 1UL << i;
            }
            var indices = new int[entry.Parts.Length];
            for (var j = 0; j < indices.Length; j++)
            {
                if (entry.Parts[j]?.Split(' ') is not [var id, var size])
                    throw new InvalidDataException("Expected part id and size.");
                var index = parts.Index(id, size);
                if (index < 0 || _byPart[index] >= 0 || Craft(parts.Parts[index]))
                    throw new InvalidDataException($"Invalid research part {entry.Parts[j]}.");
                _byPart[index] = i;
                indices[j] = index;
            }
            total += entry.Cost;
            _nodes[i] = new(entry.Name, entry.Cost, requires, indices);
        }
        for (var i = 0; i < _byPart.Length; i++)
            if (_byPart[i] < 0 && !Craft(parts.Parts[i]))
                throw new InvalidDataException($"Missing research for {parts.Parts[i].Id} {parts.Parts[i].Size}.");
        if (total > file.StartingPoints) throw new InvalidDataException("Research grant cannot cover all nodes.");
        Start = new(file.StartingPoints, free);
        Complete = new(file.StartingPoints - (int)total, ulong.MaxValue >> (64 - _nodes.Length));
    }

    private static bool Craft(PartDefinition part) => part.Role is "escapeDrone" or "workDrone";

    public bool Allows(ResearchState state, PartTree tree)
    {
        foreach (ref readonly var part in tree.Parts)
        {
            var node = NodeFor(_catalog.Index(part.Type, part.Size));
            if (node < 0 || !state.Has(node)) return false;
        }
        return true;
    }

    public bool Valid(ResearchState state)
    {
        if ((state.Held & ~Complete.Held) != 0 || (state.Held & Start.Held) != Start.Held) return false;
        var remaining = Start.Points;
        for (var i = 0; i < Nodes.Length; i++)
        {
            if (!state.Has(i)) continue;
            if ((Nodes[i].Requires & ~state.Held) != 0) return false;
            remaining -= Nodes[i].Cost;
        }
        return remaining == state.Points;
    }

    public ResearchReply Unlock(ref ResearchState state, int index)
    {
        var node = Nodes[index];
        if (state.Has(index)) return ResearchReply.AlreadyHeld;
        if ((node.Requires & ~state.Held) != 0) return ResearchReply.MissingPrerequisite;
        if (node.Cost > state.Points) return ResearchReply.InsufficientPoints;
        state = new(state.Points - node.Cost, state.Held | (1UL << index));
        return ResearchReply.Granted;
    }
}
