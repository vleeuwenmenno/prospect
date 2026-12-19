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

    /// <summary>The place of a choice among this option's, or -1 when it has no such choice.</summary>
    public int Index(string? choice)
    {
        for (int i = 0; i < Choices.Length; i++)
            if (Choices[i] == choice) return i;
        return -1;
    }

    /// <summary>Whether two parts declare the same options with the same choices in the same order.</summary>
    internal static bool Same(ImmutableArray<PartOption> a, ImmutableArray<PartOption> b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (a[i].Id != b[i].Id || !a[i].Choices.AsSpan().SequenceEqual(b[i].Choices.AsSpan())) return false;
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
