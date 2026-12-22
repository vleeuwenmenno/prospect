using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Prospect.Game.World;

/// <summary>
/// Something the player chooses for each placed part of a kind: a toggle or a selector with several choices, such
/// as a bay's cover (<c>open</c> or <c>closed</c>). A part's definition declares its options; a placed part keeps
/// what was chosen (<see cref="PartInstance.Options"/>). The first choice is the one a part has until the player
/// picks another, and the choices are offered in the order they are written.
/// </summary>
public sealed record PartOption(string Id, ImmutableArray<string> Choices)
{
    /// <summary>The most options one part may declare: a placed part's choices are one byte each in a 32-bit word.</summary>
    public const int Limit = 4;

    /// <summary>The most choices one option may offer. An options panel shows them all in rows of buttons.</summary>
    public const int MaxChoices = 16;

    /// <summary>
    /// The option of a module bay's cover: <see cref="Open"/>, the first choice, shows the bay's slots and what is
    /// in them; <see cref="Closed"/> draws a cover over them (<see cref="PartCovers"/>). The look only: boxes, mass,
    /// shield and collision are the same either way.
    /// </summary>
    public const string Cover = "cover";

    /// <summary>See <see cref="Cover"/>.</summary>
    public const string Open = "open";

    /// <summary>See <see cref="Cover"/>.</summary>
    public const string Closed = "closed";

    /// <summary>
    /// The option of the action group a part fires with (<see cref="ActionGroups"/>), for a part that may be in one:
    /// a mining laser today. Its choices are the groups in key order and then none (<see cref="GroupChoices"/>), so
    /// the first choice is group 1, the group a placed laser starts in, and a design made before the option fires as
    /// it did. A part design's mount reports the choice as its <see cref="DesignMount.Group"/>
    /// (<see cref="GroupOf"/>), which is all the server, the client and the interface read of a design's group.
    /// </summary>
    public const string Group = "group";

    /// <summary>
    /// The option of a part's skin: <see cref="Industrial"/>, the first choice, or <see cref="Sleek"/>. A look only:
    /// the same hidden boxes, nodes, figures and cost, so a model builder is all that reads it. Declared only by a part
    /// that has a sleek model, and so it may differ between the sizes of one part (one size may have a sleek model
    /// and another not), the one option that may.
    /// </summary>
    public const string Skin = "skin";

    /// <summary>See <see cref="Skin"/>.</summary>
    public const string Industrial = "industrial";

    /// <summary>See <see cref="Skin"/>.</summary>
    public const string Sleek = "sleek";

    /// <summary>The choice of <see cref="Group"/> for a part that fires with no group.</summary>
    public const string NoGroup = "none";

    /// <summary>
    /// The choices of <see cref="Group"/>, in the one order a part may declare them: "1" to "10", then
    /// <see cref="NoGroup"/>. The place of a choice says the group, so no other order is admitted.
    /// </summary>
    public static ImmutableArray<string> GroupChoices { get; } =
        [.. Enumerable.Range(1, ActionGroups.Count).Select(group => group.ToString(System.Globalization.CultureInfo.InvariantCulture)), NoGroup];

    /// <summary>The choice of <see cref="Group"/> that stands for a group: 1 to 10, or 0 for none.</summary>
    public static string GroupChoice(int group) => GroupChoices[group is >= 1 and <= ActionGroups.Count ? group - 1 : ActionGroups.Count];

    /// <summary>
    /// The action group a placed part fires with by its design: what was chosen for <see cref="Group"/>, group 1 for a
    /// part that declares no such option (<see cref="ActionGroups.Default"/> of a part that may be in a group).
    /// Asked only of a part that may be in one.
    /// </summary>
    public static byte GroupOf(in ResolvedPart part)
    {
        int option = part.Definition.Option(Group);
        if (option < 0) return 1;
        int choice = part.Choice(option);
        return choice < ActionGroups.Count ? (byte)(choice + 1) : ActionGroups.None;
    }

    /// <summary>
    /// Whether a choice of this option changes the part's model. Only such options tell two models of one part
    /// apart (<see cref="ResolvedPart.Look"/>); an action group shows nowhere on the part.
    /// </summary>
    internal static bool Shows(string id) => id is Cover or Skin;

