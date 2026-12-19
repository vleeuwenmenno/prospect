using System.Numerics;
using Prospect.Game.Client;
using Prospect.Game.Persistence;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// What a second reading of stage eight asked of mining on a ship of parts beyond <see cref="PartMiningTests"/>: a
/// hopper rolled onto its side, a laser moved to another group in flight, the Miner's ore through a save, to the bit,
/// with every save that does not fit its bins refused, and the rules a mutation run found no test for (the hopper's
/// face from the catalogue, a lost bin's weight, an edit that renumbers the bins, the bite against a laser's cut).
/// Last, the Miner held as the mining captures hold it, mining on through many chunks: no snapshot corrects it.
/// </summary>
public sealed class PartMiningReviewTests(ITestOutputHelper output)
{
    private static GameContent Content => PartMiningTests.Content;

    /// <summary>
    /// The Miner with its hopper rolled a quarter turn, so its intake faces port, and its port aft thruster swapped for
    /// a tractor beam there: the beam on the cockpit's roof is left where it was.
    /// </summary>
    private static GameContent SideHopper(ContentCopy files)
    {
        const string Thruster = "{ \"type\": \"thruster\", \"size\": \"S\", \"parent\": 1, \"join\": { \"on\": \"portAft\", \"using\": \"base\" } }";
        const string Hopper = "{ \"type\": \"oreHopper\", \"size\": \"S\", \"parent\": 1, \"join\": { \"on\": \"tail\", \"using\": \"nose\" } }";
        var ship = files.Read("parts/miner.json");
        Assert.Contains(Thruster, ship);
        Assert.Contains(Hopper, ship);
        ship = ship.Replace(Thruster, Thruster.Replace("thruster", "tractorBeam"))
            .Replace(Hopper, Hopper.Replace("\"using\": \"nose\" }", "\"using\": \"nose\", \"angles\": { \"z\": 270 } }"));
        files.Write("parts/sidehopper.json", ship);
        files.Replace("ships/fleet.json", "\"file\": \"skiff\"", "\"file\": \"sidehopper\"");
        return files.Load();
    }

    [Fact]
    public void AHopperRolledOntoItsSideTakesChunksInThroughItsSideFromTheBeamThatSeesThatSideOnly()
    {
        using var files = new ContentCopy();
        var content = SideHopper(files);
        using var rig = new PartShipRig(1, PartShipRig.OpenSpace, content);
        var design = rig.Design;
        var hopper = design.Hoppers[0];
        PartMiningTests_Intake(design, hopper, out var middle, out var normal);
        output.WriteLine($"the intake faces {normal} at {middle}; beams at {string.Join(", ", design.Tractors.Select(m => design.MountOffsets[m]))}");
        Assert.True(MathF.Abs(normal.X) > 0.99f, "the intake should face a side");

        // The beam on the flank the intake opens to sees it; the one on the roof is on the wrong side of its plane.
        var side = Array.Find(design.Tractors, m => MathF.Sign(design.MountOffsets[m].X) == MathF.Sign(normal.X) && MathF.Abs(design.MountOffsets[m].X) > 0.5f);
        var roof = Array.Find(design.Tractors, m => m != side);
        Assert.True(TractorReach.PartIntake(design, default, side, hopper));
        Assert.False(TractorReach.PartIntake(design, default, roof, hopper));
        Assert.Equal(-1, TractorReach.ChooseHopper(design, default, roof));

        // The path stages outside the side face and glides in along its normal, never along the hull's up.
        const float Half = 0.28f, Margin = 0.15f;
        Assert.True(TractorPath.TryGuideIntake(design, default, side, hopper, Half, Margin, out var guide));
        Assert.True((guide.Staging - (middle + normal * (Half + Margin))).Length() < 1e-4f, $"{guide.Staging}");
        Assert.True((guide.Slot - (middle - normal * Half)).Length() < 1e-4f, $"{guide.Slot}");
        Assert.False(TractorPath.TryGuideIntake(design, default, roof, hopper, Half, Margin, out _));

        // A real chunk off the port side is led in through it, and its ore is in a bin.
        rig.Step(60);
        var chunks = PartMiningTests.Chunks(rig.Server);
        var at = rig.State.Position + Vector3.Transform(middle + normal * 8 + new Vector3(0, 0, -1), rig.State.Orientation);
        Assert.True(chunks.Add(content, new OreChunk { Position = at, Orientation = Quaternion.Identity, Resource = 2, Grade = 0.8f, Mass = 400 }, out _));
        var sideways = false;
        for (var t = 0; t < 1800 && !chunks.Items.IsEmpty; t++)
        {
            rig.Step();
            if (chunks.Items.IsEmpty) break;
            ref readonly var chunk = ref chunks.Items[0];
            if (chunk.TractorHull == rig.Own) Assert.Equal(side, chunk.TractorMount);
            if (chunk.TractorStage != 1) continue;
            var local = Vector3.Transform(chunk.Position.RelativeTo(rig.State.Position), Quaternion.Conjugate(rig.State.Orientation));
            sideways |= MathF.Abs(Vector3.Dot(local - middle, normal)) < 1.5f && MathF.Abs(local.Y - middle.Y) < 0.5f;
        }

        Assert.True(chunks.Items.IsEmpty, "the chunk was never taken in");
        Assert.True(sideways, "the chunk did not glide in through the side");
        Assert.Equal(400.0, PartMiningTests.Held(rig), 6);
        Assert.Equal(2, PartMiningTests.Bins(rig)[0].Resource);
        rig.Step(30);
        Assert.Equal(PartMiningTests.Bins(rig), rig.View().Ore.ToArray());
        rig.AssertNeverCorrected("a chunk led in through a side intake");
    }

