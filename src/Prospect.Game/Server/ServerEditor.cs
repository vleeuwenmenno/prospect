using System.Numerics;
using System.Security.Cryptography;
using Prospect.Engine.Diagnostics;
using Prospect.Engine.Net;
using Prospect.Engine.Time;
using Prospect.Game.Protocol;
using Prospect.Game.World;

namespace Prospect.Game.Server;

/// <summary>
/// The ship editor's side of the server. A player asks to edit the hull they fly; the server allows it once the
/// hull has gone long enough without damage, and ends the edit the moment the hull is damaged, left, destroyed or
/// sent into a jump. A committed design arrives in ordered chunks into one of a fixed number of buffers, is
/// checked off the tick, and is added to the catalogue, which only grows. The hull is replaced by a new hull of
/// the new design when its owner's client can show it. A repair is the same replacement by the design the hull
/// has: no bytes, no check, no new number. A ship of parts is edited the same way, by a tree of parts in place of
/// a grid of blocks; a hull never changes kind. Everything here runs on the tick thread except the check.
/// </summary>
public sealed partial class ServerHost
{
    /// <summary>
    /// One design held while it arrives and is checked. The buffer is taken when the server starts, so receiving
    /// a design takes no memory, and a server holds as many as its rules give it buffers.
    /// </summary>
    private sealed class EditUpload(int bytes)
    {
        public readonly byte[] Buffer = new byte[bytes];
        public readonly byte[] Hash = new byte[SHA256.HashSizeInBytes];
        public int Total;
        public int Received;

        /// <summary>True from the commit that took the buffer until nothing reads it any more.</summary>
        public bool Held;

        /// <summary>The check, which reads the buffer until it completes.</summary>
        public Task<EditChecked?>? Worker;

        /// <summary>True when the edit ended while the check ran: the buffer is free once the check completes.</summary>
        public bool Orphaned;
    }

    /// <summary>A design that passed the check, with the bytes and hash the catalogue keeps. Nothing writes to them again.</summary>
    private sealed record EditChecked(HullDesign Design, byte[] Bytes, byte[] Hash);

    private EditUpload[] _uploads = [];
    private readonly CancellationTokenSource _editCancel = new();
    private uint _nextEditToken;
    private bool _editStopped;

    /// <summary>How many designs the catalogue had when the server started: what a client's own files can hold.</summary>
    private int _startupDesigns;

    private void ReceiveEditor(Connection connection, ref NetReader reader)
    {
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        if (!EditorRequestMessage.TryRead(ref reader, hash, out var request))
            return;

        switch (request.Kind)
        {
            case EditorRequestKind.NewShip:
                BeginNewShip(connection, request.Name, parts: false);
                break;
            case EditorRequestKind.NewPartShip:
                BeginNewShip(connection, request.Name, parts: true);
                break;
            case EditorRequestKind.Begin:
                BeginEdit(connection, request.Hull);
                break;
            case EditorRequestKind.Cancel:
                if (connection.EditPhase != EditorPhase.Closed && request.Token == connection.EditToken)
                    EndEdit(connection, EditorReason.Cancelled);
                else
                    SendEditorState(connection);
                break;
            case EditorRequestKind.Repair:
                RepairEdit(connection, request.Token);
                break;
            case EditorRequestKind.JettisonContainer:
                JettisonContainer(connection, request);
                break;
            case EditorRequestKind.AddContainer:
                AddContainer(connection, request);
                break;
            case EditorRequestKind.FillTank:
                FillTanks(connection, request);
                break;
            default:
                CommitEdit(connection, request, hash);
                break;
        }
    }

    /// <summary>The fewest ticks between two tank fills of one player: a quarter of a second.</summary>
    private const long FillIntervalTicks = TickLoop.SimulationHz / 4;

    /// <summary>
    /// Debug, for local games: fills the tanks in the blocks the request names to capacity, in the hull of the open
    /// edit. Only when the server allows it (<see cref="ServerConfig.AllowDebugFill"/>). Everything is checked
    /// before anything is written: the edit is the sender's and open, the hull is the sender's own, and each block
    /// is in range and a tank the hull has not lost; one bad block refuses the whole request. Each tank is written
    /// through the block state and the hull's fuel is added up again, as every change to a tank must. The edit
    /// stays open whatever the answer. To be removed with the Fill tank button.
    /// </summary>
    private void FillTanks(Connection connection, in EditorRequestMessage request)
    {
        if (!_allowDebugFill)
        {
            ReplyEdit(connection, EditorReason.FillOff);
            return;
        }

        if (connection.EditPhase != EditorPhase.Open || request.Token != connection.EditToken)
        {
            SendEditorState(connection);
            return;
        }

        var invalid = EditInvalid(connection);
        if (invalid != EditorReason.None)
        {
            EndEdit(connection, invalid);
            return;
        }

        // Owned by the sender: a hull edited from the drone is the player's own, and EditInvalid checked that too.
        var index = connection.EditHull.Index;
        if (_hulls.Info(index).Owner != connection.PlayerId)
        {
            ReplyEdit(connection, EditorReason.FillRefused);
            return;
        }

        if (_tick < connection.EditNextFill)
        {
            ReplyEdit(connection, EditorReason.TooSoon, 1);
            return;
        }

        connection.EditNextFill = _tick + FillIntervalTicks;
        var design = _content.Designs[_hulls.Info(index).Design];
        var state = _hulls.Info(index).BlockState;
        var alive = _hulls.BlockStates.Alive(state);
        var tanks = design.Tanks;
        for (var i = 0; i < request.FillCount; i++)
        {
            var block = request.Blocks[i];
            if ((uint)block >= (uint)design.BlockCount || design.TankOf(block) < 0 || !BlockSet.Has(alive, block))
            {
                ReplyEdit(connection, EditorReason.FillRefused);
                return;
            }
        }

        var levels = _hulls.BlockStates.TankLevels(state);
        for (var i = 0; i < request.FillCount; i++)
        {
            var tank = design.TankOf(request.Blocks[i]);
            levels[tank] = tanks[tank].Capacity;
        }

        _hulls.State(index).Fuel = TankFuel.Total(levels, tanks);

        // A ship of parts weighs what its tanks hold, and between ticks its figures are those of what it holds now.
        _field.ReadPartFigures(index);
        ReplyEdit(connection, EditorReason.FillDone);
    }

