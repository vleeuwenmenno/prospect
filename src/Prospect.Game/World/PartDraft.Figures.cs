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
    private Figures Now => _current.Site.Figures;

    /// <summary>Dry tonnes, centre and inertia from PartMassSums. Pass Tree to the flight evaluator for thrust figures.</summary>
    public PartMass Dry => Now.Dry;
    /// <summary>Count of attached parts.</summary>
    public int Count => Tree.Parts.Length;
    /// <summary>Raw tonnes of each ore, from mass shares.</summary>
    public ReadOnlyDictionary<string, double> Ores => Now.Ores;
    /// <summary>Axis-aligned bounds of attached solids in metres.</summary>
    public (Vector3 Min, Vector3 Max) Bounds => Now.Bounds;
    /// <summary>All warnings in tree order followed by ship-wide findings.</summary>
    public ReadOnlySpan<PartWarning> Warnings => Now.Warnings;

    private sealed class Figures
    {
        internal readonly PartMass Dry;
        internal readonly ReadOnlyDictionary<string, double> Ores;
        internal readonly (Vector3 Min, Vector3 Max) Bounds;
        internal readonly PartWarning[] Warnings;

        internal Figures(Site site)
        {
            var tree = site.Tree;
            var sums = new PartMassSums(tree);
            Dry = sums.Refresh(site.Alive, new double[sums.TankCount]);
            Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
            foreach (var box in site.Collision.Boxes)
            {
                var extent = PartFrame.Bounds(box.Half, box.Orientation);
                min = Vector3.Min(min, box.Center - extent);
                max = Vector3.Max(max, box.Center + extent);
            }
            Bounds = (min, max);
            SortedDictionary<string, double> ores = new(StringComparer.Ordinal);
            List<PartWarning> warnings = [];
            HashSet<FuelKind> fuels = [];
            bool engine = false, power = false;
            foreach (var part in tree.Resolved)
            {
                var def = part.Definition;
                foreach (var (ore, share) in def.Materials)
                    ores[ore] = ores.GetValueOrDefault(ore) + part.Figure("mass") * share / 10000;
                if (def.Tank) fuels.Add(def.Propellant);
            }
            Ores = new(ores);
            for (int i = 0; i < tree.Parts.Length; i++)
            {
                var def = tree.Resolved[i].Definition;
                bool bare = def.Module is { RequiresBayToRun: true } && tree.Parts[i].Join.Using != null;
                if (bare) warnings.Add(new(PartWarningKind.BareModule, i));
                if (def.Role == "serviceBay" && site.Layout[i] == null) warnings.Add(new(PartWarningKind.EmptyBay, i));
                if (def.Jet && def.Fuel != null && !fuels.Contains(def.Propellant))
                    warnings.Add(new(PartWarningKind.NoTank, i, def.Fuel));
                engine |= def.MainEngine;
                power |= tree.Resolved[i].Figure("generation") > 0 && !bare;
            }
            // A craft is the whole ship and carries its own jets, power and battery: it pushes every way with no
            // main engine, so neither ship-wide warning applies to it.
            var craft = tree.Parts.Length > 0 && tree.Resolved[0].Definition.Craft;
            if (!engine && !craft) warnings.Add(new(PartWarningKind.NoEngine));
            if (!power && !craft) warnings.Add(new(PartWarningKind.NoPower));
            Warnings = warnings.ToArray();
        }
    }
}
