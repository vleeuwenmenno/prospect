using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// The one validator of a ship of parts (<see cref="DesignBytes.Decode"/> with parts, which ends in
/// <see cref="PartAdmission.Check"/>): what a player's upload, a downloaded catalogue and a saved world all pass.
/// Every design here is written as bytes by the test's own encoder, which checks nothing, as a hostile client's would.
/// </summary>
public sealed class PartAdmissionTests(ITestOutputHelper output)
{
    private static readonly GameContent Content = GameContent.Load();
    private static PartCatalog Catalog => Content.Parts;

    private static PartInstance Part(string type, string size, int parent = -1, string? on = null, string? with = null, int steps = 0, int u = 0, int v = 0, PartAngles angles = default) =>
        new(type, size, steps, parent, parent < 0 ? default : new PartAttachment(on, with, angles, u, v));

    /// <summary>A small ship every case starts from: cockpit, fuselage, a thruster on a pad, a tank, an engine.</summary>
    private static PartInstance[] Small() =>
    [
        Part("cockpit", "S"),
        Part("fuselage", "S", 0, "tail", "nose", steps: 2),
        Part("tank", "S", 1, "tail", "nose", steps: 2),
        Part("engine", "S", 2, "tail", "nose"),
        Part("thruster", "S", 1, "portFore", "base"),
    ];

    [Fact]
    public void AShipWrittenByTheTestsOwnEncoderIsAdmittedSoARefusalIsTheDesignsFault()
    {
        var design = Decode(HostileParts.Design(Catalog, Small()));
        Assert.Equal(5, design.Parts!.Parts.Length);
        Assert.Equal(1, design.Tanks.Length);
        Assert.Equal(6, design.PartNozzles.Length);
        Assert.Equal(PartRefusal.None, PartAdmission.Check(design.Parts, out _));
    }

    [Fact]
    public void ATreeThatIsNoTreeIsRefused()
    {
        var cases = new (string Name, Func<PartInstance[], PartInstance[]> Make, string Says)[]
        {
            ("no command part", parts => [Part("fuselage", "S", steps: 2)], "Root must be"),
            ("a root that is attached", parts => { parts[0] = parts[0] with { Join = new("tail") }; return parts; }, ""),
            ("an orphan", parts => { parts[2] = parts[2] with { Parent = -1 }; return parts; }, "parent"),
            ("a part that is its own parent", parts => { parts[2] = parts[2] with { Parent = 2 }; return parts; }, "parent"),
            ("a cycle", parts => { parts[2] = parts[2] with { Parent = 3 }; return parts; }, "parent"),
            ("a part not in preorder", parts => { parts[4] = parts[4] with { Parent = 2 }; return parts; }, ""),
            ("a node used twice", parts => [parts[0], parts[1], parts[2], Part("tank", "S", 1, "tail", "nose", steps: 2)], "occupied"),
            ("a part on a node that does not take it", parts => { parts[2] = parts[2] with { Join = new("portAft", "nose") }; return parts; }, ""),
            ("a part joined by no node of its own", parts => { parts[2] = parts[2] with { Join = new("tail", null) }; return parts; }, ""),
            ("the wrong class", parts => [parts[0], Part("fuselage", "M", 0, "tail", "nose", steps: 2)], ""),
            ("a bay holding a part that is no module", parts => [parts[0], Part("serviceBay", "S", 0, "tail", "nose"), Part("tank", "S", 1, "S1", steps: 2)], ""),
            ("a bay holding a module too large", parts => [parts[0], Part("serviceBay", "S", 0, "tail", "nose"), Part("reactor", "M", 1, "S1")], ""),
            ("a bay slot used twice", parts => [parts[0], Part("serviceBay", "S", 0, "tail", "nose"), Part("gyro", "S", 1, "S1"), Part("battery", "S", 1, "S1")], ""),
            ("a bay laid out for two sizes at once", parts => [parts[0], Part("adapter", "S", 0, "tail", "nose"), Part("serviceBay", "M", 1, "tail", "nose"), Part("reactor", "M", 2, "M1"), Part("gyro", "S", 2, "S1")], ""),
            ("a length below the least", parts => { parts[1] = parts[1] with { Steps = 1 }; return parts; }, "length"),
            ("a length above the most", parts => { parts[1] = parts[1] with { Steps = 13 }; return parts; }, "length"),
            ("a length on a part that has none", parts => { parts[3] = parts[3] with { Steps = 3 }; return parts; }, "length"),
            ("a turn out of range", parts => { parts[2] = parts[2] with { Join = parts[2].Join with { Angles = new(0, 0, 360) } }; return parts; }, ""),
            ("a turn of 65,535", parts => { parts[4] = parts[4] with { Join = parts[4].Join with { Angles = new(65535, 0, 0) } }; return parts; }, ""),
            ("a place off the pad", parts => { parts[4] = parts[4] with { Join = parts[4].Join with { U = 100_000 } }; return parts; }, ""),
            ("a place on a node that is no pad", parts => { parts[2] = parts[2] with { Join = parts[2].Join with { U = 5 } }; return parts; }, ""),
            ("two parts inside each other", parts => [.. parts, Part("thruster", "S", 1, "portFore", "base", u: 1)], "lies inside"),
        };
        foreach (var (name, make, says) in cases)
        {
            var error = Refused(HostileParts.Design(Catalog, make(Small())));
            output.WriteLine($"{name}: {error}");
            Assert.Contains(says, error);
        }
    }

