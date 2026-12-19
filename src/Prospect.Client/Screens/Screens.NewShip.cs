using Brutal.ImGuiApi;
using Brutal.Numerics;
using Prospect.Client.Ui;
using Prospect.Client.World;
using Prospect.Game.Client;
using Prospect.Game.Protocol;

namespace Prospect.Client.Screens;

/// <summary>
/// The New ship dialog's wiring: the editor key in the escape drone asks for a name and a new one-block ship; the
/// key with Ctrl held edits the drone itself. The rules and keys are <see cref="NewShipDialog"/>'s and the content
/// <see cref="NewShipPanel"/>'s; this is the window around it and what it takes from the screens.
/// </summary>
internal sealed partial class ScreenHost
{
    private readonly NewShipDialog _newShip = new();
    private readonly ImInputString _newShipName = new(NewShipDialog.NameBytes);
    private bool _closeNewShipEditor;

    /// <summary>
    /// The capture hooks, once the player flies the drone: <c>new-ship</c> opens the dialog empty,
    /// <c>new-ship-refused</c> with a refusal shown (put there by the hook, not sent by a server), and
    /// <c>new-ship-editor</c> builds a ship through the real dialog and server, so the editor opens on it, and
    /// <c>new-ship-closed</c> does the same and then cancels that edit, so the player ends in the new ship.
    /// The drone-edit tip fires as it does on the key, and shows with <c>--tips-sample on</c>.
    /// </summary>
    internal void PreviewNewShip(string view, SessionSnapshot snapshot, PlayerInputBridge bridge)
    {
        var refused = view == "new-ship-refused";
        var builds = view is "new-ship-editor" or "new-ship-closed";
        _closeNewShipEditor = view == "new-ship-closed";
        _newShipName.SetValue(refused ? "Prospector" : builds ? "Scout" : "");
        _newShip.BeginRefused(refused ? EditorReason.DuplicateName : EditorReason.None);
        FireTip(TipTriggers.DroneEditHint);
        if (builds)
            _newShip.Submit("Scout", snapshot, bridge);
    }

    // The part ship captures (PreviewPartBuild): which one runs, the step it has reached and when that step began.
    private string? _partBuildView;
    private int _partBuildStep;
    private float _partBuildAt;
    private bool _partBuildCovers;
    private int[]? _partBuildGroups;

    /// <summary>
    /// The capture hooks for a ship of parts, once the player flies the drone (scripted runs only, an unsaved private
    /// local game): <c>new-part-ship</c> opens the dialog with Parts chosen. The others build a cockpit through the real
    /// dialog and server, so the part workshop opens on it where it floats, and load the content's example ship into
    /// the draft: <c>part-build</c> stops there, Launch lit. <c>part-build-edit</c> launches it, waits until the player
    /// flies it, asks to edit it again and fills its tanks through the debug request: the workshop on the flown ship,
    /// Apply in place of Launch. <c>part-build-fly</c> then leaves that edit, so the player flies a fuelled ship of their
    /// own making and <c>--thrust</c> moves it. Every step is the player's own call; nothing is put there by the hook.
    /// With <paramref name="covers"/> (<c>--part-covers</c>) every bay's cover is closed in the draft before Launch;
    /// with <paramref name="groups"/> (<c>--part-groups</c>) its mining lasers are put in those action groups.
    /// </summary>
    internal void PreviewPartBuild(string view, SessionSnapshot snapshot, PlayerInputBridge bridge, bool covers = false, int[]? groups = null)
    {
        _partBuildCovers = covers;
        _partBuildGroups = groups;
        _newShipName.SetValue(view == "new-part-ship" ? "" : "Kestrel");
        _newShip.BeginRefused(EditorReason.None);
        _newShip.Choose(true);
        if (view == "new-part-ship")
            return;
        _partBuildView = view;
        _partBuildStep = 0;
        _partBuildAt = _ui.Time;
        _newShip.Submit("Kestrel", snapshot, bridge);
    }

    /// <summary>True once a part ship capture has reached the state it is to show.</summary>
    internal bool PartBuildReady { get; private set; }

