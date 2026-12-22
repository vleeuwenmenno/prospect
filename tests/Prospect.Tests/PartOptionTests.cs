using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Prospect.Engine.IO;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// A part's options (docs/roadmap/ships-rework.md, "A part's options"): what a definition may declare, what a tree
/// keeps of the player's choices, and that every edit, file and record carries them.
/// </summary>
public sealed class PartOptionTests
{
    private static readonly string Fixture = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures/part-catalog.json"));
    private static readonly PartCatalog Catalog = PartCatalog.Load(Fixture);
    private static readonly PartCatalog Industrial = PartCatalog.Load(File.ReadAllText(AppPaths.Content("parts", "industrial.json")));
    private static readonly PartAttachment Tail = new("tail", "nose");
    private static readonly PartChoices Shut = default(PartChoices).With(PartOption.Cover, PartOption.Closed);

    private static PartDraft Draft(PartCatalog? catalog = null, string type = "cab", string size = "S")
    {
        Assert.True(PartRules.TryCreate(catalog ?? Catalog, [new(type, size)], out var tree, out var error), error);
        return new(tree!, 128);
    }

    private static void Done(PartEdit result) => Assert.Equal(PartEdit.Done, result);
    private static byte[] Bytes(PartDraft d) => PartBytes.Encode(d.Tree, out _);
    private static JsonArray Parts(JsonNode data) => data["parts"]!.AsArray();

    // Where the fixture's file lists its first part of an identifier: a catalogue keeps its parts in an order of its own.
    private static int Index(string id)
    {
        var parts = Parts(JsonNode.Parse(Fixture)!);
        for (var i = 0; i < parts.Count; i++)
            if (parts[i]!["id"]!.GetValue<string>() == id) return i;
        throw new InvalidDataException(id);
    }

    // A core, an M bay on its tail and two S cells in the bay's slots.
    private static PartDraft Bay()
    {
        var d = Draft(Catalog, "core", "M");
        Done(d.Attach(0, Tail, "bay", "M"));
        Done(d.Attach(1, new("S1"), "cell", "S"));
        Done(d.Attach(1, new("S2"), "cell", "S"));
        return d;
    }

    [Fact]
    public void ShipPartsOfferBothSkinsAndKeepTheirRoleOptions()
    {
        int bays = 0, lasers = 0, skinned = 0, unskinned = 0;
        foreach (var part in Industrial.Parts)
        {
            if (part.Craft || part is { Size: "XS", Role: "adapter" })
            {
                unskinned++;
                Assert.True(part.Options.IsDefaultOrEmpty);
                continue;
            }
            skinned++;
            var skin = Assert.Single(part.Options, option => option.Id == PartOption.Skin);
            Assert.Equal([PartOption.Industrial, PartOption.Sleek], skin.Choices);
            Assert.Equal(part.Role is "serviceBay" or "miningLaser" ? 2 : 1, part.Options.Length);
            if (part.Role == "serviceBay")
            {
                bays++;
                var cover = Assert.Single(part.Options, option => option.Id == PartOption.Cover);
                Assert.Equal([PartOption.Open, PartOption.Closed], cover.Choices);
            }
            if (part.Role == "miningLaser")
            {
                lasers++;
                Assert.Equal(PartOption.GroupChoices, Assert.Single(part.Options, option => option.Id == PartOption.Group).Choices);
            }
        }
        Assert.Equal(2, bays);
        Assert.Equal(2, lasers);
        Assert.Equal(59, skinned);
        Assert.Equal(3, unskinned);
    }

