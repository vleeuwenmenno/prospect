using System.Numerics;
using System.Security.Cryptography;
using Prospect.Engine.Diagnostics;
using Prospect.Game.Persistence;
using Prospect.Game.World;

namespace Prospect.Game.Server;

/// <summary>
/// The saved world's side of the server: restoring a snapshot before the first tick, copying the world into the
/// capture buffer between two intervals, the durable owners and entities, and closing. A server without a world
/// store has none of it and runs as it always did. Everything here runs on the tick thread except the
/// constructor's restore, the status getters and <see cref="BeginClose"/>.
/// <para>
/// A saved world keeps its own clock. The scheduler's count of callbacks starts at zero in every run and goes on
/// while nobody plays; the world's interval is saved with the world, is bound at the start of each callback and
/// is only used up by a callback that simulates it. With nobody let in the callback still reads the network,
/// ends handshakes, saves and closes, and the interval stays where it is.
/// </para>
/// <para>
/// Owners are durable, connections are not. An owner is created once, and only that gives a starting fleet; a
/// connection that is let in as an existing owner is put back into the hull the owner flies, and when it leaves
/// the hulls stay. For now the only proof of being an owner is the in-process link of the host's own client,
/// so a saved world lets nobody else in: an account a server can verify comes first.
/// </para>
/// </summary>
public sealed partial class ServerHost
{
    private readonly SaveWorker? _save;
    private readonly SaveLimits _saveLimits = SaveLimits.Default;
    private readonly SavedOwner[] _owners = [];
    private readonly SaveCompatibility _compatibility;
    private readonly Guid _worldId;
    private readonly string _worldName = "";
    private readonly long _worldCreated;
    private readonly string[] _settingIds = [];
    private readonly long _autosaveInterval;
    private readonly long _retryInterval;
    private readonly int _stopTimeout;
    private int _ownerCount;
    private ulong _nextEntityId = 1;

    // The world's count of changes, which a save is compared with to tell whether the world has moved on.
    private long _dirty;

    // Set when something outside a simulated interval changed the world: an owner let in, a command taken.
    private bool _touched;
    private long _lastCapture;
    private long _refusedGrowth;
    private volatile bool _captureBroken;

    private int _closePhase;
    private int _closeFinal;
    private volatile bool _tickFaulted;

    internal enum ClaimState { None, Pending, Committed, Failed, Conflict, Rejected, Unknown, AlreadyLinked, Refused, Cancelled }

    private int _claimOwner = -1;
    private SavedAccount _claimAccount;
    private long _claimOperation;
    private ClaimState _claimState;

    // Tick-thread status. Operation identity is independent of capture revision and store generation.
    internal (ClaimState State, long OperationId) Claim => (_claimState, _claimOperation);

    /// <summary>
    /// Trusted server-side seam only, on the tick thread after proof verification. It performs no authentication.
    /// Only the verified private proof path calls this in production; no network handler can call it.
    /// </summary>
    internal ClaimState StageVerifiedLocalClaim(SavedAccount account)
    {
        ProcessClaimResult();
        if (_visibility != Prospect.Game.Protocol.ServerVisibility.Private
            || _save is null || _save.Latest.Halted || _captureBroken || _tickFaulted
            || Volatile.Read(ref _closePhase) != (int)ClosePhase.Open
            || _claimOwner >= 0 || account == default || !account.IsValid)
            return ClaimState.Refused;
        var slot = LocalOwner();
        if (slot < 0)
            return ClaimState.Refused;
        var localConnected = false;
        foreach (var connection in _connections)
            if (connection.State == ConnectionState.Active && connection.OwnerSlot == slot && connection.Transport.IsInProcess)
                localConnected = true;
        if (!localConnected)
            return ClaimState.Refused;
        if (_owners[slot].Account == account)
            return ClaimState.AlreadyLinked;
        if (_owners[slot].Account != default)
            return ClaimState.Refused;
        for (var i = 0; i < _ownerCount; i++)
            if (_owners[i].Account == account)
                return ClaimState.Refused;
        _claimOwner = slot;
        _claimAccount = account;
        _claimOperation = 0;
        _claimState = ClaimState.Pending;
        return _claimState;
    }

    private void ProcessClaimResult()
    {
        if (_claimOwner < 0 || _claimOperation == 0 || _save is null)
            return;
        var report = _save.Latest;
        if (report.OperationId != _claimOperation || report.Outcome is not { } outcome)
            return;
        _claimState = outcome switch
        {
            CommitOutcome.Committed => ClaimState.Committed,
            CommitOutcome.Failed => ClaimState.Failed,
            CommitOutcome.Conflict => ClaimState.Conflict,
            CommitOutcome.Rejected => ClaimState.Rejected,
            _ => ClaimState.Unknown,
        };
        if (outcome == CommitOutcome.Committed)
        {
            _owners[_claimOwner].Account = _claimAccount;
            _touched = true;
        }
        _claimOwner = -1;
        _claimAccount = default;
    }

    /// <summary>True when this server keeps its world in a store.</summary>
    public bool IsPersistent => _save is not null;

    /// <summary>Where the world's saves stand. Safe from any thread; takes no memory.</summary>
    public SaveStatus Save
    {
        get
        {
            if (_save is not { } worker)
                return SaveStatus.Off;
            var report = worker.Latest;
            var broken = _captureBroken;
            var state = report.Halted || broken
                ? SaveState.Halted
                : worker.BufferOwner switch
                {
                    SaveWorker.Owner.Capturing => SaveState.Capturing,
                    SaveWorker.Owner.Worker => SaveState.Writing,
                    _ => SaveState.Idle,
                };
            return new SaveStatus(
                state,
                Volatile.Read(ref _dirty) != report.SavedRevision,
                report.Generation,
                report.SavedTick,
                report.SavedAtUnixMs,
                report.Failures,
                broken ? "The world no longer fits a save." : report.Error,
                report.Backup,
                report.BackupGeneration,
                report.BackupError,
                Volatile.Read(ref _refusedGrowth)
            );
        }
    }

