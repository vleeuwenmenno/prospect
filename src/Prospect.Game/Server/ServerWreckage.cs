using System.Numerics;
using Prospect.Engine.Net;
using Prospect.Game.Protocol;
using Prospect.Game.World;

namespace Prospect.Game.Server;

public sealed partial class ServerHost
{
    private WreckSettingsMessage _wreckSettings;
    private long _wreckSettingsVersion = 1;

    // A parent may have been shed, destroyed or replaced by the time we know which pieces survive. Keep its
    // part data once, shared by all its reservations. Once a reservation succeeds there are at most 255 hulls
    // left to visit, and the first free slot of a world with room is always below 255.
    private readonly record struct Reservation(int Start, int Piece, int Losses, double Total, Vector3 Center, int CargoStart, int CargoCount,
        int OreStart, int OreCount);
    private readonly HoldContainer[] _splitCargo = new HoldContainer[byte.MaxValue * BlockStateStore.MaxContainers];
    private int _cargoUsed;

    // What the parent's bins held before anything was shed, once a parent like its hold: a branch keeps the ore of
    // the bins that leave with it, as a block wreck keeps the ore of the bins in its piece.
    private readonly OreBin[] _splitOre = new OreBin[byte.MaxValue * OreBins.MaxBins];
    private int _oreUsed;
    private readonly SplitPart[] _splitParts;
    private readonly Reservation[] _reservations = new Reservation[byte.MaxValue];
    private int _splitUsed;

