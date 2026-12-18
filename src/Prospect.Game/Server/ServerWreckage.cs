using System.Numerics;
using Prospect.Engine.Net;
using Prospect.Game.Protocol;
using Prospect.Game.World;

namespace Prospect.Game.Server;

public sealed partial class ServerHost
{
    private WreckSettingsMessage _wreckSettings;
    private long _wreckSettingsVersion = 1;
    private readonly HullConnectivity _wreckPieces = new(GeometryAdmission.MaxBlocks);

    private void TickWreckage()
    {
        foreach (var connection in _connections)
        {
            if (connection.State != ConnectionState.Active || !connection.CatalogueReady || connection.WreckSettingsVersion == _wreckSettingsVersion) continue;
            var writer = new NetWriter(_sendBuffer);
            _wreckSettings.Write(ref writer);
            if (connection.Transport.Send(connection.Peer, NetChannel.Reliable, writer.Written)) connection.WreckSettingsVersion = _wreckSettingsVersion;
        }
        var slots = _hulls.Slots;
        for (var i = 0; i < slots; i++)
        {
            if (!_hulls.IsAliveAt(i)) continue;
            var revision = _hulls.Revision(i);
            if (_hulls.Info(i).ConnectivityRevision == revision) continue;
            SplitWreckage(i);
        }
        for (var i = 0; i < _hulls.Slots; i++)
        {
            if (!_hulls.IsAliveAt(i) || !_hulls.Info(i).Wreck) continue;
            ref var info = ref _hulls.Info(i);
            var position = _hulls.State(i).Position;
            var near = false;
            foreach (var connection in _connections)
            {
                if (connection.State != ConnectionState.Active || !_hulls.IsAlive(connection.Hull)) continue;
                var delta = position.RelativeTo(_hulls.State(connection.Hull.Index).Position);
                if (delta.LengthSquared() <= _content.Exploration.SensorRadius * _content.Exploration.SensorRadius)
                { near = true; break; }
            }
            if (!near) info.WreckAge++;
            if (((long)_wreckSettings.Minutes * 3600) > 0 && info.WreckAge >= ((long)_wreckSettings.Minutes * 3600))
            { _hulls.Destroy(_hulls.HandleAt(i)); continue; }
            var sector = Galaxy.SectorOf(position);
            var newer = 0;
            for (var j = 0; j < _hulls.Slots; j++)
                if (_hulls.IsAliveAt(j) && _hulls.Info(j).Wreck && Galaxy.SectorOf(_hulls.State(j).Position) == sector
                    && (_hulls.Info(j).WreckBorn > info.WreckBorn || (_hulls.Info(j).WreckBorn == info.WreckBorn && _hulls.Info(j).Entity > info.Entity))) newer++;
            if (newer >= _wreckSettings.PerSector) _hulls.Destroy(_hulls.HandleAt(i));
        }
    }

    private void SplitWreckage(int index)
    {
        var source = _hulls.Info(index).BlockState;
        var designIndex = _hulls.Info(index).Design;
        var design = _content.Designs[designIndex];
        if (design.Parts is not null)
        {
            SplitPartWreckage(index, designIndex, design);
            return;
        }

        _wreckPieces.Find(design, _hulls.Blocks(index));
        if (_wreckPieces.Count == 0)
        {
            var pilot = PilotOf(_hulls.HandleAt(index));
            if (pilot is not null) LoseHull(pilot); else _hulls.Destroy(_hulls.HandleAt(index));
            return;
        }
        _field.Refit(index);
        var parent = _hulls.State(index);
        var parentCenter = _hulls.Flight(index).CenterOfMass;
        for (var piece = 0; piece < _wreckPieces.Count; piece++)
        {
            if (piece == _wreckPieces.Kept) continue;
            MakeWreck(index, designIndex, design, parent, parentCenter, _wreckPieces.Pieces, piece);
            for (var b = 0; b < design.BlockCount; b++)
                if (_wreckPieces.Pieces[b] == piece) _hulls.BlockStates.Lose(source, b);
        }
        _field.Refit(index);
        _hulls.State(index).Hull = (float)_hulls.BlockStates.HitTotal(source);
        _hulls.Info(index).ConnectivityRevision = _hulls.Revision(index);
    }