    /// <summary>Where closing the server stands. Safe from any thread; takes no memory.</summary>
    public CloseStatus Close
    {
        get
        {
            var phase = (ClosePhase)Volatile.Read(ref _closePhase);
            if (phase != ClosePhase.Completed)
                return new CloseStatus(phase, FinalCommitOutcome.Pending, CheckpointOutcome.NotAttempted, BackupOutcome.NotAttempted, null);
            var final = (FinalCommitOutcome)Volatile.Read(ref _closeFinal);
            var report = _save?.Latest;
            return final switch
            {
                FinalCommitOutcome.Committed => new CloseStatus(phase, final, report!.Checkpoint, report.FinalBackup, report.CloseError)
                {
                    CheckpointError = report.CheckpointError,
                    BackupError = report.BackupError,
                },
                FinalCommitOutcome.Failed => new CloseStatus(phase, final, CheckpointOutcome.NotAttempted, BackupOutcome.NotAttempted, _captureBroken ? "The world no longer fits a save." : report?.Error ?? "The final save failed."),
                FinalCommitOutcome.Unknown => new CloseStatus(phase, final, CheckpointOutcome.NotAttempted, BackupOutcome.NotAttempted, report?.Error ?? "The store could not tell whether the final save was committed."),
                FinalCommitOutcome.SkippedAfterFault => new CloseStatus(phase, final, CheckpointOutcome.NotAttempted, BackupOutcome.NotAttempted, "The simulation stopped inside an interval; the world was not saved in that state."),
                FinalCommitOutcome.Abandoned => new CloseStatus(phase, final, CheckpointOutcome.NotAttempted, BackupOutcome.NotAttempted, "The server was disposed before its final save was known to be complete."),
                _ => new CloseStatus(phase, final, CheckpointOutcome.NotAttempted, BackupOutcome.NotAttempted, null),
            };
        }
    }

    /// <summary>
    /// Asks the server to close: to stop the world after the interval it is in, save that state as the world's
    /// clean close and only then let its connections go. Returns at once and may be called from any thread, any
    /// number of times; watch <see cref="Close"/> for the end, then dispose the server. A server without a world
    /// store has nothing to save and is closed as soon as this returns.
    /// <para>
    /// From the next callback on nothing changes the world: the network is not read, so a client that
    /// disconnects during the close changes nothing that is saved, and no interval is simulated. The server
    /// must be ticking for the close to move on, by its own loop or, for a server that was never started, by
    /// whoever ticks it. Disposing before <see cref="CloseStatus.Completed"/> ends the wait and leaves the world
    /// not marked as closed cleanly.
    /// </para>
    /// </summary>
    public void BeginClose()
    {
        if (_save is null)
            CompleteClose(FinalCommitOutcome.NotPersisted);
        else
            Interlocked.CompareExchange(ref _closePhase, (int)ClosePhase.Freezing, (int)ClosePhase.Open);
    }

    /// <summary>
    /// Checks a snapshot's settings and catalogue against the content and returns the content as the saved
    /// world plays by it: its settings, and its whole catalogue in the saved order with the saved roles.
    /// Nothing of the current files' fleet is put back in: a design, a number or a role that the files have
    /// since changed stays as it was saved. Throws <see cref="InvalidDataException"/> for a save that does not
    /// belong to this content or does not hold together.
    /// </summary>
    private static GameContent RestoreContent(ServerConfig config, GameContent content, WorldSnapshot world)
    {
        if (world.Compatibility != SaveCompatibility.Of(content))
            throw new InvalidDataException("The world was saved with other content or by another build of the game; it was left as it is.");

        // The settings by id, each exactly once and each a value the catalogue would have produced itself.
        var catalog = content.SettingCatalog;
        var settings = catalog.Defaults;
        if (world.SettingCount != catalog.Definitions.Length || world.SettingIds.Length < world.SettingCount)
            throw new InvalidDataException("The saved world's settings are not this content's.");
        Span<bool> seen = stackalloc bool[WorldSettings.Capacity];
        for (var i = 0; i < world.SettingCount; i++)
        {
            var definition = catalog.Find(world.SettingIds[i]);
            if (definition is null || seen[definition.Index])
                throw new InvalidDataException("The saved world's settings are not this content's.");
            seen[definition.Index] = true;
            settings.Set(definition, world.SettingValues[i]);
            if (settings.Get(definition) != world.SettingValues[i])
                throw new InvalidDataException($"The saved world's setting {definition.Id} is outside its range.");
        }

        if (catalog.Sanitize(settings) != settings)
            throw new InvalidDataException("The saved world's settings do not hold together.");

        // A saved world is not reconfigured at launch. What the configuration leaves at its default is not a wish.
        if (config.Settings is { } asked && catalog.Sanitize(asked) != settings)
            throw new InvalidDataException("A saved world keeps the settings it was created with; they cannot be set when it is loaded.");
        if (config.GalaxySeed != ServerConfig.DefaultSeed && config.GalaxySeed != world.Seed)
            throw new InvalidDataException("A saved world keeps its seed; it cannot be set when the world is loaded.");
        if (config.SpawnSector != default && config.SpawnSector != world.SpawnSector)
            throw new InvalidDataException("A saved world keeps its spawn sector; it cannot be set when the world is loaded.");

        var count = world.DesignCount;
        if (count is < 1 or > SaveLimits.MaxDesigns || world.Designs.Length < count || world.DesignHashes.Length < count
            || (uint)world.DroneDesign >= (uint)count || (uint)world.WorkDroneDesign >= (uint)count || (uint)world.StarterDesign >= (uint)count
            || world.StartingFleet.Length > byte.MaxValue)
            throw new InvalidDataException("The saved design catalogue does not hold together.");
        foreach (var design in world.StartingFleet)
            if ((uint)design >= (uint)count) throw new InvalidDataException("The saved starting fleet names a design the catalogue does not have.");

        // A design is rebuilt from its bytes under the world's rules, as a client's is. One the files still
        // have byte for byte is the same design, so that object is used and its shell is not built again.
        var under = content.WithSettings(settings);
        var stock = new byte[under.Designs.Length][];
        for (var i = 0; i < stock.Length; i++)
            stock[i] = DesignBytes.Encode(under.Designs[i]);
        var designs = new HullDesign[count];
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        long total = 0;
        for (var i = 0; i < count; i++)
        {
            var bytes = world.Designs[i];
            total += bytes.Length;
            if (bytes.Length > under.BlockTransfers.MaxBytes || !under.BlockTransfers.AllowsCatalogue(total) || world.DesignHashes[i].Length != SHA256.HashSizeInBytes)
                throw new InvalidDataException("The saved design catalogue is larger than this content allows.");
            for (var j = 0; j < stock.Length && designs[i] is null; j++)
            {
                if (!bytes.AsSpan().SequenceEqual(stock[j]))
                    continue;
                SHA256.HashData(bytes, hash);
                if (!hash.SequenceEqual(world.DesignHashes[i]))
                    throw new InvalidDataException($"Saved design {i} does not match its hash.");
                designs[i] = under.Designs[j];
            }

            if (designs[i] is not null)
                continue;
            try
            {
                // The catalogue is the server's own, so it may hold a ship built of parts: its bytes go through
                // the one validator, as a client's copy of them does.
                designs[i] = DesignBytes.Decode(bytes, world.DesignHashes[i], under);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // Whatever the bytes make the decoder throw, the save is refused and says which design did it.
                throw new InvalidDataException($"Saved design {i} cannot be rebuilt: {e.Message}", e);
            }
        }

        // Each role is a design it can play (GameContent.RoleKinds): both drones are small craft, the starting ship is not.
        if (GameContent.RoleKinds(designs, world.DroneDesign, world.WorkDroneDesign, world.StarterDesign) is { } role)
            throw new InvalidDataException($"The saved {role}.");

        // The drone a bay launches stays a small craft without a drive, whatever the catalogue was saved with.
        if (designs[world.WorkDroneDesign].Class != HullClass.Fighter || designs[world.WorkDroneDesign].Flight.Ftl != FtlKind.None)
            throw new InvalidDataException("The saved work drone is not a small craft without a jump drive.");
        return under.WithCatalogue(designs, world.DroneDesign, world.StartingFleet, world.WorkDroneDesign, world.StarterDesign);
    }