    // The intake's middle and outward normal in the hull's frame, from the rule the server uses.
    private static void PartMiningTests_Intake(HullDesign design, int hopper, out Vector3 middle, out Vector3 normal) =>
        PartMining.Intake(design, hopper, out middle, out normal, out _, out _);

    [Fact]
    public void ALaserMovedToAnotherGroupInFlightFiresOnlyWithThatGroupAndThePilotIsToldTheServersAnswer()
    {
        using var rig = new PartShipRig(1, content: Content);
        var design = rig.Design;
        PartMiningTests.AtRock(rig);
        Assert.Equal(1, rig.Snap().GroupOf(rig.Own, design, 0));
        Assert.Equal(1, rig.Snap().GroupOf(rig.Own, design, 1));

        rig.Clients[0].Input.SetActionGroup(rig.Own, 1, 3);
        rig.Step(30);
        Assert.Equal(1, rig.Snap().GroupOf(rig.Own, design, 0));
        Assert.Equal(3, rig.Snap().GroupOf(rig.Own, design, 1));

        PartMiningTests.Fire(rig, 1);
        rig.Step(30);
        Assert.Equal(0b01ul, rig.Info.Lasers.Firing);
        Assert.Equal(1, rig.Snap().LaserBeamCount);
        PartMiningTests.Fire(rig, 3);
        rig.Step(30);
        Assert.Equal(0b10ul, rig.Info.Lasers.Firing);
        PartMiningTests.Fire(rig, 1, 3);
        rig.Step(30);
        Assert.Equal(0b11ul, rig.Info.Lasers.Firing);

        // A part the ship has no laser for is not given a group.
        rig.Clients[0].Input.SetActionGroup(rig.Own, design.Lasers.Length, 2);
        rig.Step(30);
        Assert.Equal(0b11ul, rig.Info.Lasers.Firing);
        PartMiningTests.Fire(rig);
        rig.Step(30);
        rig.AssertNeverCorrected("groups changed in flight");
    }

    // ---------------------------------------------------------------- saved worlds

    private static SaveRig Open(MemoryWorld folder, Func<WorldSnapshot, WorldSnapshot>? edit = null) =>
        new(folder, Content, edit, config: new ServerConfig { FirstShip = FirstShipChoice.Example });

    /// <summary>What the bins of a hull hold, as bits.</summary>
    private static string Ore(SaveRig rig, int slot) => string.Join(",", rig.Hulls.BlockStates.Bins(rig.Hulls.Info(slot).BlockState).ToArray()
        .Select(bin => $"{BitConverter.DoubleToInt64Bits(bin.Kg):x}/{bin.Resource}/{BitConverter.SingleToInt32Bits(bin.Grade):x}"));

