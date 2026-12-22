using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Prospect.Client.Screens;
using Prospect.Engine.IO;
using Prospect.Game.Client;
using Prospect.Game.Protocol;
using Prospect.Game.World;
using Prospect.Game.World.RockEditing;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// A mining laser's action group as a part option (docs/roadmap/ships-rework.md, "Options as built"): what a catalogue
/// may declare, what a design then reports for each laser, the bytes, the draft's edit, and a real server and clients
/// in which a laser fires only with the group its builder chose.
/// </summary>
public sealed class PartLaserGroupTests
{
    private static readonly GameContent Content = PartMiningTests.Variant();
    private static readonly PartCatalog Industrial = Content.Parts;
    private static readonly string Catalogue = File.ReadAllText(AppPaths.Content("parts", "industrial.json"));

    private static PartChoices In(string choice) => default(PartChoices).With(PartOption.Group, choice);

    // The Miner's tree with its two lasers given these choices.
    private static PartTree Miner(string first, string second, GameContent? content = null)
    {
        content ??= Content;
        var parts = content.PartShip!.Tree.Parts.ToArray();
        var lasers = Enumerable.Range(0, parts.Length).Where(i => parts[i].Type == "miningLaser").ToArray();
        Assert.Equal(2, lasers.Length);
        parts[lasers[0]] = parts[lasers[0]] with { Options = In(first) };
        parts[lasers[1]] = parts[lasers[1]] with { Options = In(second) };
        Assert.True(PartRules.TryCreate(content.Parts, parts, preorder: true, out var tree, out _, out var error), error);
        return tree!;
    }

    private static int[] Groups(HullDesign design)
    {
        var groups = new int[design.Lasers.Length];
        for (var i = 0; i < groups.Length; i++) groups[i] = design.Mounts[design.Lasers[i]].Group;
        return groups;
    }

    // The shipped content with the Miner as its part ship, its lasers put in these groups by its own file.
    private static GameContent Grouped(string first, string second) => PartMiningTests.Variant(other: copy =>
    {
        var ship = JsonNode.Parse(copy.Read("parts/miner.json"))!;
        ship["version"] = 2;
        var lasers = ship["parts"]!.AsArray().Where(part => part!["type"]!.GetValue<string>() == "miningLaser").ToArray();
        Assert.Equal(2, lasers.Length);
        lasers[0]!["options"] = new JsonObject { [PartOption.Group] = first };
        lasers[1]!["options"] = new JsonObject { [PartOption.Group] = second };
        copy.Write("parts/miner.json", ship.ToJsonString());
    });

    // ---------------------------------------------------------------- the catalogue

