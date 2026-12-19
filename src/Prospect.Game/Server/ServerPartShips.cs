using Prospect.Game.Persistence;
using Prospect.Game.World;

namespace Prospect.Game.Server;

// Ships built of parts as hulls in play (docs/roadmap/ships-rework.md, "Into play: stages").
public sealed partial class ServerHost
{
    /// <summary>
    /// The design number of the example part ship every new player starts in, or -1 on a server that hands out none
    /// (<see cref="ServerConfig.PartShips"/>). A part ship is a hull like any other: made by <see cref="CreateHull"/>,
    /// stepped by the one field, seen through <see cref="MaySeeHull"/>, saved and loaded with the world, edited
    /// as parts by the player who flies it (<see cref="BeginEdit"/>, <see cref="ReplacePartHull"/>), repaired as
    /// the design it has (<see cref="RepairEdit"/>), and taken apart by its tree when it loses a part
    /// (<see cref="SplitPartWreckage"/>). What it cannot do is refused where it is asked for: becoming a ship of
    /// blocks, and every role a ship of blocks has that parts do not have yet.
    /// </summary>
    private readonly int _partShip = -1;

    /// <summary>The design a new owner's first ship is of: the part ship where the server hands them out, else the pod.</summary>
    private int FirstShip => _partShip >= 0 ? _partShip : _content.PodDesign;

    /// <summary>
    /// A saved world's content with the example part ship in its catalogue, and the ship's number there. A world
    /// that has the ship already, byte for byte, keeps it where it is: it is found, never added twice. Otherwise it
    /// goes in at the end, through the one validator, and no design the world has changes its number. A part file
    /// that was changed since is another design, and the hulls of the old one keep theirs.
    /// Throws <see cref="InvalidDataException"/> when the content names no part ship or the catalogue is full.
    /// </summary>
    private static GameContent WithWorldPartShip(GameContent restored, WorldSnapshot world, out int number)
    {
        var bytes = restored.PartShipBytes();
        for (var i = 0; i < world.DesignCount; i++)
        {
            if (!bytes.AsSpan().SequenceEqual(world.Designs[i]))
                continue;
            number = i;
            return restored;
        }

        if (restored.Designs.Length >= SaveLimits.MaxDesigns)
            throw new InvalidDataException("The saved world's design catalogue is full: it cannot take the part ship.");
        number = restored.Designs.Length;
        return restored.WithPartShip();
    }
}