    /// <summary>The place of a choice among this option's, or -1 when it has no such choice.</summary>
    public int Index(string? choice)
    {
        for (int i = 0; i < Choices.Length; i++)
            if (Choices[i] == choice) return i;
        return -1;
    }

    /// <summary>
    /// Whether two sizes of a part declare the same options with the same choices in the same order, a
    /// <see cref="Skin"/> left out: only a size with a sleek model has one.
    /// </summary>
    internal static bool Same(ImmutableArray<PartOption> a, ImmutableArray<PartOption> b)
    {
        var x = a.Where(o => o.Id != Skin).ToArray();
        var y = b.Where(o => o.Id != Skin).ToArray();
        if (x.Length != y.Length) return false;
        for (int i = 0; i < x.Length; i++)
            if (x[i].Id != y[i].Id || !x[i].Choices.AsSpan().SequenceEqual(y[i].Choices.AsSpan())) return false;
        return true;
    }

    /// <summary>Throws <see cref="InvalidDataException"/> unless these are options a part may declare.</summary>
    internal static void Check(ImmutableArray<PartOption> options, string part)
    {
        bool valid = !options.IsDefault && options.Length <= Limit;
        for (int i = 0; valid && i < options.Length; i++)
        {
            var option = options[i];
            valid = option is not null && !string.IsNullOrWhiteSpace(option.Id) && !option.Choices.IsDefault
                && option.Choices.Length is >= 2 and <= MaxChoices;
            for (int j = 0; valid && j < i; j++) valid = options[j].Id != option!.Id;
            for (int j = 0; valid && j < option!.Choices.Length; j++)
                valid = !string.IsNullOrWhiteSpace(option.Choices[j]) && option.Index(option.Choices[j]) == j;
        }
        if (!valid) throw new InvalidDataException($"Invalid options for {part}.");
    }

    /// <summary>
    /// Throws <see cref="InvalidDataException"/> unless every option the part declares is one the game gives a
    /// meaning, on a part that can have it: an option nothing reads would be a switch that does nothing. A new
    /// option is a case here, whatever reads it, and its words in the workshop's look; the tree, its records, the
    /// draft and the options panel carry it as they stand.
    /// </summary>
    internal static void CheckMeaning(PartDefinition part)
    {
        foreach (var option in part.Options)
        {
            bool known = option.Id switch
            {
                // A cover lies over slots, so only a part that has them may be closed, and it starts open.
                Cover => part.Nodes.Any(node => node.Kind == PartJoin.Slot) && option.Choices is [Open, Closed],
                // A group is for a part that fires, and the place of a choice is the group: one list, in one order.
                Group => part.Laser is not null && option.Choices.AsSpan().SequenceEqual(GroupChoices.AsSpan()),
                // A skin is a look on a ship part: industrial first, never on a standalone drone craft.
                Skin => !part.Craft && option.Choices is [Industrial, Sleek],
                _ => false
            };
            if (!known) throw new InvalidDataException($"Option {option.Id} is unknown, or {part.Id} cannot have it with these choices.");
        }
    }
}

/// <summary>
/// The one rule of what a closed bay's cover hides (<see cref="PartOption.Cover"/>), for whoever draws or picks
/// parts: a part seated in a slot of a bay whose cover is closed is under the cover. It changes nothing but the
/// look: such a part is still on the ship, weighs, works and collides as before.
/// </summary>
public static class PartCovers
{
    /// <summary>Whether this part is a bay with its cover closed.</summary>
    public static bool Closed(in ResolvedPart part) => part.Options != 0 && part.Chose(PartOption.Cover, PartOption.Closed);

    /// <summary>Whether this part is drawn in its sleek skin (<see cref="PartOption.Skin"/>).</summary>
    public static bool Sleek(in ResolvedPart part) => part.Options != 0 && part.Chose(PartOption.Skin, PartOption.Sleek);

    /// <summary>
    /// The bay whose closed cover lies over part <paramref name="index"/>, by its place in the same list, or -1 for
    /// a part in the open. The lists are a tree's, or a branch's whose parts name their parents by their place in
    /// it (its root has none).
    /// </summary>
    public static int Over(ReadOnlySpan<PartInstance> parts, ReadOnlySpan<ResolvedPart> resolved, int index)
    {
        int parent = parts[index].Parent;
        if ((uint)parent >= (uint)resolved.Length || !Closed(resolved[parent])) return -1;
        var bay = resolved[parent].Definition;
        int node = bay.Index(parts[index].Join.On);
        return node >= 0 && bay.Nodes[node].Kind == PartJoin.Slot ? parent : -1;
    }