    [Fact]
    public void TheChoicesAreTheTenGroupsInKeyOrderAndThenNone()
    {
        Assert.Equal(["1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "none"], PartOption.GroupChoices);
        Assert.True(PartOption.GroupChoices.Length <= PartOption.MaxChoices);
        for (var group = 1; group <= ActionGroups.Count; group++)
            Assert.Equal(group.ToString(), PartOption.GroupChoice(group));
        Assert.Equal(PartOption.NoGroup, PartOption.GroupChoice(ActionGroups.None));
        Assert.Equal(PartOption.NoGroup, PartOption.GroupChoice(11));
        Assert.Equal(PartOption.NoGroup, PartOption.GroupChoice(-1));

        foreach (var size in new[] { "S", "M" })
        {
            var laser = Industrial.Parts.ToArray().Single(part => part.Role == "miningLaser" && part.Size == size);
            var option = Assert.Single(laser.Options, o => o.Id == PartOption.Group);
            Assert.Equal(PartOption.Group, option.Id);
            Assert.Equal(PartOption.GroupChoices, option.Choices);
        }

        // The group is what a part fires with, never what it looks like: a laser in another group is the same model.
        Assert.False(PartOption.Shows(PartOption.Group));
        Assert.True(PartOption.Shows(PartOption.Cover));
    }

    [Fact]
    public void ACatalogueMayGiveAGroupOnlyToALaserAndOnlyTheseChoicesInThisOrder()
    {
        PartCatalog With(string id, string? options)
        {
            var data = JsonNode.Parse(Catalogue)!;
            foreach (var part in data["parts"]!.AsArray().Where(part => part!["id"]!.GetValue<string>() == id))
            {
                if (options is null) part!.AsObject().Remove("options");
                else part!["options"] = JsonNode.Parse(options);
            }

            return PartCatalog.Load(data.ToJsonString());
        }

        const string All = """["1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "none"]""";
        Assert.NotNull(With("miningLaser", $$"""[{"id": "group", "choices": {{All}}}]"""));
        Assert.ThrowsAny<Exception>(() => With("tank", $$"""[{"id": "group", "choices": {{All}}}]"""));
        Assert.ThrowsAny<Exception>(() => With("tractorBeam", $$"""[{"id": "group", "choices": {{All}}}]"""));
        Assert.ThrowsAny<Exception>(() => With("miningLaser", """[{"id": "group", "choices": ["1", "2", "3", "4", "5", "6", "7", "8", "9", "10"]}]"""));
        Assert.ThrowsAny<Exception>(() => With("miningLaser", """[{"id": "group", "choices": ["none", "1", "2", "3", "4", "5", "6", "7", "8", "9", "10"]}]"""));
        Assert.ThrowsAny<Exception>(() => With("miningLaser", """[{"id": "group", "choices": ["2", "1", "3", "4", "5", "6", "7", "8", "9", "10", "none"]}]"""));
        Assert.ThrowsAny<Exception>(() => With("miningLaser", """[{"id": "group", "choices": ["1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "none", "11"]}]"""));
        Assert.ThrowsAny<Exception>(() => With("miningLaser", """[{"id": "group", "choices": ["1", "none"]}]"""));
        Assert.ThrowsAny<Exception>(() => With("miningLaser", """[{"id": "cover", "choices": ["open", "closed"]}]"""));

        // A laser that declares no group is in group 1, as every laser was before the option.
        var plain = With("miningLaser", null);
        Assert.True(PartRules.TryCreate(plain, [new("cockpit", "S"), new("fuselage", "S", 2, 0, new("tail", "nose")),
            new("miningLaser", "S", 0, 1, new("portFore", "base"))], preorder: true, out var tree, out _, out var error), error);
        Assert.Equal(1, PartOption.GroupOf(tree!.Resolved[2]));
        Assert.False(PartRules.TryCreate(plain, [new("cockpit", "S"), new("fuselage", "S", 2, 0, new("tail", "nose")),
            new("miningLaser", "S", 0, 1, new("portFore", "base"), In("2"))], preorder: true, out _, out _, out _));
    }

    // ---------------------------------------------------------------- the design

    [Fact]
    public void ADesignReportsForEachLaserTheGroupItsPartWasGivenAndNothingElseOfItChanges()
    {
        var plain = PartMiningTests.Miner(Content);
        Assert.Equal([1, 1], Groups(plain));
        for (var choice = 0; choice < PartOption.GroupChoices.Length; choice++)
        {
            var expected = choice < ActionGroups.Count ? choice + 1 : ActionGroups.None;
            var design = PartMiningTests.Build(Content, Miner(PartOption.GroupChoices[choice], "1"));
            Assert.Equal([expected, 1], Groups(design));
            design = PartMiningTests.Build(Content, Miner("7", PartOption.GroupChoices[choice]));
            Assert.Equal([7, expected], Groups(design));
            Assert.True(ActionGroups.Valid(design.Mounts[design.Lasers[1]].Group));

            // A group is a setting, not a figure: flight, sheet, bounds, mounts and their places are the plain ship's.
            Assert.Equal(plain.Flight, design.Flight);
            Assert.Equal(plain.Stats, design.Stats);
            Assert.Equal(plain.ShellStep, design.ShellStep);
            Assert.Equal(plain.BlockOffsets.ToArray(), design.BlockOffsets.ToArray());
            Assert.Equal(plain.MountOffsets.ToArray(), design.MountOffsets.ToArray());
            Assert.Equal(plain.Lasers.ToArray(), design.Lasers.ToArray());
        }

        // A beam is a mount too and has no group, whatever the lasers have.
        var mixed = PartMiningTests.Build(Content, Miner("4", "none"));
        for (var m = 0; m < mixed.Mounts.Length; m++)
            if (mixed.Mounts[m].Type.Laser is null) Assert.Equal(ActionGroups.None, mixed.Mounts[m].Group);
        Assert.Equal(3, mixed.Mounts.Length);

        // The strip a pilot sees counts each laser in its design's group.
        var strip = new ActionGroupStrip();
        strip.Read(new SessionSnapshot(Content), 7, mixed, 0, false);
        Assert.Equal(1, strip.Count);
        Assert.True(strip.TryGet(4, out var cell));
        Assert.Equal(1, cell.Parts);
        strip.Read(new SessionSnapshot(Content), 7, PartMiningTests.Build(Content, Miner("10", "2")), 0, false);
        Assert.Equal(2, strip.Count);
        Assert.Equal([2, 10], strip.Cells.ToArray().Select(c => c.Group).ToArray());
    }

    // ---------------------------------------------------------------- bytes and files

    [Fact]
    public void TheGroupIsTheChoiceByteOfTheRecordSoNoVersionMovesAndNoDesignGrows()
    {
        Assert.Equal(3, PartBytes.Version);
        var plain = Content.PartShip!.Tree;
        var bytes = PartBytes.Encode(plain, out _);
        var tree = Miner("3", "none");
        var grouped = PartBytes.Encode(tree, out var hash);
        Assert.Equal(bytes.Length, grouped.Length);
        Assert.NotEqual(bytes, grouped);

        // The first choice is not written down: a laser put back in group 1 gives the bytes of one nobody touched.
        Assert.Equal(bytes, PartBytes.Encode(Miner("1", "1"), out _));
        Assert.Equal(default, Miner("1", "1").Parts[2].Options);

        Assert.True(PartBytes.TryDecode(Industrial, grouped, hash, out var decoded, out var error), error);
        var lasers = Enumerable.Range(0, decoded!.Parts.Length).Where(i => decoded.Parts[i].Type == "miningLaser").ToArray();
        Assert.Equal(In("3"), decoded.Parts[lasers[0]].Options);
        Assert.Equal(In(PartOption.NoGroup), decoded.Parts[lasers[1]].Options);
        Assert.Equal(3, PartOption.GroupOf(decoded.Resolved[lasers[0]]));
        Assert.Equal(ActionGroups.None, PartOption.GroupOf(decoded.Resolved[lasers[1]]));
        Assert.Equal(grouped, PartBytes.Encode(decoded, out _));

        // The record's last word is the choice: 2 for group 3, 10 for none, and nothing past the last choice.
        int Record(int part) => grouped.Length - (tree.Parts.Length - part) * 28 + 24;
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(grouped.AsSpan(Record(lasers[0]))));
        Assert.Equal(10u, BinaryPrimitives.ReadUInt32LittleEndian(grouped.AsSpan(Record(lasers[1]))));
        bool Word(int part, uint word, out PartTree? read)
        {
            var changed = (byte[])grouped.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(changed.AsSpan(Record(part)), word);
            return PartBytes.TryDecode(Industrial, changed, SHA256.HashData(changed), out read, out _);
        }

        for (uint word = 0; word <= 10; word++)
        {
            Assert.True(Word(lasers[0], word, out var read));
            Assert.Equal(word < 10 ? (int)word + 1 : 0, PartOption.GroupOf(read!.Resolved[lasers[0]]));
        }

        Assert.False(Word(lasers[0], 11, out _));
        Assert.False(Word(lasers[0], 255, out _));
        Assert.True(Word(lasers[0], 0x102, out var sleek));
        Assert.True(PartCovers.Sleek(sleek!.Resolved[lasers[0]]));
        Assert.Equal(3, PartOption.GroupOf(sleek.Resolved[lasers[0]]));
        Assert.False(Word(lasers[0], 0x202, out _));
        Assert.False(Word(PartShipSaveTests.PartOf(PartMiningTests.Miner(Content), "oreHopper"), 2, out _));

        // A design's own bytes carry it, name and all, and a decoded design reports the groups.
        var design = PartMiningTests.Build(Content, tree);
        var whole = DesignBytes.Encode(design);
        Assert.Equal(DesignBytes.Encode(PartMiningTests.Miner(Content)).Length, whole.Length);
        var back = DesignBytes.Decode(whole, SHA256.HashData(whole), Content);
        Assert.Equal([3, 0], Groups(back));
        Assert.Equal(whole, DesignBytes.Encode(back));
    }

    [Fact]
    public void ADesignFileNamesTheGroupAndAFileThatNamesNoneLoadsInGroupOne()
    {
        var file = PartBytes.ToJson(Miner("3", "none"));
        var text = Encoding.UTF8.GetString(file).Replace(" ", "");
        Assert.Contains("\"options\":{\"group\":\"3\"}", text);
        Assert.Contains("\"options\":{\"group\":\"none\"}", text);
        Assert.True(PartBytes.TryJson(Industrial, file, out var read, out var error), error);
        Assert.Equal(PartBytes.Encode(Miner("3", "none"), out _), PartBytes.Encode(read!, out _));

        bool File(string options, string type = "miningLaser") => PartBytes.TryJson(Industrial, Encoding.UTF8.GetBytes(
            $$$"""{"version":2,"parts":[{"type":"cockpit","size":"S"},{"type":"fuselage","size":"S","steps":2,"parent":0,"join":{"on":"tail","using":"nose"}},{"type":"{{{type}}}","size":"S","parent":1,"join":{"on":"portFore","using":"base"}{{{options}}}}]}"""), out _, out _);
        Assert.True(File(""));
        Assert.True(File(""","options":{"group":"1"}"""));
        Assert.True(File(""","options":{"group":"10"}"""));
        Assert.True(File(""","options":{"group":"none"}"""));
        Assert.False(File(""","options":{"group":"0"}"""));
        Assert.False(File(""","options":{"group":"11"}"""));
        Assert.False(File(""","options":{"group":3}"""));
        Assert.False(File(""","options":{"cover":"closed"}"""));
        Assert.True(File("", "thruster"));
        Assert.False(File(""","options":{"group":"2"}""", "thruster"));

        // The shipped ships name no group: every laser of theirs is in group 1, and their bytes are what they were.
        foreach (var name in new[] { "miner.json", "skiff.json", "freighter.json", "prospector.json" })
        {
            Assert.True(PartBytes.TryJson(Industrial, System.IO.File.ReadAllBytes(AppPaths.Content("parts", name)), out var shipped, out error), $"{name}: {error}");
            for (var i = 0; i < shipped!.Parts.Length; i++)
            {
                Assert.Equal(default, shipped.Parts[i].Options);
                if (shipped.Resolved[i].Definition.Laser is not null) Assert.Equal(1, PartOption.GroupOf(shipped.Resolved[i]));
            }
        }
    }

    // ---------------------------------------------------------------- the draft

    private static PartDraft Cockpit()
    {
        Assert.True(PartRules.TryCreate(Industrial, [new("cockpit", "S")], out var tree, out var error), error);
        return new(tree!, 8);
    }

    [Fact]
    public void AMirroredPairTakesTheChoiceInOneUndoStepAndACopyKeepsIt()
    {
        var d = Cockpit();
        Assert.Equal(PartEdit.Done, d.Attach(0, new("tail", "nose"), "fuselage", "S", 2));
        Assert.Equal(PartEdit.Done, d.Attach(1, new("starboardFore", "base"), "miningLaser", "S", 0, PartSymmetry.Mirror()));
        Assert.Equal(4, d.Count);
        Assert.Equal("1", d.Option(2, PartOption.Group));
        Assert.Equal("1", d.Option(3, PartOption.Group));
        Assert.Null(d.Option(1, PartOption.Group));
        var plain = PartBytes.Encode(d.Tree, out _);
        var depth = d.UndoDepth;

        Assert.Equal(PartEdit.Unchanged, d.SetOption(2, PartOption.Group, "1"));
        Assert.Equal(PartEdit.UnknownOption, d.SetOption(2, PartOption.Group, "11"));
        Assert.Equal(PartEdit.UnknownOption, d.SetOption(2, PartOption.Group, "0"));
        Assert.Equal(PartEdit.UnknownOption, d.SetOption(1, PartOption.Group, "2"));
        Assert.Equal(depth, d.UndoDepth);

        Assert.Equal(PartEdit.Done, d.SetOption(3, PartOption.Group, "4"));
        Assert.Equal(0, d.Skipped);
        Assert.Equal(depth + 1, d.UndoDepth);
        Assert.Equal(In("4"), d.Tree.Parts[2].Options);
        Assert.Equal(In("4"), d.Tree.Parts[3].Options);
        var four = PartBytes.Encode(d.Tree, out _);
        Assert.True(d.Undo());
        Assert.Equal(plain, PartBytes.Encode(d.Tree, out _));
        Assert.True(d.Redo());
        Assert.Equal(four, PartBytes.Encode(d.Tree, out _));

        // None is a choice like any other, and group 1 again writes nothing down.
        Assert.Equal(PartEdit.Done, d.SetOption(2, PartOption.Group, PartOption.NoGroup));
        Assert.Equal(ActionGroups.None, PartOption.GroupOf(d.Tree.Resolved[2]));
        Assert.Equal(ActionGroups.None, PartOption.GroupOf(d.Tree.Resolved[3]));
        Assert.Equal(PartEdit.Done, d.SetOption(2, PartOption.Group, "1"));
        Assert.Equal(plain, PartBytes.Encode(d.Tree, out _));

        // A copy of a laser is in the group of the one it was copied from.
        Assert.Equal(PartEdit.Done, d.SetOption(2, PartOption.Group, "9"));
        Assert.Equal(PartEdit.Done, d.Copy(2));
        Assert.Equal(PartEdit.Done, d.Paste());
        Assert.Equal(In("9"), d.GhostInstances()[0].Options);
        d.Cancel();

        // The mass, the boxes and the dry figures never read the group.
        var again = Cockpit();
        Assert.Equal(PartEdit.Done, again.Attach(0, new("tail", "nose"), "fuselage", "S", 2));
        Assert.Equal(PartEdit.Done, again.Attach(1, new("starboardFore", "base"), "miningLaser", "S", 0, PartSymmetry.Mirror()));
        Assert.Equal(again.Dry, d.Dry);
        Assert.Equal(again.Bounds, d.Bounds);
    }

    [Fact]
    public void AChoiceOfGroupDoesNotChangeWhichPartIsWhichOrWhichModelIsDrawn()
    {
        var plain = Content.PartShip!.Tree;
        var grouped = Miner("5", "none");
        Span<int> same = stackalloc int[grouped.Parts.Length];
        PartFuel.Match(plain, grouped, same);
        for (var i = 0; i < same.Length; i++) Assert.Equal(i, same[i]);

        // One model for a laser whatever its group; a closed bay is still a model of its own.
        var lasers = Enumerable.Range(0, grouped.Parts.Length).Where(i => grouped.Parts[i].Type == "miningLaser").ToArray();
        Assert.NotEqual(grouped.Resolved[lasers[0]].Options, grouped.Resolved[lasers[1]].Options);
        Assert.Equal(plain.Resolved[lasers[0]].Look, grouped.Resolved[lasers[0]].Look);
        Assert.Equal(plain.Resolved[lasers[1]].Look, grouped.Resolved[lasers[1]].Look);
        Assert.Equal(0u, grouped.Resolved[lasers[0]].Look);
        var bay = PartShipSaveTests.PartOf(PartMiningTests.Miner(Content), "serviceBay");
        var parts = plain.Parts.ToArray();
        parts[bay] = parts[bay] with { Options = default(PartChoices).With(PartOption.Cover, PartOption.Closed) };
        Assert.True(PartRules.TryCreate(Industrial, parts, preorder: true, out var closed, out _, out var error), error);
        Assert.NotEqual(plain.Resolved[bay].Look, closed!.Resolved[bay].Look);
        Assert.Equal(closed.Resolved[bay].Options, closed.Resolved[bay].Look);
    }

    // ---------------------------------------------------------------- a real server and clients

    private static void AtRock(PartYard yard, int slot)
    {
        var rig = yard.Rig;
        var rocks = MiningFixtures.Field<RockField>(rig.Server, "_rocks");
        var (rock, asteroid) = MiningFixtures.FindRock(rocks);
        ref var state = ref rig.Hulls.State(slot);
        state.Position = rig.Server.Galaxy.CenterOf(rock.Sector) + asteroid.LocalPosition + Vector3.UnitZ * (MiningFixtures.Surface(asteroid, Vector3.UnitZ) + 25);
        state.Orientation = Quaternion.Identity;
        state.Velocity = Vector3.Zero;
        state.AngularVelocity = Vector3.Zero;
        yard.Step(30);
    }

    // Holds fire with these groups for a second and says which lasers the server then fires.
    private static ulong Firing(PartYard yard, uint hull, params int[] groups)
    {
        yard.Rig.Clients[0].Input.AimLasers(hull, MiningFixtures.Mask(groups), Vector3.Zero, -Vector3.UnitZ);
        yard.Step(30);
        return yard.Rig.Hulls.Info(PartYard.Index(hull)).Lasers.Firing;
    }

    private static ulong Firing(PartShipRig rig, params int[] groups)
    {
        PartMiningTests.Fire(rig, groups);
        rig.Step(30);
        return rig.Info.Lasers.Firing;
    }

    private static readonly int[] Every = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];

