using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Prospect.Game.World;

/// <summary>Whole millimetres. An end anchor adds the procedural length along local +Z.</summary>
public readonly record struct PartPoint(int X = 0, int Y = 0, int Z = 0, bool End = false)
{
    internal PartPoint Expand(int length) => End ? this with { Z = checked(Z + length), End = false } : this;
    internal Double3 Metres => new(X / 1000d, Y / 1000d, Z / 1000d);
}

/// <summary>A local collision box carrying a share of the part's mass in ten-thousandths.</summary>
[method: JsonConstructor]
public readonly record struct PartCollider(PartPoint Min, PartPoint Max, int MassShare);

/// <summary>The parent interface determines the degrees of freedom at a joint.</summary>
public enum PartJoin
{
    /// <summary>Two matching faces meet flush.</summary>
    Stack,
    /// <summary>A child face lands at a point on a bounded plane.</summary>
    Surface,
    /// <summary>A bay supplies the complete module pose.</summary>
    Slot
}

/// <summary>A joining face, surface patch or module pivot. Surface bounds are half extents in millimetres.</summary>
[method: JsonConstructor]
public readonly record struct PartNode(string Id, PartJoin Kind, string Size, PartPoint At,
    PartAngles Angles = default, int HalfU = 0, int HalfV = 0, bool OnSurface = false)
{
    internal string? FacePolicy { get; init; }

    /// <summary>A marked pad on a part whose faces take only plates (a tank is round under its box): it takes only plates too.</summary>
    internal bool PlatesOnly { get; init; }
    internal Double3? FaceCentre { get; init; }

    internal PartPose Frame(int u = 0, int v = 0)
    {
        var frame = PartPose.Frame(FaceCentre ?? At.Metres, Angles);
        return frame with { Origin = frame.Point(new(u / 1000d, v / 1000d, 0)) };
    }
}

/// <summary>Fixed and per-step contributions to a figure such as mass, capacity or thrust.</summary>
public readonly record struct PartFigure(double Fixed = 0, double PerStep = 0);

/// <summary>A module may have an external interface as well as its bay mounting.</summary>
public readonly record struct PartModule(bool External, bool RequiresBayToRun = false);

/// <summary>A procedural part stretches in whole steps between inclusive limits.</summary>
public readonly record struct PartLength(int StepMm, int MinSteps, int MaxSteps);

/// <summary>An independently throttled outlet. Local +Z is the exhaust direction.</summary>
[method: JsonConstructor]
public readonly record struct PartNozzle(PartPoint At, PartAngles Angles = default);