    /// <summary>
    /// Rebuilds the edited hull as the design it has: the blueprint, which no loss changes. It goes the way of a
    /// committed design the catalogue already holds, so the same things end or refuse it: a stale token, damage
    /// since the edit began, a jump, leaving the hull, and the time between a player's commits. A hull that has
    /// lost no block and no hull points is left alone; a shield that is down is not the hull's damage. A repair
    /// restores blocks, not fuel: the new hull holds the tanks the old one had. Repair is free for now, as building is.
    /// </summary>
    private void RepairEdit(Connection connection, uint token)
    {
        if (connection.EditPhase != EditorPhase.Open || token != connection.EditToken)
        {
            SendEditorState(connection);
            return;
        }

        var invalid = EditInvalid(connection);
        if (invalid != EditorReason.None)
        {
            EndEdit(connection, invalid);
            return;
        }

        // A ship of parts is repaired as one of blocks is: replaced by the design it has, every part back, by the
        // replacement its own kind has (ReplacePartHull). A part that was lost comes back with an empty tank.
        var design = _hulls.Info(connection.EditHull.Index).Design;
        if (!NeedsRepair(connection))
            ReplyEdit(connection, EditorReason.NoChange);
        else if (_tick < connection.EditNextCommit)
            ReplyEdit(connection, EditorReason.TooSoon, WaitSeconds(connection.EditNextCommit - _tick));
        else
        {
            connection.EditNextCommit = _tick + (long)_content.Editor.CommitSeconds * TickLoop.SimulationHz;
            Publish(connection, design);
        }
    }

    /// <summary>
    /// Allows a player to edit the hull they fly, or says why not. Other players nearby do not stand in the way
    /// and the hull is not protected while it is edited: damage ends the edit.
    /// </summary>
    private void BeginEdit(Connection connection, uint hull)
    {
        // A design that is on its way or being shown must be cancelled first; asking again says where it stands.
        if (connection.EditPhase is EditorPhase.Receiving or EditorPhase.Checking or EditorPhase.Publishing)
        {
            SendEditorState(connection);
            return;
        }

        connection.EditPhase = EditorPhase.Closed;
        connection.RemoteEdit = false;
        if (!_hulls.IsAlive(connection.Hull) || connection.Hull.Packed != hull)
        {
            RefuseEdit(connection, hull, EditorReason.NotPiloting, 0);
            return;
        }

        // A damaged hull's edit opens, of parts as of blocks: a repair is asked inside it, and a design committed
        // for it before that is answered with RepairFirst (CommitEdit).
        ref var info = ref _hulls.Info(connection.Hull.Index);
        if (_hulls.State(connection.Hull.Index).Jump != JumpPhase.None || info.Order.Kind == OrderKind.Jump || (connection.Order.Kind == OrderKind.Jump && connection.OrderId != info.OrderId))
        {
            RefuseEdit(connection, hull, EditorReason.Jumping, 0);
            return;
        }

        var left = _content.Editor.QuietTicksLeft(_tick, info.DamageTick);
        if (left > 0)
        {
            RefuseEdit(connection, hull, EditorReason.Quiet, WaitSeconds(left));
            return;
        }

        // Zero never names an edit, so a client can tell "no edit" from the first one.
        if (++_nextEditToken == 0)
            _nextEditToken = 1;
        connection.EditPhase = EditorPhase.Open;
        connection.EditToken = _nextEditToken;
        connection.EditHull = connection.Hull;
        connection.EditStartTick = _tick;
        ReplyEdit(connection, EditorReason.None);
    }