    [Fact]
    public void ALaserFiresOnlyWithTheGroupItsDesignGivesItAndOneInNoGroupNeverFires()
    {
        using var rig = new PartShipRig(2, content: Grouped("3", "none"));
        var design = rig.Design;
        Assert.Equal([3, 0], Groups(design));
        PartMiningTests.AtRock(rig);
        var snapshot = rig.Snap();
        var mine = snapshot.Content.Designs[rig.View().Design];
        Assert.Equal(3, snapshot.GroupOf(rig.Own, mine, 0));
        Assert.Equal(ActionGroups.None, snapshot.GroupOf(rig.Own, mine, 1));
        Assert.Equal(3, rig.Server.GroupOf(rig.Slot, design, 0));
        Assert.Equal(ActionGroups.None, rig.Server.GroupOf(rig.Slot, design, 1));

        Assert.Equal(0ul, Firing(rig, 1));
        Assert.Equal(0, rig.Snap().LaserBeamCount);
        Assert.Equal(0b01ul, Firing(rig, 3));
        Assert.Equal(1, rig.Snap().LaserBeamCount);
        Assert.Equal(0ul, Firing(rig, 1, 2, 4, 5, 6, 7, 8, 9, 10));
        Assert.Equal(0b01ul, Firing(rig, Every));

        // The strip shows the one group the ship has a part in.
        var strip = new ActionGroupStrip();
        strip.Read(rig.Snap(), rig.Own, mine, MiningFixtures.Mask(3), true);
        Assert.Equal(1, strip.Count);
        Assert.True(strip.TryGet(3, out var cell));
        Assert.Equal((1, true), (cell.Parts, cell.On));

        // In flight the pilot moves the second laser into group 2; DESIGN then gives back what the builder chose: none.
        rig.Clients[0].Input.SetActionGroup(rig.Own, 1, 2);
        rig.Step(30);
        Assert.Equal(2, rig.Snap().GroupOf(rig.Own, mine, 1));
        Assert.Equal(0b10ul, Firing(rig, 2));
        Assert.Equal(0b11ul, Firing(rig, 2, 3));
        rig.Clients[0].Input.SetActionGroup(rig.Own, 1, ActionGroups.NotOverridden);
        rig.Clients[0].Input.SetActionGroup(rig.Own, 0, 6);
        rig.Step(30);
        Assert.Equal(ActionGroups.None, rig.Snap().GroupOf(rig.Own, mine, 1));
        Assert.Equal(6, rig.Snap().GroupOf(rig.Own, mine, 0));
        Assert.Equal(0ul, Firing(rig, 2, 3));
        Assert.Equal(0b01ul, Firing(rig, 6));
        rig.Clients[0].Input.SetActionGroup(rig.Own, 0, ActionGroups.NotOverridden);
        rig.Step(30);
        Assert.Equal(3, rig.Snap().GroupOf(rig.Own, mine, 0));
        Assert.Equal(0b01ul, Firing(rig, 3));
        Firing(rig);

        // The other player has the design with its groups, and reads them for a ship that is not theirs.
        Assert.True(rig.Seen(rig.Own, 1) is not null, "the other player sees the ship");
        var theirs = rig.Snap(1).Content.Designs[rig.Seen(rig.Own, 1)!.Value.Design];
        Assert.Equal([3, 0], Groups(theirs));
        Assert.Equal(3, rig.Snap(1).GroupOf(rig.Own, theirs, 0));
        Assert.Equal(DesignBytes.Encode(design), DesignBytes.Encode(theirs));
        rig.AssertNeverCorrected("lasers in the groups their design gives them");
    }