    /// <summary>Puts ore of two kinds in the Miner's first two bins, one of them to the brim, and lets the hull weigh it.</summary>
    private static void Load(SaveRig rig, int slot)
    {
        var states = rig.Hulls.BlockStates;
        var handle = rig.Hulls.Info(slot).BlockState;
        Assert.Equal(19200.0, states.AddOre(handle, 0, 19200, 0.8125f));
        Assert.Equal(6000.375, states.AddOre(handle, 3, 6000.375, 0.55f));
        rig.Field.Refit(slot);
    }

    [Fact]
    public void ALoadedMinerFliesOnBitForBitWithItsOreAsTheOneThatWasNeverSaved()
    {
        var folder = SaveRig.NewWorld(Content);
        using var first = Open(folder);
        first.Join();
        var slot = PartShipSaveTests.Flown(first);
        var design = first.Field.Designs[first.Hulls.Info(slot).Design];
        Assert.Equal(3, design.Bins.Length);
        Assert.Equal(2, design.Lasers.Length);
        first.Tick(20);
        Load(first, slot);
        PartShipSaveTests.Knock(first, slot);
        first.Tick(40);

        var flown = new Dictionary<long, (PartShipSaveTests.Print Print, string Ore)>();
        first.Autosave(wait: false);
        flown[first.WorldTick] = (PartShipSaveTests.Print.Of(first, slot), Ore(first, slot));
        first.WaitIdle();
        var saved = folder.Bytes!.ToArray();
        for (var n = 0; n < 600; n++)
        {
            first.Tick();
            flown[first.WorldTick] = (PartShipSaveTests.Print.Of(first, slot), Ore(first, slot));
        }

        var world = folder.Decode();
        Assert.Equal(3, world.Hulls[0].Bins);
        Assert.Equal(19200.0, world.OreBins[world.Hulls[0].BinStart].Kg);

        using var second = Open(new MemoryWorld { Bytes = saved, Generation = 1 });
        var at = second.WorldTick;
        Assert.True(flown.ContainsKey(at), $"the save is of tick {at}");
        Assert.Equal(flown[at].Ore, Ore(second, 0));
        Assert.True(flown[at].Print == PartShipSaveTests.Print.Of(second, 0), $"as loaded:\n{flown[at].Print}\n{PartShipSaveTests.Print.Of(second, 0)}");

        // The ore is part of what the hull weighs (the print holds the figures), so a load that lost it, or weighed it
        // anywhere else, parts the two at once.
        // A loaded world waits for its owner: the ticks it flies while they come in are compared as well.
        second.Join();
        var compared = 0;
        while (flown.ContainsKey(second.WorldTick + 1))
        {
            second.Tick();
            var (print, ore) = flown[second.WorldTick];
            Assert.Equal(ore, Ore(second, 0));
            Assert.True(print == PartShipSaveTests.Print.Of(second, 0), $"tick {second.WorldTick}:\n{print}\n{PartShipSaveTests.Print.Of(second, 0)}");
            compared++;
        }

        Assert.True(compared >= 500, $"{compared} ticks were compared");
        output.WriteLine($"{compared} ticks agree to the bit with {first.Hulls.BlockStates.OreKilograms(first.Hulls.Info(slot).BlockState):0.###} kg of ore aboard");
    }

    [Theory]
    [InlineData("over capacity")]
    [InlineData("an ore the galaxy lacks")]
    [InlineData("no number")]
    [InlineData("ore with no grade")]
    [InlineData("a lost bin")]
    [InlineData("a bin short")]
    public void ASavedMinerWhoseBinsHoldWhatTheyCannotIsRefusedWhole(string what)
    {
        var folder = SaveRig.NewWorld(Content);
        int lostBin;
        using (var rig = Open(folder))
        {
            rig.Join();
            var slot = PartShipSaveTests.Flown(rig);
            var design = rig.Field.Designs[rig.Hulls.Info(slot).Design];
            rig.Tick(20);
            Load(rig, slot);

            // The last bin shot away: the stern that hung on it leaves as a wreck, and the bin holds nothing.
            lostBin = 2;
            Assert.True(rig.Hulls.BlockStates.Hit(rig.Hulls.Info(slot).BlockState, design.Bins[lostBin].Block, float.MaxValue));
            rig.Tick(30);
            Assert.True(rig.Hulls.BlockStates.Bins(rig.Hulls.Info(slot).BlockState)[lostBin].IsEmpty);
            Assert.True(rig.Close().Clean);
        }

        using (Open(folder)) { }

        WorldSnapshot Spoil(WorldSnapshot world)
        {
            var index = Array.FindIndex(world.Hulls, hull => hull.Owner != 0);
            ref var hull = ref world.Hulls[index];
            Assert.Equal(3, hull.Bins);
            ref var first = ref world.OreBins[hull.BinStart];
            Assert.Equal(19200.0, first.Kg);
            switch (what)
            {
                case "over capacity": first.Kg = 19200.5; break;
                case "an ore the galaxy lacks": first.Resource = Content.Galaxy.Resources.Length; break;
                case "no number": first.Kg = double.NaN; break;
                case "ore with no grade": first.Grade = 0; break;
                case "a lost bin": world.OreBins[hull.BinStart + lostBin] = new OreBin { Kg = 10, Resource = 1, Grade = 0.9f }; break;
                case "a bin short": hull.Bins--; break;
                default: throw new InvalidOperationException(what);
            }

            return world;
        }

        var refusal = Assert.Throws<InvalidDataException>(() => Open(folder, edit: Spoil));
        output.WriteLine($"{what}: {refusal.Message}");
        Assert.Contains("ore", refusal.Message);
        Assert.False(folder.Leased);
        using (Open(folder)) { }
    }