    /// <summary>
    /// Puts a snapshot's owners, hulls and pushed asteroids into the empty world, in the saved order, and
    /// judges every one of them on the way. Block state is brought back by replaying the losses, each tank is
    /// given what it held, flight figures are read off the restored sums and fuel off the restored tanks, and
    /// motion, charge, jumps and orders are then left exactly as saved.
    /// Throws <see cref="InvalidDataException"/> for anything a world of this content could not have saved.
    /// </summary>
    private void RestoreWorld(WorldSnapshot world)
    {
        if (world.NextWorldTick is < 0 or > long.MaxValue / 2 || world.NextOwnerId == 0 || world.NextEntityId == 0)
            throw new InvalidDataException("The saved world's clock or counters do not hold together.");
        if (world.OwnerCount > _saveLimits.MaxOwners || world.HullCount > _saveLimits.MaxHulls || world.BlockCount > _saveLimits.MaxBlocks
            || world.RockCount > _saveLimits.MaxRocks || world.LossCount > world.BlockCount || world.TankCount > world.BlockCount)
            throw new InvalidDataException("The saved world holds more than a world may.");
        // The catalogue may have one design more than the save: the part ship a server that hands them out adds
        // to a world that has none yet. Every design the save has is held to its own bytes.
        if (world.DesignCount > _catalogue.Count)
            throw new InvalidDataException("The saved design catalogue does not hold together.");
        for (var i = 0; i < world.DesignCount; i++)
        {
            if (!_catalogue.Bytes[i].AsSpan().SequenceEqual(world.Designs[i]) || !_catalogue.Hashes[i].AsSpan().SequenceEqual(world.DesignHashes[i]))
                throw new InvalidDataException($"Saved design {i} is not in its canonical form.");
        }

        if (!SavedOwner.Valid(world.Owners.AsSpan(0, world.OwnerCount), world.NextOwnerId))
            throw new InvalidDataException("The saved owners do not hold together.");
        foreach (ref readonly var owner in world.Owners.AsSpan(0, world.OwnerCount))
            if (!_content.Research.Valid(owner.Research))
                throw new InvalidDataException("Invalid saved research.");
        world.Owners.AsSpan(0, world.OwnerCount).CopyTo(_owners);

        _ownerCount = world.OwnerCount;
        if ((uint)world.FreeContainerCount > FreeContainers.Capacity) throw new InvalidDataException("Too many free containers.");
        if (world.FreeContainerCount > 0 && !world.CargoRules.Valid(Galaxy.Resources.Length))
            throw new InvalidDataException("Invalid saved cargo rules.");
        var keptContainers = 0;
        for (var i = 0; i < world.FreeContainerCount; i++)
        {
            var c = world.FreeContainers[i];
            if (c.ClaimOwner != 0 && OwnerSlot(c.ClaimOwner) < 0)
                throw new InvalidDataException("Unknown container claim owner.");
            if (!WorldSnapshotCodec.ValidFreeContainer(c, world.CargoRules, world.NextWorldTick, world.NextContainerId))
                throw new InvalidDataException("Invalid saved free container.");
            for (var j = 0; j < i; j++)
                if (world.FreeContainers[j].Id == c.Id) throw new InvalidDataException("Duplicate free container identity.");
            if (!FreeContainers.Valid(_content, c))
            { Logs.Sim.Warning($"Dropped free container {c.Id} after cargo content retune."); continue; }
            _containerSend[keptContainers++] = c;
        }
        _containers.Restore(_containerSend.AsSpan(0, keptContainers), world.NextContainerId);
        _containers.EnforceCaps(_content);
        RestoreCharts(world);
        RestoreModules(world);
        RestoreDroneScans(world);

        var entities = new HashSet<ulong>(world.HullCount);
        var restoredHulls = new HullHandle[world.HullCount];
        var partPieces = new PartBranches();
        var blocks = 0;
        var losses = 0;
        var tanks = 0;
        var cargoCount = 0;
        var bayCount = 0;
        var binCount = 0;
        for (var i = 0; i < world.HullCount; i++)
        {
            ref var saved = ref world.Hulls[i];
            // Against the save's own catalogue: a design the server added to it on loading (the part ship) is one
            // no saved hull can be of.
            if (saved.Design >= world.DesignCount)
                throw new InvalidDataException($"Saved hull {i} is of a design the catalogue does not have.");
            var design = _content.Designs[saved.Design];

            // Only a hull of the drone design, or of one the drone was edited into, is ever a pilot's escape drone:
            // one is made of it and an edit keeps it by the same rule (DroneKind). Any other ship that said it was one
            // would be spared the room every other hull leaves, be refused ejecting, offer the drone's edit and new
            // ship, and be destroyed when its owner took control of another ship.
            if (saved.EscapeDrone && !DroneKind(design, _content.Designs[world.DroneDesign]))
                throw new InvalidDataException($"Saved hull {i} is a ship that calls itself an escape drone.");
            var owner = OwnerSlot(saved.Owner);

            // The ranges are checked against the running totals: a hull cannot claim another hull's blocks.
            if ((owner < 0 && saved.Owner != 0) || saved.Entity == 0 || saved.Entity >= world.NextEntityId || !entities.Add(saved.Entity)
                || saved.Blocks != design.BlockCount || saved.BlockStart != blocks || saved.LossStart != losses
                || (uint)saved.LossCount > (uint)saved.Blocks || blocks + saved.Blocks > world.BlockCount || losses + saved.LossCount > world.LossCount)
                throw new InvalidDataException($"Saved hull {i} does not hold together.");

            var handle = _hulls.Restore(saved.Owner, saved.Design, design, saved.State);
            restoredHulls[i] = handle;
            ClearActionGroups(handle.Index);
            ref var info = ref _hulls.Info(handle.Index);
            if (!_hulls.BlockStates.TryRestore(info.BlockState, world.Losses.AsSpan(losses, saved.LossCount), world.HitPoints.AsSpan(blocks, saved.Blocks), saved.HitTotal, out var error))
                throw new InvalidDataException($"Saved hull {i}: {error}.");
            if (_hulls.Revision(handle.Index) == (uint)saved.Blocks)
                throw new InvalidDataException($"Saved hull {i} is a hull that was destroyed.");

            // A ship holds together by its tree. What a tick leaves standing is one piece: a ship with
            // its command part and all that hangs on it, or a wreck that is one branch. Parts in several pieces
            // are a hull the server never finished taking apart, and a ship without its command part has ended.
            if (!partPieces.Whole(design.Parts, _hulls.Blocks(handle.Index), wreck: saved.Owner == 0))
                throw new InvalidDataException(saved.Owner != 0 && !BlockSet.Has(_hulls.Blocks(handle.Index), 0)
                    ? $"Saved hull {i} is a ship that has lost its command part."
                    : $"Saved hull {i} is a ship whose parts do not hang together.");

            // A tank holds what it was saved with, and only what such a tank can: one figure for each tank of the
            // design, a number from nothing to the tank's capacity, and nothing in a tank that was lost.
            if (saved.Tanks != design.Tanks.Length || saved.TankStart != tanks || tanks + saved.Tanks > world.TankCount
                || !_hulls.BlockStates.TryRestoreTanks(info.BlockState, world.TankFuel.AsSpan(tanks, saved.Tanks)))
                throw new InvalidDataException($"Saved hull {i}: its fuel is outside what its tanks hold.");
            if (saved.CargoStart != cargoCount || saved.CargoCount < 0 || saved.CargoCount > BlockStateStore.MaxContainers
                || saved.CargoCount > world.CargoCount - cargoCount)
                throw new InvalidDataException($"Saved hull {i}: invalid cargo range.");

            // What is left of the rams it is in is within what a ram of this content starts with, each is with a ship
            // there has been, and none took anything of a part that is gone. Only a wreck or an escape drone came off another ship, one
            // that was there before it; a ram broke off only a wreck. None of those ships need still be there.
            var shares = world.RamShares.AsSpan(blocks, saved.Blocks);
            var known = (saved.Family == 0 || ((saved.Owner == 0 || saved.EscapeDrone) && saved.Family < saved.Entity))
                && (saved.BrokenBy == 0 || (saved.Owner == 0 && saved.Family != 0 && saved.BrokenBy < world.NextEntityId));
            for (var r = 0; r < RamTable.Places; r++) known &= saved.Rams[r].Partner < world.NextEntityId;
            if (!known || !RamTable.Valid(saved.Rams, shares, _hulls.Blocks(handle.Index), _content.Rules))
                throw new InvalidDataException($"Saved hull {i}: the rams it is in do not hold together.");
            shares.CopyTo(_hulls.BlockStates.RamShares(info.BlockState));
            info.Rams = saved.Rams;
            info.Family = saved.Family;
            info.BrokenBy = saved.BrokenBy;
            var cargo = world.Cargo.AsSpan(cargoCount, saved.CargoCount);
            if (!world.CargoRules.ValidHold(design, _hulls.Blocks(handle.Index), Galaxy.Resources.Length, cargo))
                throw new InvalidDataException($"Saved hull {i}: invalid cargo records.");
            foreach (var container in cargo)
                if (!_hulls.BlockStates.TryAddCargo(info.BlockState, _content, container, CargoScratch))
                    Logs.Sim.Warning($"Saved hull {i}: dropped cargo container from rack {container.Rack} after cargo content retune.");
            cargoCount += saved.CargoCount;
            blocks += saved.Blocks;
            losses += saved.LossCount;
            tanks += saved.Tanks;

            info.Wreck = saved.Owner == 0;
            if (saved.WreckBorn < 0 || saved.WreckBorn > world.NextWorldTick || saved.WreckAge < 0 || saved.WreckAge > world.NextWorldTick
                || (!info.Wreck && (saved.WreckBorn != 0 || saved.WreckAge != 0))
                || (info.Wreck && (saved.EscapeDrone || saved.Order.Kind != OrderKind.None || saved.State.Jump != JumpPhase.None || saved.State.Energy != 0 || saved.State.Shield != 0)))
                throw new InvalidDataException($"Saved hull {i} has invalid wreck state.");
            info.WreckBorn = saved.WreckBorn;
            info.WreckAge = saved.WreckAge;

            // A bay keeps what it had inside and the drone it was rebuilding; drones that were out came home with the save.
            if (!info.Wreck) AttachBays(handle);
            if (saved.BayStart != bayCount || saved.Bays < 0 || saved.Bays > world.BayCount - bayCount
                || !RestoreBays(handle, world.BayStocked.AsSpan(bayCount, saved.Bays), world.BayRebuild.AsSpan(bayCount, saved.Bays), world.NextWorldTick, out error))
                throw new InvalidDataException($"Saved hull {i}: {(error.Length > 0 ? error : "its drone bays do not fit the save")}.");
            bayCount += saved.Bays;
            if (saved.AutoPickup)
            {
                var autoPage = PageOf(handle);
                if (autoPage < 0) throw new InvalidDataException($"Saved hull {i}: auto pickup without a drone bay.");
                _bayPages[autoPage].AutoPickup = true;
            }
            if (saved.PickUpOres)
            {
                var orePage = PageOf(handle);
                if (orePage < 0) throw new InvalidDataException($"Saved hull {i}: ore pickup without a drone bay.");
                _bayPages[orePage].PickUpOres = true;
            }

            // A bin holds what it was saved with, and only what such a bin can: one record for each bin of the
            // design, an ore this galaxy has, at most the bin's capacity, and nothing in a bin that was lost.
            if (saved.BinStart != binCount || saved.Bins != design.Bins.Length || saved.Bins > world.BinCount - binCount
                || !_hulls.BlockStates.TrySetOre(_hulls.Info(handle.Index).BlockState, world.OreBins.AsSpan(binCount, saved.Bins), Galaxy.Resources.Length))
                throw new InvalidDataException($"Saved hull {i}: its ore is outside what its bins hold.");
            binCount += saved.Bins;
            info = ref _hulls.Info(handle.Index);
            info.ConnectivityRevision = _hulls.Revision(handle.Index);
            _field.RestoreFigures(handle.Index);
            error = JudgeHull(saved, _hulls.Flight(handle.Index), design, world.NextWorldTick);
            if (error is not null)
                throw new InvalidDataException($"Saved hull {i}: {error}.");

            info.Entity = saved.Entity;
            info.EscapeDrone = saved.EscapeDrone;

            // What the last look at the gas found, so the hull flies on by the heat rates it had; the next look,
            // at the tick it would have been made anyway, puts right whatever a save says.
            info.Cold = saved.Cold;
            _hulls.Flight(handle.Index).Cold = saved.Cold;
            info.DamageTick = saved.DamageTick;
            info.Order = saved.Order;
            info.Visual = saved.Visual;

            // A dent stands only while it bends a part the hull still has. A centimetre either way is let through: this
            // machine need not round as the one that saved the world did.
            for (var d = 0; d < saved.Visual.Count; d++)
                if (!saved.Visual.Dents[d].ReachesAny(design, _hulls.Blocks(handle.Index), slack: 0.01f))
                    throw new InvalidDataException($"Saved hull {i}: a dent lies on no part it has.");

            // Which hull is flown follows from the owner: one fact, kept in one place.
            info.Piloted = owner >= 0 && _owners[owner].Controlled == saved.Entity;
        }

        if (blocks != world.BlockCount || losses != world.LossCount || tanks != world.TankCount || cargoCount != world.CargoCount || bayCount != world.BayCount || binCount != world.BinCount)
            throw new InvalidDataException("The saved hulls do not add up to the saved blocks.");

        for (var i = 0; i < _ownerCount; i++)
        {
            if (_owners[i].Controlled != 0 && !FindEntity(_owners[i].Controlled, _owners[i].Id).IsValid)
                throw new InvalidDataException("A saved owner flies a hull that is not theirs or is not there.");
        }

        // What the running world guarantees must hold from the first interval: every owner can still be put in
        // a drone, whatever else the world holds, because that drone is created without asking. A drone an owner
        // already flies is that owner's; every other hull and block must leave the room HasRoom keeps back.
        long normalHulls = world.HullCount;
        long normalBlocks = world.BlockCount;
        var droneBlocks = _content.Designs[_content.DroneDesign].BlockCount;
        for (var i = 0; i < _ownerCount; i++)
        {
            var flown = _owners[i].Controlled != 0 ? FindEntity(_owners[i].Controlled, _owners[i].Id) : default;
            if (!flown.IsValid || !_hulls.Info(flown.Index).EscapeDrone)
                continue;
            normalHulls--;
            normalBlocks -= Math.Min(droneBlocks, _hulls.BlockStates.Blocks(_hulls.Info(flown.Index).BlockState));
        }

        if (normalHulls > _saveLimits.MaxHulls - _saveLimits.MaxOwners || normalBlocks > _saveLimits.MaxBlocks - (long)_saveLimits.MaxOwners * droneBlocks)
            throw new InvalidDataException("The saved world leaves no room for the drone a pilot is put in when their hull is gone.");

        for (var i = 0; i < world.RockCount; i++)
        {
            ref readonly var rock = ref world.Rocks[i];

            // Against the list this seed and this generator actually make: an index means nothing against another.
            if (!IsFinite(rock.Offset) || !Moves(rock.Velocity) || rock.StartTick > world.NextWorldTick
                || (uint)rock.Rock.Index >= (uint)_rocks.Sector(rock.Rock.Sector).AsteroidCount
                || _rocks.MovedIn(rock.Rock.Sector) is { } moved && moved.EntryOf(rock.Rock.Index) > 0
                || !_rocks.Set(rock))
                throw new InvalidDataException($"Saved asteroid {i} is not an asteroid of this galaxy, is named twice, or is one more than a world may move.");
        }

        RestoreRockEdits(world);
        RestoreMining(world, restoredHulls);
        _nextPlayerId = world.NextOwnerId;
        _nextEntityId = world.NextEntityId;
        _tick = world.NextWorldTick;
    }

