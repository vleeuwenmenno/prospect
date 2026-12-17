using System.Collections.ObjectModel;
using System.Numerics;

namespace Prospect.Game.World;

/// <summary>Nonblocking findings. The part index is -1 for a ship-wide warning.</summary>
public readonly record struct PartWarning(PartWarningKind Kind, int Part = -1, string? Fuel = null);

/// <summary>Capabilities the screen can call out while a design is incomplete.</summary>
public enum PartWarningKind
{
    /// <summary>No main engine.</summary>
    NoEngine,
    /// <summary>No reactor.</summary>
    NoPower,
    /// <summary>No tank for the indicated fuel.</summary>
    NoTank,
    /// <summary>A bay without modules.</summary>
    EmptyBay,
    /// <summary>A mountable module cannot run outside a bay.</summary>
    BareModule
}

public sealed partial class PartDraft
{
    private PartWarning[] _warnings = [];
    private readonly Dictionary<string, double> _ores = new(StringComparer.Ordinal);

    /// <summary>Dry tonnes, centre and inertia from PartMassSums. Pass Tree to the flight evaluator for thrust figures.</summary>
    public PartMass Dry { get; private set; }
    /// <summary>Count of attached parts.</summary>
    public int Count => Tree.Parts.Length;
    /// <summary>Raw tonnes of each ore, from mass shares.</summary>
    public ReadOnlyDictionary<string, double> Ores { get; private set; } = null!;
    /// <summary>Axis-aligned bounds of attached solids in metres.</summary>
    public (Vector3 Min, Vector3 Max) Bounds { get; private set; }
    /// <summary>All warnings in tree order followed by ship-wide findings.</summary>
    public ReadOnlySpan<PartWarning> Warnings => _warnings;

    private void RefreshFigures()
    {
        var sums = new PartMassSums(Tree);
        Dry = sums.Refresh(_site.Alive, new double[sums.TankCount]);
        Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        foreach (var box in _site.Collision.Boxes)
        {
            var extent = PartFrame.Bounds(box.Half, box.Orientation);
            min = Vector3.Min(min, box.Center - extent);
            max = Vector3.Max(max, box.Center + extent);
        }
        Bounds = (min, max);
        _ores.Clear();
        Ores ??= new(_ores);
        List<PartWarning> warnings = [];
        HashSet<string> fuels = new(StringComparer.Ordinal);
        bool engine = false, power = false;
        foreach (var part in Tree.Resolved)
        {
            var def = part.Definition;
            foreach (var (ore, share) in def.Materials)
                _ores[ore] = _ores.GetValueOrDefault(ore) + part.Figure("mass") * share / 10000;
            if (def.Role == "tank" && def.Fuel != null) fuels.Add(def.Fuel);
        }
        for (int i = 0; i < Count; i++)
        {
            var def = Tree.Resolved[i].Definition;
            bool bare = def.Module is { RequiresBayToRun: true } && Tree.Parts[i].Join.Using != null;
            if (bare) warnings.Add(new(PartWarningKind.BareModule, i));
            if (def.Role == "serviceBay" && _site.Layout[i] == null) warnings.Add(new(PartWarningKind.EmptyBay, i));
            if (def.Role is "engine" or "thruster" && def.Fuel != null && !fuels.Contains(def.Fuel))
                warnings.Add(new(PartWarningKind.NoTank, i, def.Fuel));
            engine |= def.Role == "engine";
            power |= def.Role == "reactor" && !bare;
        }
        if (!engine) warnings.Add(new(PartWarningKind.NoEngine));
        if (!power) warnings.Add(new(PartWarningKind.NoPower));
        _warnings = warnings.ToArray();
    }
}
