using Prospect.Client.World;
using Prospect.Game.Client;
using Prospect.Game.Protocol;

namespace Prospect.Client.Screens;

/// <summary>
/// Keeps the part workshop and the ship editor's edit of a ship of parts together. The editor has the protocol (the
/// grant, the commit, the server's answers, the ship to fly afterwards); the workshop has the draft and the view. An
/// edit that opens brings the workshop up on the hull's own tree; the player leaving the workshop, by its own
/// question when there are changes, cancels the edit; an edit that ends, applied or closed by the server, takes the
/// workshop away. No fonts and no drawing, so the frame order tests run the game's own rule.
/// </summary>
internal sealed class PartBuildLink
{
    private float _refusalAt = float.NegativeInfinity;

    /// <summary>True while the workshop shows the editor's edit.</summary>
    public bool Active { get; private set; }

    /// <summary>
    /// Where the bar's Launch, Apply or Repair button was last drawn, for a test that clicks it; empty while it is not drawn.
    /// </summary>
    public HudRect ApplyButton { get; set; }

    /// <summary>
    /// True when an edit of a ship of parts has opened and the workshop is not on it yet: the caller opens the
    /// workshop as it opens it for the player and hands it to <see cref="Begin"/>.
    /// </summary>
    public bool Opens(ShipEditor editor) => editor.Building && !Active;

    /// <summary>Binds the workshop to the edit: its draft becomes the edited hull's tree, under the ship's name.</summary>
    public void Begin(ShipEditor editor, PartWorkshop workshop)
    {
        if (!Opens(editor) || editor.Parts is not { } tree || editor.Source is not { } source)
            return;
        Active = true;
        workshop.Bind(tree, source.Name, editor.BuildingNew);
        _refusalAt = editor.RefusalAt;
    }

    /// <summary>
    /// Follows one frame, before the workshop is drawn. True when the server has just turned a tree down while the
    /// edit stays open: the caller says <see cref="ShipEditor.Refusal"/> in the workshop's bar.
    /// </summary>
    public bool Track(ShipEditor editor, PartWorkshop? workshop, PlayerInputBridge bridge)
    {
        if (!Active)
            return false;
        if (!editor.Building)
        {
            // Applied, or ended by the server: the editor says which in its notice.
            End(workshop);
            return false;
        }

        if (workshop is not { Shown: true })
        {
            // Leave, or Discard after the workshop's question: the edit is given back. A ship just built is left as
            // it was made, and the editor hands the player over to it.
            End(workshop);
            editor.Cancel(bridge);
            return false;
        }

        if (editor.RefusalAt == _refusalAt)
            return false;
        _refusalAt = editor.RefusalAt;
        return editor.Refusal != EditorReason.None;
    }

    /// <summary>Forgets the edit, for a session that ended.</summary>
    public void Reset(PartWorkshop? workshop) => End(workshop);

    private void End(PartWorkshop? workshop)
    {
        Active = false;
        ApplyButton = default;
        if (workshop is not { Bound: true })
            return;
        workshop.Unbind();
        workshop.Shown = false;
    }

    /// <summary>
    /// Sends the workshop's tree for the edit it shows: Launch for a ship just asked for, Apply for the one flown.
    /// What stands against it is said in the workshop's bar and nothing is sent. True when the tree went out.
    /// </summary>
    public static bool Apply(ShipEditor editor, PartWorkshop workshop, PlayerInputBridge bridge)
    {
        if (!workshop.Bound || !editor.CanBuild)
            return false;
        if (workshop.Draft.Holding || workshop.Dragging)
        {
            workshop.Say("Put the held part down first");
            return false;
        }

        var tree = workshop.Draft.Tree;
        if (editor.Unchanged(tree))
            workshop.Say("Nothing to apply: the ship is as it was", Ui.Theme.TextDim);
        else if (editor.ApplyParts(bridge, tree, out var problem))
            return true;
        else
            workshop.Say(problem ?? "The design could not be sent");
        return false;
    }

    /// <summary>
    /// Asks for the repair of the damaged ship the workshop shows: the server rebuilds it as it was built. Only from
    /// an unchanged draft, so no change is thrown away, as the block editor's Repair asks. What stands against it is
    /// said in the workshop's bar and nothing is sent. True when the request went out.
    /// </summary>
    public static bool Repair(ShipEditor editor, PartWorkshop workshop, PlayerInputBridge bridge)
    {
        if (!workshop.Bound || !editor.CanRepairParts)
            return false;
        if (workshop.Draft.Holding || workshop.Dragging)
        {
            workshop.Say("Put the held part down first");
            return false;
        }

        if (!editor.Unchanged(workshop.Draft.Tree))
        {
            workshop.Say("Repair rebuilds the ship as built: undo your changes first");
            return false;
        }

        return editor.RepairParts(bridge);
    }
}