    [Fact]
    public void RecordsThatNameWhatTheCatalogueHasNotAreRefused()
    {
        // The records name parts and nodes by number; a number past the end is nothing a tree could be made of.
        var cases = new (string Name, Action<byte[]> Spoil)[]
        {
            ("an unknown part", records => Word(records, 1, 0, (ushort)Catalog.Parts.Length)),
            ("part 65,534", records => Word(records, 1, 0, 65534)),
            ("an unknown node on the parent", records => Word(records, 1, 4, 99)),
            ("an unknown node of its own", records => Word(records, 1, 6, 99)),
            ("a parent that is not there", records => Word(records, 2, 2, 400)),
            ("a root with a parent", records => Word(records, 0, 2, 0)),
            ("no part at all", records => BinaryPrimitives.WriteUInt16LittleEndian(records.AsSpan(2), 0)),
            ("another record version", records => BinaryPrimitives.WriteUInt16LittleEndian(records, 2)),
            ("the record version before options", records => BinaryPrimitives.WriteUInt16LittleEndian(records, 1)),
            ("a choice for a part with no option", records => BinaryPrimitives.WriteUInt32LittleEndian(records.AsSpan(8 + 28 * 1 + 24), 1)),
            ("a box count that is not the tree's", records => BinaryPrimitives.WriteInt32LittleEndian(records.AsSpan(4), 5)),
            ("a box count below nothing", records => BinaryPrimitives.WriteInt32LittleEndian(records.AsSpan(4), -1)),
        };
        foreach (var (name, spoil) in cases)
        {
            var records = HostileParts.Records(Catalog, Small());
            spoil(records);
            output.WriteLine($"{name}: {Refused(HostileParts.Wrap("Hostile", records))}");
        }

        static void Word(byte[] records, int part, int at, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(records.AsSpan(8 + 28 * part + at), value);
    }

    [Fact]
    public void BytesThatAreNotExactlyOneDesignAreRefused()
    {
        var good = HostileParts.Design(Catalog, Small());
        Decode(good);
        var records = HostileParts.Records(Catalog, Small());
        // The thruster on its pad before the tank on the tail: the same ship, its siblings in another order.
        var small = Small();
        PartInstance[] swapped = [small[0], small[1], small[4], small[2], small[3] with { Parent = 3 }];
        var cases = new (string Name, byte[] Bytes)[]
        {
            ("nothing", []),
            ("three bytes", good[..3]),
            ("a block design's encoding", Spoil(good, 0, 7)),
            ("the next part encoding", Spoil(good, 0, 0xFE)),
            ("no name", HostileParts.Wrap("", records)),
            ("an unknown class", Spoil(good, 4 + 1 + 7, 9)),
            ("a colour that is no number", Spoil(good, 4 + 1 + 7 + 1 + 3, 0x7F, 2, 0xC0)),
            ("cut short", good[..^1]),
            ("a byte too many", [.. good, 0]),
            ("a record length that lies", Spoil(good, 4 + 1 + 7 + 1 + 12, (byte)(records.Length + 1))),
            ("siblings out of the canonical order", HostileParts.Design(Catalog, swapped)),
        };
        foreach (var (name, bytes) in cases)
            output.WriteLine($"{name}: {Refused(bytes)}");

        // The hash is the announcement's: bytes that are a design but not the one announced are refused too.
        Assert.Throws<InvalidDataException>(() => DesignBytes.Decode(good, new byte[32], Content, parts: true));

        // And none of it is read as a ship of parts unless the caller says the bytes may be one.
        Assert.Throws<InvalidDataException>(() => DesignBytes.Decode(good, SHA256.HashData(good), Content));

        static byte[] Spoil(byte[] bytes, int at, byte value, int more = 0, byte with = 0)
        {
            var copy = bytes.ToArray();
            copy[at] = value;
            if (more > 0) copy[at - more + 1] = with;
            return copy;
        }
    }

    [Fact]
    public void ASurfacePartTiltedOntoItsOwnPadPlaneIsRefusedWhateverTheTwistOfItsParent()
    {
        // A thruster tilted a quarter turn on its pad has its box's middle on the pad's plane, half of it buried in
        // the fuselage. The exception for a tilted foot holds only while the middle is outside the plane by more than
        // the overlap margin, worked out in doubles from the exact poses, so rounding never lets one through.
        var tilts = new PartAngles[] { new(90, 0, 0), new(270, 0, 0), new(0, 90, 0), new(0, 270, 0) };
        var admitted = new List<string>();
        for (var twist = 0; twist < 360; twist++)
            foreach (var tilt in tilts)
            {
                PartInstance[] parts =
                [
                    Part("cockpit", "S"),
                    Part("fuselage", "S", 0, "tail", "nose", steps: 4, angles: new(0, 0, twist)),
                    Part("thruster", "S", 1, "portFore", "base", angles: tilt),
                ];
                if (!PartRules.TryCreate(Catalog, parts, preorder: false, out var tree, out _, out _)) continue;
                if (PartAdmission.Check(tree!, out _) != PartRefusal.Overlap) admitted.Add($"twist {twist}, tilt {tilt}");
            }

        Assert.True(admitted.Count == 0, $"{admitted.Count} admitted, first {string.Join("; ", admitted.Take(5))}");

        // The reviewer's case, as bytes through the decoder.
        PartInstance[] buried =
        [
            Part("cockpit", "S"),
            Part("fuselage", "S", 0, "tail", "nose", steps: 4, angles: new(0, 0, 15)),
            Part("thruster", "S", 1, "portFore", "base", angles: new(90, 0, 0)),
        ];
        Assert.Contains("lies inside", Refused(HostileParts.Design(Catalog, buried)));

        // A slighter tilt keeps the middle well outside: the foot may bite into its pad, as before.
        PartInstance[] tilted =
        [
            Part("cockpit", "S"),
            Part("fuselage", "S", 0, "tail", "nose", steps: 4, angles: new(0, 0, 15)),
            Part("thruster", "S", 1, "portFore", "base", angles: new(30, 0, 0)),
        ];
        Assert.Equal(3, Decode(HostileParts.Design(Catalog, tilted)).BlockCount);
    }

    [Fact]
    public void ADesignPastALimitIsRefusedAtThatLimit()
    {
        // Nozzles: a thruster has five, so twenty-six thrusters on the pads of seven fuselages are 130.
        var nozzles = new List<PartInstance> { Part("cockpit", "S") };
        for (var body = 0; body < 7; body++)
        {
            nozzles.Add(Part("fuselage", "S", body == 0 ? 0 : 1 + (body - 1) * 5, "tail", "nose", steps: 2));
            var at = nozzles.Count - 1;
            foreach (var pad in new[] { "portAft", "portFore", "starboardAft", "starboardFore" })
                nozzles.Add(Part("thruster", "S", at, pad, "base"));
        }

        // The tail of each fuselage comes after its pads in the canonical order; the test's encoder writes what
        // it is given, so the list is put in that order first.
        var ordered = HostileParts.Canonical(Catalog, [.. nozzles]);
        Assert.Equal(36, ordered.Length);
        Assert.Contains("nozzles", Refused(HostileParts.Design(Catalog, ordered)));
        Assert.Equal(PartAdmission.MaxNozzles, 128);

        // One thruster fewer than the limit's worth is a ship: the limit is the reason, not the shape.
        var within = nozzles.ToArray()[..^3];
        Assert.Equal(125, Decode(HostileParts.Design(Catalog, HostileParts.Canonical(Catalog, within))).PartNozzles.Length);

        // Parts: the count is in the header, and a count past the catalogue's limit is refused before a record is read.
        var many = new byte[8 + 28 * 129];
        BinaryPrimitives.WriteUInt16LittleEndian(many, 3);
        BinaryPrimitives.WriteUInt16LittleEndian(many.AsSpan(2), 129);
        BinaryPrimitives.WriteInt32LittleEndian(many.AsSpan(4), 129);
        Assert.Contains("header", Refused(HostileParts.Wrap("Many", many)));

        // Bytes: more than the catalogue's records may be, and more than a design may be at all.
        Assert.Contains("header", Refused(HostileParts.Wrap("Long", new byte[Catalog.Limits.MaxBytes + 1])));
        Assert.Contains("transfer", Refused(new byte[Content.BlockTransfers.MaxBytes + 1]));

        // Depth and extent: a chain of trusses is too deep at the thirty-third part and too long before that at
        // full length.
        var deep = new List<PartInstance> { Part("cockpit", "S") };
        for (var i = 0; i < 40; i++) deep.Add(Part("truss", "S", i, "tail", "nose", steps: 1));
        Assert.Contains("deep", Refused(HostileParts.Design(Catalog, [.. deep])));
        var far = new List<PartInstance> { Part("cockpit", "S") };
        for (var i = 0; i < 8; i++) far.Add(Part("truss", "S", i, "tail", "nose", steps: 16));
        Assert.Contains("extent", Refused(HostileParts.Design(Catalog, [.. far])));
    }

    [Fact]
    public void TheLimitsNoShippedCatalogueReachesAreHeldUnderALargerOne()
    {
        // The shipped catalogue allows 128 parts, which is below what a hull's record, its tanks and the box limit
        // carry. A catalogue that allows more must still be held to them: here one does.
        using var files = new ContentCopy();
        files.Replace("parts/industrial.json", "\"maxParts\": 128", "\"maxParts\": 2000")
            .Replace("parts/industrial.json", "\"maxDepth\": 32", "\"maxDepth\": 2000")
            .Replace("parts/industrial.json", "\"maxBoxes\": 256", "\"maxBoxes\": 4000")
            .Replace("parts/industrial.json", "\"maxBytes\": 4096", "\"maxBytes\": 32000")
            .Replace("parts/industrial.json", "\"maxJsonBytes\": 65536", "\"maxJsonBytes\": 4000000")
            .Replace("parts/industrial.json", "\"maxExtentMm\": 100000", "\"maxExtentMm\": 100000000");
        var large = files.Load();

        PartInstance[] Chain(string type, int count, int steps)
        {
            var parts = new List<PartInstance> { Part("cockpit", "S") };
            for (var i = 0; i < count; i++) parts.Add(Part(type, "S", i, "tail", "nose", steps: steps));
            return [.. parts];
        }

        string Says(PartInstance[] parts)
        {
            var bytes = HostileParts.Design(large.Parts, parts);
            return Assert.Throws<InvalidDataException>(() => DesignBytes.Decode(bytes, SHA256.HashData(bytes), large, parts: true)).Message;
        }

        HullDesign Admitted(PartInstance[] parts)
        {
            var bytes = HostileParts.Design(large.Parts, parts);
            return DesignBytes.Decode(bytes, SHA256.HashData(bytes), large, parts: true);
        }

        // The rule itself answers each limit by name: what the decoder says after it may come from a later check.
        PartRefusal Refusal(PartInstance[] parts, out string problem)
        {
            Assert.True(PartRules.TryCreate(large.Parts, parts, preorder: false, out var tree, out _, out var error), error);
            return PartAdmission.Check(tree!, out problem);
        }

        Assert.Equal(PartRefusal.None, Refusal(Chain("tank", 127, 2), out _));
        Assert.Equal(PartRefusal.TooManyTanks, Refusal(Chain("tank", 128, 2), out var problem));
        Assert.Contains("127 tanks", problem);
        Assert.Equal(PartRefusal.None, Refusal(Chain("truss", 909, 1), out _));
        Assert.Equal(PartRefusal.TooManyParts, Refusal(Chain("truss", 910, 1), out problem));
        Assert.Contains("910 parts", problem);

        Assert.Equal(TankFuel.MaxPartTanks, PartAdmission.MaxTanks);
        Assert.Equal(127, Admitted(Chain("tank", 127, 2)).Tanks.Length);
        Assert.Contains("tanks", Says(Chain("tank", 128, 2)));

        Assert.Equal(GeometryAdmission.MaxBlocks, PartAdmission.MaxParts);
        Assert.Equal(Prospect.Game.Protocol.HullRecord.MaxHealth, PartAdmission.MaxParts);
        Assert.Equal(910, Admitted(Chain("truss", 909, 1)).BlockCount);
        Assert.Contains("parts", Says(Chain("truss", 910, 1)));

        // Boxes: a catalogue that allows fewer refuses at the part that would pass it.
        using var few = new ContentCopy();
        few.Replace("parts/industrial.json", "\"maxBoxes\": 256", "\"maxBoxes\": 30");
        var tight = few.Load();
        // With the count the tree has, the header is refused before a record is read; with a count that lies, the
        // tree is, at the part that passes the limit.
        var chain = Chain("truss", 29, 1);
        foreach (var (count, says) in new[] { ((int?)null, "header"), (30, "boxes") })
        {
            var boxes = HostileParts.Wrap("Boxes", HostileParts.Records(tight.Parts, chain, count));
            Assert.Contains(says, Assert.Throws<InvalidDataException>(() => DesignBytes.Decode(boxes, SHA256.HashData(boxes), tight, parts: true)).Message);
        }
    }

    [Fact]
    public void ALoneCommandPartIsAShipThatDoesNothingAndBreaksNothing()
    {
        // A design need not fly. One part, no thrust, no wheel, no reactor: every figure a number, and a step
        // under full input leaves it where it is.
        var design = Decode(HostileParts.Design(Catalog, [Part("cockpit", "S")]));
        Assert.Equal(1, design.BlockCount);
        Assert.Equal(0, design.Tanks.Length);
        Assert.Equal(0, design.PartNozzles.Length);
        Assert.True(float.IsFinite(design.Flight.Mass) && design.Flight.Mass > 0);
        Assert.Equal(0f, design.Flight.PowerGenerated);
        Assert.Equal(default, design.Flight.TurnAcceleration);

        using var hulls = new HullStore(2);
        var field = new HullField(hulls, [design]);
        hulls.Create(1, 0, design, new Double3(10, 20, 30));
        ref var state = ref hulls.State(0);
        var heading = state.Orientation;
        var inputs = new[]
        {
            new FlightInput { Forward = 127, Strafe = -127, Vertical = 127, Pitch = 127, Yaw = 127, Roll = -127, Boost = true, Dampeners = true },
            new FlightInput { Forward = -127, Roll = 127, ComputerOff = true },
            new FlightInput { Dampeners = true },
        };
        for (var tick = 0; tick < 600; tick++)
        {
            field.BeginRound();
            field.Step(0, inputs[tick / 200]);
        }

        Assert.Equal(new Double3(10, 20, 30), state.Position);
        Assert.Equal(default, state.Velocity);
        Assert.Equal(default, state.AngularVelocity);
        Assert.Equal(heading, state.Orientation);
        Assert.True(float.IsFinite(state.Energy) && float.IsFinite(state.Heat));
    }

    [Fact]
    public void TheMostExpensiveDesignAtEveryLimitAtOnceIsDecodedInBoundedTime()
    {
        // Everything a hostile design can make the validator do is bounded by the catalogue's limits: 128 parts,
        // 256 boxes, 4,096 bytes of records. The costliest design is one that is admitted, since a refusal ends the
        // work early. Here: as many parts as a tree may have, every pad of every body filled, as many nozzles as
        // the limit lets through, parts as close as parts may be so every box has neighbours to be tested against.
        var (best, worst, design) = Time(Content, Dense(Catalog, 30));
        Assert.Equal(Catalog.Limits.MaxParts, design.BlockCount);
        Assert.True(design.PartNozzles.Length > PartAdmission.MaxNozzles - 5, $"{design.PartNozzles.Length} nozzles");
        output.WriteLine($"shipped limits: {design.BlockCount} parts, {design.Collision.Boxes.Length} boxes, {design.PartNozzles.Length} nozzles, {DesignBytes.Encode(design).Length} bytes: decode and admit {best:0.00} ms at best, {worst:0.00} ms at worst of twenty");
        Assert.True(best < 50, $"decoding the costliest design took {best:0.0} ms at best");

        // No shipped part has more than two boxes, so 128 parts do not reach 256 boxes. What that many boxes cost
        // is measured under a catalogue that allows the parts for them: the box limit is the bound on the overlap
        // test, each box asking the tree of boxes once.
        using var files = new ContentCopy();
        files.Replace("parts/industrial.json", "\"maxParts\": 128", "\"maxParts\": 300")
            .Replace("parts/industrial.json", "\"maxDepth\": 32", "\"maxDepth\": 64")
            .Replace("parts/industrial.json", "\"maxBytes\": 4096", "\"maxBytes\": 8192")
            .Replace("parts/industrial.json", "\"maxJsonBytes\": 65536", "\"maxJsonBytes\": 400000")
            .Replace("parts/industrial.json", "\"maxExtentMm\": 100000", "\"maxExtentMm\": 400000");
        var large = files.Load();
        var (most, slowest, full) = Time(large, Dense(large.Parts, 60));
        Assert.True(full.Collision.Boxes.Length >= 250 && full.Collision.Boxes.Length <= large.Parts.Limits.MaxBoxes, $"{full.Collision.Boxes.Length} boxes");
        output.WriteLine($"at the box limit: {full.BlockCount} parts, {full.Collision.Boxes.Length} boxes: decode and admit {most:0.00} ms at best, {slowest:0.00} ms at worst of twenty");
        Assert.True(most < 100, $"decoding a design at the box limit took {most:0.0} ms at best");
    }

    [Fact]
    public void ADesignOfTiltedPlatesWhoseBoundsAllOverlapIsAdmittedInBoundedTime()
    {
        // The costliest case for the overlap test is not the most parts but the most pairs of boxes whose bounds
        // meet while the boxes do not: every such pair reaches the exact test. Here a catalogue allows a plate of
        // four thin boxes, the most a part may have, and 64 of them hang in a stack off one pad, each tilted 45
        // degrees to the hull's axes, so the bounds of each box take in its neighbours' while the plates stand apart.
        using var files = new ContentCopy();
        var catalog = System.Text.Json.Nodes.JsonNode.Parse(files.Read("parts/industrial.json"))!.AsObject();
        var limits = catalog["limits"]!.AsObject();
        limits["maxBoxes"] = 260;
        limits["maxDepth"] = 80;
        limits["maxJsonBytes"] = 400000;
        var boxes = new System.Text.Json.Nodes.JsonArray();
        foreach (var (x, y) in new[] { (-1600, 0), (0, 0), (-1600, 1600), (0, 1600) })
            boxes.Add(System.Text.Json.Nodes.JsonNode.Parse($$"""{"min": {"x": {{x}}, "y": {{y}}, "z": 0}, "max": {"x": {{x + 1600}}, "y": {{y + 1600}}, "z": 10}, "massShare": 2500}"""));
        var plate = System.Text.Json.Nodes.JsonNode.Parse("""
            {"id": "plate", "role": "truss", "variant": "industrial", "size": "S",
             "nodes": [{"id": "nose", "kind": "stack", "size": "S", "at": {}, "angles": {"y": 180}, "onSurface": true},
                       {"id": "tail", "kind": "stack", "size": "S", "at": {"y": 12, "z": 12}}],
             "figures": {"mass": {"fixed": 0.1}}, "materials": {"iron": 10000}}
            """u8)!.AsObject();
        plate["boxes"] = boxes;
        catalog["parts"]!.AsArray().Add(plate);
        files.Write("parts/industrial.json", catalog.ToJsonString());
        var content = files.Load();

        var parts = new List<PartInstance> { Part("cockpit", "S"), Part("fuselage", "S", 0, "tail", "nose", steps: 3) };
        // Tilted away from the body, so the first plate clears it; each next one stands 12 mm further off and
        // 12 mm higher, which keeps the plates apart and their bounds within each other's.
        parts.Add(Part("plate", "S", 1, "portFore", "nose", angles: new(X: 315)));
        while (parts.Count < 66) parts.Add(Part("plate", "S", parts.Count - 1, "tail", "nose"));
        Assert.True(PartRules.TryCreate(content.Parts, [.. parts], preorder: false, out var tree, out _, out var error), error);
        Assert.True(PartAdmission.Check(tree!, out var problem) == PartRefusal.None, problem);

        // Pairs of boxes of different parts whose bounds meet: each one is an exact test.
        var solids = PartSolid.Expand(tree!);
        var pairs = 0;
        for (var i = 0; i < solids.Length; i++)
            for (var j = i + 1; j < solids.Length; j++)
            {
                if (solids[i].Owner == solids[j].Owner) continue;
                var (a, b) = (solids[i].Bounds(), solids[j].Bounds());
                var d = solids[i].Center - solids[j].Center;
                if (Math.Abs(d.X) <= a.X + b.X && Math.Abs(d.Y) <= a.Y + b.Y && Math.Abs(d.Z) <= a.Z + b.Z) pairs++;
            }

        var (best, worst, design) = Time(content, [.. parts]);
        Assert.Equal(256, design.Collision.Boxes.Count(box => box.Owner >= 2));
        output.WriteLine($"tilted plates: {design.BlockCount} parts, {design.Collision.Boxes.Length} boxes, {pairs} pairs whose bounds meet: decode and admit {best:0.00} ms at best, {worst:0.00} ms at worst of twenty");
        Assert.True(pairs > 20000, $"{pairs} pairs");
        Assert.True(best < 100, $"decoding the tilted plates took {best:0.0} ms at best");
    }

    // A long body with every pad filled: thrusters while the nozzle limit lets them through, then modules.
    internal static PartInstance[] Dense(PartCatalog catalog, int bodies)
    {
        var parts = new List<PartInstance> { Part("cockpit", "S") };
        for (var i = 0; i < bodies; i++)
            parts.Add(Part("fuselage", "S", i, "tail", "nose", steps: 3));
        parts.Add(Part("engine", "S", bodies, "tail", "nose"));
        string[] fill = ["thruster", "battery", "gyro", "reactor"];
        var most = Math.Min(catalog.Limits.MaxParts, catalog.Limits.MaxBoxes - 3);
        for (var at = 0; at <= bodies && parts.Count < most; at++)
        {
            var definition = catalog.Parts[catalog.Index(parts[at].Type, parts[at].Size)];
            foreach (var node in definition.Nodes)
            {
                if (node.Kind != PartJoin.Surface || parts.Count >= most) continue;
                foreach (var type in fill)
                {
                    PartInstance[] tried = [.. parts, Part(type, "S", at, node.Id, "base")];
                    if (!PartRules.TryCreate(catalog, tried, preorder: false, out var tree, out _, out _) || PartAdmission.Check(tree!, out _) != PartRefusal.None) continue;
                    parts.Add(tried[^1]);
                    break;
                }
            }
        }

        return HostileParts.Canonical(catalog, [.. parts]);
    }

    private static (double Best, double Worst, HullDesign Design) Time(GameContent content, PartInstance[] parts)
    {
        var bytes = HostileParts.Design(content.Parts, parts);
        var hash = SHA256.HashData(bytes);
        var design = DesignBytes.Decode(bytes, hash, content, parts: true);

        // Warm, then the best and the worst of twenty.
        var watch = new Stopwatch();
        double best = double.MaxValue, worst = 0;
        for (var n = 0; n < 24; n++)
        {
            watch.Restart();
            DesignBytes.Decode(bytes, hash, content, parts: true);
            var took = watch.Elapsed.TotalMilliseconds;
            if (n < 4) continue;
            best = Math.Min(best, took);
            worst = Math.Max(worst, took);
        }

        return (best, worst, design);
    }

    private static HullDesign Decode(byte[] bytes) => DesignBytes.Decode(bytes, SHA256.HashData(bytes), Content, parts: true);

    private static string Refused(byte[] bytes) => Assert.Throws<InvalidDataException>(() => Decode(bytes)).Message;
}

/// <summary>
/// An encoder of part designs that checks nothing: it writes what it is given, as a client that means harm would.
/// A name the catalogue has not becomes a number past its end.
/// </summary>
internal static class HostileParts
{
    private const ushort None = ushort.MaxValue;