    [Fact]
    public void AHoppersIntakeIsTheFaceItsCatalogueEntryNamesTurnedWithThePart()
    {
        // The shipped hoppers all open upward, so a design that ignored the catalogue's face would pass every other
        // test. A catalogue whose hopper opens forward gives an intake facing the way the part's front is turned.
        var content = PartMiningTests.Variant(parts =>
        {
            foreach (var size in new[] { "S", "M" })
                PartMiningTests.Entry(parts, "oreHopper", size)["hopper"]!["face"] = "front";
        });
        var turned = PartMiningTests.Miner(content);
        var hopper = turned.Hoppers[0];
        Assert.Equal(BlockFacing.Front, turned.HopperFace(hopper));
        Assert.Equal(BlockFacing.Up, PartMiningTests.Miner().HopperFace(PartMiningTests.Miner().Hoppers[0]));
        PartMiningTests_Intake(turned, hopper, out _, out var normal);
        var expected = Vector3.Transform(Facings.Vector(BlockFacing.Front), turned.CargoSolids[hopper].Orientation);
        Assert.True((normal - expected).Length() < 1e-5f, $"{normal} against {expected}");
    }

    [Fact]
    public void ABinThatIsLostWeighsNothingEvenWhenARecordStillNamesOreInIt()
    {
        // The store empties a bin it loses, but the weighing must not lean on that: a record handed to the sums with
        // ore in a bin the ship no longer has adds nothing.
        var design = PartMiningTests.Miner();
        var sums = design.PartSums!;
        var alive = design.FullSet.ToArray();
        OreBin[] ore = [new() { Kg = 9000, Resource = 0, Grade = 0.8f }, new() { Kg = 9000, Resource = 0, Grade = 0.8f }, OreBin.Empty];
        var whole = sums.Payload(alive, [], ore);
        Assert.Equal(18.0, whole.Mass, 9);
        BlockSet.Remove(alive, design.Bins[1].Block);
        Assert.Equal(9.0, sums.Payload(alive, [], ore).Mass, 9);
        BlockSet.Remove(alive, design.Bins[0].Block);
        Assert.Equal(0.0, sums.Payload(alive, [], ore).Mass);
    }