    [Fact]
    public void WholeShipReachesBothSizesWithoutChangingCoversOrGroups()
    {
        Assert.True(PartBytes.TryJson(Industrial, File.ReadAllBytes(AppPaths.Content("parts", "miner.json")), out var tree, out var error), error);
        var draft = new PartDraft(tree!, 128);
        Done(draft.SetOptionEverywhere(PartOption.Cover, PartOption.Closed));
        Done(draft.SetOptionEverywhere(PartOption.Group, "3"));
        var before = Bytes(draft);
        Done(draft.SetOptionEverywhere(PartOption.Skin, PartOption.Sleek));
        foreach (var part in draft.Tree.Resolved)
        {
            Assert.True(PartCovers.Sleek(part));
            if (part.Definition.Role == "serviceBay") Assert.True(PartCovers.Closed(part));
            if (part.Definition.Role == "miningLaser") Assert.Equal(3, PartOption.GroupOf(part));
        }
        draft.Undo();
        Assert.Equal(before, Bytes(draft));

        // Mixing skinned XS and S parts with an unskinned XS adapter skips the adapter cleanly.
        PartInstance[] mixed = [new("cockpit", "XS"), new("adapter", "XS", 0, 0, Tail), new("fuselage", "S", 2, 1, Tail)];
        Assert.True(PartRules.TryCreate(Industrial, mixed, out var mixedTree, out error), error);
        var mixedDraft = new PartDraft(mixedTree!, 128);
        Done(mixedDraft.SetOptionEverywhere(PartOption.Skin, PartOption.Sleek));
        foreach (var part in mixedDraft.Tree.Resolved)
            Assert.Equal(part.Definition.Option(PartOption.Skin) >= 0, PartCovers.Sleek(part));
    }

    /// <summary>
    /// A catalogue is refused for an option the game does not know, a cover on a part with no slot to cover, a cover
    /// whose choices are not open then closed, an option named twice, and an option with one choice.
    /// </summary>
    [Fact]
    public void ACatalogueMayOnlyDeclareWhatTheGameDraws()
    {
        PartCatalog With(int part, string options)
        {
            var data = JsonNode.Parse(Fixture)!;
            Parts(data)[part]!["options"] = JsonNode.Parse(options);
            return PartCatalog.Load(data.ToJsonString());
        }

        var bay = Index("bay");
        var tube = Index("tube");
        Assert.NotNull(With(bay, """[{"id": "cover", "choices": ["open", "closed"]}]"""));
        Assert.ThrowsAny<Exception>(() => With(bay, """[{"id": "paint", "choices": ["red", "blue"]}]"""));
        Assert.ThrowsAny<Exception>(() => With(tube, """[{"id": "cover", "choices": ["open", "closed"]}]"""));
        Assert.ThrowsAny<Exception>(() => With(bay, """[{"id": "cover", "choices": ["closed", "open"]}]"""));
        Assert.ThrowsAny<Exception>(() => With(bay, """[{"id": "cover", "choices": ["open", "closed", "ajar"]}]"""));
        Assert.ThrowsAny<Exception>(() => With(bay, """[{"id": "cover", "choices": ["open"]}]"""));
        Assert.ThrowsAny<Exception>(() => With(bay, """[{"id": "cover", "choices": ["open", "closed"]}, {"id": "cover", "choices": ["open", "closed"]}]"""));
        Assert.ThrowsAny<Exception>(() => With(tube, """[{"id": "skin", "choices": ["sleek", "industrial"]}]"""));

        // Standalone drone craft have their own models and may not declare a skin.
        var shipped = JsonNode.Parse(File.ReadAllText(AppPaths.Content("parts", "industrial.json")))!;
        var drone = Parts(shipped).Single(p => p!["role"]!.GetValue<string>() == PartDefinition.EscapeDroneRole)!;
        drone["options"] = JsonNode.Parse("""[{"id": "skin", "choices": ["industrial", "sleek"]}]"""u8);
        Assert.Throws<InvalidDataException>(() => PartCatalog.Load(shipped.ToJsonString()));
    }

    /// <summary>
    /// A choice is one edit and one undo step; the first choice is never written down, so opening a bay again gives
    /// the very bytes of a bay nobody touched. A part without the option, and a choice it does not offer, are refused.
    /// </summary>
    [Fact]
    public void AChoiceIsOneUndoStepAndTheFirstChoiceIsNotWrittenDown()
    {
        var d = Bay();
        var open = Bytes(d);
        var depth = d.UndoDepth;
        Assert.Equal(PartOption.Open, d.Option(1, PartOption.Cover));
        Assert.Null(d.Option(0, PartOption.Cover));
        Assert.Equal(PartEdit.UnknownOption, d.SetOption(0, PartOption.Cover, PartOption.Closed));
        Assert.Equal(PartEdit.UnknownOption, d.SetOption(1, PartOption.Cover, "ajar"));
        Assert.Equal(PartEdit.UnknownOption, d.SetOption(1, "paint", PartOption.Closed));
        Assert.Equal(PartEdit.UnknownPart, d.SetOption(9, PartOption.Cover, PartOption.Closed));
        Assert.Equal(PartEdit.Unchanged, d.SetOption(1, PartOption.Cover, PartOption.Open));
        Assert.Equal(depth, d.UndoDepth);

        Done(d.SetOption(1, PartOption.Cover, PartOption.Closed));
        Assert.Equal(depth + 1, d.UndoDepth);
        Assert.Equal(PartOption.Closed, d.Option(1, PartOption.Cover));
        Assert.Equal(Shut, d.Tree.Parts[1].Options);
        Assert.True(PartCovers.Closed(d.Tree.Resolved[1]));
        Assert.NotEqual(open, Bytes(d));
        var shut = Bytes(d);

        Assert.True(d.Undo());
        Assert.Equal(open, Bytes(d));
        Assert.True(d.Redo());
        Assert.Equal(shut, Bytes(d));

        Done(d.SetOption(1, PartOption.Cover, PartOption.Open));
        Assert.Equal(default, d.Tree.Parts[1].Options);
        Assert.Equal(open, Bytes(d));
    }