    /// <summary>
    /// Takes the announcement of a design. Everything that can refuse it without the bytes is checked here, before
    /// a buffer is taken: the edit, damage to repair first, the size, the catalogue's room, and whether the catalogue
    /// has the design already.
    /// </summary>
    private void CommitEdit(Connection connection, in EditorRequestMessage request, ReadOnlySpan<byte> hash)
    {
        if (connection.EditPhase != EditorPhase.Open || request.Token != connection.EditToken)
        {
            SendEditorState(connection);
            return;
        }

        var invalid = EditInvalid(connection);
        if (invalid != EditorReason.None)
        {
            EndEdit(connection, invalid);
            return;
        }

        // A damaged hull is repaired before it is rebuilt as anything else, whatever design is named: before a
        // buffer, a check or the catalogue is touched. Damage after the edit began has ended it above.
        if (NeedsRepair(connection))
        {
            ReplyEdit(connection, EditorReason.RepairFirst);
            return;
        }

        // A design the catalogue holds is named by its hash and takes no buffer and no decode, whatever its size: it
        // is found first. Only what is to be sent is held to a size.
        var current = _hulls.Info(connection.EditHull.Index).Design;
        var known = _catalogue.Find(hash, request.Total);

        // A ship of parts has a limit of its own, which bounds its parts before a buffer is taken.
        var most = _content.Designs[current].Parts is null ? _content.BlockTransfers.MaxBytes : _content.Editor.PartDesignBytes;
        if (known < 0 && (request.Total < 1 || request.Total > most))
        {
            ReplyEdit(connection, EditorReason.TooLarge);
            return;
        }

        if (known == current)
        {
            // The same design again is no edit; the hull keeps what it has. A repair is asked for by name.
            ReplyEdit(connection, EditorReason.NoChange);
            return;
        }

        if (known >= 0)
        {
            // The catalogue has these bytes already: nothing to send, nothing to check, no new number.
            if (!SameKind(_content.Designs[known], _content.Designs[current]))
                ReplyEdit(connection, EditorReason.WrongKind);
            else if (_tick < connection.EditNextCommit)
                ReplyEdit(connection, EditorReason.TooSoon, WaitSeconds(connection.EditNextCommit - _tick));
            else
            {
                connection.EditNextCommit = _tick + (long)_content.Editor.CommitSeconds * TickLoop.SimulationHz;
                Publish(connection, (byte)known);
            }
            return;
        }

        if (!_catalogue.Allows(request.Total))
        {
            ReplyEdit(connection, EditorReason.CatalogueFull);
            return;
        }

        if (_tick < connection.EditNextCommit)
        {
            ReplyEdit(connection, EditorReason.TooSoon, WaitSeconds(connection.EditNextCommit - _tick));
            return;
        }

        EditUpload? free = null;
        foreach (var upload in _uploads)
        {
            if (upload.Held)
                continue;
            free = upload;
            break;
        }

        if (free is null)
        {
            ReplyEdit(connection, EditorReason.Busy);
            return;
        }

        free.Held = true;
        free.Total = request.Total;
        free.Received = 0;
        hash.CopyTo(free.Hash);
        connection.EditUpload = free;
        connection.EditPhase = EditorPhase.Receiving;
        connection.EditDeadline = _tick + (long)_content.Editor.UploadSeconds * TickLoop.SimulationHz;
        connection.EditNextCommit = _tick + (long)_content.Editor.CommitSeconds * TickLoop.SimulationHz;
        ReplyEdit(connection, EditorReason.None);
    }

    /// <summary>
    /// Takes the next bytes of a design. A chunk is copied only when it is for the edit being received and starts
    /// exactly where the last one ended; anything else ends the upload, and the player may commit again.
    /// </summary>
    private void ReceiveEditorData(Connection connection, ref NetReader reader)
    {
        var ok = EditorDataMessage.TryReadHeader(ref reader, out var token, out var offset, out var count);

        // Chunks of an edit that has moved on are late, not wrong.
        if (connection.EditPhase != EditorPhase.Receiving || (ok && token != connection.EditToken))
            return;

        var upload = connection.EditUpload!;
        if (!ok || offset != upload.Received || count > upload.Total - upload.Received)
        {
            FailUpload(connection, EditorReason.UploadFailed);
            return;
        }

        reader.ReadBytes(count).CopyTo(upload.Buffer.AsSpan(offset));
        var before = upload.Received;
        upload.Received += count;

        // Once a part design's name length is in, the announced size is held to the largest design of that name the
        // catalogue admits: a short name leaves no room for records past the catalogue's part limit.
        if (before <= PartDesigns.NameLengthAt && upload.Received > PartDesigns.NameLengthAt && PartDesigns.Claims(upload.Buffer.AsSpan(0, upload.Received))
            && _content.Designs[_hulls.Info(connection.EditHull.Index).Design].Parts is not null
            && upload.Total > PartDesigns.MaxBytes(_content.Parts, upload.Buffer[PartDesigns.NameLengthAt]))
        {
            FailUpload(connection, EditorReason.TooLarge);
            return;
        }

        if (upload.Received < upload.Total)
            return;

        // The whole design is here. The hull it is for may have gone since the commit was taken.
        var invalid = EditInvalid(connection);
        if (invalid != EditorReason.None)
        {
            EndEdit(connection, invalid);
            return;
        }

        // What the bytes say they are is read before anything is decoded: a hull of blocks is never rebuilt as
        // one of parts, nor one of parts as one of blocks, and neither decoder is run on the other's bytes.
        var parts = _content.Designs[_hulls.Info(connection.EditHull.Index).Design].Parts is not null;
        if (PartDesigns.Claims(upload.Buffer.AsSpan(0, upload.Total)) != parts)
        {
            FailUpload(connection, EditorReason.WrongKind);
            return;
        }

        // Hashing, decoding and every geometry check run off the tick, on a copy of nothing: the worker reads the
        // buffer, which nobody else touches until its result has been taken.
        var buffer = upload.Buffer;
        var total = upload.Total;
        var expected = upload.Hash;
        var content = _content;
        var cancel = _editCancel.Token;
        upload.Worker = Task.Run(() =>
        {
            if (cancel.IsCancellationRequested)
                return null;
            try
            {
                var bytes = buffer.AsSpan(0, total);
                var design = DesignBytes.Decode(bytes, expected, content, parts);
                return new EditChecked(design, bytes.ToArray(), expected.AsSpan().ToArray());
            }
            catch (Exception)
            {
                // These are a stranger's bytes. Whatever they make the decoder throw, the design is refused.
                return null;
            }
        });
        connection.EditPhase = EditorPhase.Checking;
        ReplyEdit(connection, EditorReason.None);
    }