    [Fact]
    public void AnEditThatRenumbersTheBinsCarriesEachBinsOreByItsPathNeverByItsNumber()
    {
        // A forked ship: a bin on the truss's starboard end, then two more behind it. A bin added on the port end
        // comes first in the tree's order, so every bin that was there gets a new number. Matched by number, or by
        // the stand-in grid (laid out by number), each bin would take its neighbour's ore; by path each keeps its own
        // and the new bin is empty.
        using var yard = new PartYard(edit: files => files.Replace("ships/fleet.json", "\"file\": \"skiff\"", "\"file\": \"miner\""));
        var rig = yard.Rig;
        PartInstance cockpit = new("cockpit", "S"), adapter = new("adapter", "S", 0, 0, new("tail", "nose")), truss = new("truss", "M", 2, 1, new("tail", "nose"));
        PartInstance Bin(int parent) => new("oreBin", "S", 2, parent, new("tail", "nose"));
        PartInstance Side(int parent, string node) => new("oreBin", "S", 2, parent, new(node, "nose"));
        yard.Open(0);
        var forked = PartYard.Index(yard.Apply(0, yard.Tree(cockpit, adapter, truss, Side(2, "tailStarboard"), Bin(3), Bin(4)), yard.DesignOf(yard.Own(0))));
        OreBin[] held = [new() { Kg = 5000, Resource = 0, Grade = 0.8f }, new() { Kg = 7000, Resource = 1, Grade = 0.6f }, new() { Kg = 9000, Resource = 2, Grade = 0.9f }];
        Assert.True(rig.Hulls.BlockStates.TrySetOre(rig.Hulls.Info(forked).BlockState, held, yard.Content.Galaxy.Resources.Length));
        rig.Field.Refit(forked);

        yard.Step(80);
        yard.Open(0);
        var before = yard.DesignOf(yard.Own(0));
        var changed = PartYard.Index(yard.Apply(0, yard.Tree(cockpit, adapter, truss, Side(2, "tailPort"), Side(2, "tailStarboard"), Bin(4), Bin(5)), before));
        var after = yard.DesignOf(yard.Own(0));
        Assert.Equal(before.Bins.ToArray().Select(b => b.Block + 1).ToArray(), after.Bins.ToArray()[1..].Select(b => b.Block).ToArray());
        Assert.Equal([OreBin.Empty, .. held], PartMiningTests.Bins(rig, changed));
        Assert.True(yard.Until(() => rig.View().Ore.Length == 4));
        Assert.Equal([OreBin.Empty, .. held], rig.View().Ore.ToArray());
    }

    [Fact]
    public void ALaserPartWhoseCutIsNarrowerThanTheBiteIsRefusedThoughItsRadiusIsAScrapesRadius()
    {
        // With the shipped rules the smallest scrape is already as wide as the 0.5 m bite, so the bite's own rule is
        // only seen with a wider bite: at 1.5 m a 0.5 m radius, which a scrape may have, cuts too narrow a groove.
        static void Wider(ContentCopy files) => files.Replace("rules/mining.json", "\"biteMetres\": 0.5", "\"biteMetres\": 1.5");
        PartMiningTests.Variant(parts => PartMiningTests.Entry(parts, "miningLaser", "S")["laser"]!["cutRadius"] = 0.75, Wider);
        var failure = Record.Exception(() => PartMiningTests.Variant(parts => PartMiningTests.Entry(parts, "miningLaser", "S")["laser"]!["cutRadius"] = 0.5, Wider));
        Assert.IsType<InvalidDataException>(failure);
        Assert.Contains("bite", failure.Message);
    }