    private void TickWreckage()
    {
        foreach (var connection in _connections)
        {
            if (connection.State != ConnectionState.Active || !connection.CatalogueReady || connection.WreckSettingsVersion == _wreckSettingsVersion) continue;
            var writer = new NetWriter(_sendBuffer);
            _wreckSettings.Write(ref writer);
            if (connection.Transport.Send(connection.Peer, NetChannel.Reliable, writer.Written)) connection.WreckSettingsVersion = _wreckSettingsVersion;
        }
        _cargoUsed = _oreUsed = _splitUsed = 0;
        var slots = _hulls.Slots;
        for (var i = 0; i < slots; i++)
        {
            if (!_hulls.IsAliveAt(i)) continue;
            if (_hulls.Info(i).ReservedBlocks != 0) continue;
            var revision = _hulls.Revision(i);
            if (_hulls.Info(i).ConnectivityRevision == revision && !_field.Torn(i)) continue;
            SplitWreckage(i);
        }
        Span<Double3> pilots = stackalloc Double3[byte.MaxValue];
        Span<double> reach = stackalloc double[byte.MaxValue];
        var pilotCount = GatherPilots(pilots, reach);
        for (var i = 0; i < _hulls.Slots; i++)
        {
            if (!_hulls.IsAliveAt(i) || !_hulls.Info(i).Wreck) continue;
            ref var info = ref _hulls.Info(i);
            var position = _hulls.State(i).Position;
            var near = false;
            for (var p = 0; p < pilotCount; p++)
            {
                var delta = position.RelativeTo(pilots[p]);
                if (delta.LengthSquared() <= reach[p] * reach[p])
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

        // Cleanup also uses only the slot, birth, position and entity. Only now do survivors need block states.
        if (_splitUsed != 0)
            for (var i = 0; i < _hulls.Slots; i++)
                if (_hulls.IsAliveAt(i) && _hulls.Info(i).ReservedBlocks != 0) BuildBranch(i);
    }

    /// <summary>
    /// A ship that has lost a part or broken a joint comes apart by its tree (<see cref="PartBranches"/>): a lost part
    /// takes its branch with it, a broken joint lets go of the branch behind it, and each branch that left with live parts in it becomes one wreck (<see cref="MakeRoomForWreck"/>,
    /// <see cref="StartWreck"/>). The hull keeps what still hangs on its command part.
    /// A ship that has lost the command part itself has ended: every piece of it is a wreck, the hull is gone and
    /// its pilot is in the escape drone, as after any loss. A wreck has no command part and never ends that way: it
    /// keeps the piece with its lowest part, and is gone only with its last part.
    /// </summary>
    private void SplitWreckage(int index)
    {
        var designIndex = _hulls.Info(index).Design;
        var design = _content.Designs[designIndex];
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
            var start = _splitUsed;
            var cargoStart = _cargoUsed;
            var oreStart = _oreUsed;
            var states = _hulls.BlockStates;
            var losses = states.Losses(source);
            var health = states.HitPoints(source);
            var tanks = states.Tanks(source);
            var rams = _hulls.Info(index).Rams;
            var family = _field.Family(index);
            var brokenBy = _field.TakeBreaker(index) is not 0 and var breaker ? breaker : _hulls.Info(index).BrokenBy;
            var shares = states.RamShares(source);
            var bent = _hulls.Info(index).Visual.Torn();
            for (var piece = 0; piece < branches.Count; piece++)
            {
                if (piece == kept || !MakeRoomForWreck(index, design.BlockCount)) continue;
                if (start == _splitUsed)
                {
                    var hold = states.Cargo(source);
                    hold.CopyTo(_splitCargo.AsSpan(_cargoUsed));
                    _cargoUsed += hold.Length;
                    var bins = states.Bins(source);
                    bins.CopyTo(_splitOre.AsSpan(_oreUsed));
                    _oreUsed += bins.Length;
                    for (var part = 0; part < design.BlockCount; part++)
                        _splitParts[_splitUsed++] = new SplitPart(branches.Pieces[part], part < losses.Length ? losses[part] : 0,
                            health[part], design.TankOf(part) is >= 0 and var tank ? tanks[tank] : 0, shares[part]);
                }

                var slot = _hulls.ReserveWreck(designIndex, design.BlockCount, parent).Index;
                ref var info = ref _hulls.Info(slot);
                info.Entity = _nextEntityId++;
                info.Wreck = true;
                info.WreckBorn = _tick;

                // It is still in the crash that broke it off, and still that ship to whoever that ship is ramming.
                info.Rams = rams;
                info.Family = family;
                info.BrokenBy = brokenBy;

                // The metal stays as it was bent; which dents reach this piece is asked once its parts are known.
                info.Visual = bent;
                ClearActionGroups(slot);
                _reservations[slot] = new Reservation(start, piece, losses.Length, states.HitTotal(source), parentCenter, cargoStart, _cargoUsed - cargoStart,
                    oreStart, _oreUsed - oreStart);
            }
            if (kept < 0)
            {
                _field.Mend(index);
                EndHull(index);
                return;
            }

            // The pieces that left are taken from the hull by the call a predicting client makes for its copy, so
            // both are left with the same parts, figures and velocity.
            _field.ShedBranches(index);
        }

        _field.Mend(index);
        _field.TakeBreaker(index);
        _hulls.Info(index).Visual.Prune(design, _hulls.Blocks(index));
        _hulls.State(index).Hull = (float)_hulls.BlockStates.HitTotal(source);
        _hulls.Info(index).ConnectivityRevision = _hulls.Revision(index);
    }

    /// <summary>The hull in a slot is gone: its pilot, if it has one, gets out in a drone where it was.</summary>
    private void EndHull(int index)
    {
        var pilot = PilotOf(_hulls.HandleAt(index));
        if (pilot is not null) LoseHull(pilot); else _hulls.Destroy(_hulls.HandleAt(index));
    }

    private bool MakeRoomForWreck(int index, int blocks)
    {
        // Keep the existing one-byte snapshot record budget and pre-sized hull storage bounded.
        while (_hulls.Count >= 255 || !HasRoom(1, blocks))
        {
            var oldest = -1;
            for (var candidate = 0; candidate < _hulls.Slots; candidate++)
                if (candidate != index && _hulls.IsAliveAt(candidate) && _hulls.Info(candidate).Wreck
                    && (oldest < 0 || _hulls.Info(candidate).Entity < _hulls.Info(oldest).Entity)) oldest = candidate;
            if (oldest < 0) break;
            _hulls.Destroy(_hulls.HandleAt(oldest));
        }
        return _hulls.Count < 255 && HasRoom(1, blocks);
    }

    private void BuildBranch(int slot)
    {
        var reservation = _reservations[slot];
        ref var info = ref _hulls.Info(slot);
        var design = _content.Designs[info.Design];
        _hulls.BuildWreck(slot, design);
        _hulls.BlockStates.SetBranch(info.BlockState, _splitParts.AsSpan(reservation.Start, design.BlockCount),
            reservation.Piece, reservation.Losses, reservation.Total, _splitCargo.AsSpan(reservation.CargoStart, reservation.CargoCount),
            _splitOre.AsSpan(reservation.OreStart, reservation.OreCount));
        info.Visual.Prune(design, _hulls.Blocks(slot));
        StartWreck(slot, _hulls.State(slot), reservation.Center);
    }

    private void StartWreck(int slot, HullState parent, Vector3 parentCenter)
    {
        ref var info = ref _hulls.Info(slot);
        var target = info.BlockState;
        _hulls.State(slot) = parent;
        _hulls.State(slot).Energy = 0;
        _hulls.State(slot).Shield = 0;

        // It is in no jump, and none of a jump's clocks run on: a record that says it is in none and that so much of
        // the tunnel is behind it is one no client takes (HullRecord.TryRead), and the rest of the snapshot with it.
        _hulls.State(slot).Jump = JumpPhase.None;
        _hulls.State(slot).JumpTimer = _hulls.State(slot).JumpCalculation = _hulls.State(slot).JumpTunnelSeconds = 0;
        _hulls.State(slot).JumpTunnelElapsed = 0;
        _hulls.State(slot).Thrust = default;

        // Nothing of a wreck works: a branch that left a ship under boost is not boosting.
        _hulls.State(slot).Boosting = false;
        _field.RestoreFigures(slot);
        _hulls.State(slot).Hull = (float)_hulls.BlockStates.HitTotal(target);
        _hulls.State(slot).Velocity = parent.Velocity + HullRotation.Rotate(
            Vector3.Cross(parent.AngularVelocity, _hulls.Flight(slot).CenterOfMass - parentCenter), parent.Orientation);
        info.ConnectivityRevision = _hulls.Revision(slot);
    }
}