    /// <summary>
    /// Once a tick, before the hulls step: announces new designs, ends edits that no longer hold, and moves each
    /// edit on as far as it can go. Takes no memory while nothing is being edited.
    /// </summary>
    private void TickEditor(long tick)
    {
        foreach (var upload in _uploads)
        {
            if (!upload.Orphaned || !upload.Worker!.IsCompleted)
                continue;
            upload.Worker = null;
            upload.Orphaned = false;
            upload.Held = false;
        }

        foreach (var connection in _connections)
        {
            if (connection.State != ConnectionState.Active || !connection.CatalogueReady)
                continue;

            // Preserve contiguous catalogue numbering, but do not announce hidden construction as it happens.
            var required = connection.NoticedDesigns;
            for (var slot = 0; slot < _hulls.Slots; slot++)
                if (_hulls.IsAliveAt(slot) && (_hulls.Info(slot).Owner == connection.PlayerId
                    || BlockSet.Has(connection.Visible, slot)))
                    required = Math.Max(required, _hulls.Info(slot).Design + 1);
            foreach (var editing in _connections)
                if (editing.EditPhase == EditorPhase.Publishing && _hulls.IsAlive(editing.EditHull)
                    && (editing.PlayerId == connection.PlayerId || BlockSet.Has(connection.Visible, editing.EditHull.Index)))
                    required = Math.Max(required, editing.EditDesign + 1);
            while (connection.NoticedDesigns < required)
            {
                var id = connection.NoticedDesigns;
                var writer = new NetWriter(_sendBuffer);
                DesignNoticeMessage.Write(ref writer, (byte)id, _catalogue.Bytes[id].Length, _catalogue.Hashes[id]);
                if (!connection.Transport.Send(connection.Peer, NetChannel.Reliable, writer.Written))
                    break;
                connection.NoticedDesigns++;
            }

            if (connection.EditReplyDirty)
                SendEditorState(connection);
            if (connection.EditPhase == EditorPhase.Closed)
                continue;

            var invalid = EditInvalid(connection);
            if (invalid != EditorReason.None)
            {
                EndEdit(connection, invalid);
                continue;
            }

            if (connection.EditPhase == EditorPhase.Receiving && tick > connection.EditDeadline)
                FailUpload(connection, EditorReason.UploadTimedOut);
            if (connection.EditPhase == EditorPhase.Checking && connection.EditUpload!.Worker!.IsCompleted)
            {
                if (connection.CreatingShip) DecideNewShip(connection);
                else Decide(connection);
            }
            if (connection.EditPhase == EditorPhase.Publishing)
                TryReplace(connection, tick);
        }
    }

    /// <summary>
    /// Why an edit can no longer go on, or none. Asked every tick an edit is open, again when a design is
    /// committed, after it has been checked and before the hull is replaced.
    /// </summary>
    private EditorReason EditInvalid(Connection connection)
    {
        if (!_hulls.IsAlive(connection.EditHull) || (connection.RemoteEdit ? connection.Hull != connection.EditPilot || !_hulls.IsAlive(connection.Hull) || !_hulls.Info(connection.Hull.Index).EscapeDrone || _hulls.Info(connection.EditHull.Index).Owner != connection.PlayerId : connection.Hull != connection.EditHull))
            return EditorReason.HullChanged;
        ref var info = ref _hulls.Info(connection.EditHull.Index);

        // Compared, never subtracted: a hull that was never damaged carries the lowest tick there is.
        if (info.DamageTick >= connection.EditStartTick)
            return EditorReason.Damaged;
        if ((connection.RemoteEdit && _hulls.State(connection.Hull.Index).Jump != JumpPhase.None) || _hulls.State(connection.EditHull.Index).Jump != JumpPhase.None || info.Order.Kind == OrderKind.Jump || (connection.Order.Kind == OrderKind.Jump && connection.OrderId != info.OrderId))
            return EditorReason.Jumping;
        return EditorReason.None;
    }

    /// <summary>
    /// Whether the edited hull has lost a block or hull points, as <see cref="HullDesign.NeedsRepair"/> says. A
    /// shield that is down is not damage to the hull.
    /// </summary>
    private bool NeedsRepair(Connection connection) => NeedsRepair(connection.EditHull.Index);

    private bool NeedsRepair(int index)
    {
        return _content.Designs[_hulls.Info(index).Design].NeedsRepair(_hulls.Revision(index), _hulls.State(index).Hull, _hulls.Info(index).Visual.Count);
    }