    /// <summary>
    /// Why a saved hull's motion cannot be what a world of this content saved, or null. Charge is held to the
    /// figures the hull has after its losses, exactly: the simulation clamps it to them every time they change.
    /// Hull points are held loosely: an intact hull's come from the design's figures and a damaged hull's from
    /// its hit total, which are different arithmetic.
    /// </summary>
    private static string? JudgeHull(in SavedHull hull, in FlightParams flight, HullDesign design, long nextTick)
    {
        ref readonly var state = ref hull.State;
        var orientation = state.Orientation.LengthSquared();
        if (!double.IsFinite(state.Position.X) || !double.IsFinite(state.Position.Y) || !double.IsFinite(state.Position.Z)
            || !Moves(state.Velocity) || !Moves(state.AngularVelocity) || !(MathF.Abs(orientation - 1f) < 1e-3f))
            return "its place or motion is not one a hull can have";
        if (!(state.Heat >= 0f && state.Heat <= 1f) || !(state.Energy >= 0f && state.Energy <= flight.EnergyStorage)
            || !(state.Shield >= 0f && state.Shield <= flight.ShieldCapacity) || !(state.ShieldCooldown >= 0f) || !float.IsFinite(state.ShieldCooldown))
            return "its charge is outside what the hull holds";
        if (!state.Thrust.IsValid)
            return "its thrust is not one a hull has";
        var intact = Math.Max(design.Flight.HullPoints, (float)design.IntactHitTotal);
        if (!(state.Hull >= 0f && state.Hull <= intact * 1.0001f))
            return "its hull points are outside what the design has";
        if (state.ShieldHit.AgeTicks > ShieldHit.MaxAgeTicks || state.ShieldChangeTicks > ShieldHit.MaxAgeTicks)
            return "its shield marks are older than a mark gets";
        if (state.Jump > JumpPhase.Arrive || !(state.JumpTimer >= 0f) || !float.IsFinite(state.JumpTimer) || !(state.JumpCalculation >= 0f) || !float.IsFinite(state.JumpCalculation)
            || !(state.JumpTunnelSeconds >= 0f && state.JumpTunnelSeconds <= HullSim.MaxJumpTravelSeconds) || !(state.JumpTunnelElapsed >= 0.0) || !double.IsFinite(state.JumpTunnelElapsed))
            return "its jump does not hold together";
        if (hull.Order.Kind > OrderKind.Jump || !double.IsFinite(hull.Order.Target.X) || !double.IsFinite(hull.Order.Target.Y) || !double.IsFinite(hull.Order.Target.Z))
            return "its order does not hold together";
        // Only a hull with a drive enters the tunnel, and nothing strikes a hull there, so none loses its drive in
        // transit; one saved in transit without one would cross the galaxy at the drive's speed on no drive at all.
        // A hull struck after its own step may be saved aligning, charging or arriving without the drive it had:
        // its next step drops the jump or ends the arrival, as it would have had the world never been closed.
        if (state.Jump == JumpPhase.Tunnel && flight.Ftl == FtlKind.None)
            return "it is in transit without a jump drive";
        if (state.Jump == JumpPhase.Tunnel && (hull.Order.Kind != OrderKind.Jump
            || state.JumpTunnelElapsed > state.JumpTunnelSeconds || state.JumpTunnelSeconds <= 0))
            return "its transit has no destination or valid clock";
        if (hull.DamageTick > nextTick || hull.Visual.Spark.Tick > nextTick && hull.Visual.Spark.Sequence != 0)
            return "it was damaged in an interval the world has not reached";
        if (!hull.Visual.Valid(design) || hull.Visual.Count > hull.Visual.Version || hull.Visual.Spark.Sequence != 0 && !hull.Visual.Spark.Contact.Valid(design))
            return "its dents do not hold together";

        return null;
    }