    [Fact]
    public void AGroupChosenInAnEditReachesTheServerAndAnotherPlayerAndTheLaserFiresWithItAndNoOreMoves()
    {
        using var yard = new PartYard(clients: 2, edit: files => files.Replace("ships/fleet.json", "\"file\": \"skiff\"", "\"file\": \"miner\""));
        var rig = yard.Rig;
        var given = rig.Design;
        Assert.Equal([1, 1], Groups(given));
        OreBin[] held = [new() { Kg = 5000, Resource = 0, Grade = 0.8f }, new() { Kg = 7000, Resource = 1, Grade = 0.6f }, new() { Kg = 9000, Resource = 2, Grade = 0.9f }];
        Assert.True(rig.Hulls.BlockStates.TrySetOre(rig.Info.BlockState, held, yard.Content.Galaxy.Resources.Length));
        rig.Field.Refit(rig.Slot);
        yard.Step(90);

        // In flight the pilot moved the first laser to group 5: a setting of that hull, gone with it.
        rig.Clients[0].Input.SetActionGroup(rig.Own, 0, 5);
        yard.Step(30);
        Assert.Equal(5, rig.Snap().GroupOf(rig.Own, rig.Snap().Content.Designs[rig.View().Design], 0));

        // The draft's own edit, as the options panel makes it, and the upload a player's Apply makes.
        Assert.Equal((EditorPhase.Open, EditorReason.None), (yard.Open(0).Phase, yard.Editor(0).Reason));
        var draft = new PartDraft(given.Parts!, 8);
        var lasers = Enumerable.Range(0, draft.Count).Where(i => draft.Tree.Parts[i].Type == "miningLaser").ToArray();
        Assert.Equal(PartEdit.Done, draft.SetOption(lasers[0], PartOption.Group, "2"));
        Assert.Equal(PartEdit.Done, draft.SetOption(lasers[1], PartOption.Group, PartOption.NoGroup));
        Assert.Equal(PartDesigns.Encode(given.Name, given.Class, given.Color, given.Parts!).Length, PartDesigns.Encode(given.Name, given.Class, given.Color, draft.Tree).Length);
        var built = yard.Apply(0, draft.Tree, given);
        var slot = PartYard.Index(built);
        var design = yard.DesignOf(built);
        Assert.Equal([2, 0], Groups(design));
        Assert.Equal(given.Flight, design.Flight);
        Assert.Equal(given.Stats, design.Stats);
        Assert.Equal(2, rig.Server.GroupOf(slot, design, 0));
        Assert.Equal(ActionGroups.None, rig.Server.GroupOf(slot, design, 1));

        // The same parts, so every bin keeps its own ore to the bit.
        Assert.Equal(held, PartMiningTests.Bins(rig, slot));

        // Both players have the design to the byte and read the groups from it.
        Assert.True(yard.Until(() => yard.Own(0) == built && rig.Seen(built, 1) is not null), "both players see the rebuilt ship");
        var bytes = DesignBytes.Encode(design);
        for (var client = 0; client < 2; client++)
        {
            var theirs = rig.Snap(client).Content.Designs[rig.Seen(built, client)!.Value.Design];
            Assert.Equal(bytes, DesignBytes.Encode(theirs));
            Assert.Equal([2, 0], Groups(theirs));
            Assert.Equal(2, rig.Snap(client).GroupOf(built, theirs, 0));
            Assert.Equal(ActionGroups.None, rig.Snap(client).GroupOf(built, theirs, 1));
        }

        AtRock(yard, slot);
        Assert.Equal(0ul, Firing(yard, built, 1));
        Assert.Equal(0ul, Firing(yard, built, 5));
        Assert.Equal(0b01ul, Firing(yard, built, 2));
        Assert.Equal(1, rig.Snap().LaserBeamCount);
        Assert.Equal(0b01ul, Firing(yard, built, Every));
        Assert.Equal(0ul, Firing(yard, built, 1, 3, 4, 5, 6, 7, 8, 9, 10));
        Firing(yard, built);

        // Edited again, back to group 1 and group 10: the laser that never fired now fires with the key 0.
        yard.Step(90);
        Assert.Equal((EditorPhase.Open, EditorReason.None), (yard.Open(0).Phase, yard.Editor(0).Reason));
        var again = new PartDraft(design.Parts!, 8);
        Assert.Equal(PartEdit.Done, again.SetOption(lasers[0], PartOption.Group, "1"));
        Assert.Equal(PartEdit.Done, again.SetOption(lasers[1], PartOption.Group, "10"));
        var rebuilt = yard.Apply(0, again.Tree, design);
        Assert.Equal([1, 10], Groups(yard.DesignOf(rebuilt)));
        Assert.True(yard.Until(() => yard.Own(0) == rebuilt));
        AtRock(yard, PartYard.Index(rebuilt));
        Assert.Equal(0b01ul, Firing(yard, rebuilt, 1));
        Assert.Equal(0b10ul, Firing(yard, rebuilt, 10));
        Assert.Equal(0b11ul, Firing(yard, rebuilt, 1, 10));
        Assert.Equal(0ul, Firing(yard, rebuilt, 2));
    }

