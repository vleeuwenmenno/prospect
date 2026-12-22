using Brutal.GlfwApi;
using Brutal.Numerics;
using Prospect.Client.Input;
using Prospect.Client.Ui;
using Prospect.Game.World;

namespace Prospect.Client.World;

// A part's options (docs/roadmap/ships-rework.md, "A part's options"): a right click on a placed part opens a panel
// of what its definition lets the player choose. The panel is state here and a window in the screens; every change
// is one edit of the draft, so it is one undo step and takes the part's symmetry peers with it.
internal sealed partial class PartWorkshop
{
    /// <summary>The options panel a right click on a placed part opens.</summary>
    internal readonly PartMenu Menu = new();

    /// <summary>Seconds the workshop has been updated for: what the panel eases in by.</summary>
    internal float Clock { get; private set; }

    /// <summary>
    /// Whether the panel stays open after a choice made in it, so the player sees the change and can take it back
    /// there. From the look (<see cref="WorkshopMenuLook.CloseOnChoice"/>); any other edit closes the panel either way.
    /// </summary>
    internal bool MenuStays;

    /// <summary>Opens the options panel for a placed part, selecting it: what a right click on it does.</summary>
    internal void OpenMenu(int part, float2 at)
    {
        if (Draft.Holding || Dragging || Dialog != default || (uint)part >= (uint)Draft.Count)
            return;
        Select(part);
        Menu.Open(part, Draft.Tree, at, Clock);
    }

    // The panel belongs to the part as it stood when it was opened. Whatever changes the draft, takes a part in hand
    // or opens a dialog closes it; so does a press anywhere off it. True when a left press closed it: that press
    // has done its work and reaches nothing in the world.
    private bool TrackMenu(InputDevices d, float2 pointer, float dt)
    {
        Clock += dt;
        if (!Menu.IsOpen)
            return false;
        if (!Shown || Dialog != default || Draft.Holding || Dragging || CardDrag || !Menu.Stands(Draft.Tree))
        {
            Menu.Close();
            return false;
        }

        if (d.Muted || Menu.Contains(pointer))
            return false;
        var left = d.MousePressed(GlfwMouseButton.Left);
        if (!left && !d.MousePressed(GlfwMouseButton.Right) && !d.MousePressed(GlfwMouseButton.Middle))
            return false;
        Menu.Close();
        return left;
    }

    /// <summary>
    /// Chooses for an option of the part the panel is open on, and of its symmetry peers: one undo step. The panel
    /// closes, or stays on the part where the look says so (<see cref="MenuStays"/>).
    /// </summary>
    internal PartEdit ChooseOption(string option, string choice)
    {
        if (!Menu.Stands(Draft.Tree))
            return PartEdit.UnknownPart;
        Result = Draft.SetOption(Menu.Part, option, choice);
        if (!Fits(Result))
            Tell(Reason(Result));
        else if (Draft.Skipped > 0)
            TellSkipped("have no such option");
        else if (Result == PartEdit.Done && Look.Options.TryGetValue(option, out var words) && words.Said.TryGetValue(choice, out var said))
            Tell(said, Theme.Good);
        // The part keeps its selection through the edit, which is how it is found in the tree the edit made.
        if (MenuStays && Fits(Result) && Selected >= 0)
            Menu.Follow(Selected, Draft.Tree);
        else
            Menu.Close();
        return Result;
    }

    /// <summary>
    /// Gives every part of the draft that offers <paramref name="option"/> the choice the part the panel is open on
    /// has: one undo step (<see cref="PartDraft.SetOptionEverywhere"/>). What the skin row's Whole ship does.
    /// </summary>
    internal PartEdit ChooseEverywhere(string option)
    {
        if (!Menu.Stands(Draft.Tree))
            return PartEdit.UnknownPart;
        var choice = Draft.Tree.Resolved[Menu.Part].Chosen(option);
        Result = choice is null ? PartEdit.UnknownOption : Draft.SetOptionEverywhere(option, choice);
        if (!Fits(Result))
            Tell(Reason(Result));
        else if (Result == PartEdit.Done && Look.Options.TryGetValue(option, out var words) && words.Said.TryGetValue(choice!, out var said))
            Tell(said, Theme.Good);
        if (MenuStays && Fits(Result) && Selected >= 0)
            Menu.Follow(Selected, Draft.Tree);
        else
            Menu.Close();
        return Result;
    }

    /// <summary>Swaps the part the panel is open on, and its symmetry peers, for another variant of its role.</summary>
    internal PartEdit ChooseVariant(string type)
    {
        if (!Menu.Stands(Draft.Tree))
            return PartEdit.UnknownPart;
        var size = Draft.Tree.Parts[Menu.Part].Size;
        foreach (var part in Catalog.Parts)
            if (part.Id == type && part.Size == size && Locked(part) is not null)
            {
                Tell("Research this variant first");
                Menu.Close();
                return PartEdit.UnknownPart;
            }
        Result = Draft.Replace(Menu.Part, type);
        Tell(Fits(Result) ? null : Reason(Result));
        Menu.Close();
        return Result;
    }

    /// <summary>Selects every part of the kind the panel is open on, in the Select tool.</summary>
    internal void SelectMenuType()
    {
        if (!Menu.Stands(Draft.Tree))
            return;
        Draft.SelectType(Menu.Part);
        Tool = WorkshopTool.Select;
        Menu.Close();
    }
}
