using Prospect.Client.Input;
using Prospect.Game.Client;
using Prospect.Game.Protocol;
using Prospect.Game.World;

namespace Prospect.Client.World;

/// <summary>Why the player could not be put in control of the ship they just built.</summary>
internal enum FollowRefusal : byte
{
    /// <summary>Nothing to say: control was asked for, or there was nothing to ask for.</summary>
    None,

    /// <summary>The ship is not in the snapshot: it was lost or never arrived.</summary>
    Missing,

    /// <summary>The ship is in another sector than the drone, so the server would refuse the switch.</summary>
    OutOfSector,
}

/// <summary>Where the player's edit stands on this client.</summary>
internal enum EditorStage : byte
{
    /// <summary>No edit. The world flies as usual.</summary>
    Closed,

    /// <summary>The player asked to edit and the server has not said yes yet. The world still flies as usual.</summary>
    Requesting,

    /// <summary>The server allows the edit: the part workshop shows the ship's tree and can change it.</summary>
    Editing,

    /// <summary>A tree was committed and is on its way to the ship. The workshop's draft takes no input.</summary>
    Applying,
}

/// <summary>
/// The ship editor's client side: asks the server for an edit, follows its grant, commits a tree the part workshop
/// hands it, and follows the server's answers and the ship to fly afterwards. The draft itself is the workshop's
/// (<see cref="PartWorkshop"/>), which WorldView opens on the granted hull while <see cref="Building"/> is true. The
/// server decides everything that matters: an edit is shown only once it is granted, and a tree is only ever sent
/// with the token of the edit that is open now. Runs on the render thread.
/// </summary>
internal sealed class ShipEditor
{
    /// <summary>Seconds a request may wait for the server's answer before the editor stops waiting.</summary>
    public const float RequestTimeout = 10f;

    /// <summary>Seconds a notice about the edit stays on screen after the editor has closed.</summary>
    public const float NoticeSeconds = 6f;

    private float _time;
    private float _requestedAt;
    private uint _seenSerial;
    private uint _askedSerial;

    // The hull the player flew when the edit began, and for a new ship the hull the grant is awaited for: the edit
    // follows the granted hull, which is not the flown one when the player is in the drone.
    private uint _pilotHull;
    private uint _awaitedHull;
    private uint _commitSerial;

    // The ship a New ship just made, until its edit ends: closing that edit by the player's own hand puts them in
    // control of it. An ordinary edit, and an edit ended by the server, never does.
    private uint _createdHull;
    private uint _followHull;
    private float _followAt;
    private uint _replacedFrom, _replacedTo;

    private float _ownHull;
    private uint _ownRevision;
    private int _ownDents;

    private readonly HoldContainer[] _cargo = new HoldContainer[BlockStateStore.MaxContainers];
    private int _cargoCount;

    /// <summary>Where the edit stands.</summary>
    public EditorStage Stage { get; private set; }

    /// <summary>The design of the edited hull as the edit opened. Null while no edit is open.</summary>
    public HullDesign? Source { get; private set; }

    /// <summary>The session's content the edit was opened under.</summary>
    public GameContent? Content { get; private set; }

    /// <summary>The edited hull: the flown ship, or a ship just made from the drone.</summary>
    public uint Hull { get; private set; }

    /// <summary>The server's latest word on the edit.</summary>
    public EditorView Server { get; private set; }

    /// <summary>The ship just built that the player is to be put in control of, or zero.</summary>
    public uint FollowHull => _followHull;

    /// <summary>Seconds the editor waits for a ship just built to turn up before it says it cannot be flown.</summary>
    public const float FollowTimeout = 3f;

    /// <summary>True when the hull to follow has been awaited longer than <see cref="FollowTimeout"/>.</summary>
    public bool FollowTimedOut => _followHull != 0 && _time - _followAt > FollowTimeout;

    /// <summary>Why control of the built ship was not asked for, and when that was decided.</summary>
    public FollowRefusal FollowNotice { get; private set; }
    public float FollowNoticeAt { get; private set; } = float.NegativeInfinity;

    /// <summary>Seconds this editor has run: the clock its notices are stamped by.</summary>
    public float Time => _time;

    /// <summary>Why the last edit ended, when it did, and whether it ended by being applied or by building a ship.</summary>
    public EditorReason Notice { get; private set; }
    public bool NoticeApplied { get; private set; }
    public bool NoticeBuilt { get; private set; }
    public int NoticeWait { get; private set; }
    public float NoticeAt { get; private set; } = float.NegativeInfinity;

