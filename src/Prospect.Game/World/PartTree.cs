using System.Text.Json.Serialization;

namespace Prospect.Game.World;

/// <summary>A parent interface and optional child face. U and V are millimetres in a surface frame.</summary>
public readonly record struct PartAttachment(string? On, string? Using = null, PartAngles Angles = default, int U = 0, int V = 0);

/// <summary>
/// Only the player's choices are stored. The root has no parent or attachment. <paramref name="Options"/> is what
/// was chosen for the options the part's definition declares (<see cref="PartOption"/>); a design file leaves it
/// out for a part nobody changed.
/// </summary>
[method: JsonConstructor]
public readonly record struct PartInstance(string Type, string Size, int Steps = 0, int Parent = -1, PartAttachment Join = default,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] PartChoices Options = default);

/// <summary>A frozen design in canonical preorder. All indices refer to this revision alone.</summary>
public sealed class PartTree
{
    private readonly PartInstance[] _parts;
    private readonly ResolvedPart[] _resolved;
    private readonly PartPose[] _poses;
    private readonly int[] _ends;

    /// <summary>
    /// The catalogue this tree was read with: its parts' definitions and sizes are that catalogue's own objects, so
    /// whatever builds or draws the tree's parts must be given this one and no other copy of the same file.
    /// </summary>
    public PartCatalog Catalog { get; }

    internal PartTree(PartCatalog catalog, PartInstance[] parts, ResolvedPart[] resolved, PartPose[] poses, int boxCount)
    {
        Catalog = catalog;
        _parts = parts;
        _resolved = resolved;
        _poses = poses;
        BoxCount = boxCount;
        _ends = new int[parts.Length];
        for (int i = parts.Length - 1; i >= 0; i--)
        {
            _ends[i] = Math.Max(_ends[i], i + 1);
            if (i != 0) _ends[parts[i].Parent] = Math.Max(_ends[parts[i].Parent], _ends[i]);
        }
    }

    /// <summary>The choices in traversal order.</summary>
    public ReadOnlySpan<PartInstance> Parts => _parts;
    /// <summary>The geometry and figures for each instance.</summary>
    public ReadOnlySpan<ResolvedPart> Resolved => _resolved;
    /// <summary>Ship-space transforms in metres, relative to the command part.</summary>
    public ReadOnlySpan<PartPose> Poses => _poses;
    /// <summary>Total expanded collision work, independent of encoded size.</summary>
    public int BoxCount { get; }

    /// <summary>Returns a whole branch with the original ship's indices.</summary>
    public ReadOnlySpan<PartInstance> Branch(int index) => Parts[index.._ends[index]];

    /// <summary>Removes a non-root branch. The detached copy uses indices relative to its own root.</summary>
    public bool TryDetach(int index, out PartTree? remainder, out PartInstance[] branch, out string error)
    {
        remainder = null;
        branch = [];
        if (index <= 0 || index >= Parts.Length)
        {
            error = "Select a non-root branch.";
            return false;
        }
        branch = Branch(index).ToArray();
        branch[0] = branch[0] with { Parent = -1, Join = default };
        for (int i = 1; i < branch.Length; i++)
            branch[i] = branch[i] with { Parent = branch[i].Parent - index };
        var rest = new PartInstance[Parts.Length - branch.Length];
        Parts[..index].CopyTo(rest);
        for (int i = _ends[index]; i < Parts.Length; i++)
            rest[i - branch.Length] = Parts[i] with
            {
                Parent = Parts[i].Parent >= _ends[index]
                ? Parts[i].Parent - branch.Length : Parts[i].Parent
            };
        return PartRules.TryCreate(Catalog, rest, out remainder, out error);
    }

    /// <summary>Inserts a detached branch at the end of a parent's children and revalidates the entire design.</summary>
    public bool TryAttach(int parent, PartAttachment join, ReadOnlySpan<PartInstance> branch, out PartTree? tree, out string error)
    {
        tree = null;
        error = "Invalid branch or parent.";
        if ((uint)parent >= Parts.Length || branch.IsEmpty || branch.Length > Catalog.Limits.MaxParts - Parts.Length ||
            branch[0].Parent != -1 || branch[0].Join != default) return false;
        int start = _ends[parent];
        var all = new PartInstance[Parts.Length + branch.Length];
        Parts[..start].CopyTo(all);
        all[start] = branch[0] with { Parent = parent, Join = join };
        for (int i = 1; i < branch.Length; i++)
        {
            if ((uint)branch[i].Parent >= i) return false;
            all[start + i] = branch[i] with { Parent = start + branch[i].Parent };
        }
        for (int i = start; i < Parts.Length; i++)
            all[i + branch.Length] = Parts[i] with
            {
                Parent = Parts[i].Parent >= start
                ? Parts[i].Parent + branch.Length : Parts[i].Parent
            };
        return PartRules.TryCreate(Catalog, all, out tree, out error);
    }
}