    /// <inheritdoc cref="Over(ReadOnlySpan{PartInstance}, ReadOnlySpan{ResolvedPart}, int)"/>
    public static int Over(PartTree tree, int index) => Over(tree.Parts, tree.Resolved, index);

    /// <summary>How many of a tree's bays have their cover closed.</summary>
    public static int Count(PartTree tree)
    {
        int closed = 0;
        foreach (ref readonly var part in tree.Resolved)
            if (Closed(part)) closed++;
        return closed;
    }
}

/// <summary>One option of a placed part and what was chosen for it, both by identifier.</summary>
public readonly record struct PartChoice(string Option, string Choice);

/// <summary>
/// What the player chose for a placed part's options, by identifier, in the order of the options' identifiers. Only
/// a choice that is not the option's first is kept, so a part nobody changed has none and two parts with the same
/// choices compare equal. <see cref="PartRules"/> puts every part of a tree in that form.
/// </summary>
[JsonConverter(typeof(PartChoicesJson))]
public readonly struct PartChoices : IEquatable<PartChoices>
{
    // Never an empty array: a part with no choice is the default value, so equality and JSON agree on it.
    private readonly PartChoice[]? _items;

    private PartChoices(PartChoice[] items) => _items = items.Length == 0 ? null : items;

    /// <summary>The choices, ordered by option identifier.</summary>
    public ReadOnlySpan<PartChoice> Items => _items;

    /// <summary>How many options have a choice written down.</summary>
    public int Count => _items?.Length ?? 0;

    /// <summary>The choice written down for an option, or null.</summary>
    public string? this[string option]
    {
        get
        {
            foreach (ref readonly var item in Items)
                if (item.Option == option) return item.Choice;
            return null;
        }
    }

    /// <summary>These choices with one option set to a choice, or with the option taken out when the choice is null.</summary>
    public PartChoices With(string option, string? choice)
    {
        var items = new List<PartChoice>(Count + 1);
        bool placed = choice is null;
        foreach (ref readonly var item in Items)
        {
            int order = string.CompareOrdinal(item.Option, option);
            if (order == 0) continue;
            if (order > 0 && !placed)
            {
                items.Add(new(option, choice!));
                placed = true;
            }
            items.Add(item);
        }
        if (!placed) items.Add(new(option, choice!));
        return new(items.ToArray());
    }

    /// <inheritdoc/>
    public bool Equals(PartChoices other) => Items.SequenceEqual(other.Items);

    /// <inheritdoc/>
    public override bool Equals(object? other) => other is PartChoices choices && Equals(choices);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (ref readonly var item in Items) hash.Add(item);
        return hash.ToHashCode();
    }

    /// <summary>Whether two parts have the same choices.</summary>
    public static bool operator ==(PartChoices a, PartChoices b) => a.Equals(b);

    /// <summary>Whether two parts differ in a choice.</summary>
    public static bool operator !=(PartChoices a, PartChoices b) => !a.Equals(b);

    /// <inheritdoc/>
    public override string ToString() => string.Join(", ", Items.ToArray().Select(item => $"{item.Option}={item.Choice}"));
}

/// <summary>
/// A part's choices in a design file: an object of option and choice identifiers, <c>{"cover": "closed"}</c>. An
/// option named twice, more options than a part may have, or a choice that is not text is refused here; whether the
/// part has such an option is the tree's rule (<see cref="PartRules"/>).
/// </summary>
internal sealed class PartChoicesJson : JsonConverter<PartChoices>
{
    public override PartChoices Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException("A part's options are an object.");
        PartChoices choices = default;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            string option = reader.GetString() ?? "";
            if (!reader.Read() || reader.TokenType != JsonTokenType.String) throw new JsonException("A part's choice is text.");
            if (choices.Count == PartOption.Limit || choices[option] is not null) throw new JsonException("A part's option is named twice, or it has too many.");
            choices = choices.With(option, reader.GetString() ?? "");
        }
        return choices;
    }

    public override void Write(Utf8JsonWriter writer, PartChoices value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (ref readonly var item in value.Items) writer.WriteString(item.Option, item.Choice);
        writer.WriteEndObject();
    }
}