    /// <summary>
    /// The cover changes nothing the simulation reads: mass, hidden boxes and bounds are the open bay's.
    /// </summary>
    [Fact]
    public void AClosedCoverIsLookOnly()
    {
        var d = Bay();
        var dry = d.Dry;
        var bounds = d.Bounds;
        var boxes = d.Tree.BoxCount;
        Done(d.SetOption(1, PartOption.Cover, PartOption.Closed));
        Assert.Equal(dry, d.Dry);
        Assert.Equal(bounds, d.Bounds);
        Assert.Equal(boxes, d.Tree.BoxCount);
        for (var i = 0; i < d.Count; i++)
            Assert.Equal(Bay().Tree.Poses[i], d.Tree.Poses[i]);
    }

    /// <summary>
    /// A module in a slot of a closed bay lies under its cover; the bay itself, a part joined to a bay by a stack
    /// node and a module of an open bay do not.
    /// </summary>
    [Fact]
    public void OnlyWhatSitsInASlotOfAClosedBayIsCovered()
    {
        var d = Draft(Industrial, "cockpit", "S");
        Done(d.Attach(0, Tail, "serviceBay", "S"));
        Done(d.Attach(1, new("S1"), "battery", "S"));
        Done(d.Attach(1, Tail, "serviceBay", "S"));
        // A tree keeps its own order, so the parts are found by what they are.
        int Find(Func<PartInstance, bool> which) => Array.FindIndex(d.Tree.Parts.ToArray(), p => which(p));
        Done(d.Attach(Find(p => p.Type == "serviceBay" && p.Parent != 0), new("S1"), "gyro", "S"));
        for (var i = 0; i < d.Count; i++) Assert.Equal(-1, PartCovers.Over(d.Tree, i));
        Assert.Equal(0, PartCovers.Count(d.Tree));

        Done(d.SetOption(Find(p => p.Type == "serviceBay" && p.Parent == 0), PartOption.Cover, PartOption.Closed));
        Assert.Equal(1, PartCovers.Count(d.Tree));
        var battery = Find(p => p.Type == "battery");
        var gyro = Find(p => p.Type == "gyro");
        var second = d.Tree.Parts[gyro].Parent;
        Assert.True(PartCovers.Closed(d.Tree.Resolved[d.Tree.Parts[battery].Parent]));
        Assert.Equal(d.Tree.Parts[battery].Parent, PartCovers.Over(d.Tree, battery));
        Assert.Equal(-1, PartCovers.Over(d.Tree, second));
        Assert.Equal(-1, PartCovers.Over(d.Tree, gyro));
        Assert.Equal(-1, PartCovers.Over(d.Tree, 0));
        Assert.Equal(-1, PartCovers.Over(d.Tree, d.Tree.Parts[battery].Parent));
    }

