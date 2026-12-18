namespace Prospect.Game.Server;

// Ships built of parts as hulls in play, stage one (docs/roadmap/ships-rework.md, "Into play: stages").
public sealed partial class ServerHost
{
    /// <summary>
    /// The design number of the example part ship every player starts in, or -1 on a server without part ships
    /// (<see cref="ServerConfig.PartShips"/>). A part ship is a hull like any other: made by <see cref="CreateHull"/>,
    /// stepped by the one field, seen through <see cref="MaySeeHull"/>. What it cannot do yet is refused where it is
    /// asked for: an edit or a repair (<see cref="BeginEdit"/>), breaking up (<see cref="SplitWreckage"/>), and a
    /// place in a saved world (the constructor).
    /// </summary>
    private readonly int _partShip = -1;
}