    /// <summary>Takes the result of a check and, for a design that passed, gives it its place in the catalogue.</summary>
    private void Decide(Connection connection)
    {
        var upload = connection.EditUpload!;
        var result = upload.Worker!.IsCompletedSuccessfully ? upload.Worker.Result : null;
        ReleaseUpload(connection);
        if (result is null)
        {
            connection.EditPhase = EditorPhase.Open;
            ReplyEdit(connection, EditorReason.Invalid);
            return;
        }

        // Refused at the commit already; asked again so that no path to the catalogue skips it.
        if (NeedsRepair(connection))
        {
            connection.EditPhase = EditorPhase.Open;
            ReplyEdit(connection, EditorReason.RepairFirst);
            return;
        }

        // The design must be the edited hull's kind: its class and block size decide what it is and how large
        // the grid is in space, and its name and colour are shown to everyone.
        var current = _hulls.Info(connection.EditHull.Index).Design;
        if (!SameKind(result.Design, _content.Designs[current]))
        {
            connection.EditPhase = EditorPhase.Open;
            ReplyEdit(connection, EditorReason.WrongKind);
            return;
        }

        Span<HoldContainer> planned = stackalloc HoldContainer[BlockStateStore.MaxContainers];
        var cargo = _hulls.BlockStates.Cargo(_hulls.Info(connection.EditHull.Index).BlockState);
        if (!CargoTransfer.TryPlan(_content, _content.Designs[current], result.Design, cargo, planned, CargoScratch))
        {
            connection.EditPhase = EditorPhase.Open;
            ReplyEdit(connection, EditorReason.CargoFull);
            return;
        }

        // Asked again: another player's design may have gone in while this one was on its way.
        var id = _catalogue.Find(result.Hash, result.Bytes.Length);
        if (id == current)
        {
            connection.EditPhase = EditorPhase.Open;
            ReplyEdit(connection, EditorReason.NoChange);
            return;
        }

        if (id < 0)
        {
            if (!_catalogue.Allows(result.Bytes.Length))
            {
                connection.EditPhase = EditorPhase.Open;
                ReplyEdit(connection, EditorReason.CatalogueFull);
                return;
            }

            // The catalogue only grows: the designs it had keep their numbers and stay the same objects, so
            // every hull, record and transfer that names one stays right.
            id = _catalogue.Append(result.Bytes, result.Hash);
            _content = _content.WithDesign(result.Design);
            _field.SetDesigns(_content.Designs);
            Logs.Sim.Info($"{connection.Name} (player {connection.PlayerId}) added design {id}: {result.Design.BlockCount} blocks, {result.Bytes.Length} bytes");
        }

        Publish(connection, (byte)id);
    }

    /// <summary>The design has a number; the hull is replaced once the clients that must show it can.</summary>
    private void Publish(Connection connection, byte design)
    {
        connection.EditPhase = EditorPhase.Publishing;
        connection.EditDesign = design;
        connection.EditOwnerReady = false;
        connection.EditDeadline = _tick + (long)_content.Editor.ReadySeconds * TickLoop.SimulationHz;
        ReplyEdit(connection, EditorReason.None);
    }

    /// <summary>
    /// Replaces the hull when its owner's client is ready for the design, and the other players' clients are or
    /// have had their time. Nobody is held up meanwhile: every hull keeps flying, the edited one included.
    /// </summary>
    private void TryReplace(Connection connection, long tick)
    {
        var design = connection.EditDesign;
        if (BlockSet.Has(connection.FailedDesigns, design))
        {
            EndEdit(connection, EditorReason.ClientFailed);
            return;
        }

        if (!BlockSet.Has(connection.ReadyDesigns, design))
        {
            if (tick > connection.EditDeadline)
                EndEdit(connection, EditorReason.ClientNotReady);
            return;
        }

        if (!connection.EditOwnerReady)
        {
            connection.EditOwnerReady = true;
            connection.EditDeadline = tick + (long)_content.Editor.PeerWaitSeconds * TickLoop.SimulationHz;
        }

        // A client that is not ready is sent no hull of the design, so for it the ship would be gone until it
        // is. The others get a moment to catch up; one that never does holds nobody up for longer.
        if (tick < connection.EditDeadline)
        {
            foreach (var other in _connections)
            {
                if (other.State == ConnectionState.Active && other.CatalogueReady
                    && (other.PlayerId == connection.PlayerId || Covered(other.PlayerId, _hulls.State(connection.EditHull.Index).Position))
                    && !BlockSet.Has(other.ReadyDesigns, design) && !BlockSet.Has(other.FailedDesigns, design))
                    return;
            }
        }

        if (connection.CreatingShip) CreateNewShip(connection, design);
        else ReplaceHull(connection, design);
    }

