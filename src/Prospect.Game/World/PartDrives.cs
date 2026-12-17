namespace Prospect.Game.World;

using static PartPose;

/// <summary>One immutable layout per tree. The pilot's direct groups use the intact dry centre.</summary>
internal sealed class PartDrives
{
    internal const int Limit = 128;

    internal readonly record struct Jet(int Owner, Double3 Position, Double3 Push, Double3 Turn,
        double Thrust, FuelKind Fuel, double Burn, double Power);

    internal readonly record struct Module(int Owner, double Torque, double Power, double Generation, double Storage);

    internal readonly PartTree Tree;
    internal readonly Jet[] Jets;
    internal readonly DesignTank[] Tanks;
    internal readonly Module[] Modules;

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
        for (int i = 0; i < tree.Parts.Length; i++)
        {
            ref readonly var part = ref tree.Resolved[i];
            var definition = part.Definition;
            switch (definition.Role)
            {
                case "tank":
                    tanks.Add(new(i, definition.Propellant, (float)(1000 * part.Figure("capacity"))));
                    break;
                case "gyro":
                    modules.Add(new(i, part.Figure("torque"), part.Figure("power"), 0, 0));
                    break;
                case "battery":
                    modules.Add(new(i, 0, 0, 0, part.Figure("storage")));
                    break;
                case "reactor":
                    modules.Add(new(i, 0, 0, part.Figure("generation"), 0));
                    break;
                case "engine":
                case "thruster":
                    if (jets.Count + definition.Nozzles.Length > Limit)
                        throw new ArgumentException("Too many independent nozzles for part flight.", nameof(tree));
                    foreach (var nozzle in definition.Nozzles)
                    {
                        var at = nozzle.At.Expand(part.LengthMm).Metres;
                        var pose = tree.Poses[i].Compose(Frame(at, nozzle.Angles));
                        var push = pose.Z * -1;
                        var arm = Cross(pose.Origin - dry.Center, push);
                        var length = arm.Length;
                        jets.Add(new(i, pose.Origin, push, length > 1e-12 ? arm * (1 / length) : default,
                            part.Figure("thrust"), definition.Propellant, part.Figure("burn"), part.Figure("power")));
                    }
                    break;
            }
        }
        Jets = jets.ToArray();
        Tanks = tanks.ToArray();
        Modules = modules.ToArray();
    }
}