    /// <summary>
    /// The tree's records: a header and twenty-eight bytes a part. A part's last four bytes are its options' word:
    /// what its own choices come to, or the word given for it in <paramref name="words"/>, whatever it says.
    /// </summary>
    internal static byte[] Records(PartCatalog catalog, PartInstance[] parts, int? boxes = null, uint?[]? words = null)
    {
        var bytes = new byte[8 + 28 * parts.Length];
        var count = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            var type = catalog.Index(p.Type, p.Size);
            var record = bytes.AsSpan(8 + 28 * i, 28);
            var definition = type >= 0 ? catalog.Parts[type] : null;
            count += definition?.Boxes.Length ?? 1;
            var parent = (uint)p.Parent < (uint)parts.Length ? catalog.Index(parts[p.Parent].Type, parts[p.Parent].Size) : -1;
            var on = p.Join.On is null ? None : parent >= 0 && catalog.Parts[parent].TargetIndex(p.Join.On) is >= 0 and var found ? (ushort)found : (ushort)999;
            var with = p.Join.Using is null ? None : definition?.Index(p.Join.Using) is >= 0 and var own ? (ushort)own : (ushort)999;
            BinaryPrimitives.WriteUInt16LittleEndian(record, type < 0 ? (ushort)60000 : (ushort)type);
            BinaryPrimitives.WriteUInt16LittleEndian(record[2..], p.Parent < 0 ? None : (ushort)p.Parent);
            BinaryPrimitives.WriteUInt16LittleEndian(record[4..], on);
            BinaryPrimitives.WriteUInt16LittleEndian(record[6..], with);
            BinaryPrimitives.WriteUInt16LittleEndian(record[8..], (ushort)p.Steps);
            BinaryPrimitives.WriteUInt16LittleEndian(record[10..], (ushort)p.Join.Angles.X);
            BinaryPrimitives.WriteUInt16LittleEndian(record[12..], (ushort)p.Join.Angles.Y);
            BinaryPrimitives.WriteUInt16LittleEndian(record[14..], (ushort)p.Join.Angles.Z);
            BinaryPrimitives.WriteInt32LittleEndian(record[16..], p.Join.U);
            BinaryPrimitives.WriteInt32LittleEndian(record[20..], p.Join.V);
            uint word = 0;
            if (words is not null && words[i] is { } given) word = given;
            else definition?.TryChoose(p.Options, out word);
            BinaryPrimitives.WriteUInt32LittleEndian(record[24..], word);
        }