    /// <summary>The latest refusal of something asked within an open edit, and when.</summary>
    public EditorReason Refusal { get; private set; }
    public int RefusalWait { get; private set; }
    public float RefusalAt { get; private set; } = float.NegativeInfinity;

    /// <summary>Debug: the server's answer to the last Fill tanks request, and when it came.</summary>
    public EditorReason FillResult { get; private set; }
    public float FillResultAt { get; private set; } = float.NegativeInfinity;

    private static bool IsFillReason(EditorReason reason) => reason is EditorReason.FillDone or EditorReason.FillOff or EditorReason.FillRefused;

    /// <summary>
    /// The tree of the hull being edited, as its design has it: what the part workshop starts from. Null whenever no
    /// edit is open: every way an edit ends lets go of it.
    /// </summary>
    public PartTree? Parts { get; private set; }

    /// <summary>True while an edit is open or on its way to the ship: the part workshop shows it.</summary>
    public bool Building => Stage is EditorStage.Editing or EditorStage.Applying && Parts is not null;

    /// <summary>True while a tree may be sent: the edit is open and nothing is on its way.</summary>
    public bool CanBuild => Stage == EditorStage.Editing && Parts is not null && Source is not null && Server.Phase == EditorPhase.Open && !Server.Pending && Token != 0;

    /// <summary>True when the edit is of a ship the player has just asked for from the drone, not of the one flown.</summary>
    public bool BuildingNew => Building && Hull != _pilotHull;

    /// <summary>The token of the open edit, which a commit carries.</summary>
    public uint Token { get; private set; }

    /// <summary>The edited hull's hold as the snapshot has it, which a tree must still find room for.</summary>
    public ReadOnlySpan<HoldContainer> LiveCargo => _cargo.AsSpan(0, _cargoCount);

    /// <summary>True when the ship has lost parts or hull points, or was repaired before, so its design can rebuild it.</summary>
    public bool Damaged => Source is { } source && source.NeedsRepair(_ownRevision, _ownHull, _ownDents);

    /// <summary>Asks the server to edit the hull the player flies. The editor opens only when it says yes.</summary>
    public void Request(in HullView own, PlayerInputBridge bridge)
    {
        if (Stage != EditorStage.Closed || own.Id == 0)
            return;
        bridge.RequestEdit(own.Id);
        Stage = EditorStage.Requesting;
        _pilotHull = own.Id;
        _awaitedHull = 0;
        _createdHull = 0;
        _askedSerial = Server.Serial;
        _requestedAt = _time;
        Notice = EditorReason.None;
        NoticeApplied = false;
    }

    /// <summary>
    /// Waits for the server's grant to edit a ship it has just created for the player, who stays in the drone
    /// <paramref name="pilot"/>. The grant comes with the creation answer; the workshop opens only once the new hull
    /// is in the snapshot, as <see cref="Track"/> finds it.
    /// </summary>
    public void AwaitCreated(uint pilot, uint hull)
    {
        if (Stage != EditorStage.Closed || hull == 0)
            return;
        Stage = EditorStage.Requesting;
        _pilotHull = pilot;
        _awaitedHull = hull;
        _createdHull = hull;
        _requestedAt = _time;
        Notice = EditorReason.None;
        NoticeApplied = false;
    }

    /// <summary>
    /// The editor key, read in the shortcut phase before flight while no workshop is shown: it asks to edit the flown
    /// ship, or cancels an edit that is asked for; Escape cancels it too. A focused text field keeps its letters and
    /// its Escape. True when a key was used, so nothing else acts on it this frame. An open edit is the workshop's,
    /// which reads its own keys.
    /// </summary>
    public bool HandleKeys(ActionMap actions, InputDevices devices, in HullView own, PlayerInputBridge bridge, bool typing, bool pointerOwned)
    {
        if (actions.InterfaceShortcutPressed(devices, InputAction.ToggleEditor, typing, pointerOwned))
        {
            if (Stage == EditorStage.Closed)
                Request(own, bridge);
            else
                Cancel(bridge);
            return true;
        }

        if (Stage != EditorStage.Closed && !typing && actions.InterfaceShortcutPressed(devices, InputAction.Pause, typing, pointerOwned))
        {
            Cancel(bridge);
            return true;
        }

        return false;
    }

