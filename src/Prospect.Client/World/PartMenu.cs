using Brutal.Numerics;
using Prospect.Game.World;

namespace Prospect.Client.World;

/// <summary>
/// The options panel the part workshop opens on a right click on a placed part: which part it is for, where it was
/// opened on the screen and where its window stands. It holds no choices of its own: what a part offers comes from
/// its definition (<see cref="PartDefinition.Options"/>) and what is chosen from the draft's tree each frame, and
/// every change goes through <see cref="PartWorkshop"/>, so what the panel shows and what a press does cannot drift
/// apart. The window is drawn by the screens (<c>WorkshopMenuPanel</c>).
/// </summary>
internal sealed class PartMenu
{
    private PartTree? _tree;

    /// <summary>True while the panel is open.</summary>
    public bool IsOpen { get; private set; }

    /// <summary>The part the panel is for, by its place in the draft's tree; -1 while it is closed.</summary>
    public int Part { get; private set; } = -1;

    /// <summary>Where the pointer was when the panel was opened, in screen pixels.</summary>
    public float2 At { get; private set; }

    /// <summary>Seconds the workshop had run, at the frame the panel opened; the screens ease it in from this.</summary>
    public float OpenedAt { get; private set; }

    /// <summary>Where the window stands, set by the screens as they draw it: a press outside it closes the panel.</summary>
    public float2 Min, Size;

    /// <summary>Opens the panel at <paramref name="at"/> for a part of <paramref name="tree"/>, replacing any open one.</summary>
    public void Open(int part, PartTree tree, float2 at, float now)
    {
        IsOpen = true;
        Part = part;
        _tree = tree;
        At = at;
        OpenedAt = now;
        // No window has been drawn for it yet: until one is, every point is outside it.
        Min = Size = default;
    }

    /// <summary>
    /// Keeps the panel open on <paramref name="part"/> of the tree its own change made: only the panel's own choice
    /// may call this, every other edit closes it (<see cref="Stands"/>).
    /// </summary>
    public void Follow(int part, PartTree tree)
    {
        if (!IsOpen)
            return;
        Part = part;
        _tree = tree;
    }

    /// <summary>
    /// Whether the panel still belongs to what is on the bench: the tree it was opened for, with its part in it. An
    /// edit of any kind makes a new tree, so undo, redo, a delete, a load and a bound edit that ends all close it.
    /// </summary>
    public bool Stands(PartTree tree) => IsOpen && ReferenceEquals(tree, _tree) && (uint)Part < (uint)tree.Parts.Length;

    /// <summary>Whether a point in screen pixels lies on the panel's window as it was last drawn.</summary>
    public bool Contains(float2 point) =>
        IsOpen && point.X >= Min.X && point.Y >= Min.Y && point.X < Min.X + Size.X && point.Y < Min.Y + Size.Y;

    /// <summary>Closes the panel. True when it was open.</summary>
    public bool Close()
    {
        var was = IsOpen;
        IsOpen = false;
        Part = -1;
        _tree = null;
        return was;
    }
}