    // Written so that what is not a number fails it.
    private static bool Moves(Vector3 value) => value.Length() <= SaveLimits.MaxMotion;

    private static bool IsFinite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    /// <summary>
    /// Copies the world as it stands between two intervals into the capture buffer. Takes no memory and looks
    /// at nothing but the server's own state. The catalogue is taken by its arrays, which are replaced and never
    /// written to, with the count that goes with them. False if the world does not fit the buffer, which the
    /// checks before every growth are there to make impossible: nothing is cut to fit, the capture is given up.
    /// </summary>
    private bool Capture(WorldSnapshot buffer)
    {
        if (_ownerCount > buffer.Owners.Length || _hulls.Count > buffer.Hulls.Length || _hulls.BlockTotal > buffer.HitPoints.Length
            || _rocks.Deltas.Length > buffer.Rocks.Length || _chartCount > buffer.Charts.Length
            || _rockEdits.Log.RockCount > buffer.EditedRocks.Length || _rockEdits.Log.Count > buffer.RockEdits.Length)
            return false;

        if (!CaptureModules(buffer)) return false;
        if (!CaptureDroneScans(buffer)) return false;
        _charts.AsSpan(0, _chartCount).CopyTo(buffer.Charts);
        buffer.ChartCount = _chartCount;
        buffer.Compatibility = _compatibility;
        buffer.WorldId = _worldId;
        buffer.Name = _worldName;
        buffer.CreatedUnixMs = _worldCreated;
        buffer.Seed = _galaxySeed;
        buffer.SpawnSector = _spawnSector;
        buffer.SettingIds = _settingIds;
        buffer.SettingCount = _settingIds.Length;
        var definitions = _content.SettingCatalog.Definitions;
        var settings = _content.Settings;
        for (var i = 0; i < definitions.Length; i++)
            buffer.SettingValues[i] = settings.Get(definitions[i]);

        buffer.SettingValues[_content.Rules.WreckLifetimeIndex] = _wreckSettings.Minutes;
        buffer.SettingValues[_content.Rules.WreckMaxIndex] = _wreckSettings.PerSector;

        buffer.NextWorldTick = _tick;
        buffer.CapturedUnixMs = _clock.GetUtcNow().ToUnixTimeMilliseconds();
        buffer.NextOwnerId = _nextPlayerId;
        buffer.NextEntityId = _nextEntityId;

        // One read of each: the two arrays were replaced together by this thread, so they are one catalogue.
        buffer.Designs = _catalogue.Bytes;
        buffer.DesignHashes = _catalogue.Hashes;
        buffer.DesignCount = buffer.Designs.Length;
        buffer.DroneDesign = _content.DroneDesign;
        buffer.WorkDroneDesign = _content.WorkDroneDesign;
        buffer.StarterDesign = _content.StarterDesign;
        buffer.StartingFleet = _content.StartingFleet;

        buffer.HullCount = 0;
        buffer.BlockCount = 0;
        buffer.LossCount = 0;
        buffer.TankCount = 0;
        buffer.CargoCount = 0;
        buffer.BayCount = 0;
        buffer.BinCount = 0;
        buffer.ActionGroupCount = 0;
        buffer.CargoRules = SavedCargoRules.Of(_content);
        buffer.FreeContainerCount = _containers.Items.Length;
        buffer.NextContainerId = _containers.NextId;
        _containers.Items.CopyTo(buffer.FreeContainers);
        for (var i = 0; i < _hulls.Slots; i++)
        {
            if (!_hulls.IsAliveAt(i))
                continue;
            ref var info = ref _hulls.Info(i);

            // A drone out of its bay is not saved: the save counts it back into the bay it came from.
            if (info.WorkDrone)
                continue;
            var points = _hulls.BlockStates.HitPoints(info.BlockState);
            var lost = _hulls.BlockStates.Losses(info.BlockState);
            ref var saved = ref buffer.Hulls[buffer.HullCount++];
            saved.Entity = info.Entity;
            saved.Owner = info.Owner;
            saved.Design = info.Design;
            saved.EscapeDrone = info.EscapeDrone;
            saved.Cold = info.Cold;
            saved.DamageTick = info.DamageTick;
            saved.WreckBorn = info.WreckBorn;
            saved.WreckAge = info.WreckAge;
            saved.State = _hulls.State(i);

            // What the hull has of each fuel is its tanks added up: the tanks are saved, the sum is made again.
            saved.State.Fuel = default;
            saved.Order = info.Order;
            saved.Visual = info.Visual;
            saved.HitTotal = _hulls.BlockStates.HitTotal(info.BlockState);
            saved.BlockStart = buffer.BlockCount;
            saved.Blocks = points.Length;
            saved.LossStart = buffer.LossCount;
            saved.LossCount = lost.Length;
            points.CopyTo(buffer.HitPoints.AsSpan(buffer.BlockCount));

            // A world closed in the middle of a ram plays on with what is left of it.
            saved.Rams = info.Rams;
            saved.Family = info.Family;
            saved.BrokenBy = info.BrokenBy;
            _hulls.BlockStates.RamShares(info.BlockState).CopyTo(buffer.RamShares.AsSpan(buffer.BlockCount));
            lost.CopyTo(buffer.Losses.AsSpan(buffer.LossCount));
            buffer.BlockCount += points.Length;
            buffer.LossCount += lost.Length;

            // A tank is a block, so the room for every hull's blocks is room for every hull's tanks.
            var fuel = _hulls.BlockStates.Tanks(info.BlockState);
            saved.TankStart = buffer.TankCount;
            saved.Tanks = fuel.Length;
            fuel.CopyTo(buffer.TankFuel.AsSpan(buffer.TankCount));
            buffer.TankCount += fuel.Length;
            var cargo = _hulls.BlockStates.Cargo(info.BlockState);
            saved.CargoStart = buffer.CargoCount;
            saved.CargoCount = cargo.Length;
            cargo.CopyTo(buffer.Cargo.AsSpan(buffer.CargoCount));
            buffer.CargoCount += cargo.Length;

            // A bay is a block, so the room for every hull's blocks is room for every hull's bays.
            var page = PageOf(_hulls.HandleAt(i));
            var bays = page >= 0 ? _content.Designs[info.Design].Bays : [];
            saved.BayStart = buffer.BayCount;
            saved.Bays = bays.Length;
            saved.AutoPickup = page >= 0 && _bayPages[page].AutoPickup;
            saved.PickUpOres = page >= 0 && _bayPages[page].PickUpOres;

            // A bin is a block, so the room for every hull's blocks is room for every hull's bins.
            var ore = _hulls.BlockStates.Bins(info.BlockState);
            saved.BinStart = buffer.BinCount;
            saved.Bins = ore.Length;
            ore.CopyTo(buffer.OreBins.AsSpan(buffer.BinCount));
            buffer.BinCount += ore.Length;
            // A lost bay keeps nothing, and a load refuses one that does. Its drones out dock as a recall would send
            // them: in the hull's other bays, as far as those have room. The rest have no bay to come home to.
            var alive = _hulls.Blocks(i);
            var homeless = 0;
            for (var b = 0; b < bays.Length; b++)
            {
                var capacity = _content.Designs[info.Design].Types[bays[b]].Bay!.Capacity;
                var live = BlockSet.Has(alive, bays[b]);
                var stocked = live ? SavedStock(page, b, capacity) : 0;
                if (!live) homeless += _bayPages[page].Bays[b].Out;
                buffer.BayStocked[buffer.BayCount] = (byte)stocked;
                buffer.BayRebuild[buffer.BayCount++] = !live || stocked >= capacity ? 0 : SavedRebuild(page, b);
            }

            for (var b = 0; b < bays.Length && homeless > 0; b++)
            {
                if (!BlockSet.Has(alive, bays[b])) continue;
                var capacity = _content.Designs[info.Design].Types[bays[b]].Bay!.Capacity;
                ref var stocked = ref buffer.BayStocked[saved.BayStart + b];
                var taken = Math.Min(homeless, capacity - stocked);
                stocked += (byte)taken;
                homeless -= taken;
                if (stocked >= capacity) buffer.BayRebuild[saved.BayStart + b] = 0;
            }

            CaptureActionGroups(buffer, i, buffer.HullCount - 1);
        }

        buffer.OreChunkCount = _chunks.Items.Length;
        buffer.NextOreChunkId = _chunks.NextId;
        _chunks.Items.CopyTo(buffer.OreChunks);

        // An owner whose hull went while they were away is saved as flying nothing: they get a drone when let in.
        for (var i = 0; i < _ownerCount; i++)
        {
            buffer.Owners[i] = _owners[i];
            if (_owners[i].Controlled != 0 && !FindEntity(_owners[i].Controlled, _owners[i].Id).IsValid)
                buffer.Owners[i].Controlled = 0;
        }

        buffer.OwnerCount = _ownerCount;
        var rocks = _rocks.Deltas;
        rocks.CopyTo(buffer.Rocks);
        buffer.RockCount = rocks.Length;
        CaptureRockEdits(buffer);
        return true;
    }

