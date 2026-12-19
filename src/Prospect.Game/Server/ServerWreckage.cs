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
            if (_hulls.Info(i).ConnectivityRevision == revision) continue;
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
    /// ship's pieces become wrecks (<see cref="MakeRoomForWreck"/>, <see cref="StartWreck"/>). The hull keeps what still hangs on its command part.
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
            var start = _splitUsed;
            var cargoStart = _cargoUsed;
            var oreStart = _oreUsed;
            var states = _hulls.BlockStates;
            var losses = states.Losses(source);
            var health = states.HitPoints(source);
            var tanks = states.Tanks(source);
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
                            health[part], design.TankOf(part) is >= 0 and var tank ? tanks[tank] : 0);
                }

                var slot = _hulls.ReserveWreck(designIndex, design.BlockCount, parent).Index;
                ref var info = ref _hulls.Info(slot);
                info.Entity = _nextEntityId++;
                info.Wreck = true;
                info.WreckBorn = _tick;
                ClearActionGroups(slot);
                _reservations[slot] = new Reservation(start, piece, losses.Length, states.HitTotal(source), parentCenter, cargoStart, _cargoUsed - cargoStart,
                    oreStart, _oreUsed - oreStart);
            }
            if (kept < 0)
            {
                EndHull(index);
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
        if (!MakeRoomForWreck(index, design.BlockCount)) return;
        var source = _hulls.Info(index).BlockState;
        var wreck = CreateHull(0, designIndex, parent.Position, fullTanks: false);
        ref var info = ref _hulls.Info(wreck.Index);
        info.Wreck = true;
        info.WreckBorn = _tick;
        var target = info.BlockState;
        _hulls.BlockStates.CopyFrom(target, _hulls.BlockStates, source);
        for (var b = 0; b < design.BlockCount; b++)
            if (pieces[b] != piece) _hulls.BlockStates.Lose(target, b);
        StartWreck(wreck.Index, parent, parentCenter);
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
        StartWreck(slot, _hulls.State(slot), reservation.Center);
    }

    private void StartWreck(int slot, HullState parent, Vector3 parentCenter)
    {
        ref var info = ref _hulls.Info(slot);
        var target = info.BlockState;
        _hulls.State(slot) = parent;
        _hulls.State(slot).Energy = 0;
        _hulls.State(slot).Shield = 0;
        _hulls.State(slot).Jump = JumpPhase.None;
        _hulls.State(slot).Thrust = default;

        // Nothing of a wreck works: a branch that left a ship of parts under boost is not boosting.
        if (_content.Designs[info.Design].Parts is not null) _hulls.State(slot).Boosting = false;
        _field.RestoreFigures(slot);
        _hulls.State(slot).Hull = (float)_hulls.BlockStates.HitTotal(target);
        _hulls.State(slot).Velocity = parent.Velocity + HullRotation.Rotate(
            Vector3.Cross(parent.AngularVelocity, _hulls.Flight(slot).CenterOfMass - parentCenter), parent.Orientation);
        info.ConnectivityRevision = _hulls.Revision(slot);
    }
}
