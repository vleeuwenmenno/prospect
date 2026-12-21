using System.Numerics;
using Prospect.Game.World;

namespace Prospect.Game.Server;

public sealed partial class ServerHost
{
    private float? _scriptedRamSpeed;
    private bool _scriptedRamPlaced;
    private float? _scriptedRamShipSpeed;

    /// <summary>
    /// Four seconds in, a wreck of the flown ship's design is put 60 m off its right side, nose on to the ship's mass
    /// centre, and let go at the speed asked for. Ordinary flight and collision do the rest.
    /// </summary>
    private void TickScriptedRamShip(long tick)
    {
        if (_scriptedRamShipSpeed is not { } speed || tick < 4f / HullSim.Dt) return;
        foreach (var connection in _connections)
        {
            if (connection.State != ConnectionState.Active || _hulls.Info(connection.Hull.Index).EscapeDrone) continue;
            var state = _hulls.State(connection.Hull.Index);
            var design = _hulls.Info(connection.Hull.Index).Design;
            var across = HullRotation.Rotate(Vector3.UnitX, state.Orientation);
            var centre = state.Position + HullRotation.Rotate(_hulls.Flight(connection.Hull.Index).CenterOfMass, state.Orientation);
            var slot = CreateHull(0, design, centre + across * 60, fullTanks: true).Index;
            ref var info = ref _hulls.Info(slot);
            info.Wreck = true;
            info.WreckBorn = _tick;
            ref var rammer = ref _hulls.State(slot);
            rammer.Orientation = PartHull.Settle(state.Orientation * Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2));
            rammer.Velocity = state.Velocity - across * speed;
            _scriptedRamShipSpeed = null;
        }
    }

    private void TickScriptedRam(long tick)
    {
        if (_scriptedRamSpeed is not { } speed || tick < (_scriptedRamPlaced ? 6f : 3f) / HullSim.Dt) return;
        foreach (var connection in _connections)
        {
            if (connection.State != ConnectionState.Active) continue;
            var index = connection.Hull.Index;
            ref var state = ref _hulls.State(index);
            var sector = _rocks.Sector(_spawnSector);
            if (sector.AsteroidCount == 0) continue;
            var largest = 0;
            for (var i = 1; i < sector.AsteroidCount; i++)
                if (sector.Asteroids[i].Radius > sector.Asteroids[largest].Radius) largest = i;
            ref var rock = ref sector.Asteroids[largest];
            var direction = Vector3.UnitY;
            var surface = direction * (rock.Radius * AsteroidShape.RadiusAlong(rock.Shape, Vector3.Transform(direction, Quaternion.Conjugate(rock.Rotation))));
            var design = _content.Designs[_hulls.Info(index).Design];
            var bottom = float.PositiveInfinity;
            for (var b = 0; b < design.BlockCount; b++)
                bottom = Math.Min(bottom, design.BlockOffsets[b].Y - design.BlockHalfExtents[b].Y);
            var normal = Vector3.Transform(AsteroidShape.Normal(rock.Shape, Vector3.Transform(surface, Quaternion.Conjugate(rock.Rotation)), rock.Radius, 0.45f), rock.Rotation);
            state.Orientation = Quaternion.Normalize(new Quaternion(Vector3.Cross(Vector3.UnitY, normal), 1f + Vector3.Dot(Vector3.UnitY, normal)));
            state.AngularVelocity = Vector3.Zero;
            state.Position = Galaxy.CenterOf(_spawnSector) + rock.LocalPosition + surface + normal * (-bottom + (_scriptedRamPlaced ? -0.01f : 0.05f));
            state.Velocity = _scriptedRamPlaced ? -normal * speed : Vector3.Zero;
        }
        if (_scriptedRamPlaced) _scriptedRamSpeed = null;
        _scriptedRamPlaced = true;
    }
}
