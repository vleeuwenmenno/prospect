using Prospect.Game.Client;
using Prospect.Game.Protocol;
using Prospect.Game.World;

namespace Prospect.Client.World;

// The edit of a ship built of parts. Everything between the player and the server is this editor's, as for a ship of
// blocks: the request, the grant, the hull a new ship is awaited as, the commit, the server's answers, the notices and
// the ship to fly afterwards. What is different is the draft: a ship of parts has none here. Its tree is edited in the
// part workshop (PartWorkshop), which WorldView opens on the granted hull while Building is true, and which hands
// its tree back to ApplyParts.
internal sealed partial class ShipEditor
{
    /// <summary>
    /// The tree of the hull being edited when it is built of parts, as its design has it: what the part workshop
    /// starts from. Null for a ship of blocks and whenever no edit is open: every way an edit ends lets go of it.
    /// </summary>
    public PartTree? Parts { get; private set; }

    /// <summary>True while an edit of a ship of parts is open or on its way to the ship: the part workshop shows it.</summary>
    public bool Building => Stage is EditorStage.Editing or EditorStage.Applying && Parts is not null;

    /// <summary>True while a ship of parts' tree may be sent: the edit is open and nothing is on its way.</summary>
    public bool CanBuild => Stage == EditorStage.Editing && Parts is not null && Source is not null && Server.Phase == EditorPhase.Open && !Server.Pending && Token != 0;

    /// <summary>True when the edit is of a ship the player has just asked for from the drone, not of the one flown.</summary>
    public bool BuildingNew => Building && Hull != _pilotHull;

    private void EnterParts(SessionSnapshot snapshot, in HullView own)
    {
        // No block draft, no check job and nothing kept from an earlier edit: the workshop has the draft.
        Source = snapshot.Content.Designs[own.Design];
        Draft = null;
        DraftKept = false;
        _depth = 0;
        _sourceHull = 0;
        ClearSelection();
        Stage = EditorStage.Editing;
        _ownHull = own.Hull;
        _ownRevision = own.Revision;
        _ownDents = own.Visual.Count;
        Notice = Refusal = EditorReason.None;
        NoticeApplied = false;
        Carry = EditorCarry.None;
        FocusRequested = false;
    }

    /// <summary>
    /// What stands against sending a tree, in the player's words, or null: the limits every ship of parts is held
    /// to (<see cref="PartAdmission.Check"/>, the server's own rule) and the size its bytes may have. The server
    /// checks all of it again; this only saves the player an upload that would be refused.
    /// </summary>
    public string? PartsProblem(PartTree tree)
    {
        if (Content is not { } content)
            return "No edit is open";
        return RefusalText(PartAdmission.Check(tree, out _, content.Blocks.Limits))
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
    /// Commits a tree for the open edit of a ship of parts, under the name, class and colour the ship has. The
    /// tree is frozen: the workshop's draft may go on changing. False, and nothing is sent, when the edit cannot
    /// take it now, the tree has a problem (<paramref name="problem"/>, from <see cref="PartsProblem"/>, asked once
    /// here) or the tree is the one the ship has. The answer arrives as any commit's does.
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
    /// True while the edited ship of parts may be repaired: it has lost parts or hull points
    /// (<see cref="Damaged"/>, the test the server makes) and the edit can take a request now. A damaged ship is
    /// repaired before it is rebuilt as anything else, as a ship of blocks is.
    /// </summary>
    public bool CanRepairParts => CanBuild && Damaged;

    /// <summary>
    /// Asks the server to rebuild the edited ship of parts as the design it has, whole, with nothing uploaded: every
    /// lost part back, a lost tank empty. The answer arrives as an apply's does. False, and nothing is sent, when
    /// there is nothing to repair or the edit cannot take it now.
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
    /// Debug, for local games: whether the server would fill the edited part ship's tanks now. The hull's tanks are
    /// those of the design it has, never the workshop's draft: a tank that is only in the draft is filled after it
    /// has been applied. To be removed with the block editor's Fill tank button.
    /// </summary>
    public bool CanFillParts => CanBuild && !Damaged && Server.DebugFill && Source is { Tanks.Length: > 0 };

    /// <summary>Debug: asks the server to fill the edited part ship's tanks, as many as one request names.</summary>
    public bool FillParts(PlayerInputBridge bridge)
    {
        if (!CanFillParts)
            return false;
        var tanks = Source!.Tanks;
        Span<int> blocks = stackalloc int[Math.Min(tanks.Length, EditorRequestMessage.MaxFill)];
        for (var i = 0; i < blocks.Length; i++)
            blocks[i] = tanks[i].Block;
        bridge.FillTanks(Token, blocks);
        return true;
    }
}