    /// <summary>
    /// Once per callback of a saved world, after its interval or instead of it: starts a save when the world
    /// has changed, the time has come and the buffer is free. A save that failed is made again, of the state the
    /// world has by then, after a shorter wait. Nothing is queued: while a save is being written this does
    /// nothing, and the world's changes wait in the world.
    /// </summary>
    private void ServiceSave(long now)
    {
        var worker = _save!;
        ProcessClaimResult();
        var report = worker.Latest;
        if (_claimOwner >= 0)
        {
            if (_claimOperation != 0)
                return;
            if (Volatile.Read(ref _closePhase) != (int)ClosePhase.Open)
                return;
            if (report.Halted || _captureBroken)
            {
                _claimState = report.Unknown ? ClaimState.Unknown : report.Outcome == CommitOutcome.Conflict ? ClaimState.Conflict : ClaimState.Rejected;
                _claimOwner = -1;
                _claimAccount = default;
                return;
            }
            if (!worker.TryBeginCapture(out var candidate))
                return;
            report = worker.Latest;
            if (report.Halted)
            {
                worker.Abandon();
                _claimState = report.Unknown ? ClaimState.Unknown : report.Outcome == CommitOutcome.Conflict ? ClaimState.Conflict : ClaimState.Rejected;
                _claimOwner = -1;
                _claimAccount = default;
                return;
            }
            if (!Capture(candidate))
            {
                worker.Abandon();
                _captureBroken = true;
                _claimState = ClaimState.Rejected;
                _claimOwner = -1;
                return;
            }
            candidate.Owners[_claimOwner].Account = _claimAccount;
            _claimOperation = worker.Submit(false, _dirty);
            _lastCapture = now;
            return;
        }
        if (report.Halted || _captureBroken || _dirty == report.SavedRevision)
            return;
        if (now - _lastCapture < (report.Failures > 0 ? _retryInterval : _autosaveInterval))
            return;
        if (!worker.TryBeginCapture(out var buffer))
            return;

        _lastCapture = now;
        if (Capture(buffer))
        {
            worker.Submit(final: false, _dirty);
            return;
        }

        worker.Abandon();
        _captureBroken = true;
        Logs.Sim.Error("The world no longer fits a save; saving has stopped and the last completed save stands.");
    }