        BinaryPrimitives.WriteUInt16LittleEndian(bytes, 3);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), (ushort)parts.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), boxes ?? count);
        return bytes;
    }

    /// <summary>Records as a design's bytes: the encoding, a name, the ship class, a colour and the records' length.</summary>
    internal static byte[] Wrap(string name, byte[] records, byte kind = 0)
    {
        var text = Encoding.UTF8.GetBytes(name);
        var bytes = new byte[4 + 1 + text.Length + 1 + 12 + 4 + records.Length];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, -1);
        bytes[4] = (byte)text.Length;
        text.CopyTo(bytes, 5);
        var at = 5 + text.Length;
        bytes[at++] = kind;
        foreach (var figure in new[] { 0.3f, 0.4f, 0.5f })
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(at), figure);
            at += 4;
        }

        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(at), records.Length);
        records.CopyTo(bytes, at + 4);
        return bytes;
    }

    /// <summary>A design named "Hostile" of the parts as given.</summary>
    internal static byte[] Design(PartCatalog catalog, PartInstance[] parts, string name = "Hostile") => Wrap(name, Records(catalog, parts));

    /// <summary>
    /// The parts in the order the rules keep a tree in, for a list written parent by parent: preorder, siblings by
    /// node. The rules are asked without their limits mattering to the caller: a list they refuse is returned as it is.
    /// </summary>
    internal static PartInstance[] Canonical(PartCatalog catalog, PartInstance[] parts) =>
        PartRules.TryCreate(catalog, parts, preorder: false, out var tree, out _, out _) ? tree!.Parts.ToArray() : Preorder(parts);

    // Preorder without the rules, for a list the rules refuse: children in the order given.
    private static PartInstance[] Preorder(PartInstance[] parts)
    {
        var order = new List<int>();
        var stack = new Stack<int>();
        stack.Push(0);
        while (stack.TryPop(out var at))
        {
            order.Add(at);
            for (var i = parts.Length - 1; i > at; i--)
                if (parts[i].Parent == at) stack.Push(i);
        }

        var place = new int[parts.Length];
        for (var i = 0; i < order.Count; i++) place[order[i]] = i;
        return [.. order.Select(i => parts[i] with { Parent = parts[i].Parent < 0 ? -1 : place[parts[i].Parent] })];
    }
}