    /// <summary>The player cancels: whatever stage the edit is in ends.</summary>
    public void Cancel(PlayerInputBridge bridge)
    {
        if (Stage == EditorStage.Closed)
            return;
        bridge.CancelEdit();
        // Cancelling the edit of a ship just built leaves it as it was made, and the player goes to fly it.
        StartFollow(_createdHull);
        Stage = EditorStage.Closed;
        Parts = null;
        Notice = EditorReason.None;
    }

    /// <summary>Forgets everything, for a new session.</summary>
    public void Reset()
    {
        Stage = EditorStage.Closed;
        Source = null;
        Content = null;
        Parts = null;
        Server = default;
        _seenSerial = _askedSerial = _commitSerial = 0;
        _pilotHull = _awaitedHull = _createdHull = _followHull = 0;
        FollowNotice = FollowRefusal.None;
        FollowNoticeAt = float.NegativeInfinity;
        Notice = Refusal = EditorReason.None;
        _replacedFrom = _replacedTo = 0;
        _cargoCount = 0;
    }

    /// <summary>
    /// The hull an applied edit replaced and the one that replaced it, once, so the view can carry its target
    /// and selection over.
    /// </summary>
    public bool TakeReplacement(out uint from, out uint to)
    {
        from = _replacedFrom;
        to = _replacedTo;
        _replacedFrom = _replacedTo = 0;
        return from != 0 && to != 0;
    }

    /// <summary>Follows the server's answers. Call once a frame while in space, before the view reads input.</summary>
    public void Track(SessionSnapshot snapshot, PlayerInputBridge bridge, float dt)
    {
        _time += dt;
        var view = snapshot.Editor;
        Server = view;
        var fresh = view.Serial != _seenSerial;
        _seenSerial = view.Serial;
        ref var own = ref snapshot.Hulls[snapshot.OwnHull];

        switch (Stage)
        {
            case EditorStage.Requesting when _awaitedHull != 0:
                // A new ship: the grant arrived with the creation answer, and the hull may follow it a moment
                // later. The workshop opens only once the hull is here; the player stays in the drone throughout.
                if (own.Id != _pilotHull)
                {
                    bridge.CancelEdit();
                    Close(EditorReason.HullChanged, 0);
                }
                else if (view.Phase == EditorPhase.Open && view.Hull == _awaitedHull && view.Token != 0)
                {
                    var at = FindHull(snapshot, _awaitedHull);
                    if (at >= 0)
                        Enter(snapshot, snapshot.Hulls[at], view);
                }
                else if (view.Phase is EditorPhase.Closed or EditorPhase.Applied && view.Reason != EditorReason.Cancelled)
                    Close(view.Reason, view.WaitSeconds);

                if (Stage == EditorStage.Requesting && _time - _requestedAt > RequestTimeout)
                {
                    bridge.CancelEdit();
                    Close(EditorReason.Unavailable, 0);
                }

                break;

            case EditorStage.Requesting:
                if (view.Serial != _askedSerial && !view.Pending)
                {
                    _askedSerial = view.Serial;
                    if (view.Phase == EditorPhase.Open && view.Hull == own.Id && view.Token != 0)
                        Enter(snapshot, own, view);
                    else if (view.Phase == EditorPhase.Open)
                    {
                        // Granted for a hull the player no longer flies: give it back.
                        bridge.CancelEdit();
                        Close(EditorReason.HullChanged, 0);
                    }
                    else if (view.Phase == EditorPhase.Closed && view.Reason != EditorReason.Cancelled)
                        Close(view.Reason, view.WaitSeconds);
                    // A cancel's answer from an earlier edit, or a stage of one, is not the answer to this request.
                }

                if (Stage == EditorStage.Requesting && _time - _requestedAt > RequestTimeout)
                {
                    bridge.CancelEdit();
                    Close(EditorReason.Unavailable, 0);
                }

                break;

            case EditorStage.Editing:
                // The edited hull is the granted one: the flown ship for an own edit, a ship made from the drone
                // otherwise. Its figures are read from its own record, never the flown hull's.
                var edited = FindHull(snapshot, Hull);
                if (edited >= 0)
                {
                    ref var hull = ref snapshot.Hulls[edited];
                    _ownHull = hull.Hull;
                    _ownRevision = hull.Revision;
                    _ownDents = hull.Visual.Count;
                }

                if (own.Id != _pilotHull || edited < 0)
                {
                    bridge.CancelEdit();
                    Close(EditorReason.HullChanged, 0);
                }
                else if (view.Phase is EditorPhase.Closed or EditorPhase.Applied)
                    Close(view.Reason, view.WaitSeconds);
                else if (view.Phase == EditorPhase.Open)
                {
                    if (view.Token != 0)
                        Token = view.Token;
                    if (fresh && IsFillReason(view.Reason))
                    {
                        FillResult = view.Reason;
                        FillResultAt = _time;
                    }
                    else if (fresh && view.Reason != EditorReason.None)
                        Refuse(view.Reason, view.WaitSeconds);
                }

                break;

            case EditorStage.Applying:
                if (view.Phase == EditorPhase.Applied)
                {
                    _replacedFrom = view.ReplacedHull;
                    _replacedTo = view.Hull;
                    // The ship just built was replaced by the one the player designed: that is the one to fly.
                    StartFollow(view.Hull);
                    Stage = EditorStage.Closed;
                    Parts = null;
                    Notice = EditorReason.None;
                    NoticeApplied = true;
                    NoticeBuilt = Hull != _pilotHull;
                    NoticeAt = _time;
                }
                else if (view.Phase == EditorPhase.Closed)
                    Close(view.Reason, view.WaitSeconds);
                else if (view.Phase == EditorPhase.Open && view.Serial != _commitSerial && !view.Pending)
                {
                    // Turned down, by the server or by the session before it was sent; the edit stays open.
                    Stage = EditorStage.Editing;
                    Token = view.Token;
                    if (view.Reason != EditorReason.None && !IsFillReason(view.Reason))
                        Refuse(view.Reason, view.WaitSeconds);
                }

                break;
        }

        var cargo = Hull == own.Id ? own.Cargo.Span : ReadOnlySpan<HoldContainer>.Empty;
        cargo.CopyTo(_cargo);
        _cargoCount = cargo.Length;
    }

