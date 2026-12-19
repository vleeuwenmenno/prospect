using System.Numerics;
using Prospect.Game.World;

namespace Prospect.Game.Server;

public sealed partial class ServerHost
{
    private int _scriptedExhaustShield;
    private int _scriptedEscorts;
    private bool _escortsAsFirstShip;

    // Hold two real hulls beside one another for repeatable exhaust captures. Thrust and fuel still use normal flight.
    private void TickScriptedExhaustShield()
    {
        if (_scriptedExhaustShield == 0) return;
        foreach (var connection in _connections)
        {
            if (connection.State != ConnectionState.Active) continue;
            var own = connection.Hull.Index;
            ref var source = ref _hulls.State(own);
            source.Position = Galaxy.CenterOf(_spawnSector);
            source.Velocity = Vector3.Zero;
            source.Orientation = Quaternion.Identity;
            source.AngularVelocity = Vector3.Zero;
            var (nearLow, nearHigh) = ExhaustBounds(_content.Designs[_hulls.Info(own).Design]);
            for (var i = 0; i < _hulls.Slots; i++)
            {
                if (i == own || !_hulls.IsAliveAt(i) || _hulls.Info(i).Owner != connection.PlayerId) continue;
                // Box beside box with a short gap: behind the source for its engines, left of it for its right thrust.
                // Measured from the blocks' or parts' bounds in the hull's frame, not from the size: a ship of parts
                // has its origin at its command part, far from the middle of its box.
                var (farLow, farHigh) = ExhaustBounds(_content.Designs[_hulls.Info(i).Design]);
                ref var target = ref _hulls.State(i);
                target.Position = source.Position + (_scriptedExhaustShield == 2
                    ? new Vector3(nearLow.X - farHigh.X - 1f, 0, 0)
                    : new Vector3(0, 0, nearHigh.Z - farLow.Z + 0.8f));
                target.Velocity = Vector3.Zero;
                target.Orientation = Quaternion.Identity;
                target.AngularVelocity = Vector3.Zero;
                break;
            }
        }
    }

    /// <summary>The corners of the box round a design's blocks or parts, in the hull's frame.</summary>
    private static (Vector3 Low, Vector3 High) ExhaustBounds(HullDesign design)
    {
        var low = new Vector3(float.MaxValue);
        var high = new Vector3(float.MinValue);
        for (var b = 0; b < design.BlockCount; b++)
        {
            low = Vector3.Min(low, design.BlockOffsets[b] - design.BlockHalfExtents[b]);
            high = Vector3.Max(high, design.BlockOffsets[b] + design.BlockHalfExtents[b]);
        }
        return (low, high);
    }
}