    /// <summary>
    /// A ship of parts that has lost a part comes apart by its tree (<see cref="PartBranches"/>): a lost part takes
    /// its branch with it, and each branch that left with live parts in it becomes one wreck, by the rule a block
    /// ship's pieces become wrecks (<see cref="MakeWreck"/>). The hull keeps what still hangs on its command part.
    /// A ship that has lost the command part itself has ended: every piece of it is a wreck, the hull is gone and
    /// its pilot is in the escape drone, as after any loss. A wreck has no command part and never ends that way: it
    /// keeps the piece with its lowest part, and is gone only with its last part.
    /// </summary>
    private void SplitPartWreckage(int index, byte designIndex, HullDesign design)
    {
        var source = _hulls.Info(index).BlockState;
        if (BlockSet.Count(_hulls.Blocks(index)) == 0)
        {
            EndHull(index);
            return;
        }

        _field.Refit(index);
        var branches = _field.Branches(index)!;
        if (branches.Count > 1 || branches.Kept < 0)
        {
            var parent = _hulls.State(index);
            var parentCenter = _hulls.Flight(index).CenterOfMass;
            var kept = branches.Kept;
            for (var piece = 0; piece < branches.Count; piece++)
                if (piece != kept) MakeWreck(index, designIndex, design, parent, parentCenter, branches.Pieces, piece);
            if (kept < 0)
            {
                // The pilot gets out where the command part was, which is at the head of what is now a wreck. A
                // drone leaves a lost hull at the hull's pivot and at half its speed; here that hull is still there
                // and still coming, so the drone would start inside its own wreck and be run down by it. It is set
                // its own reach beyond the middle of the lost command part, away from the rest of the ship, going
                // as that point of the ship went: clear of the wreck and drifting with it.
                var pilot = PilotOf(_hulls.HandleAt(index));
                EndHull(index);
                if (pilot is not null && _hulls.IsAlive(pilot.Hull) && _hulls.Info(pilot.Hull.Index).EscapeDrone)
                {
                    var place = design.BlockOffsets[0];
                    var away = place - parentCenter;
                    if (away.LengthSquared() > 1e-6f)
                        place += Vector3.Normalize(away) * _content.Designs[_content.DroneDesign].Flight.Radius;
                    ref var drone = ref _hulls.State(pilot.Hull.Index);
                    drone.Position = parent.Position + HullRotation.Rotate(place, parent.Orientation);
                    drone.Velocity = parent.Velocity + HullRotation.Rotate(
                        Vector3.Cross(parent.AngularVelocity, place - parentCenter), parent.Orientation);
                }

                return;
            }

            // The pieces that left are taken from the hull by the call a predicting client makes for its copy, so
            // both are left with the same parts, figures and velocity.
            _field.ShedBranches(index);
        }

        _hulls.State(index).Hull = (float)_hulls.BlockStates.HitTotal(source);
        _hulls.Info(index).ConnectivityRevision = _hulls.Revision(index);
    }

    /// <summary>The hull in a slot is gone: its pilot, if it has one, gets out in a drone where it was.</summary>
    private void EndHull(int index)
    {
        var pilot = PilotOf(_hulls.HandleAt(index));
        if (pilot is not null) LoseHull(pilot); else _hulls.Destroy(_hulls.HandleAt(index));
    }

    /// <summary>
    /// Makes a wreck of one piece of the hull in a slot: a hull of the same design with no owner and only that
    /// piece alive, with the hit points and the fuel the piece had, where the hull is and turning as it turns, its
    /// mass centre going as that point of the hull went. <paramref name="pieces"/> names each block's piece.
    /// <paramref name="parent"/> and <paramref name="parentCenter"/> are the hull's state and mass centre before any
    /// piece left. The oldest wrecks give way while the world is full; with no room left the piece is not made, and
    /// its blocks are simply lost when the caller takes them from the hull. Creating a hull can move the hull
    /// storage: hold no reference into it across this call.
    /// </summary>
    private void MakeWreck(int index, byte designIndex, HullDesign design, in HullState parent, Vector3 parentCenter, ReadOnlySpan<int> pieces, int piece)
    {
        // Keep the existing one-byte snapshot record budget and pre-sized hull storage bounded.
        while (_hulls.Count >= 255 || !HasRoom(1, design.BlockCount))
        {
            var oldest = -1;
            for (var candidate = 0; candidate < _hulls.Slots; candidate++)
                if (candidate != index && _hulls.IsAliveAt(candidate) && _hulls.Info(candidate).Wreck
                    && (oldest < 0 || _hulls.Info(candidate).Entity < _hulls.Info(oldest).Entity)) oldest = candidate;
            if (oldest < 0) break;
            _hulls.Destroy(_hulls.HandleAt(oldest));
        }
        if (_hulls.Count >= 255 || !HasRoom(1, design.BlockCount)) return;

        var source = _hulls.Info(index).BlockState;
        var wreck = CreateHull(0, designIndex, parent.Position, fullTanks: false);
        ref var info = ref _hulls.Info(wreck.Index);
        info.Wreck = true;
        info.WreckBorn = _tick;
        var target = info.BlockState;
        _hulls.BlockStates.CopyFrom(target, _hulls.BlockStates, source);
        for (var b = 0; b < design.BlockCount; b++)
            if (pieces[b] != piece) _hulls.BlockStates.Lose(target, b);
        _hulls.State(wreck.Index) = parent;
        _hulls.State(wreck.Index).Energy = 0;
        _hulls.State(wreck.Index).Shield = 0;
        _hulls.State(wreck.Index).Jump = JumpPhase.None;
        _hulls.State(wreck.Index).Thrust = default;

        // Nothing of a wreck works: a branch that left a ship of parts under boost is not boosting.
        if (design.Parts is not null) _hulls.State(wreck.Index).Boosting = false;
        _field.RestoreFigures(wreck.Index);
        _hulls.State(wreck.Index).Hull = (float)_hulls.BlockStates.HitTotal(target);
        _hulls.State(wreck.Index).Velocity = parent.Velocity + HullRotation.Rotate(
            Vector3.Cross(parent.AngularVelocity, _hulls.Flight(wreck.Index).CenterOfMass - parentCenter), parent.Orientation);
        info.ConnectivityRevision = _hulls.Revision(wreck.Index);
    }
}