    /// <summary>The index of a hull in the snapshot, or -1 while the snapshot does not have it.</summary>
    private static int FindHull(SessionSnapshot snapshot, uint id)
    {
        for (var i = 0; i < snapshot.HullCount; i++)
            if (snapshot.Hulls[i].Id == id)
                return i;
        return -1;
    }

    /// <summary>
    /// What stands against sending a tree, in the player's words, or null: the limits every ship is held to
    /// (<see cref="PartAdmission.Check"/>, the server's own rule) and the size its bytes may have. The server checks
    /// all of it again; this only saves the player an upload that would be refused.
    /// </summary>
    public string? PartsProblem(PartTree tree)
    {
        if (Content is not { } content)
            return "No edit is open";
        return RefusalText(PartAdmission.Check(tree, out _, content.ShipRules.Limits))
            ?? (Source is { } current && !CargoTransfer.Fits(content, current, tree, LiveCargo) ? "Unload cargo before removing, shrinking or moving its rack" : null)
            ?? (Source is { } source && PartDesigns.Length(source.Name, tree.Parts.Length) > content.Editor.PartDesignBytes
                ? "The design is too large to send"
                : null);
    }

    /// <summary>
    /// The player's words for an admission refusal, or null for <see cref="PartRefusal.None"/>. Every refusal has
    /// a sentence: a missing one would let the workshop upload a tree the server then ends with a bare "invalid".
    /// </summary>
    public static string? RefusalText(PartRefusal refusal) => refusal switch
    {
        PartRefusal.None => null,
        PartRefusal.TooManyParts => "Too many parts for one ship",
        PartRefusal.TooManyTractors => "Too many tractor beams for one ship",
        PartRefusal.TooManyLasers => "Too many tractor beams and mining lasers for one ship",
        PartRefusal.TooManyBins => "Too many ore bins for one ship",
        PartRefusal.TooManyHoppers => "Too many ore hoppers for one ship",
        PartRefusal.TooManyTanks => "Too many tanks for one ship",
        PartRefusal.TooManyNozzles => "Too many engines and thrusters for one ship",
        PartRefusal.Overlap => "Parts overlap",
        PartRefusal.MixedDrives => "A ship takes one kind of FTL drive; this one has two",
        PartRefusal.TooManyBays => "Too many drone bays for one ship",
        PartRefusal.MixedLocators => "A ship takes one kind of asteroid locator; this one has both",
        PartRefusal.CraftPart => "A drone is a craft of one part; it cannot be built into a ship",
        _ => "The ship cannot be built",
    };