    [Fact]
    public void AWorldSavedWithLasersInOtherGroupsLoadsThemThereAndTheyFireWithThem()
    {
        MemoryWorld folder;
        byte[] bytes;
        ulong entity;
        Action<ContentCopy> miner = files => files.Replace("ships/fleet.json", "\"file\": \"skiff\"", "\"file\": \"miner\"");
        using (var yard = new PartYard(edit: miner, world: content => SaveRig.NewWorld(content)))
        {
            var rig = yard.Rig;
            folder = yard.World!;
            yard.Step(90);
            Assert.Equal((EditorPhase.Open, EditorReason.None), (yard.Open(0).Phase, yard.Editor(0).Reason));
            var draft = new PartDraft(rig.Design.Parts!, 8);
            var lasers = Enumerable.Range(0, draft.Count).Where(i => draft.Tree.Parts[i].Type == "miningLaser").ToArray();
            Assert.Equal(PartEdit.Done, draft.SetOption(lasers[0], PartOption.Group, "4"));
            Assert.Equal(PartEdit.Done, draft.SetOption(lasers[1], PartOption.Group, "8"));
            var built = yard.Apply(0, draft.Tree, rig.Design);
            Assert.True(yard.Until(() => yard.Own(0) == built));
            bytes = DesignBytes.Encode(yard.DesignOf(built));
            entity = rig.Hulls.Info(PartYard.Index(built)).Entity;

            // A group changed in flight is the hull's own setting and is saved beside the design's, as for blocks.
            rig.Clients[0].Input.SetActionGroup(built, 0, 9);
            yard.Step(30);
            Assert.Equal(9, rig.Server.GroupOf(PartYard.Index(built), yard.DesignOf(built), 0));
            yard.Close();
        }

        Assert.True(folder.Clean);
        var saved = folder.Decode();
        var kept = saved.Hulls.Take(saved.HullCount).Single(hull => hull.Entity == entity);
        Assert.Equal(bytes, saved.Designs[kept.Design]);

        using (var yard = new PartYard(edit: miner, world: _ => folder))
        {
            var rig = yard.Rig;
            Assert.Equal(entity, rig.Info.Entity);
            Assert.Equal(bytes, DesignBytes.Encode(rig.Design));
            Assert.Equal([4, 8], Groups(rig.Design));
            var theirs = rig.Snap().Content.Designs[rig.Seen(rig.Own)!.Value.Design];
            Assert.Equal(bytes, DesignBytes.Encode(theirs));
            Assert.Equal(9, rig.Snap().GroupOf(rig.Own, theirs, 0));
            Assert.Equal(8, rig.Snap().GroupOf(rig.Own, theirs, 1));
            PartMiningTests.AtRock(rig);
            Assert.Equal(0ul, Firing(rig, 1));
            Assert.Equal(0ul, Firing(rig, 4));
            Assert.Equal(0b01ul, Firing(rig, 9));
            Assert.Equal(0b10ul, Firing(rig, 8));

            // DESIGN in the popup gives the loaded ship back the group its builder chose.
            rig.Clients[0].Input.SetActionGroup(rig.Own, 0, ActionGroups.NotOverridden);
            rig.Step(30);
            Assert.Equal(4, rig.Snap().GroupOf(rig.Own, theirs, 0));
            Assert.Equal(0ul, Firing(rig, 9));
            Assert.Equal(0b01ul, Firing(rig, 4));
            Assert.Equal(0b11ul, Firing(rig, 4, 8));
        }
    }
}