/// <summary>
/// One variant at one supported size. Each size has explicit geometry and figures. <paramref name="Drive"/> names
/// the kind of jump an <c>ftl</c> part makes (<c>hyperspace</c>, <c>wormhole</c> or <c>rift</c>); of the other roles only
/// the escape drone has one. <paramref name="Charts"/> says the part can scan the sector it is in; only a part with a
/// <c>sensor</c> figure may.
/// </summary>
public sealed record PartDefinition(string Id, string Role, string Variant, string Size,
    ImmutableArray<PartNode> Nodes, ImmutableArray<PartCollider> Boxes,
    ImmutableDictionary<string, PartFigure> Figures, ImmutableDictionary<string, int> Materials,
    PartLength? Length = null, PartModule? Module = null, string? Fuel = null,
    ImmutableArray<PartNozzle> Nozzles = default, bool Handed = false, string? Drive = null, bool Charts = false, PartRack? Rack = null, TractorSpec? Tractor = null)
{
    /// <summary>The <c>sensor</c> figure: how far the part senses, in kilometres. A part without one senses nothing.</summary>
    public const string SensorFigure = "sensor";

    /// <summary>The <c>ftlPower</c> figure: megawatts a drive takes in while it charges.</summary>
    public const string FtlPowerFigure = "ftlPower";

    /// <summary>The <c>ftlRange</c> figure: how far a drive jumps, in sectors.</summary>
    public const string FtlRangeFigure = "ftlRange";

    /// <summary>A <c>miningLaser</c> part's figures; no other role has them.</summary>
    public PartLaser? Laser { get; init; }

    /// <summary>An <c>oreHopper</c> part's intake face; no other role has one.</summary>
    public PartHopper? Hopper { get; init; }

    /// <summary>A <c>droneBay</c> part's figures and hatch face; no other role has them.</summary>
    public PartBay? Bay { get; init; }

    /// <summary>A module scanner part's figures; only the scanner and locator roles have them (<see cref="PartScanner.FamilyOf"/>).</summary>
    public PartScanner? Scanner { get; init; }

    /// <summary>The kind of jump this part makes; none for a part that is no drive.</summary>
    internal FtlKind Jump => Drive switch
    {
        "hyperspace" => FtlKind.Hyperspace,
        "wormhole" => FtlKind.Wormhole,
        "rift" => FtlKind.Rift,
        _ => FtlKind.None,
    };

    /// <summary>
    /// The roles of a craft that is one part on its own: the escape drone a pilot is put in (<c>escapeDrone</c>) and
    /// the drone a bay launches (<c>workDrone</c>). Such a part carries every figure its craft flies by (jets, power,
    /// battery, torque, and for the escape drone a shield and a drive), has no node or free face, is never offered in
    /// the workshop and is admitted only as a tree's lone part (<see cref="PartAdmission"/>).
    /// </summary>
    public static bool IsCraft(string role) => role is EscapeDroneRole or WorkDroneRole;

    /// <summary>The role of the escape drone's one part.</summary>
    public const string EscapeDroneRole = "escapeDrone";

    /// <summary>The role of a work drone's one part.</summary>
    public const string WorkDroneRole = "workDrone";

    /// <summary>Whether this part is a craft on its own (<see cref="IsCraft"/>).</summary>
    public bool Craft => IsCraft(Role);

    internal FuelKind Propellant => Fuel is null
        ? Role == "tank" ? FuelKind.Bipropellant : FuelKind.None
        : Fuels.Parse(Fuel, Id);

    /// <summary>
    /// A drive unit (<c>driveUnit</c>): a tank and an engine in one part. It holds fuel as a tank does and pushes as an
    /// engine does, and every rule of either asks <see cref="Tank"/> and <see cref="Jet"/>, never the role.
    /// </summary>
    public const string DriveUnitRole = "driveUnit";

    /// <summary>Whether the part holds fuel (<c>capacity</c>, tonnes): a tank or a drive unit. The one test of a fuel tank.</summary>
    public bool Tank => Role is "tank" or DriveUnitRole;

    /// <summary>Whether the part has nozzles that push: an engine, a thruster, a drive unit or a craft of one part. The one test of a jet.</summary>
    public bool Jet => Role is "engine" or "thruster" or DriveUnitRole || Craft;

    /// <summary>Whether the part is a main engine, drawn with a bell's plume: an engine or a drive unit.</summary>
    public bool MainEngine => Role is "engine" or DriveUnitRole;

    /// <summary>
    /// The power figures a part may carry whatever its role: <c>generation</c> (MW, a reactor's), <c>storage</c> (MJ,
    /// a battery's) and <c>torque</c> (kN·m, a gyro's, which draws its <c>power</c> figure). A module of that role has
    /// its own; a command part may have them built in. <see cref="PartDrives"/> reads them from any part alike.
    /// </summary>
    public static readonly string[] PowerFigures = ["generation", "storage", "torque"];

    internal bool Allows(int steps) => Length is { } l ? steps >= l.MinSteps && steps <= l.MaxSteps : steps == 0;

    /// <summary>What the outer box faces accept independently of authored nodes.</summary>
    public string Faces { get; init; } = "none";

    /// <summary>A seat that can itself be mounted on a round part.</summary>
    public bool Plate { get; init; }

    // Only parent targets include faces. Child sockets always index the authored nodes alone.
    internal ImmutableArray<string> FaceIds { get; init; } = [];
    internal int TargetCount => Nodes.Length + FaceIds.Length;
    internal string TargetId(int index) => index < Nodes.Length ? Nodes[index].Id : FaceIds[index - Nodes.Length];

    internal int TargetIndex(string? id)
    {
        if (id == null || !id.StartsWith("face:", StringComparison.Ordinal)) return Index(id);
        int face = FaceIds.IndexOf(id);
        return face < 0 ? -1 : Nodes.Length + face;
    }

    internal int Index(string? id)
    {
        for (int i = 0; i < Nodes.Length; i++)
            if (Nodes[i].Id == id) return i;
        return -1;
    }

    /// <summary>
    /// What the player may choose for each placed part of this kind, ordered by identifier. Every size of a part
    /// declares the same ones.
    /// </summary>
    public ImmutableArray<PartOption> Options { get; init; } = [];

    /// <summary>The place of an option among this part's, or -1 when it has no such option.</summary>
    public int Option(string? id)
    {
        for (int i = 0; i < Options.Length; i++)
            if (Options[i].Id == id) return i;
        return -1;
    }

    /// <summary>
    /// A placed part's choices as one byte an option, in the options' order: the place of the chosen choice, zero
    /// for the first. False for an option or a choice this part does not declare.
    /// </summary>
    internal bool TryChoose(PartChoices choices, out uint word)
    {
        word = 0;
        foreach (ref readonly var item in choices.Items)
        {
            int option = Option(item.Option);
            int choice = option < 0 ? -1 : Options[option].Index(item.Choice);
            if (choice < 0) return false;
            word |= (uint)choice << (8 * option);
        }
        return true;
    }

    /// <summary>
    /// The choices a word of bytes stands for, in the form a tree keeps them: only what is not an option's first
    /// choice. False for a byte past this part's options or past an option's choices.
    /// </summary>
    internal bool TryChoices(uint word, out PartChoices choices)
    {
        choices = default;
        for (int option = 0; option < PartOption.Limit; option++)
        {
            int choice = (int)(word >> (8 * option)) & 0xFF;
            if (choice == 0) continue;
            if (option >= Options.Length || choice >= Options[option].Choices.Length) return false;
            choices = choices.With(Options[option].Id, Options[option].Choices[choice]);
        }
        return true;
    }

    /// <summary>
    /// Of another part's choices, those this part has too: what a part keeps when it is swapped for another variant.
    /// </summary>
    internal PartChoices Keep(PartChoices choices)
    {
        uint word = 0;
        foreach (ref readonly var item in choices.Items)
        {
            int option = Option(item.Option);
            int choice = option < 0 ? -1 : Options[option].Index(item.Choice);
            if (choice > 0) word |= (uint)choice << (8 * option);
        }
        TryChoices(word, out var kept);
        return kept;
    }

    internal ResolvedPart Resolve(int steps, uint options = 0) => new(this, steps, checked((Length?.StepMm ?? 0) * steps), options);

    /// <summary>A placed part of this kind at its length and with its choices; a choice this part has not is left out.</summary>
    internal ResolvedPart Resolve(in PartInstance part)
    {
        TryChoose(Keep(part.Options), out uint word);
        return Resolve(part.Steps, word);
    }

    /// <summary>Resolves this part at its default length (its minimum steps, or zero for a fixed-length part).</summary>
    public ResolvedPart ResolveDefault() => Resolve(Length?.MinSteps ?? 0);
}

