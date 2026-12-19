namespace Prospect.Game.World;

using static PartPose;

/// <summary>One immutable layout per tree. The pilot's direct groups use the intact dry centre. A jet's turn is the
/// unit moment it gives about that centre, or nothing when it has no lever to speak of.</summary>
internal sealed class PartDrives
{
    internal const int Limit = PartAdmission.MaxNozzles;

    /// <summary>The least lever about the dry centre, as a share of the longest in the layout, with which a nozzle
    /// answers a turn key while the computer is off. Any centred engine misses that centre by millimetres, and a
    /// turn key must not light it. A constant and not a figure in <c>blocks.json</c> while no hull in play flies by
    /// parts: that file is in the content identity, so a new figure there refuses every saved world for nothing.</summary>
    internal const double LeastLever = .02;

    internal readonly record struct Jet(int Owner, Double3 Position, Double3 Push, Double3 Turn,
        double Thrust, FuelKind Fuel, double Burn, double Power);

    internal readonly record struct Module(int Owner, double Torque, double Power, double Generation, double Storage,
        double Shield = 0, double Recharge = 0, double ShieldPower = 0);

    /// <summary>A jump drive: its part, the kind of jump, megawatts it takes in while charging and its reach in sectors.</summary>
    internal readonly record struct Drive(int Owner, FtlKind Kind, double Power, double Sectors);

    /// <summary>A part that senses: its part and how far, in metres. Whether it charts is the part's own <c>Charts</c> flag, read where the stand-in block is made.</summary>
    internal readonly record struct Sensor(int Owner, double Reach);

    /// <summary>A module scanner: its part and the figures every scan rule reads. Its family is its part's role.</summary>
    internal readonly record struct Scanner(int Owner, ModuleSpec Spec);

    internal readonly PartTree Tree;
    internal readonly Jet[] Jets;
    internal readonly DesignTank[] Tanks;
    internal readonly Module[] Modules;

    /// <summary>The tree's jump drives, in part order. Admission holds them to one kind.</summary>
    internal readonly Drive[] Ftl;

    /// <summary>The tree's sensing parts, in part order: any part whose catalogue entry has a <c>sensor</c> figure.</summary>
    internal readonly Sensor[] Sensors;

    /// <summary>The tree's module scanners, in part order. Admission holds its locators to one kind.</summary>
    internal readonly Scanner[] Scanners;

    /// <summary>
    /// Whether the pilot's flight computer switch reaches this ship (<see cref="FlightInput.ComputerOff"/>): every
    /// ship of parts but a drone. A drone is a craft of one part, flown with its computer on, as the drone of blocks
    /// it replaced was.
    /// </summary>
    internal readonly bool Switch = true;

    internal PartDrives(PartTree tree)
    {
        Tree = tree;
        var dry = default(PartMass);
        for (int i = 0; i < tree.Parts.Length; i++)
        {
            ref readonly var part = ref tree.Resolved[i];
            dry = dry.Merge(PartMass.Unit(part, tree.Poses[i]).Scale(part.Figure("mass")));
        }

        var jets = new List<Jet>();
        var tanks = new List<DesignTank>();
        var modules = new List<Module>();
        var ftl = new List<Drive>();
        var sensors = new List<Sensor>();
        var scanners = new List<Scanner>();
        for (int i = 0; i < tree.Parts.Length; i++)
        {
            ref readonly var part = ref tree.Resolved[i];
            var definition = part.Definition;
            var reach = 1000 * part.Figure(PartDefinition.SensorFigure);
            if (reach > 0) sensors.Add(new(i, reach));
            if (definition.Scanner is { } scanner)
            {
                scanners.Add(new(i, scanner.Spec(definition)));
                // What a scanner draws while it only stands by, as a block ship's scanner mount does.
                if (part.Figure("power") > 0) modules.Add(new(i, 0, part.Figure("power"), 0, 0));
            }
            if (definition.Tank)
                tanks.Add(new(i, definition.Propellant, (float)(1000 * part.Figure("capacity"))));
            // A reactor, a battery and a gyro carry these figures, and so may a command part that has them built in:
            // one module a part, read the same whatever its role. A gyro's draw is its power figure.
            double generation = part.Figure("generation"), storage = part.Figure("storage"), torque = part.Figure("torque");
            // A craft part's figures go in the one module of its own case below.
            if (!definition.Craft && (generation > 0 || storage > 0 || torque > 0))
                modules.Add(new(i, torque, torque > 0 ? part.Figure("power") : 0, generation, storage));
            switch (definition.Role)
            {
                case "ftl":
                    ftl.Add(new(i, definition.Jump, part.Figure(PartDefinition.FtlPowerFigure), part.Figure(PartDefinition.FtlRangeFigure)));
                    break;
                case "shield":
                    modules.Add(new(i, 0, 0, 0, 0, part.Figure("shield"), part.Figure("shieldRecharge"), part.Figure("power")));
                    break;
                case PartDefinition.EscapeDroneRole:
                case PartDefinition.WorkDroneRole:
                    // A craft of one part: what its gyros, reactor, battery and emitter give, in one module, and its
                    // drive if it has one. Its jets are read below, as any jet's.
                    Switch = false;
                    modules.Add(new(i, part.Figure("torque"), part.Figure("idlePower"), part.Figure("generation"), part.Figure("storage"),
                        part.Figure("shield"), part.Figure("shieldRecharge"), part.Figure("shieldPower")));
                    if (definition.Jump != FtlKind.None)
                        ftl.Add(new(i, definition.Jump, part.Figure(PartDefinition.FtlPowerFigure), part.Figure(PartDefinition.FtlRangeFigure)));
                    break;
            }
            if (definition.Jet)
            {
                if (jets.Count + definition.Nozzles.Length > Limit)
                    throw new ArgumentException("Too many independent nozzles for part flight.", nameof(tree));
                foreach (var nozzle in definition.Nozzles)
                {
                    var at = nozzle.At.Expand(part.LengthMm).Metres;
                    var pose = tree.Poses[i].Compose(Frame(at, nozzle.Angles));
                    var push = pose.Z * -1;
                    // The moment at unit thrust for now. Its share needs the longest of them all.
                    jets.Add(new(i, pose.Origin, push, Cross(pose.Origin - dry.Center, push),
                        part.Figure("thrust"), definition.Propellant, part.Figure("burn"), part.Figure("power")));
                }
            }
        }
        Jets = jets.ToArray();
        double longest = 1e-12;
        foreach (var jet in Jets) longest = Math.Max(longest, jet.Turn.Length);
        foreach (ref var jet in Jets.AsSpan())
        {
            var length = jet.Turn.Length;
            jet = jet with { Turn = length > longest * LeastLever ? jet.Turn * (1 / length) : default };
        }
        Tanks = tanks.ToArray();
        Modules = modules.ToArray();
        Ftl = ftl.ToArray();
        Sensors = sensors.ToArray();
        Scanners = scanners.ToArray();
    }
}