    /// <summary>
    /// The mining captures (<c>--fly-parts --open laser-command</c>, <c>--open ore</c>) show "PREDICT OFF BY" in red
    /// for their first ten seconds. That figure is the largest correction of late, falling 2 % a snapshot, and what it
    /// holds there is the fixture setting the hull down kilometres from where it spawned. This is the same scene with
    /// no such move in it: the hull turned nose to the rock from above its side, as the fixture turns it, mining on
    /// while chunk after chunk goes into its bins. With the shipped Miner the lasers overheat and shut down; with a
    /// weaker reactor the battery runs flat, the lasers wait for power and the beam leads chunks in on the trickle.
    /// At rest no snapshot corrects the hull. Then it is flown about with the lasers still held: the pilot is told a
    /// chunk has landed only with the snapshot of that tick, so the few ticks it had flown ahead were flown without
    /// its weight, and that snapshot, and no other, turns the hull by a few thousandths of a degree.
    /// </summary>
    [Theory]
    [InlineData(false, 1600, 450)]
    [InlineData(true, 2000, 200)]
    public void AMinerHeldOverARockAsTheCapturesHoldItMinesOnThroughChunkAfterChunkAndOnlyAChunkLandingUnderWayCorrectsIt(bool weakReactor, int atRest, int underWay)
    {
        using var rig = new PartShipRig(1, content: weakReactor ? PartMiningTests.Variant(parts => PartMiningTests.Entry(parts, "reactor", "M")["figures"]!["generation"]!["fixed"] = 7.5) : Content);
        var (rock, asteroid) = MiningFixtures.FindRock(MiningFixtures.Field<RockField>(rig.Server, "_rocks"));
        var away = Vector3.Normalize(new Vector3(0.5f, 0.8f, 0.33f));
        rig.State.Position = rig.Server.Galaxy.CenterOf(rock.Sector) + asteroid.LocalPosition + away * (MiningFixtures.Surface(asteroid, away) + 25);
        rig.State.Orientation = Quaternion.Normalize(new Quaternion(Vector3.Cross(Vector3.UnitZ, away), 1f + Vector3.Dot(Vector3.UnitZ, away)));
        rig.State.Velocity = Vector3.Zero;
        rig.State.AngularVelocity = Vector3.Zero;
        if (weakReactor) rig.State.Energy = 30f;

        // The client learns of the move, as a capture's does: that correction is the fixture's and is not counted.
        rig.Step(30);
        rig.Reset();
        var dry = rig.Hulls.Flight(rig.Slot).Mass;
        rig.Clients[0].Input.AimLasers(rig.Own, MiningFixtures.Mask(1), Vector3.Zero, -away);

        int landed = 0, shutDown = 0, waits = 0, ledWhileWaiting = 0;
        var held = 0.0;
        for (var tick = 0; tick < atRest; tick++)
        {
            var locked = rig.Info.Lasers.Locked;
            var waiting = rig.Info.Lasers.AwaitingPower;
            rig.Step();
            if (PartMiningTests.Held(rig) > held) landed++;
            held = PartMiningTests.Held(rig);
            if (locked == 0 && rig.Info.Lasers.Locked != 0) shutDown++;
            if (!waiting && rig.Info.Lasers.AwaitingPower) waits++;
            if (rig.Info.Lasers.AwaitingPower && rig.Info.Power.Tractor > 0) ledWhileWaiting++;
        }

        output.WriteLine($"MINE held over a rock, weak reactor {weakReactor}: {MiningFixtures.EditsOn(rig.Server, rock)} edits, {landed} chunks into the bins ({held:0} kg), lasers shut down {shutDown} times, waited for power {waits} times ({ledWhileWaiting} ticks a beam was paid meanwhile); {rig.Figures}");
        if (weakReactor)
        {
            Assert.True(landed >= 1, "no chunk reached a bin");
            Assert.True(waits >= 2, "the battery never ran flat twice");
            Assert.True(ledWhileWaiting > 100, "no beam led a chunk in while the lasers waited for power");
        }
        else
        {
            Assert.True(landed >= 2, $"{landed} chunks reached a bin");
            Assert.True(shutDown >= 1, "the lasers never overheated");
        }

        // Both sides weigh what the bins took, and through all of it the pilot flew the hull the server flew.
        Assert.Equal(dry + held / 1000, rig.Hulls.Flight(rig.Slot).Mass, 0.05);
        Assert.Equal(PartMiningTests.Bins(rig), rig.View().Ore.ToArray());
        Assert.Equal(atRest, rig.Snapshots);
        rig.AssertNeverCorrected("mining on, held over a rock");

        // Under way with the fire still held. A client that weighed the ore wrongly, or not where its bin is, would
        // be corrected by every snapshot from here on.
        rig.Reset();
        rig.Clients[0].Input.Submit(new PlayerControls { Strafe = 1, Vertical = 1, Roll = 1 });
        var from = rig.State.Position;
        var landedUnderWay = 0;
        for (var tick = 0; tick < underWay; tick++)
        {
            var corrected = rig.Corrected;
            rig.Step();
            var lands = PartMiningTests.Held(rig) > held;
            held = PartMiningTests.Held(rig);
            if (lands) landedUnderWay++;
            Assert.True(lands || rig.Corrected == corrected, $"tick {tick} under way: a snapshot corrected the hull and no chunk had landed: {rig.Figures}");
        }

        var flown = (rig.State.Position - from).Length;
        output.WriteLine($"MINE under way, weak reactor {weakReactor}: {landedUnderWay} chunks into the bins, {flown:0.0} m flown; {rig.Figures}");
        Assert.True(flown > 3, "the hull was not flown");
        Assert.True(weakReactor || landedUnderWay >= 1, "no chunk landed while the hull was under way");
        Assert.True(rig.Corrected <= landedUnderWay, rig.Figures);
        Assert.True(rig.Position < 1e-3f && rig.Angle < 1e-3f && rig.Velocity < 5e-3f && rig.Spin < 5e-3f, rig.Figures);
    }
}