    /// <summary>One frame of a part ship capture, after the link between the workshop and the edit was followed.</summary>
    private void RunPartBuildCapture(SessionSnapshot snapshot)
    {
        if (_partBuildView is not { } view || _app.Session?.Client.Input is not { } bridge || snapshot.OwnHull < 0)
            return;
        var world = _app.World;
        var editor = world.Editor;
        var waited = _ui.Time - _partBuildAt;
        void Next()
        {
            _partBuildStep++;
            _partBuildAt = _ui.Time;
        }

        switch (_partBuildStep)
        {
            case 0 when world.Workshop is { Shown: true, Bound: true, Fresh: true } fresh && waited > 0.5f:
                // The player builds: here the content's example ship at once, as the workshop's Load does it.
                if (snapshot.Content.PartShip is { } example)
                    fresh.Load(example.Tree, saved: false);
                if (view == "part-build-face")
                    fresh.AddFaceLasers();
                if (_partBuildCovers)
                    fresh.CloseCovers();
                if (_partBuildGroups is { } groups)
                    fresh.SetGroups(groups);
                PartBuildReady = view == "part-build";
                Next();
                break;
            // Creating a ship starts the server's commit cooldown: Launch after it.
            case 1 when view != "part-build" && world.Workshop is { Bound: true } built && editor.CanBuild && waited > snapshot.Content.Editor.CommitSeconds + 0.5f:
                if (PartBuildLink.Apply(editor, built, bridge))
                    Next();
                break;
            case 2 when editor.Stage == EditorStage.Closed && !snapshot.OwnIsDrone && snapshot.Content.Designs[world.Own.Design].Parts is not null && waited > 1f:
                editor.Request(world.Own, bridge);
                Next();
                break;
            // An edit the server would not open, or ended (the ship was hit a moment ago, by --cut-part), is asked for
            // again.
            case 3 or 4 when !PartBuildReady && editor.Stage == EditorStage.Closed && world.Workshop is not { Shown: true } && !snapshot.OwnIsDrone && waited > 3f:
                editor.Request(world.Own, bridge);
                _partBuildStep = 3;
                _partBuildAt = _ui.Time;
                break;
            // A damaged ship is shown as it is, Repair lit: filling its tanks is not what that capture is about.
            case 3 when world.Workshop is { Shown: true, Bound: true, Fresh: false } && editor.Damaged && waited > 0.5f:
                _partBuildStep = 4;
                _partBuildAt = _ui.Time;
                break;
            case 3 when world.Workshop is { Shown: true, Bound: true, Fresh: false } && editor.CanFillParts && waited > 0.5f:
                editor.FillParts(bridge);
                Next();
                break;
            case 4 when world.Workshop is { Shown: true, Bound: true } again && waited > 1f:
                if (view is "part-build-fly" or "part-build-face")
                    again.Leave();
                PartBuildReady = true;
                Next();
                break;
        }
    }

    /// <summary>Follows the server's answer to the request, once a frame while in the game.</summary>
    private void UpdateNewShip(SessionSnapshot snapshot)
    {
        // The capture hook that closes the edit it opened: the editor's own cancel, as the player's key would.
        if (_closeNewShipEditor && _app.World.Editor.Shown && _app.Session?.Client.Input is { } bridge)
        {
            _closeNewShipEditor = false;
            _app.World.Editor.Cancel(bridge);
        }

        if (_newShip.Open && snapshot.OwnHull >= 0)
            _newShip.Update(snapshot, _app.World.Editor, snapshot.Hulls[snapshot.OwnHull].Id);
    }

    /// <summary>The dialog over the world, dimmed behind, in a window of its own that takes the pointer and the keyboard.</summary>
    private void DrawNewShip(SessionSnapshot snapshot)
    {
        var bridge = _app.Session?.Client.Input;
        if (!_newShip.Open || bridge is null)
            return;
        var panel = NewShipDialog.Panel(_ui.DisplaySize, Kit.Scale);
        DrawDim(0.55f);
        BeginRoot("##newship"u8);
        BeginPanel("##newshippanel"u8, new float2(panel.Left, panel.Top), new float2(panel.Width, panel.Height));
        NewShipPanel.DrawBody(_newShip, _newShipName, snapshot, bridge, _ui);
        EndPanel();
        EndRoot();
    }
}