    /// <summary>
    /// Puts a new hull of the committed design where the edited one is and removes the old one. The new hull has
    /// a new id: a hull never changes design, and a repaired hull is a new hull of the same one. It is still
    /// the same ship, so it keeps the old hull's durable name (<see cref="HullInfo.Entity"/>). It keeps the
    /// owner, the pilot, the heading and the motion, and the grid stays where it was in space, so a block that
    /// was not touched does not move. Its blocks are new and whole, as building is free. Each of its tanks keeps
    /// fuel through overlap first, then pumps spill into same-fuel room (<see cref="CarryFuel"/>). A repaired
    /// lost tank stays empty, as nothing refuels a ship. Its ore bins keep their ore the same way, overlap first
    /// (<see cref="CarryOre"/>). Its shield and battery keep the charge
    /// they had, up to what the new design holds. The old hull is removed only after the new one exists.
    /// </summary>
    private void ReplaceHull(Connection connection, byte design)
    {
        if (_hulls.Count >= HullStore.MaxHulls)
        {
            EndEdit(connection, EditorReason.HullLimit);
            return;
        }

        var old = connection.EditHull;

        // Copies: creating a hull can move the storage.
        var oldInfo = _hulls.Info(old.Index);
        var oldState = _hulls.State(old.Index);
        var from = _content.Designs[oldInfo.Design];
        var to = _content.Designs[design];

        // Asked again where the hull is made, so that no way to a replacement skips it: a hull of blocks is never
        // rebuilt as one of parts, nor one of parts as one of blocks. Each kind is then replaced by its own rule.
        if ((from.Parts is null) != (to.Parts is null))
        {
            EndEdit(connection, EditorReason.PartShip);
            return;
        }

        if (from.Parts is not null)
        {
            ReplacePartHull(connection, design, old, oldInfo, oldState, from, to);
            return;
        }

        Span<HoldContainer> planned = stackalloc HoldContainer[BlockStateStore.MaxContainers];
        var cargo = _hulls.BlockStates.Cargo(oldInfo.BlockState);
        if (!CargoTransfer.TryPlan(_content, from, to, cargo, planned, CargoScratch))
        {
            connection.EditPhase = EditorPhase.Open;
            ReplyEdit(connection, EditorReason.CargoFull);
            return;
        }
        var cargoCount = cargo.Length;

        // A saved world takes a larger design only while its save has room for the difference.
        if (to.BlockCount > from.BlockCount && !HasRoom(0, to.BlockCount - from.BlockCount))
        {
            EndEdit(connection, EditorReason.HullLimit);
            return;
        }

        // A hull's position is its design's centre. The two designs share a grid, so the new centre is the old
        // one moved by the difference of the centres, in the hull's own frame.
        var moved = (to.Pivot - from.Pivot) * to.BlockSize;
        var position = oldState.Position + Vector3.Transform(new Vector3((float)moved.X, (float)moved.Y, (float)moved.Z), oldState.Orientation);
        var next = CreateHull(oldInfo.Owner, design, position, fullTanks: false, oldInfo.Entity);

        if (!_hulls.BlockStates.TrySetCargo(_hulls.Info(next.Index).BlockState, _content, planned[..cargoCount]))
        {
            _hulls.Destroy(next);
            connection.EditPhase = EditorPhase.Open;
            ReplyEdit(connection, EditorReason.CargoFull);
            return;
        }
        CarryOre(oldInfo.BlockState, from, _hulls.Info(next.Index).BlockState, to);
        _field.RestoreFigures(next.Index);

        ref var state = ref _hulls.State(next.Index);
        ref var flight = ref _hulls.Flight(next.Index);
        state.Orientation = oldState.Orientation;
        state.Velocity = oldState.Velocity;
        state.AngularVelocity = oldState.AngularVelocity;
        state.Heat = oldState.Heat;
        state.BoostLocked = oldState.BoostLocked;
        state.Energy = Math.Min(oldState.Energy, flight.EnergyStorage);
        state.Fuel = CarryFuel(oldInfo.BlockState, from, _hulls.Info(next.Index).BlockState, to);
        CarryShield(ref state, oldState, flight);

        ref var info = ref _hulls.Info(next.Index);
        info.Piloted = oldInfo.Piloted;
        info.OrderId = connection.OrderId;
        info.DamageTick = oldInfo.DamageTick;
        info.EscapeDrone = oldInfo.EscapeDrone;
        CarryLaserHeat(oldInfo, ref info);
        CarryBays(old, next);
        _hulls.Destroy(old);

        FinishReplace(connection, old, next, design);
    }

