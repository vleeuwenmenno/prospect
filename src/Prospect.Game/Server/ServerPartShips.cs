using Prospect.Game.Persistence;
using Prospect.Game.World;

namespace Prospect.Game.Server;

/// <summary>Which ship a server gives a new owner (<see cref="ServerConfig.FirstShip"/>).</summary>
public enum FirstShipChoice : byte
{
    /// <summary>The content's starting ship (<see cref="GameContent.Starter"/>): what every game gives.</summary>
    Starter,

    /// <summary>The content's example ship (<see cref="GameContent.PartShip"/>): tests and scripted captures.</summary>
    Example,
}

// Ships built of parts as hulls in play (docs/roadmap/ships-rework.md, "Into play: stages").
public sealed partial class ServerHost
{
    /// <summary>
    /// The design number of the ship every new owner starts in: the starting ship in every game, the example ship
    /// only where a test or a scripted capture asked (<see cref="ServerConfig.FirstShip"/>).
    /// A part ship is a hull like any other: made by <see cref="CreateHull"/>, stepped by the one field, seen through
    /// <see cref="MaySeeHull"/>, saved and loaded with the world, edited as parts by the player who flies it
    /// (<see cref="BeginEdit"/>, <see cref="ReplacePartHull"/>), repaired as the design it has
    /// (<see cref="RepairEdit"/>), and taken apart by its tree when it loses a part (<see cref="SplitWreckage"/>).
    /// </summary>
    private readonly int _firstShip;

    /// <summary>The design a new owner's first ship is of.</summary>
    private int FirstShip => _firstShip;

    /// <summary>
    /// The content's example ship. Throws <see cref="InvalidDataException"/> when the content names none.
    /// </summary>
    private static PartShipFile ExampleShip(GameContent content) =>
        content.PartShip ?? throw new InvalidDataException("fleet.json names no part ship (partShip).");

    /// <summary>
    /// A saved world's content with a ship of parts in its catalogue, and the ship's number there. A world that has
    /// the ship already, byte for byte, keeps it where it is: it is found, never added twice. Otherwise it goes in at
    /// the end, through the one validator, and no design the world has changes its number. A ship file that was
    /// changed since is another design, and the hulls of the old one keep theirs.
    /// Throws <see cref="InvalidDataException"/> when the catalogue is full.
    /// </summary>
    private static GameContent WithWorldPartShip(GameContent restored, WorldSnapshot world, PartShipFile ship, out int number)
    {
        var bytes = restored.PartShipBytes(ship);
        for (var i = 0; i < world.DesignCount; i++)
        {
            if (!bytes.AsSpan().SequenceEqual(world.Designs[i]))
                continue;
            number = i;
            return restored;
        }

        if (restored.Designs.Length >= SaveLimits.MaxDesigns)
            throw new InvalidDataException("The saved world's design catalogue is full: it cannot take the ship of parts.");
        number = restored.Designs.Length;
        return restored.WithPartShip(ship);
    }
}