    /// <summary>
    /// A callback of a saved world that was asked to close. The world is frozen: this is all that runs. It
    /// waits for the buffer an earlier save may still hold, captures the frozen state once, and waits for the
    /// worker to commit it; then the connections are let go and the loop is told to stop.
    /// </summary>
    private void ServiceClose()
    {
        var worker = _save!;
        ProcessClaimResult();
        if (_claimOwner >= 0)
        {
            if (_claimOperation != 0)
                return;
            _claimOwner = -1;
            _claimAccount = default;
            _claimState = ClaimState.Cancelled;
        }
        switch ((ClosePhase)Volatile.Read(ref _closePhase))
        {
            case ClosePhase.Freezing:
                if (worker.Latest.Halted || _captureBroken)
                {
                    // Saving stopped earlier in this run: nothing more is written, and the close says why.
                    EndClose(worker.Latest.Unknown ? FinalCommitOutcome.Unknown : FinalCommitOutcome.Failed);
                }
                else if (worker.TryBeginCapture(out var buffer))
                {
                    if (Capture(buffer))
                    {
                        worker.Submit(final: true, _dirty);
                        Volatile.Write(ref _closePhase, (int)ClosePhase.Saving);
                    }
                    else
                    {
                        worker.Abandon();
                        _captureBroken = true;
                        EndClose(FinalCommitOutcome.Failed);
                    }
                }

                break;

            case ClosePhase.Saving:
                var report = worker.Latest;
                if (report.FinalDone)
                    EndClose(report.FinalCommitted ? FinalCommitOutcome.Committed : report.Unknown ? FinalCommitOutcome.Unknown : FinalCommitOutcome.Failed);
                break;
        }
    }

    private void EndClose(FinalCommitOutcome outcome)
    {
        CompleteClose(outcome);
        DisconnectAll();
        Logs.Sim.Info(outcome == FinalCommitOutcome.Committed ? $"World saved and closed at tick {_tick}" : $"World closed at tick {_tick} without a final save");

        // From the loop's own thread this only asks; the loop ends after this callback.
        _loop.Stop();
    }

    /// <summary>Ends the close with an outcome, once. The outcome is written before the phase that says it is there.</summary>
    private void CompleteClose(FinalCommitOutcome outcome)
    {
        if (Volatile.Read(ref _closePhase) == (int)ClosePhase.Completed)
            return;
        Volatile.Write(ref _closeFinal, (int)(_save is null ? FinalCommitOutcome.NotPersisted : outcome));
        Volatile.Write(ref _closePhase, (int)ClosePhase.Completed);
    }