    /// <summary>
    /// The replacement of a ship of parts by another tree of parts. The command part stays where it is in space
    /// and the hull keeps its heading and its spin, so a part that was not touched does not move. The velocity a
    /// part hull carries is that of its mass centre, which an edit moves: the new centre's is the old one's plus
    /// what the spin gives the way between them, so the ship as a whole goes on as it went. Fuel is carried tank
    /// to tank by part (<see cref="PartFuel"/>); the battery keeps its charge up to what the new parts store.
    /// Shield charge, delay and restart survive a repair or edit as they do for blocks.
    /// <para>
    /// A repair is this with the design the hull has: every part is back and whole, a tank that was not lost holds
    /// what it held, and one that was lost comes back empty, as nothing refuels a ship.
    /// </para>
    /// </summary>
    private void ReplacePartHull(Connection connection, byte design, HullHandle old, in HullInfo oldInfo, in HullState oldState, HullDesign from, HullDesign to)
    {
        // A saved world takes a larger design only while its save has room for the difference.
        if (to.BlockCount > from.BlockCount && !HasRoom(0, to.BlockCount - from.BlockCount))
        {
            EndEdit(connection, EditorReason.HullLimit);
            return;
        }

        var cargo = _hulls.BlockStates.Cargo(oldInfo.BlockState);
        Span<HoldContainer> planned = stackalloc HoldContainer[cargo.Length];
        if (!CargoTransfer.TryPlan(_content, from, to, cargo, planned, CargoScratch))
        {
            // The hold changed while the design was being published (a beam stowed a container): the edit is the
            // player's again, as a ship of blocks' is, and is not asked of the hull every tick.
            connection.EditPhase = EditorPhase.Open;
            ReplyEdit(connection, EditorReason.CargoFull);
            return;
        }

        // Read before the new hull is made: creating a hull can move the storage.
        var centre = _hulls.Flight(old.Index).CenterOfMass;
        var next = CreateHull(oldInfo.Owner, design, oldState.Position, fullTanks: false, oldInfo.Entity);
        if (!_hulls.BlockStates.TrySetCargo(_hulls.Info(next.Index).BlockState, _content, planned))
        {
            _hulls.Destroy(next);
            connection.EditPhase = EditorPhase.Open;
            ReplyEdit(connection, EditorReason.CargoFull);
            return;
        }
        var dumped = PartFuel.Transfer(from, _hulls.BlockStates.Tanks(oldInfo.BlockState), to, _hulls.BlockStates.TankLevels(_hulls.Info(next.Index).BlockState));
        CarryOre(oldInfo.BlockState, from, _hulls.Info(next.Index).BlockState, to);

        // The figures of the parts and the fuel the hull has now, and the fuel's sum with them.
        _field.RestoreFigures(next.Index);
        ref var state = ref _hulls.State(next.Index);
        ref var flight = ref _hulls.Flight(next.Index);
        state.Orientation = oldState.Orientation;
        state.AngularVelocity = oldState.AngularVelocity;
        state.Velocity = oldState.Velocity + Vector3.Transform(Vector3.Cross(oldState.AngularVelocity, flight.CenterOfMass - centre), oldState.Orientation);
        state.Heat = oldState.Heat;
        state.BoostLocked = oldState.BoostLocked;
        state.Energy = Math.Min(oldState.Energy, flight.EnergyStorage);
        CarryShield(ref state, oldState, flight);

        ref var info = ref _hulls.Info(next.Index);
        info.Piloted = oldInfo.Piloted;
        info.OrderId = connection.OrderId;
        info.DamageTick = oldInfo.DamageTick;
        info.EscapeDrone = oldInfo.EscapeDrone;
        // Heat, a wait for power and the cold a hull is in go with it, as through a ship of blocks' rebuild.
        CarryLaserHeat(oldInfo, ref info);
        CarryBays(old, next);
        _hulls.Destroy(old);
        if (dumped.Nitrogen > 0 || dumped.Hydrazine > 0 || dumped.Bipropellant > 0)
            Logs.Sim.Info($"{connection.Name} (player {connection.PlayerId}) dumped fuel no tank of the new parts had room for: nitrogen {dumped.Nitrogen:0.#} kg, hydrazine {dumped.Hydrazine:0.#} kg, bipropellant {dumped.Bipropellant:0.#} kg");
        FinishReplace(connection, old, next, design);
    }

    private static void CarryShield(ref HullState state, in HullState oldState, in FlightParams flight)
    {
        state.Shield = Math.Min(oldState.Shield, flight.ShieldCapacity);
        state.ShieldCooldown = oldState.ShieldCooldown;
        state.ShieldOffline = oldState.ShieldOffline && flight.ShieldCapacity > 0f;
    }

    /// <summary>The end of every replacement: the pilot is seated in the new hull and the edit is over.</summary>
    private void FinishReplace(Connection connection, HullHandle old, HullHandle next, byte design)
    {
        // Inputs that were queued were for the old hull.
        if (!connection.RemoteEdit)
        {
            SetHull(connection, next);
            ResetControl(connection);
        }

        connection.EditPhase = EditorPhase.Closed;
        connection.EditReply = new EditorStateMessage
        {
            Phase = EditorPhase.Applied,
            Token = connection.EditToken,
            Hull = next.Packed,
            ReplacedHull = old.Packed,
        };
        SendEditorState(connection);
        Logs.Sim.Info($"{connection.Name} (player {connection.PlayerId}) rebuilt hull {old.Packed} as {next.Packed}, design {design}");
    }

    /// <summary>Keeps fuel in overlapping tanks in the shared grid; repaired lost tanks remain empty.</summary>
    private FuelTanks CarryFuel(BlockStateHandle oldState, HullDesign from, BlockStateHandle newState, HullDesign to)
    {
        var levels = _hulls.BlockStates.TankLevels(newState);
        EditFuel.Transfer(from, _hulls.BlockStates.Tanks(oldState), to, levels);
        return TankFuel.Total(levels, to.Tanks);
    }

