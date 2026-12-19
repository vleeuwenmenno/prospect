using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using Prospect.Engine.Net;
using Prospect.Game.Client;
using Prospect.Game.Protocol;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// What a client may send in place of a ship of parts (docs/roadmap/ships-rework.md, stage P3). The bytes are a
/// stranger's: every case here is sent by the test's own hand over the link, past everything the client's code
/// would have refused to send, to a real server. Each is refused with a reason, costs the server nothing it keeps,
/// and leaves the player connected with the edit to try again.
/// </summary>
public sealed class PartShipUploadTests(ITestOutputHelper output)
{
    private static PartInstance Part(string type, string size, int parent = -1, string? on = null, string? with = null, int steps = 0, int u = 0, int v = 0, PartAngles angles = default) =>
        new(type, size, steps, parent, parent < 0 ? default : new PartAttachment(on, with, angles, u, v));

    private static PartInstance[] Small() =>
    [
        Part("cockpit", "S"),
        Part("fuselage", "S", 0, "tail", "nose", steps: 2),
        Part("tank", "S", 1, "tail", "nose", steps: 2),
        Part("engine", "S", 2, "tail", "nose"),
        Part("thruster", "S", 1, "portFore", "base"),
    ];

    /// <summary>Records under a design's own name, class and colour, so that nothing but the records is at fault.</summary>
    private static byte[] Like(HullDesign like, byte[] records)
    {
        var bytes = HostileParts.Wrap(like.Name, records, (byte)like.Class);
        var at = 4 + 1 + System.Text.Encoding.UTF8.GetByteCount(like.Name) + 1;
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(at), like.Color.X);
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(at + 4), like.Color.Y);
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(at + 8), like.Color.Z);
        return bytes;
    }

    [Fact]
    public void AHostileUploadAtEachLimitIsRefusedTheEditStaysOpenAndTheConnectionLives()
    {
        using var yard = new PartYard();
        var rig = yard.Rig;
        var catalog = yard.Content.Parts;
        yard.ToDrone(0);
        var created = yard.NewShip(0, "Kestrel");
        var lone = yard.DesignOf(created);
        var designs = yard.Designs;
        var hulls = rig.Hulls.Count;
        byte[] Of(params PartInstance[] parts) => Like(lone, HostileParts.Records(catalog, parts));

        // A hundred and forty nozzles in fewer parts than the limit: thrusters down the pads of long bodies.
        var nozzles = new List<PartInstance> { Part("cockpit", "S") };
        for (var body = 0; body < 7; body++)
        {
            nozzles.Add(Part("fuselage", "S", body == 0 ? 0 : nozzles.Count - 5, "tail", "nose", steps: 3));
            var at = nozzles.Count - 1;
            foreach (var pad in new[] { "portFore", "starboardFore", "portAft", "starboardAft" })
                nozzles.Add(Part("thruster", "S", at, pad, "base"));
        }

        var many = new PartInstance[129];
        many[0] = Part("cockpit", "S");
        for (var i = 1; i < many.Length; i++) many[i] = Part("truss", "S", i - 1, "tail", "nose", steps: 1);
        var small = Small();
        var good = Of(small);
        var cases = new (string Name, byte[] Bytes, EditorReason Reason)[]
        {
            // Its name's length leaves room for no more than the catalogue's 128 records: refused once that byte is in.
            ("more parts than the catalogue allows", Of(many), EditorReason.TooLarge),
            ("more nozzles than a hull has plumes for", Of(HostileParts.Canonical(catalog, [.. nozzles])), EditorReason.Invalid),
            ("two parts inside each other", Of([.. small, Part("thruster", "S", 1, "portFore", "base", u: 1)]), EditorReason.Invalid),
            ("no command part", Of(Part("fuselage", "S", steps: 2)), EditorReason.Invalid),
            ("a cycle", Of(small[0], small[1], small[2] with { Parent = 3 }, small[3], small[4]), EditorReason.Invalid),
            ("an orphan", Of(small[0], small[1], small[2] with { Parent = -1 }, small[3], small[4]), EditorReason.Invalid),
            ("a node used twice", Of(small[0], small[1], small[2], Part("tank", "S", 1, "tail", "nose", steps: 2)), EditorReason.Invalid),
            ("a part on a node that does not take it", Of(small[0], small[1], small[2] with { Join = new("portAft", "nose") }, small[3], small[4]), EditorReason.Invalid),
            ("the wrong class", Of(small[0], Part("fuselage", "M", 0, "tail", "nose", steps: 2)), EditorReason.Invalid),
            ("a bay holding a part that is no module", Of(small[0], Part("serviceBay", "S", 0, "tail", "nose"), Part("tank", "S", 1, "S1", steps: 2)), EditorReason.Invalid),
            ("an unknown part", Of(small[0], Part("warpCore", "S", 0, "tail", "nose")), EditorReason.Invalid),
            ("an unknown size", Of(small[0], Part("fuselage", "XL", 0, "tail", "nose", steps: 2)), EditorReason.Invalid),
            ("a length out of range", Of(small[0], small[1] with { Steps = 13 }), EditorReason.Invalid),
            ("a length on a part that has none", Of(small[0], small[1], small[2], small[3] with { Steps = 2 }), EditorReason.Invalid),
            ("a turn that is no whole degree in range", Of(small[0], small[1], small[2] with { Join = small[2].Join with { Angles = new(0, 0, 360) } }), EditorReason.Invalid),
            ("face outside the box list", Of(small[0], Part("thruster", "S", 0, "face:2:0", "base")), EditorReason.Invalid),
            ("covered box face", Of(small[0], Part("thruster", "S", 0, "face:1:4", "base")), EditorReason.Invalid),
            ("a tank without a seat", Of(small[0], small[1], small[2], Part("miningLaser", "S", 2, "face:0:3", "base")), EditorReason.Invalid),
            ("a foot over the edge", Of(small[0], small[1], Part("thruster", "S", 1, "face:0:2", "base", u: 701)), EditorReason.Invalid),
            ("a place off the pad", Of(small[0], small[1], small[2], small[3], small[4] with { Join = small[4].Join with { U = 100_000 } }), EditorReason.Invalid),
            ("a box count that lies", Like(lone, HostileParts.Records(catalog, small, boxes: 2)), EditorReason.Invalid),
            ("bytes cut short", good[..^3], EditorReason.Invalid),
            ("a byte too many", [.. good, 0], EditorReason.Invalid),
            ("noise after the encoding", [0xFF, 0xFF, 0xFF, 0xFF, .. RandomNumberGenerator.GetBytes(900)], EditorReason.Invalid),
            ("four bytes", [0xFF, 0xFF, 0xFF, 0xFF], EditorReason.Invalid),
            ("a ship under another name", HostileParts.Design(catalog, small, "Impostor"), EditorReason.WrongKind),
            ("a ship of blocks", Renamed(DesignBytes.Encode(yard.Content.Designs[yard.Content.DroneDesign])), EditorReason.WrongKind),
            ("three bytes", [1, 2, 3], EditorReason.WrongKind),
        };
        foreach (var (name, bytes, reason) in cases)
        {
            Assert.True(bytes.Length <= yard.Content.Editor.PartDesignBytes, $"{name}: {bytes.Length} bytes would be refused for size alone");
            var view = yard.Raw(0, bytes);
            Assert.True((view.Phase, view.Reason) == (EditorPhase.Open, reason), $"{name}: {view.Phase}, {view.Reason}");
            Refused(name);
        }

        // A hash that is not the bytes', and chunks that do not follow each other.
        var lied = yard.Raw(0, good, hash: new byte[32]);
        Assert.Equal((EditorPhase.Open, EditorReason.Invalid), (lied.Phase, lied.Reason));
        Refused("a hash that lies");
        var skewed = yard.Raw(0, good, chunk: 40, skew: true);
        Assert.Equal((EditorPhase.Open, EditorReason.UploadFailed), (skewed.Phase, skewed.Reason));
        Refused("chunks out of step");

        // Records past the catalogue's part limit under a short name: the size alone fits the editor's limit,
        // which holds the longest name, and the name's length refuses it at the first chunk.
        var records = new byte[yard.Content.Editor.PartDesignBytes - 23];
        BinaryPrimitives.WriteUInt16LittleEndian(records, 1);
        BinaryPrimitives.WriteUInt16LittleEndian(records.AsSpan(2), (ushort)((records.Length - 8) / 24));
        var shortName = HostileParts.Wrap("K", records);
        Assert.Equal(yard.Content.Editor.PartDesignBytes, shortName.Length);
        Assert.True((records.Length - 8) / 24 > catalog.Limits.MaxParts);
        var named = yard.Raw(0, shortName);
        Assert.Equal((EditorPhase.Open, EditorReason.TooLarge), (named.Phase, named.Reason));
        Refused("records past the part limit under a one-byte name");

        // Sizes: refused at the announcement, before a buffer is taken or a byte is read.
        foreach (var total in new[] { yard.Content.Editor.PartDesignBytes + 1, yard.Content.BlockTransfers.MaxBytes, int.MaxValue, 0 })
        {
            var view = yard.Raw(0, good, total: total);
            Assert.True((view.Phase, view.Reason) == (EditorPhase.Open, EditorReason.TooLarge), $"{total} bytes announced: {view.Phase}, {view.Reason}");
            Refused($"{total} bytes announced");
        }

        // The design the hull has is no change, and a block design the catalogue has, named by its hash, is no
        // ship of parts: nothing is uploaded for either.
        var same = yard.Raw(0, DesignBytes.Encode(lone));
        Assert.Equal((EditorPhase.Open, EditorReason.NoChange), (same.Phase, same.Reason));
        var pod = yard.Raw(0, DesignBytes.Encode(yard.Content.Pod));
        Assert.Equal((EditorPhase.Open, EditorReason.WrongKind), (pod.Phase, pod.Reason));
        Refused("a block design named by its hash");

        // After all of it the player is still there, the edit is still theirs, and a ship goes up and flies.
        var built = yard.Apply(0, yard.Tree(small), lone);
        Assert.Equal(designs + 1, yard.Designs);
        yard.Board(0, built);
        yard.Fill(built);
        yard.Step(60);
        rig.Reset();
        rig.Fly(new PlayerControls { Forward = 1, Roll = 1 }, 240);
        rig.Fly(default, 240);
        rig.AssertNeverCorrected("after every refusal");
        output.WriteLine($"{cases.Length + 8} uploads refused; then built and flown: {rig.Figures}");

        void Refused(string name)
        {
            Assert.True(rig.Hulls.IsAlive(PartYard.Handle(created)), $"{name}: the edited hull is gone");
            Assert.True(ReferenceEquals(lone, yard.DesignOf(created)), $"{name}: the edited hull changed design");
            Assert.True(designs == yard.Designs, $"{name}: the catalogue grew");
            Assert.True(hulls == rig.Hulls.Count, $"{name}: a hull was made");
            Assert.True(yard.Editor(0).Hull == created, $"{name}: the edit is of another hull");
        }
    }

    [Fact]
    public void EditorRulesNoShipOfPartsCanBeBuiltOrBoundedUnderAreRefusedAtLoad()
    {
        // The lone part is a cockpit of 313 bytes under a 255-byte name; the largest design the shipped catalogue
        // admits is 3,869 bytes: 277 of header and 128 records of 28 after a count of 8.
        var catalog = PartShipRig.Shipped.Parts;
        Assert.Equal(3869, PartDesigns.MaxBytes(catalog));
        Assert.Equal(3869, PartShipRig.Shipped.Editor.PartDesignBytes);
        Assert.Equal(22 + 1 + 3592, PartDesigns.MaxBytes(catalog, 1));

        var refused = new (string Name, string Key, string Value)[]
        {
            ("a root the catalogue lacks", "newPartShipRoot", "\"warpCore\""),
            ("a root that is no command part", "newPartShipRoot", "\"fuselage\""),
            ("no root", "newPartShipRoot", "\" \""),
            ("a size the root is not made in", "newPartShipSize", "\"XL\""),
            ("no size", "newPartShipSize", "\"\""),
            ("fewer bytes than the lone part takes", "partDesignBytes", "312"),
            ("no bytes", "partDesignBytes", "0"),
            ("more bytes than the largest design the catalogue admits", "partDesignBytes", "3870"),
            ("more bytes than a design may be", "partDesignBytes", "40000"),
        };
        foreach (var (name, key, value) in refused)
        {
            using var files = new ContentCopy();
            files.Write("net/editor.json", Rules(files, key, value));
            var error = Assert.Throws<InvalidDataException>(files.Load);
            output.WriteLine($"{name}: {error.Message}");
            Assert.Contains("editor", error.Message);
        }

        // At either end of the range the rules load.
        foreach (var bytes in new[] { 313, 3869 })
        {
            using var files = new ContentCopy();
            files.Write("net/editor.json", Rules(files, "partDesignBytes", bytes.ToString()));
            Assert.Equal(bytes, files.Load().Editor.PartDesignBytes);
        }

        static string Rules(ContentCopy files, string key, string value)
        {
            var rules = System.Text.Json.Nodes.JsonNode.Parse(files.Read("net/editor.json"))!.AsObject();
            rules[key] = System.Text.Json.Nodes.JsonNode.Parse(value);
            return rules.ToJsonString();
        }
    }

    /// <summary>A block design's bytes under a name of the same length the catalogue does not have.</summary>
    private static byte[] Renamed(byte[] bytes)
    {
        var copy = (byte[])bytes.Clone();
        copy[5] = (byte)'Q';
        return copy;
    }

    [Fact]
    public void AShipOfBlocksIsNeverRebuiltAsOneOfPartsNorOneOfPartsAsOneOfBlocks()
    {
        // The pod and the part ships share name, class and colour here, so that the kind is all that tells them apart.
        using var yard = new PartYard(escorts: 1, edit: files => files.Replace(
            "ships/fleet.json",
            "\"name\": \"Skiff\", \"class\": \"ship\", \"color\": [0.46, 0.48, 0.52]",
            "\"name\": \"Prospector\", \"class\": \"ship\", \"color\": [0.42, 0.38, 0.30]"));
        var rig = yard.Rig;
        var pod = yard.Content.Pod;
        var skiff = rig.Design;
        Assert.NotNull(skiff.Parts);
        Assert.Equal((pod.Name, pod.Class, pod.Color), (skiff.Name, skiff.Class, skiff.Color));
        var designs = yard.Designs;
        var parts = PartYard.Bytes(yard.Tree(Small()), pod);
        // Block bytes sent whole are held to the part ship's size limit first: the drone's are well under it, so
        // they go, refused for their kind before a decode, under any name.
        var blocks = Renamed(DesignBytes.Encode(yard.Content.Designs[yard.Content.DroneDesign]));
        Assert.True(blocks.Length <= yard.Content.Editor.PartDesignBytes);

        // The part ship, edited: the pod's bytes named by their hash, and block bytes sent whole.
        Assert.Equal(EditorPhase.Open, yard.Open(0).Phase);
        foreach (var (name, bytes) in new[] { ("the pod by its hash", DesignBytes.Encode(pod)), ("block bytes uploaded", blocks) })
        {
            var view = yard.Raw(0, bytes);
            Assert.True((view.Phase, view.Reason) == (EditorPhase.Open, EditorReason.WrongKind), $"{name}: {view.Phase}, {view.Reason}");
            Assert.True(rig.Hulls.IsAliveAt(rig.Slot) && rig.Design.Parts is not null, $"{name}: the part ship is not what it was");
        }

        rig.Clients[0].Input.CancelEdit();
        Assert.True(yard.Until(() => yard.Editor(0).Phase == EditorPhase.Closed));

        // The block ship beside it, edited: the part ship's bytes named by their hash, and part bytes sent whole.
        var escort = rig.Hulls.HandleAt(rig.Escort()).Packed;
        yard.Board(0, escort);
        Assert.Equal(EditorPhase.Open, yard.Open(0).Phase);
        foreach (var (name, bytes) in new[] { ("the part ship by its hash", DesignBytes.Encode(skiff)), ("part bytes uploaded", parts) })
        {
            var view = yard.Raw(0, bytes);
            Assert.True((view.Phase, view.Reason) == (EditorPhase.Open, EditorReason.WrongKind), $"{name}: {view.Phase}, {view.Reason}");
            Assert.True(rig.Hulls.IsAlive(PartYard.Handle(escort)) && yard.DesignOf(escort).Parts is null, $"{name}: the block ship is not what it was");
        }

        rig.Clients[0].Input.CancelEdit();
        Assert.True(yard.Until(() => yard.Editor(0).Phase == EditorPhase.Closed));
        Assert.Equal(designs, yard.Designs);

        // A new ship asked for as one of blocks is one block, and takes no parts; asked for as one of parts it is
        // one part, and takes no blocks.
        yard.ToDrone(0);
        var answer = yard.AskNewShip(0, "Brick", parts: false);
        Assert.True(answer.Status == NewShipStatus.Created, $"refused: {answer.Reason}");
        Assert.Null(yard.DesignOf(answer.Hull).Parts);
        var refused = yard.Raw(0, PartYard.Bytes(yard.Tree(Small()), yard.DesignOf(answer.Hull)));
        Assert.Equal((EditorPhase.Open, EditorReason.WrongKind), (refused.Phase, refused.Reason));
        Assert.Null(yard.DesignOf(answer.Hull).Parts);
        rig.Clients[0].Input.CancelEdit();
        Assert.True(yard.Until(() => yard.Editor(0).Phase == EditorPhase.Closed));

        // The drone moves on first: a new ship is set down ahead of it, where the block now floats.
        rig.Fly(new PlayerControls { Strafe = 1 }, 240);
        rig.Fly(default, 240);
        answer = yard.AskNewShip(0, "Twig");
        Assert.True(answer.Status == NewShipStatus.Created, $"refused: {answer.Reason}");
        Assert.NotNull(yard.DesignOf(answer.Hull).Parts);
        var brick = DesignBytes.Encode(yard.DesignOf(yard.Rig.Hulls.HandleAt(FindByName(yard, "Brick")).Packed));
        brick[5] = (byte)'T';
        refused = yard.Raw(0, brick);
        Assert.Equal((EditorPhase.Open, EditorReason.WrongKind), (refused.Phase, refused.Reason));
        Assert.NotNull(yard.DesignOf(answer.Hull).Parts);
        for (var i = 0; i < rig.Hulls.Slots; i++)
            if (rig.Hulls.IsAliveAt(i))
                output.WriteLine($"hull {i}: {rig.Field.Designs[rig.Hulls.Info(i).Design].Name}, {(rig.Field.Designs[rig.Hulls.Info(i).Design].Parts is null ? "blocks" : "parts")}");
    }

    private static int FindByName(PartYard yard, string name)
    {
        for (var i = 0; i < yard.Rig.Hulls.Slots; i++)
            if (yard.Rig.Hulls.IsAliveAt(i) && yard.Rig.Field.Designs[yard.Rig.Hulls.Info(i).Design].Name == name) return i;
        throw new InvalidOperationException(name);
    }

    [Fact]
    public void AFullCatalogueRefusesANewShipAndANewDesignWithItsReasonAndKeepsWhatItHas()
    {
        // Room in the catalogue for the lone part's design and no more.
        var shipped = PartShipRig.Shipped;
        var skiff = 4 + 1 + 5 + 1 + 12 + 4 + PartBytes.Length(shipped.PartShip!.Tree.Parts.Length);
        var room = shipped.Designs.Sum(design => DesignBytes.Encode(design).Length) + skiff + 100;
        using var yard = new PartYard(edit: files => files.Replace("net/blocks.json", "\"catalogueBytes\": 196608", $"\"catalogueBytes\": {room}"));
        var rig = yard.Rig;
        yard.ToDrone(0);
        var created = yard.NewShip(0, "Kestrel");
        var lone = yard.DesignOf(created);
        var designs = yard.Designs;

        // The ship as built does not fit: refused at the announcement, the edit stays open, the lone part stands.
        var view = yard.Commit(0, PartYard.Bytes(yard.Skiff, lone));
        Assert.Equal((EditorPhase.Open, EditorReason.CatalogueFull), (view.Phase, view.Reason));
        Assert.Equal(designs, yard.Designs);
        Assert.True(rig.Hulls.IsAlive(PartYard.Handle(created)));

        // Nor does another new ship, of parts or of blocks: the player is told why.
        rig.Clients[0].Input.CancelEdit();
        Assert.True(yard.Until(() => yard.Editor(0).Phase == EditorPhase.Closed));
        foreach (var parts in new[] { true, false })
        {
            var answer = yard.AskNewShip(0, "Another", parts);
            Assert.Equal((NewShipStatus.Refused, EditorReason.CatalogueFull), (answer.Status, answer.Reason));
        }

        Assert.Equal(designs, yard.Designs);
        rig.Step(120);
    }

    [Fact]
    public void RefusedAnnouncementsAndAnOpenEditOfAPartShipTakeNoMemoryOnTheTick()
    {
        using var yard = new PartYard();
        var rig = yard.Rig;
        Assert.Equal(EditorPhase.Open, yard.Open(0).Phase);
        var token = yard.Editor(0).Token;
        var request = new byte[EditorRequestMessage.MaxWireSize];
        var writer = new NetWriter(request);
        new EditorRequestMessage { Kind = EditorRequestKind.Commit, Token = token, Total = int.MaxValue }.Write(ref writer, new byte[32]);
        var length = writer.Written.Length;
        rig.Clients[0].Input.Submit(new PlayerControls { Forward = 1, Roll = 1 });
        for (var n = 0; n < 120; n++)
        {
            rig.Raw(0, NetChannel.Reliable, request.AsSpan(0, length));
            rig.Step();
        }

        // An announcement too large to be a ship is answered and forgotten: the server's tick takes nothing for it,
        // and nothing for the edit that stays open on a ship in flight.
        var probe = new AllocationProbe();
        for (var n = 0; n < 300; n++)
        {
            while (probe.Measuring())
            {
                rig.Raw(0, NetChannel.Reliable, request.AsSpan(0, length));
                rig.Step();
            }
        }

        Assert.Equal(0, probe.Bytes);
        Assert.Equal((EditorPhase.Open, EditorReason.TooLarge), (yard.Editor(0).Phase, yard.Editor(0).Reason));
    }
}
