using Brutal.ImGuiApi;
using Prospect.Client.Designs;
using Prospect.Client.Screens;
using Prospect.Client.Ui;
using Prospect.Game.Protocol;
using Prospect.Game.World;

namespace Prospect.Client.World;

// The dialogs' saves and loads, and the window's close request. The disk work runs on workers and Follow takes what
// comes back once a frame, so nothing here waits for a disk.
internal sealed partial class PartWorkshop
{
    internal PartStore? Store;
    internal readonly ImInputString Name = new(NewShipDialog.NameBytes);
    internal (string File, string Title)[] Files { get; private set; } = [];
    internal string Message { get; private set; } = "";

    // The name whose file was there already: saving under it once more replaces that file.
    internal string? Taken { get; private set; }
    private Task<(string, string)[]>? _listing;
    private Task<PartTree?>? _reading;
    private Task<DesignSaveResult>? _saving;
    private PartTree? _savingTree;
    private string _name = "";
    private bool _closing;
    internal bool Listing => _listing != null;
    internal bool Saving => _saving != null;
    internal bool Reading => _reading != null;

    // Set for the screen, which quits the game. Nothing is left to ask or to wait for then.
    internal bool QuitNow;

    // Whether the question on screen came from the window's close button. It ends with its dialog.
    internal bool Quit { get; private set; }

    internal WorkshopDialog Dialog
    {
        get;
        set
        {
            field = value;
            Quit = false;
            Message = "";
            Taken = null;
            if (value == WorkshopDialog.Load && Store is { } store) _listing = Task.Run(store.List);
        }
    }

    internal void Save(string name)
    {
        name = name.Trim();
        if (Store is not { } store || Saving) return;
        bool replace = name == Taken;
        var tree = Draft.Tree;
        Save(name, () => store.Save(name, tree, replace));
    }

    internal void Save(string name, Func<DesignSaveResult> write)
    {
        Message = "";
        Taken = null;
        _name = name;
        _savingTree = Draft.Tree;
        _saving = Task.Run(write);
    }

    internal void Read(string file)
    {
        if (Store is { } store) Read(Path.GetFileNameWithoutExtension(file), () => store.Read(file));
    }

    internal void Read(string name, Func<PartTree?> read)
    {
        Message = "";
        _name = name;
        _reading = Task.Run(read);
    }

    // A file's name may be longer than a design's. The field starts with as much of it as a design may be called.
    internal void Rename(string name) => Name.SetValue(string.Concat(name.EnumerateRunes().Take(ShipName.MaxChars)));

    private void Follow()
    {
        if (_listing is { IsCompleted: true } list)
        {
            Files = list.IsCompletedSuccessfully ? list.Result : [];
            _listing = null;
        }
        if (_reading is { IsCompleted: true } read)
        {
            _reading = null;
            if (!read.IsCompletedSuccessfully || read.Result is not { } tree) Message = "Cannot read this design";
            else if (Load(tree)) Rename(_name);
            else if (Message.Length == 0) Message = "Cannot read this design";
        }
        if (_saving is not { IsCompleted: true } saving) return;
        _saving = null;
        var (status, message) = saving.IsCompletedSuccessfully ? saving.Result : new(DesignSaveStatus.Failed, "Save failed");
        // The player may have left the dialog meanwhile. The answer then stands in the bar.
        bool shown = Dialog == WorkshopDialog.Save;
        if (status == DesignSaveStatus.Saved)
        {
            // Bound to an edit, what there is to lose is measured against the ship, not against a file.
            if (!Bound) Saved = _savingTree!;
            Tell("Design saved", Theme.Good);
            if (shown) Dialog = default;
        }
        else if (status == DesignSaveStatus.Exists)
        {
            Tell("Not saved, that name is taken");
            if (shown) Taken = _name;
        }
        else
        {
            Tell(message);
            if (shown) Message = message;
        }
        if (_closing && !Close()) QuitNow = true;
    }

    // The window is asked to close. False when the workshop has nothing to say against it. A save under way is let
    // finish first, as its outcome decides what there is to ask. A second request does not wait for it.
    internal bool Close()
    {
        if (!Shown) return false;
        if (Saving && !_closing) return _closing = true;
        _closing = false;
        _reading = null;
        if (!Dirty) return false;
        string message = Message;
        Dialog = WorkshopDialog.Leave;
        Message = message;
        return Quit = true;
    }

    // A read that is given up may still answer, or never. Nobody looks at it any more. A save runs on.
    private void CloseDialog()
    {
        _reading = null;
        Dialog = default;
        if (_closing) Close();
    }
}