    /// <summary>
    /// A choice goes to the part's symmetry peers in the same step, and a copy, a grabbed and dropped branch, a
    /// parked one and a swapped variant keep it.
    /// </summary>
    [Fact]
    public void PeersCopiesMovesAndVariantsKeepTheChoice()
    {
        // Four bays round a hub: the fixture's cab with a ring of stack nodes in place of its own.
        var data = JsonNode.Parse(Fixture)!;
        var nodes = Parts(data)[0]!["nodes"]!.AsArray();
        nodes.Clear();
        foreach (var (name, x, y) in new[] { ("east", 3000, 0), ("north", 0, 3000), ("west", -3000, 0), ("south", 0, -3000) })
            nodes.Add(new JsonObject { ["id"] = name, ["kind"] = "stack", ["size"] = "S", ["at"] = new JsonObject { ["x"] = x, ["y"] = y, ["z"] = 1000 } });
        var smooth = Parts(data)[Index("bay")]!.DeepClone();
        smooth["id"] = "smoothBay";
        smooth["variant"] = "smooth";
        Parts(data).Add(smooth);
        var d = Draft(PartCatalog.Load(data.ToJsonString()));
        Done(d.Attach(0, new("east", "nose"), "bay", "S", 0, new(Radial: 4)));
        Assert.Equal(5, d.Count);
        var depth = d.UndoDepth;

        Done(d.SetOption(3, PartOption.Cover, PartOption.Closed));
        Assert.Equal(0, d.Skipped);
        Assert.Equal(depth + 1, d.UndoDepth);
        Assert.All(d.Tree.Parts[1..].ToArray(), p => Assert.Equal(Shut, p.Options));
        var shut = Bytes(d);

        // In hand, the grabbed ring still says closed, so the ghosts are drawn closed; put back, nothing changed.
        Done(d.Grab(2));
        Assert.Equal(4, d.GhostCount);
        for (var copy = 0; copy < d.GhostCount; copy++) Assert.Equal(Shut, d.GhostInstances(copy)[0].Options);
        d.Cancel();
        Assert.Equal(shut, Bytes(d));

        // Parked and taken up again.
        Done(d.Grab(2));
        d.Snap(default, default, 0, new(9, 9, 9));
        Done(d.Park());
        Assert.Equal(Shut, d.LooseInstances(0)[0].Options);
        Assert.True(d.Undo());
        Assert.Equal(shut, Bytes(d));

        // A swapped variant with the same option keeps the choice.
        Done(d.Replace(1, "smoothBay"));
        Assert.All(d.Tree.Parts[1..].ToArray(), p => Assert.Equal(("smoothBay", Shut), (p.Type, p.Options)));
        Assert.True(d.Undo());

        // One undo opens all four again.
        Assert.True(d.Undo());
        Assert.All(d.Tree.Parts[1..].ToArray(), p => Assert.Equal(default, p.Options));
    }

    /// <summary>A copied and pasted bay is closed like the one it was copied from.</summary>
    [Fact]
    public void ACopyIsClosedLikeItsOriginal()
    {
        var d = Draft(Industrial, "cockpit", "S");
        Done(d.Attach(0, Tail, "serviceBay", "S"));
        Done(d.Attach(1, new("S1"), "battery", "S"));
        Done(d.SetOption(1, PartOption.Cover, PartOption.Closed));
        Done(d.Copy(1));
        Done(d.Paste());
        Assert.Equal(Shut, d.GhostInstances()[0].Options);
        // In hand the copy is a branch of its own, numbered from its root: its module is under its own cover.
        Assert.Equal(2, d.GhostParts().Length);
        Assert.Equal(-1, PartCovers.Over(d.GhostInstances(), d.GhostParts(), 0));
        Assert.Equal(0, PartCovers.Over(d.GhostInstances(), d.GhostParts(), 1));
        Done(d.Drop(1, Tail));
        Assert.Equal(2, PartCovers.Count(d.Tree));
        Assert.Equal(2, d.Tree.Parts.ToArray().Count(p => p.Type == "battery"));
    }

