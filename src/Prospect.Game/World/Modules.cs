
namespace Prospect.Game.World;

/// <summary>The independent equipment families. Unknown families are refused until their server behavior exists.</summary>
public enum ModuleFamily : byte { None, GasScanner, AsteroidScanner, AsteroidLocator }

/// <summary>Ordered equipment quality, independent of mark and variant.</summary>
public enum ModuleQuality : byte { Common, Uncommon, Rare, Epic, Legendary, AlienTech }

/// <summary>
/// Evaluated equipment figures of one scanner part; duplicates and resizing do not improve them.
/// <paramref name="Filter"/> marks the advanced locator: its pulse carries a <see cref="LocatorFilter"/>, and it is
/// the one thing that tells the two locator kinds apart, here and in the one-kind rule of a design.
/// </summary>
public readonly record struct ModuleSpec(ModuleFamily Family, ModuleQuality Quality, int Mark, string Variant,
    double Range, double Accuracy, double ScanSeconds, double PowerDraw, double CooldownSeconds, bool Filter = false);

/// <summary>
/// The chosen live mounted scanner of one module family and its content-derived figures. Mount is one more than the
/// scanner's index in the design's mounts (<see cref="BoxDesign.Mounts"/>); zero means absent. The scanner is there
/// exactly while the block it is mounted on is.
/// </summary>
public readonly record struct ModuleEquipment(int Mount, ModuleQuality Quality, int Mark, double Range,
    double Accuracy, double ScanSeconds, double PowerDraw, double CooldownSeconds, bool Filter = false)
{
    /// <summary>
    /// Field-wise equality written by hand: the synthesized one goes through <c>EqualityComparer&lt;T&gt;.Default</c>,
    /// whose first use for each field type allocates its comparer, and the server compares equipment on the tick.
    /// </summary>
    public bool Equals(ModuleEquipment other) =>
        Mount == other.Mount && Quality == other.Quality && Mark == other.Mark && Range == other.Range
        && Accuracy == other.Accuracy && ScanSeconds == other.ScanSeconds && PowerDraw == other.PowerDraw
        && CooldownSeconds == other.CooldownSeconds && Filter == other.Filter;

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Mount, (int)Quality, Mark, Range, Accuracy, HashCode.Combine(ScanSeconds, PowerDraw, CooldownSeconds), Filter);

    /// <summary>Copies the selected mount's evaluated specification without allocating.</summary>
    internal static ModuleEquipment Of(int mount, in ModuleSpec spec) => mount == 0 ? default :
        new(mount, spec.Quality, spec.Mark, spec.Range, spec.Accuracy, spec.ScanSeconds, spec.PowerDraw, spec.CooldownSeconds, spec.Filter);
}