/// <summary>Validated geometry and figures evaluated from the same length, without temporary arrays.</summary>
public readonly struct ResolvedPart
{
    internal ResolvedPart(PartDefinition definition, int steps, int length, uint options = 0)
        => (Definition, Steps, LengthMm, Options) = (definition, steps, length, options);

    /// <summary>The size-specific source of the part's geometry.</summary>
    public PartDefinition Definition { get; }
    /// <summary>Zero for an authored part.</summary>
    public int Steps { get; }
    /// <summary>The displacement of end anchors along Z.</summary>
    public int LengthMm { get; }
    /// <summary>
    /// What was chosen for the part's options, one byte each in the order of <see cref="PartDefinition.Options"/>:
    /// the place of the choice among the option's, so zero for a part nobody changed.
    /// </summary>
    public uint Options { get; }

    /// <summary>
    /// <see cref="Options"/> with only the choices that change the part's model (<see cref="PartOption.Shows"/>):
    /// two placed parts of one definition and length with the same figure here are drawn by one model.
    /// </summary>
    public uint Look
    {
        get
        {
            if (Options == 0) return 0;
            uint look = 0;
            var options = Definition.Options;
            for (int i = 0; i < options.Length; i++)
                if (PartOption.Shows(options[i].Id)) look |= Options & (0xFFu << (8 * i));
            return look;
        }
    }

    /// <summary>The place of what was chosen for the option at this place among the part's.</summary>
    public int Choice(int option) => (int)(Options >> (8 * option)) & 0xFF;

    /// <summary>The identifier of what was chosen for an option, or null for an option the part has not.</summary>
    public string? Chosen(string option)
    {
        int index = Definition.Option(option);
        return index < 0 ? null : Definition.Options[index].Choices[Choice(index)];
    }

    /// <summary>Whether this choice was made for this option. Never for an option or a choice the part has not.</summary>
    public bool Chose(string option, string choice) => Chosen(option) == choice;

    /// <summary>Returns a joining frame's local data at this length.</summary>
    public PartNode Node(int index)
    {
        if (index >= Definition.Nodes.Length) return PartFaces.Node(this, index - Definition.Nodes.Length);
        var n = Definition.Nodes[index];
        return n with { At = n.At.Expand(LengthMm) };
    }

    /// <summary>Returns an expanded local collision box.</summary>
    public PartCollider Box(int index)
    {
        var b = Definition.Boxes[index];
        return b with { Min = b.Min.Expand(LengthMm), Max = b.Max.Expand(LengthMm) };
    }

    /// <summary>Returns zero for a capability the part lacks.</summary>
    public double Figure(string id) => Definition.Figures.TryGetValue(id, out var f) ? f.Fixed + Steps * f.PerStep : 0;
}