    /// <summary>
    /// A design file and the canonical records both carry the choice and give the same tree back; an unknown
    /// option, a choice the part does not offer, an option on a part without one and an option named twice are
    /// refused in a file.
    /// </summary>
    [Fact]
    public void FilesAndRecordsCarryTheChoiceAndRefuseOnesNobodyDeclared()
    {
        var d = Bay();
        Done(d.SetOption(1, PartOption.Cover, PartOption.Closed));
        var file = PartBytes.ToJson(d.Tree);
        Assert.Contains("\"options\":{\"cover\":\"closed\"}", Encoding.UTF8.GetString(file).Replace(" ", ""));
        Assert.True(PartBytes.TryJson(Catalog, file, out var read, out var error), error);
        Assert.Equal(Bytes(d), PartBytes.Encode(read!, out _));
        Assert.True(PartCovers.Closed(read!.Resolved[1]));

        var bytes = PartBytes.Encode(d.Tree, out var hash);
        Assert.True(PartBytes.TryDecode(Catalog, bytes, hash, out var decoded, out error), error);
        Assert.Equal(Shut, decoded!.Parts[1].Options);
        Assert.Equal(default, decoded.Parts[0].Options);

        bool File(string options) => PartBytes.TryJson(Catalog, Encoding.UTF8.GetBytes(
            $$"""{"version":2,"parts":[{"type":"core","size":"M"},{"type":"bay","size":"M","parent":0,"join":{"on":"tail","using":"nose"}{{options}}}]}"""), out _, out _);
        Assert.True(File(""));
        Assert.True(File(""","options":{"cover":"closed"}"""));
        Assert.True(File(""","options":{"cover":"open"}"""));
        Assert.True(File(""","options":{}"""));
        Assert.False(File(""","options":{"cover":"ajar"}"""));
        Assert.False(File(""","options":{"paint":"closed"}"""));
        Assert.False(File(""","options":{"cover":"closed","cover":"open"}"""));
        Assert.False(File(""","options":{"cover":1}"""));
        Assert.False(File(""","options":["closed"]"""));
        Assert.False(PartBytes.TryJson(Catalog, """{"version":2,"parts":[{"type":"core","size":"M","options":{"cover":"closed"}}]}"""u8, out _, out _));
    }

    /// <summary>
    /// A file written before parts had options (version 1) still loads, every bay open; one that claims that
    /// version and names an option is not a file the game ever wrote.
    /// </summary>
    [Fact]
    public void AFileFromBeforeOptionsLoadsWithEveryBayOpen()
    {
        var old = """{"version":1,"parts":[{"type":"core","size":"M"},{"type":"bay","size":"M","parent":0,"join":{"on":"tail","using":"nose"}},{"type":"cell","size":"S","parent":1,"join":{"on":"S1"}}]}"""u8;
        Assert.True(PartBytes.TryJson(Catalog, old, out var tree, out var error), error);
        Assert.Equal(3, tree!.Parts.Length);
        Assert.Equal(0, PartCovers.Count(tree));
        Assert.All(tree.Parts.ToArray(), p => Assert.Equal(default, p.Options));

        // Saved again it is a file of today, and reads back the same.
        var saved = PartBytes.ToJson(tree);
        Assert.Contains("\"version\":3", Encoding.UTF8.GetString(saved).Replace(" ", ""));
        Assert.True(PartBytes.TryJson(Catalog, saved, out var again, out error), error);
        Assert.Equal(PartBytes.Encode(tree, out _), PartBytes.Encode(again!, out _));

        Assert.False(PartBytes.TryJson(Catalog,
            """{"version":1,"parts":[{"type":"core","size":"M"},{"type":"bay","size":"M","parent":0,"join":{"on":"tail","using":"nose"},"options":{"cover":"closed"}}]}"""u8, out _, out _));
        // The shipped example ships are such files, or files of today that name no option.
        foreach (var name in new[] { "skiff.json", "prospector.json", "modules.json" })
        {
            Assert.True(PartBytes.TryJson(Industrial, System.IO.File.ReadAllBytes(AppPaths.Content("parts", name)), out var shipped, out error), $"{name}: {error}");
            Assert.Equal(0, PartCovers.Count(shipped!));
        }
    }

    /// <summary>
    /// Records are refused for a choice word the part's definition does not declare: a choice past the last, a
    /// choice for an option the part has not, and a word on a part with no option at all. The hash is made to fit,
    /// so only the word is at fault.
    /// </summary>
    [Fact]
    public void RecordsRefuseAChoiceThePartDoesNotDeclare()
    {
        var d = Bay();
        Done(d.SetOption(1, PartOption.Cover, PartOption.Closed));
        var good = PartBytes.Encode(d.Tree, out var hash);
        Assert.True(PartBytes.TryDecode(Catalog, good, hash, out _, out _));
        var record = (good.Length - d.Count * 28) + 28;
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(good.AsSpan(record + 24)));