    /// <summary>
    /// Whether a design may stand in for a hull's: the same name, class, block size and colour, and both built of
    /// blocks or both built of parts. A design of parts is never what an edit makes of a ship of blocks, nor the
    /// other way round: a part design's blocks are stand-ins on a grid of their own, so nothing a replacement
    /// carries over (the shared grid, tanks, cargo, bins, bays) means anything between the two. A commit may name
    /// any design the catalogue holds by its hash, the part ships' included, and a player may give a ship any name,
    /// so the four figures alone do not keep them apart. The colour is compared bit for bit: -0 equals +0 as a
    /// float, but it is other bytes and so another design.
    /// </summary>
    private static bool SameKind(HullDesign design, HullDesign current) =>
        (design.Parts is null) == (current.Parts is null)
        && design.Class == current.Class && design.BlockSize == current.BlockSize && SameBits(design.Color, current.Color) && design.Name == current.Name;

    private static bool SameBits(System.Numerics.Vector3 a, System.Numerics.Vector3 b) =>
        BitConverter.SingleToInt32Bits(a.X) == BitConverter.SingleToInt32Bits(b.X)
        && BitConverter.SingleToInt32Bits(a.Y) == BitConverter.SingleToInt32Bits(b.Y)
        && BitConverter.SingleToInt32Bits(a.Z) == BitConverter.SingleToInt32Bits(b.Z);

    private static ushort WaitSeconds(long ticks) => (ushort)Math.Clamp((ticks + TickLoop.SimulationHz - 1) / TickLoop.SimulationHz, 1, ushort.MaxValue);

    /// <summary>The upload ends, the edit stays open: the player may commit again.</summary>
    private void FailUpload(Connection connection, EditorReason reason)
    {
        ReleaseUpload(connection);
        connection.EditPhase = EditorPhase.Open;
        ReplyEdit(connection, reason);
    }

    /// <summary>Ends an edit and tells the client why.</summary>
    private void EndEdit(Connection connection, EditorReason reason)
    {
        ReleaseUpload(connection);
        connection.EditPhase = EditorPhase.Closed;
        ReplyEdit(connection, reason);
        connection.CreatingShip = connection.CreatingParts = false;
    }

    /// <summary>Ends an edit without a word, for a player who is leaving.</summary>
    private void CloseEdit(Connection connection)
    {
        ReleaseUpload(connection);
        connection.EditPhase = EditorPhase.Closed;
        connection.CreatingShip = connection.CreatingParts = connection.RemoteEdit = false;
    }

    /// <summary>
    /// Lets go of the buffer an edit holds. One a check is still reading stays taken until the check completes,
    /// which <see cref="TickEditor"/> sees: the server never holds more designs than it has buffers.
    /// </summary>
    private static void ReleaseUpload(Connection connection)
    {
        var upload = connection.EditUpload;
        if (upload is null)
            return;
        connection.EditUpload = null;
        if (upload.Worker is { IsCompleted: false })
        {
            upload.Orphaned = true;
            return;
        }

        upload.Worker = null;
        upload.Held = false;
    }

    /// <summary>Answers a request to begin with a refusal; the client has no edit.</summary>
    private void RefuseEdit(Connection connection, uint hull, EditorReason reason, ushort waitSeconds)
    {
        connection.EditReply = new EditorStateMessage { Phase = EditorPhase.Closed, Reason = reason, Hull = hull, WaitSeconds = waitSeconds };
        SendEditorState(connection);
    }

    /// <summary>Tells the client where its edit stands now, with the reason for what just happened.</summary>
    private void ReplyEdit(Connection connection, EditorReason reason, ushort waitSeconds = 0)
    {
        connection.EditReply = new EditorStateMessage
        {
            Phase = connection.EditPhase,
            NewShip = connection.CreatingShip ? (connection.EditPhase == EditorPhase.Closed ? NewShipStatus.Refused : NewShipStatus.Pending) : NewShipStatus.None,
            Reason = reason,
            Token = connection.EditToken,
            Hull = connection.EditHull.Packed,
            WaitSeconds = waitSeconds,
        };
        SendEditorState(connection);
    }

    /// <summary>Sends the newest answer. One the transport refuses is kept and sent by <see cref="TickEditor"/>.</summary>
    private void SendEditorState(Connection connection)
    {
        var writer = new NetWriter(_sendBuffer);
        connection.EditReply.DebugFill = _allowDebugFill;
        connection.EditReply.Write(ref writer);
        connection.EditReplyDirty = !connection.Transport.Send(connection.Peer, NetChannel.Reliable, writer.Written);
    }

    /// <summary>A client says it can show an announced design, or that it cannot.</summary>
    private static void ReceiveDesignReady(Connection connection, ref NetReader reader)
    {
        if (!DesignReadyMessage.TryRead(ref reader, out var design, out var ready) || design < connection.ManifestDesigns || design >= connection.NoticedDesigns)
            return;
        if (ready)
        {
            BlockSet.Add(connection.ReadyDesigns, design);
            BlockSet.Remove(connection.FailedDesigns, design);
        }
        else if (!BlockSet.Has(connection.ReadyDesigns, design))
        {
            BlockSet.Add(connection.FailedDesigns, design);
        }
    }

    /// <summary>Stops the checks. Each is finite and bounded by the design limits, so this waits for them.</summary>
    private void StopEditor()
    {
        if (_editStopped)
            return;
        _editStopped = true;
        _editCancel.Cancel();
        foreach (var upload in _uploads)
        {
            try { upload.Worker?.Wait(); }
            catch (AggregateException) { }
            upload.Worker = null;
            upload.Held = upload.Orphaned = false;
        }

        _editCancel.Dispose();
    }
}