    /// <summary>
    /// Commits a tree for the open edit, under the name, class and colour the ship has. The tree is frozen: the
    /// workshop's draft may go on changing. False, and nothing is sent, when the edit cannot take it now, the tree
    /// has a problem (<paramref name="problem"/>, from <see cref="PartsProblem"/>, asked once here) or the tree is
    /// the one the ship has. The answer arrives through <see cref="Track"/>.
    /// </summary>
    public bool ApplyParts(PlayerInputBridge bridge, PartTree tree, out string? problem)
    {
        problem = null;
        if (!CanBuild || Source is not { } source || Unchanged(tree) || (problem = PartsProblem(tree)) is not null)
            return false;
        if (!bridge.CommitEdit(Token, PartDesigns.Encode(source.Name, source.Class, source.Color, tree)))
        {
            Refuse(EditorReason.TooLarge, 0);
            return false;
        }

        Stage = EditorStage.Applying;
        _commitSerial = Server.Serial;
        Refusal = EditorReason.None;
        return true;
    }

    /// <summary>
    /// True while the edited ship may be repaired: it has lost parts or hull points (<see cref="Damaged"/>, the test
    /// the server makes) and the edit can take a request now. A damaged ship is repaired before it is rebuilt as
    /// anything else.
    /// </summary>
    public bool CanRepairParts => CanBuild && Damaged;

    /// <summary>
    /// Asks the server to rebuild the edited ship as the design it has, whole, with nothing uploaded: every lost part
    /// back, a lost tank empty. The answer arrives as an apply's does. False, and nothing is sent, when there is
    /// nothing to repair or the edit cannot take it now.
    /// </summary>
    public bool RepairParts(PlayerInputBridge bridge)
    {
        if (!CanRepairParts)
            return false;
        bridge.RepairEdit(Token);
        Stage = EditorStage.Applying;
        _commitSerial = Server.Serial;
        Refusal = EditorReason.None;
        return true;
    }

    /// <summary>Whether a tree is, part for part, the one the edited ship has.</summary>
    public bool Unchanged(PartTree tree) => Parts is { } parts && parts.Parts.SequenceEqual(tree.Parts);

    /// <summary>
    /// Debug, for local games: whether the server would fill the edited ship's tanks now. The hull's tanks are those
    /// of the design it has, never the workshop's draft: a tank that is only in the draft is filled after it has been
    /// applied. To be removed when refuelling exists.
    /// </summary>
    public bool CanFillParts => CanBuild && !Damaged && Server.DebugFill && Source is { Tanks.Length: > 0 };

    /// <summary>Debug: asks the server to fill the edited ship's tanks, as many as one request names.</summary>
    public bool FillParts(PlayerInputBridge bridge)
    {
        if (!CanFillParts)
            return false;
        var tanks = Source!.Tanks;
        Span<int> parts = stackalloc int[Math.Min(tanks.Length, EditorRequestMessage.MaxFill)];
        for (var i = 0; i < parts.Length; i++)
            parts[i] = tanks[i].Block;
        bridge.FillTanks(Token, parts);
        return true;
    }

    private void Enter(SessionSnapshot snapshot, in HullView own, in EditorView view)
    {
        Token = view.Token;
        Hull = own.Id;
        Content = snapshot.Content;
        Source = snapshot.Content.Designs[own.Design];
        Parts = Source.Parts;
        Stage = EditorStage.Editing;
        _ownHull = own.Hull;
        _ownRevision = own.Revision;
        _ownDents = own.Visual.Count;
        Notice = Refusal = EditorReason.None;
        NoticeApplied = false;
    }

    private void Close(EditorReason reason, int wait)
    {
        // The server or a change of ship ended the edit, not the player: they stay where they are.
        _createdHull = 0;
        Stage = EditorStage.Closed;
        Notice = reason;
        Parts = null;
        NoticeWait = wait;
        NoticeAt = _time;
        NoticeApplied = false;
    }

    /// <summary>Starts waiting to put the player in control of <paramref name="hull"/> when it is one just built; ends the built ship's edit.</summary>
    private void StartFollow(uint hull)
    {
        if (_createdHull == 0 || hull == 0)
            return;
        _createdHull = 0;
        _followHull = hull;
        _followAt = _time;
        FollowNotice = FollowRefusal.None;
    }

    /// <summary>
    /// Ends the wait for the built ship's control: the view asked for it, or could not, and says why. Zero reason
    /// means the request went out.
    /// </summary>
    public void FinishFollow(FollowRefusal reason)
    {
        _followHull = 0;
        FollowNotice = reason;
        FollowNoticeAt = _time;
    }

    private void Refuse(EditorReason reason, int wait)
    {
        Refusal = reason;
        RefusalWait = wait;
        RefusalAt = _time;
    }
}