        bool Word(int part, uint word)
        {
            var bytes = (byte[])good.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(bytes.Length - (d.Count - part) * 28 + 24), word);
            return PartBytes.TryDecode(Catalog, bytes, SHA256.HashData(bytes), out _, out _);
        }

        Assert.True(Word(1, 1));
        Assert.True(Word(1, 0));
        Assert.False(Word(1, 2));
        Assert.False(Word(1, 0x100));
        Assert.False(Word(1, 0x01000001));
        Assert.False(Word(0, 1));
        Assert.False(Word(2, 1));
    }

    /// <summary>
    /// "The same part" across an edit is its path of attachments and its kind, never its choices, so closing a bay
    /// moves no fuel and no cargo: every
    /// part of the closed tree is matched to itself in the open one.
    /// </summary>
    [Fact]
    public void AChoiceDoesNotChangeWhichPartIsWhich()
    {
        Assert.True(PartBytes.TryJson(Industrial, System.IO.File.ReadAllBytes(AppPaths.Content("parts", "skiff.json")), out var skiff, out var error), error);
        var d = new PartDraft(skiff!, 8);
        for (var i = 0; i < d.Count; i++)
            if (d.Option(i, PartOption.Cover) == PartOption.Open) Done(d.SetOption(i, PartOption.Cover, PartOption.Closed));
        Assert.Equal(3, PartCovers.Count(d.Tree));
        Span<int> same = stackalloc int[d.Count];
        PartFuel.Match(skiff!, d.Tree, same);
        for (var i = 0; i < d.Count; i++) Assert.Equal(i, same[i]);
        Assert.Equal(new PartDraft(skiff!, 8).Dry, d.Dry);
    }

    /// <summary>
    /// A skin for the whole ship is one edit and one undo step over every part that offers it; a part without it is
    /// left as it is; asked again it changes nothing; and the skin, like any shown option, is look only: the ship's
    /// figures, boxes and the size of its bytes are those of the other skin.
    /// </summary>
    [Fact]
    public void AWholeShipSkinIsOneUndoStepAndLookOnly()
    {
        Assert.True(PartBytes.TryJson(Industrial, File.ReadAllBytes(AppPaths.Content("parts", "starter.json")), out var starter, out var error), error);
        var d = new PartDraft(starter!, 128);
        var sleek = Bytes(d);
        var depth = d.UndoDepth;
        Done(d.SetOptionEverywhere(PartOption.Skin, PartOption.Industrial));
        Assert.Equal(depth + 1, d.UndoDepth);
        Assert.All(Enumerable.Range(0, d.Count), i => Assert.Equal(PartOption.Industrial, d.Option(i, PartOption.Skin)));
        Assert.Equal(PartEdit.Unchanged, d.SetOptionEverywhere(PartOption.Skin, PartOption.Industrial));
        Assert.Equal(PartEdit.UnknownOption, d.SetOptionEverywhere(PartOption.Cover, PartOption.Closed));
        Assert.Equal(PartEdit.UnknownOption, d.SetOptionEverywhere(PartOption.Skin, "chrome"));

        var content = GameContent.Load();
        var a = HullDesign.OfParts("a", HullClass.Ship, Vector3.One, starter!, content.Rules, content.ShipRules.Limits);
        var b = HullDesign.OfParts("b", HullClass.Ship, Vector3.One, d.Tree, content.Rules, content.ShipRules.Limits);
        Assert.Equal(a.Flight.Mass, b.Flight.Mass);
        Assert.Equal(a.Flight.PowerGenerated, b.Flight.PowerGenerated);
        Assert.Equal(a.Flight.EnergyStorage, b.Flight.EnergyStorage);
        Assert.Equal(a.BlockOffsets.ToArray(), b.BlockOffsets.ToArray());
        Assert.Equal(a.BlockHalfExtents.ToArray(), b.BlockHalfExtents.ToArray());

        d.Undo();
        Assert.Equal(sleek, Bytes(d));
    }

    /// <summary>
    /// The XS cockpit's reactor, battery and gyro are figures of the cockpit itself, read by the one rule every
    /// module's figures go through: a ship of the cockpit alone makes power, stores it and turns.
    /// </summary>
    [Fact]
    public void ACockpitCarriesItsOwnReactorBatteryAndGyro()
    {
        Assert.True(PartRules.TryCreate(Industrial, [new("cockpit", "XS")], out var tree, out var error), error);
        var content = GameContent.Load();
        var flight = HullDesign.OfParts("cab", HullClass.Ship, Vector3.One, tree!, content.Rules, content.ShipRules.Limits).Flight;
        Assert.Equal(2f, flight.PowerGenerated);
        Assert.Equal(12f, flight.EnergyStorage);
        Assert.True(flight.TurnRate.X > 0 && flight.TurnRate.Y > 0 && flight.TurnRate.Z > 0);
    }
}