    /// <summary>
    /// Stops the save worker when the server is disposed and settles what the close came to. The worker writes
    /// the capture it already holds, a final one included, and is waited for a bounded time: a store that does
    /// not return is left to its background thread, and the close is reported as abandoned.
    /// </summary>
    private void StopSaving()
    {
        if (_save is not { } worker)
        {
            CompleteClose(FinalCommitOutcome.NotPersisted);
            return;
        }

        worker.RequestStop();
        var stopped = worker.Join(_stopTimeout);
        var report = worker.Latest;
        CompleteClose(
            (ClosePhase)Volatile.Read(ref _closePhase) switch
            {
                _ when !stopped => FinalCommitOutcome.Abandoned,
                ClosePhase.Saving when report.FinalDone => report.FinalCommitted ? FinalCommitOutcome.Committed : report.Unknown ? FinalCommitOutcome.Unknown : FinalCommitOutcome.Failed,
                ClosePhase.Saving or ClosePhase.Freezing => FinalCommitOutcome.Abandoned,
                _ => _tickFaulted ? FinalCommitOutcome.SkippedAfterFault : FinalCommitOutcome.NotRequested,
            }
        );
    }

    /// <summary>The slot of the owner with a number, or -1.</summary>
    private int OwnerSlot(uint id)
    {
        for (var i = 0; i < _ownerCount; i++)
            if (_owners[i].Id == id) return i;
        return -1;
    }

    /// <summary>The slot of the world's local owner, or -1 if it has none yet.</summary>
    private int LocalOwner()
    {
        for (var i = 0; i < _ownerCount; i++)
            if (_owners[i].Kind == OwnerKind.Local) return i;
        return -1;
    }

    /// <summary>True while a connection is let in as the owner in a slot.</summary>
    private bool OwnerBound(int slot)
    {
        foreach (var connection in _connections)
            if (connection.State == ConnectionState.Active && connection.OwnerSlot == slot) return true;
        return false;
    }

    /// <summary>The live hull with a durable name, if it belongs to an owner; an invalid handle otherwise.</summary>
    private HullHandle FindEntity(ulong entity, uint owner)
    {
        for (var i = 0; i < _hulls.Slots; i++)
        {
            if (_hulls.IsAliveAt(i) && _hulls.Info(i).Entity == entity)
                return _hulls.Info(i).Owner == owner ? _hulls.HandleAt(i) : default;
        }

        return default;
    }

    /// <summary>
    /// Whether a saved world has room for this many more hulls and blocks. Asked before anything is created, so
    /// the world never holds more than its save has room for. One drone per owner is kept back from every other
    /// use: a pilot whose hull is destroyed is put in a drone whatever else the world holds, and at most one
    /// such drone exists per owner at a time. A world that is not saved has no such bound. A refusal is
    /// counted here, for <see cref="SaveStatus.RefusedGrowth"/>: whoever asks only has to not grow.
    /// <para>
    /// The rule this keeps, and <see cref="RestoreWorld"/> checks of a save: leave out, for each owner, the
    /// escape drone they fly, up to a stock drone's blocks; every other hull and block fits the limits less one
    /// stock drone per owner. Every way a hull comes into the world keeps it: a fleet, a launched drone and a
    /// larger edit ask here first, and the drone of a pilot whose hull is gone, or of an owner let in without
    /// one, becomes that owner's one drone. So the unasked drone always fits, and a capture never overflows.
    /// </para>
    /// </summary>
    private bool HasRoom(int hulls, long blocks)
    {
        if (_save is null)
            return true;
        if (_hulls.Count + hulls <= _saveLimits.MaxHulls - _saveLimits.MaxOwners
            && _hulls.BlockTotal + blocks <= _saveLimits.MaxBlocks - (long)_saveLimits.MaxOwners * _content.Designs[_content.DroneDesign].BlockCount)
            return true;
        Volatile.Write(ref _refusedGrowth, _refusedGrowth + 1);
        return false;
    }

    /// <summary>Whether the world can take a new owner with a whole starting fleet.</summary>
    private bool HasRoomForOwner()
    {
        long blocks = _content.Designs[FirstShip].BlockCount;
        foreach (var design in _content.StartingFleet)
            blocks += _content.Designs[design].BlockCount;
        if (_ownerCount < _saveLimits.MaxOwners && _nextPlayerId != uint.MaxValue)
            return HasRoom(1 + _content.StartingFleet.Length, blocks);
        Volatile.Write(ref _refusedGrowth, _refusedGrowth + 1);
        return false;
    }

    /// <summary>
    /// Creates a hull and gives it its durable name: a new one, or <paramref name="entity"/> for the hull that
    /// replaces another in a repair or an edit and is still that ship. Creating a hull can move the hull
    /// storage: hold no reference into it across this call. Every tank starts full or empty as the caller says:
    /// a first spawn and an escape drone are full; a ship built new and a hull that replaces another start empty
    /// and the caller gives each tank what the old hull's held (<see cref="CarryFuel"/>).
    /// </summary>
    private HullHandle CreateHull(uint owner, byte design, Double3 position, bool fullTanks, ulong entity = 0)
    {
        var handle = _hulls.Create(owner, design, _content.Designs[design], position);
        if (!fullTanks)
        {
            _hulls.BlockStates.EmptyTanks(_hulls.Info(handle.Index).BlockState);
            _hulls.State(handle.Index).Fuel = default;
        }

        _hulls.Info(handle.Index).Entity = entity != 0 ? entity : _nextEntityId++;
        AttachBays(handle);
        ClearActionGroups(handle.Index);
        return handle;
    }

    /// <summary>Puts a connection at the controls of a hull, and writes it down for the owner the connection is let in as.</summary>
    private void SetHull(Connection connection, HullHandle hull)
    {
        connection.Hull = hull;
        if (connection.OwnerSlot >= 0)
            _owners[connection.OwnerSlot].Controlled = _hulls.Info(hull.Index).Entity;
    }

    /// <summary>
    /// Puts a connection that was let in as an existing owner back into the hull the owner flies. This is not a
    /// change of control: the hull keeps its order, so a jump that was charging when the world was saved goes on
    /// charging. Only what belongs to a connection starts over, the order counter with it. An owner whose hull
    /// is gone gets a drone from the spawn point, as a pilot whose drone was destroyed does.
    /// </summary>
    private void Rebind(Connection connection)
    {
        var owner = _owners[connection.OwnerSlot];
        var hull = owner.Controlled != 0 ? FindEntity(owner.Controlled, owner.Id) : default;
        if (!hull.IsValid)
        {
            hull = CreateHull(owner.Id, (byte)_content.DroneDesign, SpawnPoint, fullTanks: true);
            ref var drone = ref _hulls.Info(hull.Index);
            drone.EscapeDrone = true;
            drone.DamageTick = _tick;
        }

        ref var info = ref _hulls.Info(hull.Index);
        info.Piloted = true;
        info.OrderId = 0;
        SetHull(connection, hull);
    }
}