/// <summary>Admission budgets for a single design.</summary>
public readonly record struct PartLimits(int MaxParts, int MaxDepth, int MaxBoxes, int MaxBoxesPerPart,
    int MaxBytes, int MaxJsonBytes, int MaxExtentMm);

/// <summary>A joining class and the number of slots in each alternative module layout.</summary>
public sealed record PartSize(int WidthMm, ImmutableDictionary<string, int> Fits)
{
    /// <summary>
    /// The impulse in tonne metres per second a joint of this class holds in a crash before it breaks
    /// (<see cref="PartJoints"/>). Zero in a catalogue that names none, whose joints never break; the game's own
    /// catalogue must name one for every class (<see cref="GameContent.Load(string, string)"/>).
    /// </summary>
    public double JointStrength { get; init; }
}

/// <summary>Shared part data. Stable ordinals depend only on identifiers, never on file order.</summary>
public sealed class PartCatalog
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter<BlockFacing>(JsonNamingPolicy.CamelCase, false), new JsonStringEnumConverter<ModuleQuality>(null, false), new JsonStringEnumConverter<PartJoin>(JsonNamingPolicy.CamelCase, false) }
    };

    private sealed record FileData(PartLimits Limits, ImmutableDictionary<string, PartSize> Sizes,
        ImmutableArray<string> Ores, ImmutableArray<PartDefinition> Parts, double HullPerTonne = 0, PartShieldGrid? ShieldGrid = null);

    /// <summary>Grid levels and work limits used for both intact and damaged shells.</summary>
    public PartShieldGrid ShieldGrid { get; }

    /// <summary>Bounds checked before allocating or expanding a design.</summary>
    public PartLimits Limits { get; }
    /// <summary>Joining widths and bay capacities keyed by class name.</summary>
    public ImmutableDictionary<string, PartSize> Sizes { get; }

    /// <summary>
    /// The hit points a part has for each tonne of its dry mass (<c>hullPerTonne</c>), before the world's hull
    /// strength. Zero in a catalogue that names none: its parts can be laid out and drawn, and a ship of them is
    /// refused as a hull (<see cref="HullDesign.OfParts"/>). A stand-in until parts have hit points of their own.
    /// </summary>
    public double HullPerTonne { get; }
    /// <summary>
    /// The longest reach a part's sensor may be given, in kilometres. A server and a client each size what they
    /// keep of the gas around a sensor by the longest reach in the catalogue (<see cref="SensorReach"/>). The cache
    /// refuses a reach over eight sectors (160 km at the smallest size, 20 km), but its memory grows with the cube of
    /// the sectors it reaches: this figure is a conservative memory cap well inside that limit, not the limit.
    /// </summary>
    public const double MaxSensorKilometres = 100;

    /// <summary>
    /// The most sectors a drive may reach. A drive's range is a figure in sectors, and a hull's reach in metres is
    /// that times the world's sector size in single precision (<see cref="PartHull.Figures"/>): this keeps the product
    /// finite, with half the float range to spare, at the widest sector the world can have
    /// (<see cref="RockIndex.MaxSectorSize"/>, which also covers the 160 km the sector size setting allows).
    /// </summary>
    public const double MaxFtlSectors = float.MaxValue / 2 / RockIndex.MaxSectorSize;

    /// <summary>The longest reach of any part's sensor in this catalogue, in metres; zero when no part has one.</summary>
    public double SensorReach { get; }

    /// <summary>Supported configurations ordered by type and size identifier.</summary>
    public ReadOnlySpan<PartDefinition> Parts => _parts;

    private readonly PartDefinition[] _parts;
    private readonly Dictionary<(string, string), int> _indices = new();

    internal int Index(string id, string size) => _indices.GetValueOrDefault((id, size), -1);

    /// <summary>Reads and validates shared content before any design can refer to it.</summary>
    public static PartCatalog Load(string json, CargoCatalog? cargo = null)
    {
        try
        {
            return new(JsonSerializer.Deserialize<FileData>(json, Json) ?? throw new InvalidDataException("Missing catalogue."), cargo);
        }
        catch (Exception e) when (e is JsonException or OverflowException)
        {
            throw new InvalidDataException("Invalid part catalogue.", e);
        }
    }

    public CargoCatalog? Cargo { get; }

    private PartCatalog(FileData file, CargoCatalog? cargo)
    {
        Cargo = cargo;
        Limits = file.Limits;
        ShieldGrid = file.ShieldGrid ?? PartShieldGrid.Default;
        ShieldGrid.Validate();
        Sizes = file.Sizes;
        HullPerTonne = file.HullPerTonne;
        if (!(HullPerTonne >= 0 && HullPerTonne <= 1e6))
            throw new InvalidDataException("Invalid hit points for each tonne.");
        if (Limits.MaxParts is < 1 or > ushort.MaxValue || Limits.MaxDepth < 1 || Limits.MaxBoxes < 1 ||
            Limits.MaxBoxesPerPart < 1 || Limits.MaxBytes < 1 || Limits.MaxJsonBytes < 1 || Limits.MaxExtentMm < 1 ||
            file.Parts.Length is < 1 or > ushort.MaxValue || Sizes.Count == 0 ||
            file.Ores.Any(string.IsNullOrWhiteSpace) || file.Ores.Distinct().Count() != file.Ores.Length)
            throw new InvalidDataException("Invalid part limits, sizes or ores.");
        foreach (var (id, size) in Sizes)
            if (string.IsNullOrWhiteSpace(id) || size is null || size.WidthMm <= 0 || !(size.JointStrength >= 0 && size.JointStrength <= 1e9) ||
                size.Fits.Any(f => !Sizes.TryGetValue(f.Key, out var module) || module is null ||
                    module.WidthMm > size.WidthMm || f.Value <= 0))
                throw new InvalidDataException("Invalid size or bay layout.");

        if (file.Parts.Any(p => p is null)) throw new InvalidDataException("Missing part.");
        _parts = file.Parts.OrderBy(p => p.Id, StringComparer.Ordinal).ThenBy(p => p.Size, StringComparer.Ordinal).ToArray();
        for (int i = 0; i < Parts.Length; i++)
        {
            var p = Parts[i];
            if (!_indices.TryAdd((p.Id, p.Size), i) || (i > 0 && Parts[i - 1].Id == p.Id &&
                (Parts[i - 1].Role != p.Role || Parts[i - 1].Variant != p.Variant)))
                throw new InvalidDataException($"Inconsistent or duplicate part {p.Id}.");
            Check(p, file.Ores);
            _parts[i] = p with
            {
                Nodes = p.Nodes.OrderBy(n => n.Id, StringComparer.Ordinal)
                    .Select(n => n with { PlatesOnly = n.Kind == PartJoin.Surface && p.Faces == "plates" }).ToImmutableArray(),
                FaceIds = Enumerable.Range(0, p.Boxes.Length * 6).Select(f => $"face:{f / 6}:{f % 6}").ToImmutableArray()
            };
            // Options are named by their place in a tree's records, so their order is the identifiers' too.
            PartOption.Check(p.Options, p.Id);
            PartOption.CheckMeaning(p);
            _parts[i] = _parts[i] with { Options = p.Options.OrderBy(o => o.Id, StringComparer.Ordinal).ToImmutableArray() };
            if (i > 0 && Parts[i - 1].Id == p.Id && !PartOption.Same(Parts[i - 1].Options, Parts[i].Options))
                throw new InvalidDataException($"The sizes of {p.Id} differ in their options.");
            // A figure is affine in the length, so the longest reach of a part is at one of its two ends.
            SensorReach = Math.Max(SensorReach, 1000 * Math.Max(
                p.Resolve(p.Length?.MinSteps ?? 0).Figure(PartDefinition.SensorFigure),
                p.Resolve(p.Length?.MaxSteps ?? 0).Figure(PartDefinition.SensorFigure)));
        }
    }

    private void Check(PartDefinition p, ImmutableArray<string> ores)
    {
        if (string.IsNullOrWhiteSpace(p.Id) || string.IsNullOrWhiteSpace(p.Role) || string.IsNullOrWhiteSpace(p.Variant) ||
            !Sizes.TryGetValue(p.Size, out var size) || p.Boxes.Length < 1 || p.Boxes.Length > Limits.MaxBoxesPerPart ||
            p.Faces is not ("none" or "all" or "plates") ||
            p.Plate && (p.Faces != "all" || !p.Nodes.Any(n => n.OnSurface)) ||
            p.Nodes.Length + 6L * p.Boxes.Length > ushort.MaxValue || p.Nodes.Select(n => n.Id).Distinct().Count() != p.Nodes.Length ||
            p.Length is { } l && (l.MinSteps < 1 || l.MaxSteps < l.MinSteps || l.MaxSteps > ushort.MaxValue || l.StepMm <= 0))
            throw new InvalidDataException($"Invalid definition for {p.Id}.");

        if (p.Materials.Any(m => !ores.Contains(m.Key) || m.Value <= 0) || p.Materials.Values.Sum(v => (long)v) != 10000 ||
            p.Boxes.Any(b => b.MassShare <= 0) || p.Boxes.Sum(b => (long)b.MassShare) != 10000)
            throw new InvalidDataException($"Invalid mass shares for {p.Id}.");

        foreach (var n in p.Nodes)
            if (string.IsNullOrWhiteSpace(n.Id) || n.Id.StartsWith("face:", StringComparison.Ordinal) || !Sizes.ContainsKey(n.Size) || !n.Angles.Valid ||
                (p.Length is null && n.At.End) ||
                (n.OnSurface && n.Kind != PartJoin.Stack) || (n.Kind == PartJoin.Surface
                    ? n.HalfU <= 0 || n.HalfV <= 0 : n.HalfU != 0 || n.HalfV != 0) ||
                (n.Kind == PartJoin.Slot && (p.Role != "serviceBay" || !size.Fits.ContainsKey(n.Size))))
                throw new InvalidDataException($"Invalid node on {p.Id}.");
        if (p.Role == "serviceBay" && (size.Fits.Count == 0 ||
            size.Fits.Any(f => p.Nodes.Count(n => n.Kind == PartJoin.Slot && n.Size == f.Key) != f.Value)))
            throw new InvalidDataException($"Wrong slot count for {p.Id}.");

        // A craft part is the whole craft: no node, no free face, no length, no fuel (its jets run on power alone).
        if (p.Craft && (p.Nodes.Length != 0 || p.Faces != "none" || p.Plate || p.Length != null || p.Module != null || p.Fuel != null
            || !p.Options.IsDefaultOrEmpty))
            throw new InvalidDataException($"Invalid craft part {p.Id}.");
        bool drive = p.Jet;
        if (drive == p.Nozzles.IsDefaultOrEmpty || p.Fuel != null && !drive && !p.Tank ||
            drive && (p.Nozzles.Length > PartDrives.Limit || p.Nozzles.Any(n => !n.Angles.Valid || n.At.End && p.Length == null)))
            throw new InvalidDataException($"Invalid outlets or fuel for {p.Id}.");
        var fuel = p.Propellant;
        // A drive says which kind of jump it makes, and nothing else may: one kind a ship is asked of this.
        // The escape drone carries its own drive; no other craft does.
        if ((p.Role == "ftl") != (p.Jump != FtlKind.None) && !(p.Role == PartDefinition.EscapeDroneRole && p.Jump != FtlKind.None)
            || p.Drive is not null && p.Jump == FtlKind.None ||
            p.Charts && !p.Figures.ContainsKey(PartDefinition.SensorFigure))
            throw new InvalidDataException($"Invalid drive or sensor for {p.Id}.");

        // All anchors and figures are affine in length, so both endpoints bound every allowed expansion.
        int[] ends = [p.Length?.MinSteps ?? 0, p.Length?.MaxSteps ?? 0];
        // The trees' extent limit holds boxes only. An outlet in or on one box at both ends is in it at every
        // length between, so its lever cannot outgrow the ship.
        if (drive && p.Nozzles.Any(n => !p.Boxes.Any(b => ends.All(steps => Holds(b, n.At, p.Resolve(steps).LengthMm)))))
            throw new InvalidDataException($"Outlet outside the boxes of {p.Id}.");

        static bool Holds(PartCollider box, PartPoint point, int length)
        {
            var (lo, hi, at) = (box.Min.Expand(length), box.Max.Expand(length), point.Expand(length));
            return at.X >= lo.X && at.X <= hi.X && at.Y >= lo.Y && at.Y <= hi.Y && at.Z >= lo.Z && at.Z <= hi.Z;
        }

        foreach (int steps in ends)
        {
            var part = p.Resolve(steps);
            // Individual masses must fit flight's range. This also leaves room for the full
            // tree's moments and the torque solve in double precision at any admitted extent.
            // A laser, a hopper and a bin are their roles and nothing else is: whoever asks a design for its mining
            // parts asks these, and a role without its data would be a part that looks the part and does nothing.
            if ((p.Role == "miningLaser") != (p.Laser != null) || p.Laser is { } laser && (p.Boxes.Length != 1 || !laser.Valid)
                || (p.Role == "oreHopper") != (p.Hopper != null) || p.Hopper is { } hopper && !hopper.Valid(p)
                || (p.Role == "oreBin") != p.Figures.ContainsKey(PartMining.OreFigure)
                || p.Role == "oreBin" && (p.Boxes.Length != 1 || part.Figure(PartMining.OreFigure) is not (>= 0.001 and <= PartMining.MaxOreTonnes)))
                throw new InvalidDataException($"Invalid mining data for {p.Id}.");
            // A drone bay, a module scanner and a sensor mast are their roles too: a bay is found by its figures, a
            // scanner's family is its role, and a mast that sensed nothing would be a part that only looks the part.
            if ((p.Role == "droneBay") != (p.Bay != null) || p.Bay is { } bay && !bay.Valid(p)
                || (PartScanner.FamilyOf(p.Role) != ModuleFamily.None) != (p.Scanner != null) || p.Scanner is { } scanner && !scanner.Valid(p)
                || p.Role == "sensorMast" && !p.Figures.ContainsKey(PartDefinition.SensorFigure))
                throw new InvalidDataException($"Invalid drone bay, scanner or mast data for {p.Id}.");
            if ((p.Role == "cargoRack") != (p.Rack != null) || (p.Role == "tractorBeam") != (p.Tractor != null)
                || p.Rack is { } rack && !rack.Valid(part)
                || p.Tractor is { } beam && (p.Boxes.Length != 1 || !(beam.Range is > 0 and <= 1000 && beam.Acceleration is > 0 and <= 100
                    && beam.MaxMass is > 0 and <= 100000000 && beam.BasePower is > 0 and <= 10000 && beam.PowerPerTonne is >= 0 and <= 10000))
                || part.Figure("mass") is < float.Epsilon or > float.MaxValue ||
                p.Tank && part.Figure("capacity") is < float.Epsilon or > float.MaxValue / 65536d / 1000d ||
                drive && (!Rated("thrust") || !Rated("power") ||
                    (fuel == FuelKind.None ? part.Figure("burn") != 0 : !Rated("burn"))) ||
                p.Role == "shield" && (!Rated("shield") || !Rated("shieldRecharge") || !Rated("power")) ||
                // A gyro's torque draws its power figure, so a jet, whose power figure is its own draw, has none.
                // A craft part is the exception: it is checked whole below, and its idle draw is a figure of its own.
                !p.Craft && (p.Role == "gyro" || p.Figures.ContainsKey("torque")) && (!Rated("torque") || !Rated("power") || drive || p.Scanner != null) ||
                !p.Craft && (p.Role == "battery" || p.Figures.ContainsKey("storage")) && !Rated("storage") ||
                !p.Craft && (p.Role == "reactor" || p.Figures.ContainsKey("generation")) && !Rated("generation") ||
                p.Craft && (!Rated("torque") || !Rated("generation") || !Rated("storage")
                    || p.Figures.ContainsKey("shield") != p.Figures.ContainsKey("shieldRecharge") || p.Figures.ContainsKey("shield") != p.Figures.ContainsKey("shieldPower")
                    || p.Figures.ContainsKey("shield") && (!Rated("shield") || !Rated("shieldRecharge") || !Rated("shieldPower"))
                    || p.Figures.ContainsKey("idlePower") && part.Figure("idlePower") is < 0 or > float.MaxValue / 65536d) ||
                (p.Role == "ftl" || p.Jump != FtlKind.None) && (!Rated(PartDefinition.FtlPowerFigure) || part.Figure(PartDefinition.FtlRangeFigure) is not (>= float.Epsilon and <= MaxFtlSectors)) ||
                p.Figures.ContainsKey(PartDefinition.SensorFigure) && part.Figure(PartDefinition.SensorFigure) is not (>= 0.001 and <= MaxSensorKilometres) ||
                p.Figures.Any(f => string.IsNullOrWhiteSpace(f.Key) ||
                !double.IsFinite(part.Figure(f.Key)) || (p.Length is null && f.Value.PerStep != 0)))
                throw new InvalidDataException($"Invalid figures for {p.Id}.");
            // Even a tree full of the same module must fit the single-precision flow totals.
            bool Rated(string name) => part.Figure(name) is >= float.Epsilon and <= float.MaxValue / 65536d;
            // Expanding every node here catches an overflowing offset even on an unused face.
            for (int i = 0; i < p.Nodes.Length; i++) _ = part.Node(i);
            for (int i = 0; i < p.Boxes.Length; i++)
            {
                var b = part.Box(i);
                if (b.Min.X >= b.Max.X || b.Min.Y >= b.Max.Y || b.Min.Z >= b.Max.Z ||
                    p.Length is null && (p.Boxes[i].Min.End || p.Boxes[i].Max.End))
                    throw new InvalidDataException($"Invalid box on {p.Id}.");
            }
        }
    }
}
