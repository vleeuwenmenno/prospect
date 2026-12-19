using System.Numerics;
using System.Text.Json.Nodes;
using Prospect.Engine.IO;
using Prospect.Game.Client;
using Prospect.Game.Protocol;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// Stage eight of the part ships: a ship built of parts mines by the rules a ship of blocks has. The example is the
/// Miner (<c>content/parts/miner.json</c>): two mining lasers tilted forward on its fuselage, a tractor beam on its
/// cockpit, an ore hopper behind the fuselage and three ore bins behind that.
/// </summary>
public sealed class PartMiningTests(ITestOutputHelper output)
{
    internal static readonly GameContent Content = GameContent.Load(AppPaths.Content(), GameContent.MiningShipKey);

    /// <summary>The Miner as a design, built as a server builds it.</summary>
    internal static HullDesign Miner(GameContent? content = null) => Build(content ?? Content, (content ?? Content).PartShip!.Tree);

    internal static HullDesign Build(GameContent content, PartTree tree) =>
        HullDesign.OfParts("Miner", HullClass.Ship, Vector3.One, tree, content.Rules, content.Blocks.Limits);

    internal static HullDesign Build(GameContent content, params PartInstance[] parts)
    {
        Assert.True(PartRules.TryCreate(content.Parts, parts, preorder: false, out var tree, out _, out var error), error);
        return Build(content, tree!);
    }

    /// <summary>The shipped content with the Miner as its part ship and the part catalogue changed by <paramref name="parts"/>.</summary>
    internal static GameContent Variant(Action<JsonArray>? parts = null, Action<ContentCopy>? other = null)
    {
        using var copy = new ContentCopy();
        copy.Replace("ships/fleet.json", "\"file\": \"skiff\"", "\"file\": \"miner\"");
        if (parts is not null)
        {
            var node = JsonNode.Parse(copy.Read("parts/industrial.json"))!;
            parts(node["parts"]!.AsArray());
            copy.Write("parts/industrial.json", node.ToJsonString());
        }

        other?.Invoke(copy);
        return copy.Load();
    }

    /// <summary>A catalogue entry by its id and size.</summary>
    internal static JsonNode Entry(JsonArray parts, string id, string size) =>
        parts.First(p => p!["id"]!.GetValue<string>() == id && p["size"]!.GetValue<string>() == size)!;

    internal static OreChunks Chunks(ServerHost server) => MiningFixtures.Field<OreChunks>(server, "_chunks");

    internal static OreBin[] Bins(PartShipRig rig, int slot = -1) => rig.Hulls.BlockStates.Bins(rig.Hulls.Info(slot < 0 ? rig.Slot : slot).BlockState).ToArray();

    internal static double Held(PartShipRig rig) => rig.Hulls.BlockStates.OreKilograms(rig.Info.BlockState);

    /// <summary>
    /// Puts the rig's flown hull at rest before a rock of the home sector, nose to it along -Z and turned to the
    /// world's axes, <paramref name="standoff"/> metres from the surface, and lets the clients learn of it.
    /// </summary>
    internal static RockRef AtRock(PartShipRig rig, float standoff = 25, int slot = -1)
    {
        ref var state = ref rig.Hulls.State(slot < 0 ? rig.Slot : slot);
        var rocks = MiningFixtures.Field<RockField>(rig.Server, "_rocks");
        var (rock, asteroid) = MiningFixtures.FindRock(rocks);
        var centre = rig.Server.Galaxy.CenterOf(rock.Sector) + asteroid.LocalPosition;
        state.Position = centre + Vector3.UnitZ * (MiningFixtures.Surface(asteroid, Vector3.UnitZ) + standoff);
        state.Orientation = Quaternion.Identity;
        state.Velocity = Vector3.Zero;
        state.AngularVelocity = Vector3.Zero;
        rig.Step(30);
        rig.Reset();
        return rock;
    }

    /// <summary>Holds the fire intent: these groups, the camera at the hull looking along its nose.</summary>
    internal static void Fire(PartShipRig rig, params int[] groups) =>
        rig.Clients[0].Input.AimLasers(rig.Own, MiningFixtures.Mask(groups), Vector3.Zero, -Vector3.UnitZ);

    // ---------------------------------------------------------------- the design

    [Fact]
    public void TheMinerListsItsLasersBeamHopperAndBinsAsTheCatalogueGivesThem()
    {
        var design = Miner();
        var tree = design.Parts!;
        Assert.Equal(2, design.Lasers.Length);
        Assert.Single(design.Tractors.ToArray());
        Assert.Equal(3, design.Mounts.Length);
        Assert.Single(design.Hoppers.ToArray());
        Assert.Equal(3, design.Bins.Length);
        Assert.Empty(design.Bays.ToArray());

        var spec = Content.Parts.Parts.ToArray().First(p => p.Role == "miningLaser" && p.Size == "S").Laser!;
        foreach (var mount in design.Lasers)
        {
            ref readonly var laser = ref design.Mounts[mount];
            Assert.Equal("miningLaser", tree.Resolved[laser.Parent].Definition.Role);

            // A new laser fires with no further step: group 1, as the block editor starts one.
            Assert.Equal(1, laser.Group);
            Assert.Equal(spec.Spec(), laser.Type.Laser);
            Assert.Equal((60f, 1f, 0.25f, 6f, 40f), (spec.Range, spec.CutRadius, spec.CutRate, spec.Power, spec.GimbalDegrees));
            Assert.Equal((1f / 20f, 1f / 15f, 0.3f), (laser.Type.Laser!.HeatRate, laser.Type.Laser.CoolRate, laser.Type.Laser.UnlockHeat));

            // The beam leaves the middle of the part's outer face, along the part's own axis: local +Z.
            var solid = design.CargoSolids[laser.Parent];
            var outward = Vector3.Transform(Vector3.UnitZ, solid.Orientation);
            LaserAim.Local(design, mount, out var grid, out var normal);
            Assert.Equal(solid.Center + outward * solid.Half.Z, grid);
            Assert.Equal(outward, normal);
            Assert.Equal(Vector3.Zero, LaserAim.Pivot(design));

            // Tilted 70 degrees on its side pad: 20 degrees off the nose, so straight ahead is inside its gimbal.
            Assert.Equal(20f, MathF.Acos(Vector3.Dot(normal, -Vector3.UnitZ)) * 180f / MathF.PI, 2);
        }

        foreach (var mount in design.Tractors) Assert.Equal("tractorBeam", tree.Resolved[design.Mounts[mount].Parent].Definition.Role);
        var hopper = design.Hoppers[0];
        Assert.Equal("oreHopper", tree.Resolved[hopper].Definition.Role);
        Assert.Equal(BlockFacing.Up, design.HopperFace(hopper));
        Assert.True(design.Types[hopper].Hopper);
        for (var b = 0; b < 3; b++)
        {
            Assert.Equal("oreBin", tree.Resolved[design.Bins[b].Block].Definition.Role);

            // 9.6 t a metre of an S bin: what a block bin of that volume holds (2,400 kg a cubic metre).
            Assert.Equal(19200.0, design.Bins[b].Capacity);
            Assert.Equal(19200f, design.Types[design.Bins[b].Block].OreCapacity);
            Assert.Equal(b, design.BinOf(design.Bins[b].Block));
        }

        var m = Content.Parts.Parts.ToArray().First(p => p.Role == "oreBin" && p.Size == "M");
        Assert.Equal(38.4, m.Figures[PartMining.OreFigure].PerStep);
    }

    [Fact]
    public void TheMinersLasersReachStraightAheadAndItsOwnPartsStopABeamOnlyWhereTheyLieAndWhileTheyLive()
    {
        var design = Miner();
        var fuselage = PartShipSaveTests.PartOf(design, "fuselage");
        foreach (var mount in design.Lasers)
        {
            var spec = design.Mounts[mount].Type.Laser!;
            LaserAim.Local(design, mount, out var grid, out var outward);
            var span = LaserAim.OwnSpan(design, 40);
            Assert.Equal(81f, span);
            foreach (var metres in new[] { 60f, 25f, 10f })
            {
                var aim = Vector3.Normalize(new Vector3(0, 0, -3.2f - metres) - grid);
                Assert.True(spec.WithinGimbal(outward, aim), $"{metres} m ahead is outside the gimbal");
                Assert.True(LaserAim.Clear(design, default, mount, grid, aim, span), $"{metres} m ahead is behind the ship's own parts");
            }

            // Across the ship the fuselage is in the way: through it while it lives, past it once it is gone.
            var across = Vector3.Normalize(new Vector3(-MathF.Sign(grid.X), 0.5f, 0.3f));
            Assert.False(LaserAim.Clear(design, default, mount, grid, across, span));
            var alive = design.FullSet.ToArray();
            BlockSet.Remove(alive, fuselage);
            Assert.True(LaserAim.Clear(design, alive, mount, grid, across, span));

            // Behind its own face, and beyond 40 degrees from its axis, a laser does not fire at all.
            Assert.False(spec.WithinGimbal(outward, -outward));
            Assert.False(spec.WithinGimbal(outward, Vector3.Normalize(new Vector3(-MathF.Sign(grid.X), 0, -1))));
        }
    }

    [Fact]
    public void TheMinersBeamSeesChunksAheadAndTheHoppersIntakeAndLeadsAChunkDownThroughItsTopFace()
    {
        var design = Miner();
        var tractor = design.Tractors[0];
        var hopper = design.Hoppers[0];
        foreach (var point in new[] { new Vector3(0, 0, -25), new Vector3(0, -6, -25), new Vector3(4, 2, -20) })
            Assert.True(TractorReach.Sees(design, default, tractor, point), $"{point}");
        Assert.True(TractorReach.PartIntake(design, default, tractor, hopper));
        Assert.Equal(hopper, TractorReach.ChooseHopper(design, default, tractor));
        Assert.False(TractorReach.PartIntake(design, default, tractor, design.Bins[0].Block));
        Assert.False(TractorReach.PartIntake(design, default, design.Lasers[0], hopper));

        // The hopper is two metres of S hull behind the three-metre fuselage: its top face is at y = 1, its middle
        // four metres behind the cockpit's tail. A chunk waits its half and the margin above, then glides in until
        // its centre is its half inside.
        Assert.True(TractorPath.TryGuideIntake(design, default, tractor, hopper, 0.28f, 0.15f, out var guide));
        Assert.True((guide.Staging - new Vector3(0, 1.43f, 4)).Length() < 1e-5f, $"{guide.Staging}");
        Assert.True((guide.Slot - new Vector3(0, 0.72f, 4)).Length() < 1e-5f, $"{guide.Slot}");
        Assert.Equal(new Vector3(0.28f), guide.Half);
        Assert.True(guide.Exit.Y > design.MountOffsets[tractor].Y + 0.28f);
        Assert.True(TractorReach.Clear(design, default, guide.Exit, guide.Staging));

        // Lost, the hopper is no intake; with the beam's part lost nothing is seen.
        var alive = design.FullSet.ToArray();
        BlockSet.Remove(alive, hopper);
        Assert.Equal(-1, TractorReach.ChooseHopper(design, alive, tractor));
        Assert.False(TractorPath.TryGuideIntake(design, alive, tractor, hopper, 0.28f, 0.15f, out _));
        alive = design.FullSet.ToArray();
        BlockSet.Remove(alive, design.Mounts[tractor].Parent);
        Assert.Equal(-1, TractorReach.ChooseHopper(design, alive, tractor));
    }

    // ---------------------------------------------------------------- a real server and clients

    [Fact]
    public void TheMinerCutsARockItsBeamLeadsTheChunksIntoTheHopperAndItsPilotIsToldTheBinsWithoutTickAllocation()
    {
        using var rig = new PartShipRig(2, content: Content);
        var design = rig.Design;
        var rock = AtRock(rig);
        var dry = rig.Hulls.Flight(rig.Slot).Mass;
        var spec = design.Mounts[design.Lasers[0]].Type.Laser!;
        Assert.Equal(0, MiningFixtures.EditsOn(rig.Server, rock));
        Fire(rig, 1);
        rig.Step(30);
        Assert.Equal(2, rig.Snap().LaserBeamCount);
        Assert.Equal(spec.Power * 2, rig.Info.Power.Laser);
        Assert.Equal(spec.Power * 2, rig.Near.Info(0).Power.Laser);
        Assert.Equal(0b11ul, rig.Info.Lasers.Firing);

        // Group 2 has no laser, so nothing fires for it; group 1 again fires both.
        Fire(rig, 2);
        rig.Step(20);
        Assert.Equal(0, rig.Snap().LaserBeamCount);
        Assert.Equal(0f, rig.Info.Power.Laser);
        Fire(rig, 1);
        rig.Step(20);

        var probe = new AllocationProbe();
        bool seen = false, held = false, glided = false, billed = false, predicted = false;
        var ticks = 0;
        for (; ticks < 3600 && Held(rig) <= 0; ticks++)
        {
            while (probe.Measuring()) rig.Step();
            foreach (ref readonly var chunk in Chunks(rig.Server).Items)
            {
                seen = true;
                if (chunk.TractorHull != rig.Own) continue;
                held |= chunk.TractorHopper == design.Hoppers[0];
                glided |= chunk.TractorStage == 1;
                if (!chunk.TractorPowered || rig.Info.Power.Tractor <= 0) continue;
                billed = true;
                predicted |= rig.Near.Info(0).Power.Tractor == rig.Info.Power.Tractor;
            }
        }

        output.WriteLine($"MINE first ore after {ticks / 60f:0.0} s: {MiningFixtures.EditsOn(rig.Server, rock)} edits, {Chunks(rig.Server).Items.Length} chunks loose, bins hold {Held(rig):0} kg; {rig.Figures}");
        Assert.True(seen, "no chunk broke off");
        Assert.True(held, "no chunk was led to the hopper");
        Assert.True(glided, "no chunk glided in");
        Assert.True(billed, "the beam was never paid");
        Assert.True(predicted, "the pilot never billed the beam as the server did");
        Assert.True(Held(rig) > 0, "no ore reached a bin");
        Assert.True(MiningFixtures.EditsOn(rig.Server, rock) >= 8);
        Assert.Equal(0, probe.Bytes);

        // The pilot is told the bins, to the bit; the other player is told none of it, but sees the beams.
        Assert.True(rig.Snap(1).LaserBeamCount > 0, "the other player sees no beam");
        Fire(rig);
        rig.Step(30);
        Assert.Equal(0, rig.Snap().LaserBeamCount);
        var ore = Held(rig);
        Assert.Equal(Bins(rig), rig.View().Ore.ToArray());
        Assert.True(rig.Seen(rig.Own, 1)!.Value.Ore.IsEmpty);

        // Both sides weigh the ore, and the client's log of the rock's edits is the server's.
        Assert.Equal(dry + ore / 1000, rig.Hulls.Flight(rig.Slot).Mass, 0.02);
        Assert.Equal(rig.Hulls.Flight(rig.Slot).Mass, rig.View().Stats.Mass, 0.001f);
        Assert.Equal(rig.Hulls.Flight(rig.Slot).Mass, rig.Near.Flight(0).Mass, 0.001f);
        var log = rig.Snap().RockEdits!;
        Assert.Equal(MiningFixtures.EditsOn(rig.Server, rock), log.EditsOf(log.SlotOf(rock)));
        rig.AssertNeverCorrected("mining at rest");
    }

    [Fact]
    public void ALoadedMinerUnderThrustBoostAndTurnIsNeverCorrectedAndGoesLessFarThanAnEmptyOne()
    {
        using var rig = new PartShipRig(1, PartShipRig.OpenSpace, Content);
        var dry = rig.Hulls.Flight(rig.Slot);
        var states = rig.Hulls.BlockStates;
        Assert.Equal(19200.0, states.AddOre(rig.Info.BlockState, 0, 19200, 0.8f));
        Assert.Equal(12000.0, states.AddOre(rig.Info.BlockState, 2, 12000, 0.9f));
        rig.Field.Refit(rig.Slot);
        rig.Step(120);
        Assert.Equal(Bins(rig), rig.View().Ore.ToArray());
        Assert.Equal(dry.Mass + 31.2f, rig.Hulls.Flight(rig.Slot).Mass, 3);
        Assert.NotEqual(dry.CenterOfMass, rig.Hulls.Flight(rig.Slot).CenterOfMass);
        rig.Reset();
        var start = rig.State.Position;
        rig.Fly(new PlayerControls { Forward = 1 }, 200);
        var reached = (float)(rig.State.Position - start).Length;
        rig.Fly(new PlayerControls { Forward = 1, Boost = true, Aim = rig.Aim(0.8f, 0.4f), Align = true }, 200);
        rig.Fly(new PlayerControls { Strafe = 1, Vertical = -1, Roll = 1 }, 200);
        rig.Fly(default, 300);
        output.WriteLine($"MINE loaded manoeuvre, {reached:0.00} m in the first 200 ticks: " + rig.Figures);
        rig.AssertNeverCorrected("loaded manoeuvre");

        using var empty = new PartShipRig(1, PartShipRig.OpenSpace, Content);
        empty.Step(120);
        var from = empty.State.Position;
        empty.Fly(new PlayerControls { Forward = 1 }, 200);
        var light = (float)(empty.State.Position - from).Length;
        Assert.True(light > reached * 1.2f, $"empty {light:0.00} m, loaded {reached:0.00} m");
    }

    /// <summary>The Miner with lasers that overheat in two seconds and cool in four.</summary>
    private static GameContent Quick() => Variant(parts =>
    {
        foreach (var size in new[] { "S", "M" })
        {
            Entry(parts, "miningLaser", size)["laser"]!["heatSeconds"] = 2;
            Entry(parts, "miningLaser", size)["laser"]!["coolSeconds"] = 4;
        }
    });

    [Fact]
    public void AFiringPartLaserOverheatsShutsDownAndFiresAgainOnceCooledAndItsPilotIsToldEveryStep()
    {
        using var rig = new PartShipRig(2, content: Quick());
        var design = rig.Design;
        var spec = design.Mounts[design.Lasers[0]].Type.Laser!;
        var rock = AtRock(rig);
        ref LaserHeatState Server() => ref rig.Info.Lasers;

        void Agree(string when)
        {
            // The client steps its own hull's laser heat with the server's rule from the last snapshot's figures:
            // what it shows is the server's heat give or take the few ticks it runs ahead and the beams it knew then.
            var snapshot = rig.Snap();
            Assert.Equal(rig.Own, snapshot.LaserHeatHull);
            for (var k = 0; k < 2; k++)
                Assert.True(MathF.Abs(snapshot.LaserHeat.Heat[k] - Server().Heat[k]) < 0.08f, $"{when}: laser {k}: the client shows {snapshot.LaserHeat.Heat[k]:0.000}, the server has {Server().Heat[k]:0.000}");
        }

        Fire(rig, 1);
        rig.Step(30);
        Assert.InRange(Server().Heat[0], 0.2f, 0.26f);
        Assert.InRange(Server().Heat[1], 0.2f, 0.26f);
        Assert.Equal(spec.Power * 2, rig.Info.Power.Laser);
        Agree("heating");

        // Full heat within its two seconds: shut down, with no beam, no demand and no draw, the intent still held.
        var ticks = 30;
        for (; ticks < 200 && !Server().IsLocked(0); ticks++) rig.Step();
        Assert.InRange(ticks, 115, 126);
        rig.Step(4);
        Assert.True(Server().IsLocked(0) && Server().IsLocked(1));
        Assert.Equal(0f, rig.Info.LaserDemand);
        Assert.Equal(0f, rig.Info.Power.Laser);
        Assert.Equal(0ul, Server().Firing);
        Assert.Equal(0, rig.Snap().LaserBeamCount);
        Assert.True(rig.Snap().LaserHeat.IsLocked(0), "the pilot is told the laser is shut down");
        Agree("shut down");

        // While it cools above its mark nothing fires and nothing more is cut.
        var edits = MiningFixtures.EditsOn(rig.Server, rock);
        Assert.True(edits > 0);
        var cooling = 0;
        for (; cooling < 400 && Server().IsLocked(0); cooling++)
        {
            Assert.Equal(0f, rig.Info.Power.Laser);
            rig.Step();
        }

        // Four seconds from full to nothing: 70 % of that to the 30 % mark.
        Assert.InRange(cooling, 160, 172);
        Assert.Equal(edits, MiningFixtures.EditsOn(rig.Server, rock));
        Agree("cooled to the mark");
        rig.Step(20);
        Assert.Equal(spec.Power * 2, rig.Info.Power.Laser);
        Assert.True(rig.Snap().LaserBeamCount > 0, "the beams are back");
        Assert.False(rig.Snap().LaserHeat.IsLocked(0));
        Agree("firing again");

        // Letting go cools it to nothing, and the pilot's figure follows it down.
        Fire(rig);
        rig.Step(300);
        Assert.Equal(0f, Server().Heat[0]);
        Assert.Equal(0f, rig.Snap().LaserHeat.Heat[0]);

        // The other player is told only of the hull they fly themselves.
        Assert.NotEqual(rig.Own, rig.Snap(1).LaserHeatHull);
        Assert.Equal(0f, rig.Snap(1).LaserHeat.Heat[0]);

        // Through the whole cycle the pilot flew the hull the server flew: heat, power and the cut never moved it apart.
        rig.AssertNeverCorrected("an overheat cycle at rest");
    }

    [Fact]
    public void PartLasersThatRunTheBatteryEmptyShutOffAndFireAgainAtTheFloorAndTheirPilotIsToldEveryStep()
    {
        // The Miner's own reactor carries both lasers for ever. With a reactor that gives 6 MW the two draw more
        // than it spares, as a damaged or smaller ship's would.
        using var rig = new PartShipRig(1, content: Variant(parts => Entry(parts, "reactor", "M")["figures"]!["generation"]!["fixed"] = 6));
        var design = rig.Design;
        var spec = design.Mounts[design.Lasers[0]].Type.Laser!;
        var rock = AtRock(rig);
        var floor = rig.Hulls.Flight(rig.Slot).LaserEnergyFloor;
        Assert.Equal(40f, floor);

        void Agree(string when)
        {
            var snapshot = rig.Snap();
            Assert.True(snapshot.LaserHeat.AwaitingPower == rig.Info.Lasers.AwaitingPower, $"{when}: the client has waiting {snapshot.LaserHeat.AwaitingPower}, the server {rig.Info.Lasers.AwaitingPower}");
            Assert.True(MathF.Abs(rig.View().Energy - rig.State.Energy) < 1.5f, $"{when}: the client shows {rig.View().Energy:0.00} MJ, the server has {rig.State.Energy:0.00} MJ");
        }

        rig.State.Energy = 3f;
        rig.Step(4);
        Fire(rig, 1);
        rig.Step(12);
        Assert.Equal(spec.Power * 2, rig.Info.Power.Laser);
        Assert.False(rig.Info.Lasers.AwaitingPower);
        Agree("firing");

        // It runs empty within a few seconds and the lasers shut off: no beam, no demand, no draw, the intent held.
        var ticks = 0;
        for (; ticks < 600 && !rig.Info.Lasers.AwaitingPower; ticks++) rig.Step();
        Assert.InRange(ticks, 5, 200);
        rig.Step(8);
        Assert.True(rig.Info.Lasers.AwaitingPower);
        Assert.Equal(0f, rig.Info.LaserDemand);
        Assert.Equal(0f, rig.Info.Power.Laser);
        Assert.Equal(0ul, rig.Info.Lasers.Firing);
        Assert.Equal(0, rig.Snap().LaserBeamCount);
        Assert.True(rig.Snap().LaserHeat.AwaitingPower, "the pilot is told the lasers wait for power");
        Agree("shut off");

        // Nothing fires and nothing is cut while the battery fills to the floor: no flicker on the trickle.
        var edits = MiningFixtures.EditsOn(rig.Server, rock);
        var waited = 0;
        for (; waited < 3000 && rig.Info.Lasers.AwaitingPower; waited++)
        {
            Assert.Equal(0f, rig.Info.Power.Laser);
            if (waited % 30 == 0) Agree("waiting");
            rig.Step();
        }

        output.WriteLine($"MINE waited {waited / 60f:0.0} s for {floor} MJ; battery {rig.State.Energy:0.0} MJ");
        Assert.InRange(waited, 200, 2400);
        Assert.Equal(edits, MiningFixtures.EditsOn(rig.Server, rock));
        Assert.True(rig.State.Energy >= floor - 0.5f);

        // The intent was held all along, so they fire again on their own.
        rig.Step(20);
        Assert.Equal(spec.Power * 2, rig.Info.Power.Laser);
        Assert.False(rig.Info.Lasers.AwaitingPower);
        Assert.Equal(2, rig.Snap().LaserBeamCount);
        Agree("firing again");
        rig.Step(120);
        Assert.True(MiningFixtures.EditsOn(rig.Server, rock) > edits, "the lasers cut again");
        rig.AssertNeverCorrected("a power cycle at rest");
    }

    // ---------------------------------------------------------------- the step

    [Fact]
    public void TheFieldPaysAPartShipsLasersAfterItsBeamsHeatsThemByWhatWasPaidAndHalfAsFastInTheCold()
    {
        var design = Miner();
        using var hulls = new HullStore(4);
        var handle = hulls.Create(1, 0, design, Double3.Zero);
        var field = new HullField(hulls, [design]);
        var spec = design.Mounts[design.Lasers[0]].Type.Laser!;
        var probe = new AllocationProbe();

        void Second(float lasers, ulong firing)
        {
            for (var t = 0; t < 60; t++)
                while (probe.Measuring())
                {
                    field.BeginRound();
                    hulls.Info(handle.Index).LaserDemand = lasers;
                    hulls.Info(handle.Index).Lasers.Firing = firing;
                    field.Step(handle.Index, default);
                }
        }

        ref var info = ref hulls.Info(handle.Index);

        // Asked and paid: the laser that fires heats and the other does not.
        Second(spec.Power, 0b10);
        Assert.Equal(spec.Power, info.Power.Laser);
        Assert.Equal(spec.HeatRate, info.Lasers.Heat[1], 4);
        Assert.Equal(0f, info.Lasers.Heat[0]);

        // In the cold the same second adds what the content says.
        info.Cold = true;
        Second(spec.Power, 0b10);
        Assert.Equal(0.5f, Content.Rules.ColdCloudHeating);
        Assert.Equal(spec.HeatRate * 1.5f, info.Lasers.Heat[1], 4);
        info.Cold = false;

        // With the reactor gone the battery pays. What a step with nothing asked takes is the ship's idle draw.
        hulls.BlockStates.Lose(info.BlockState, PartShipSaveTests.PartOf(design, "reactor"));
        hulls.State(handle.Index).Shield = hulls.Flight(handle.Index).ShieldCapacity;
        hulls.State(handle.Index).Energy = 50;
        Second(0, 0);
        var idle = (50 - hulls.State(handle.Index).Energy) / 60;
        Assert.InRange(idle, 0, 0.1f);

        // Twelve megawatts of beams and twelve of lasers, and a battery that covers one of them for this tick: the
        // beams are paid first, the lasers not at all, and a laser that was not paid cools.
        var each = 12f * HullSim.Dt;
        hulls.State(handle.Index).Energy = idle + each * 1.5f;
        var heat = info.Lasers.Heat[1];
        field.BeginRound();
        info.TractorDemand = 12;
        info.LaserDemand = 12;
        info.Lasers.Firing = 0b10;
        field.Step(handle.Index, default);
        Assert.Equal(12f, info.Power.Tractor);
        Assert.Equal(0f, info.Power.Laser);
        Assert.True(info.Lasers.Heat[1] < heat);
        Assert.True(info.Lasers.AwaitingPower);

        // Enough for both: both are paid, all or nothing each.
        hulls.State(handle.Index).Energy = idle + each * 2.5f;
        field.BeginRound();
        info.Lasers.AwaitingPower = false;
        field.Step(handle.Index, default);
        Assert.Equal((12f, 12f), (info.Power.Tractor, info.Power.Laser));
        Assert.Equal(0, probe.Bytes);
    }

    [Fact]
    public void WhatTheBinsHoldIsWeighedWhereTheBinIsOnTheSheetAndInTheStep()
    {
        var design = Miner();
        using var store = new BlockStateStore();
        var handle = store.Create(design, true);
        store.Figures(design, handle, out var dry, out _);
        Assert.False(store.HoldsOre(handle));

        // Ten tonnes in the last bin move the mass centre toward that bin, by what a point mass at its middle
        // would: the Miner's reactor, tank and engine are aft of its bins, so the centre comes forward.
        var bin = design.Bins[2].Block;
        Assert.True(store.TrySetOre(handle, [OreBin.Empty, OreBin.Empty, new OreBin { Kg = 10000, Resource = 1, Grade = 0.5f }], Content.Galaxy.Resources.Length));
        Assert.True(store.HoldsOre(handle));
        store.Figures(design, handle, out var loaded, out var stats);
        Assert.Equal(dry.Mass + 10f, loaded.Mass, 3);
        Assert.Equal(loaded.Mass, stats.Mass);
        var expected = (dry.CenterOfMass * dry.Mass + design.CargoSolids[bin].Center * 10f) / (dry.Mass + 10f);
        Assert.Equal(expected.Z, loaded.CenterOfMass.Z, 3);
        var middle = design.CargoSolids[bin].Center.Z;
        Assert.True(MathF.Abs(loaded.CenterOfMass.Z - middle) < MathF.Abs(dry.CenterOfMass.Z - middle) - 0.5f, $"dry {dry.CenterOfMass.Z}, loaded {loaded.CenterOfMass.Z}, bin {middle}");
        Assert.True(loaded.Inertia.X > dry.Inertia.X);

        // A lost bin holds nothing and weighs nothing more than the ship without it.
        store.Lose(handle, bin);
        Assert.True(store.Bins(handle)[2].IsEmpty);
        Assert.False(store.HoldsOre(handle));
        store.Figures(design, handle, out var without, out _);
        Assert.True(without.Mass < dry.Mass);
    }

    // ---------------------------------------------------------------- loss

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public void ALostBinLosesItsOreAndTheBranchBehindItLeavesAsAWreckWithItsBinsStillFull(int lost)
    {
        using var rig = new PartShipRig(1, PartShipRig.OpenSpace, Content);
        var design = rig.Design;
        var states = rig.Hulls.BlockStates;
        OreBin[] held = [new() { Kg = 5000, Resource = 0, Grade = 0.8f }, new() { Kg = 7000, Resource = 1, Grade = 0.6f }, new() { Kg = 9000, Resource = 2, Grade = 0.9f }];
        Assert.True(states.TrySetOre(rig.Info.BlockState, held, Content.Galaxy.Resources.Length));
        rig.Field.Refit(rig.Slot);
        rig.Step(30);
        var whole = rig.Hulls.Flight(rig.Slot).Mass;
        Assert.Equal(held, rig.View().Ore.ToArray());

        // The bins hang one behind the other, and everything aft hangs on the last: shooting a bin away takes its
        // ore, and the bins behind it leave with the ship's stern as one wreck that keeps what they hold.
        Assert.True(states.Hit(rig.Info.BlockState, design.Bins[lost].Block, float.MaxValue));
        rig.Step(3);
        var kept = Bins(rig);
        for (var b = 0; b < 3; b++) Assert.Equal(b < lost ? held[b] : OreBin.Empty, kept[b]);
        var wreck = -1;
        for (var i = 0; i < rig.Hulls.Slots; i++)
            if (rig.Hulls.IsAliveAt(i) && rig.Hulls.Info(i).Wreck)
            {
                Assert.Equal(-1, wreck);
                wreck = i;
            }

        Assert.True(wreck >= 0, "the stern did not leave as a wreck");
        var astern = Bins(rig, wreck);
        for (var b = 0; b < 3; b++) Assert.Equal(b > lost ? held[b] : OreBin.Empty, astern[b]);

        // Ore is neither made nor kept twice: the two hulls and the lost bin's part and ore make up the whole ship.
        var gone = (float)(design.Parts!.Resolved[design.Bins[lost].Block].Figure("mass") + held[lost].Kg / 1000);
        Assert.Equal(whole - gone, rig.Hulls.Flight(rig.Slot).Mass + rig.Hulls.Flight(wreck).Mass, 2);
        Assert.Empty(Chunks(rig.Server).Items.ToArray());

        // The pilot is told what is left, and weighs the ship by it.
        rig.Step(30);
        Assert.Equal(kept, rig.View().Ore.ToArray());
        Assert.Equal(rig.Hulls.Flight(rig.Slot).Mass, rig.View().Stats.Mass, 0.001f);
    }

    [Fact]
    public void AWreckOfAMinerNeitherFiresNorPullsAndKeepsItsHeatAsItCools()
    {
        using var rig = new PartShipRig(1, content: Content);
        AtRock(rig);
        Fire(rig, 1);
        rig.Step(120);
        Assert.True(rig.Info.Lasers.Heat[0] > 0.05f);
        var owner = rig.Info.Owner;

        // The cockpit goes: every piece is a wreck. The lasers hang on the fuselage, which hung on the cockpit.
        Assert.True(rig.Hulls.BlockStates.Hit(rig.Info.BlockState, 0, float.MaxValue));
        rig.Step(30);
        var wrecks = 0;
        for (var i = 0; i < rig.Hulls.Slots; i++)
        {
            if (!rig.Hulls.IsAliveAt(i)) continue;
            ref var info = ref rig.Hulls.Info(i);
            if (info.Owner == owner && !info.Wreck) continue;
            wrecks++;
            Assert.Equal(0f, info.LaserDemand);
            Assert.Equal(0f, info.Power.Laser);
            Assert.Equal(0f, info.TractorDemand);
            Assert.Equal(0ul, info.Lasers.Firing);
        }

        Assert.True(wrecks >= 1);
        Assert.Equal(0, rig.Snap().LaserBeamCount);
    }

    // ---------------------------------------------------------------- edit and repair

    [Fact]
    public void OreFollowsItsBinByItsPathThroughAnEditSpillsIntoRoomAndOnlyThenIsDumped()
    {
        PartInstance cockpit = new("cockpit", "S"), fuselage = new("fuselage", "S", 2, 0, new("tail", "nose"));
        PartInstance Bin(int parent, int steps = 2) => new("oreBin", "S", steps, parent, new("tail", "nose"));
        var from = Build(Content, cockpit, fuselage, Bin(1, 3), Bin(2), Bin(3));
        Assert.Equal(28800.0, from.Bins[0].Capacity, 6);
        Assert.Equal((19200.0, 19200.0), (from.Bins[1].Capacity, from.Bins[2].Capacity));
        OreBin[] before = [new() { Kg = 25000, Resource = 0, Grade = 0.8f }, new() { Kg = 7000, Resource = 1, Grade = 0.6f }, new() { Kg = 9000, Resource = 0, Grade = 0.5f }];

        // The same ship again: every bin keeps exactly what it held.
        var after = new OreBin[3];
        Assert.Equal(0.0, PartOre.Transfer(from, before, from, after));
        Assert.Equal(before, after);

        // The first bin made a metre shorter keeps what it has room for; the rest goes to the other bin of that
        // ore, and nothing is dumped.
        var shorter = Build(Content, cockpit, fuselage, Bin(1), Bin(2), Bin(3));
        Assert.Equal(0.0, PartOre.Transfer(from, before, shorter, after));
        Assert.Equal((19200.0, 0, 0.8f), (after[0].Kg, after[0].Resource, after[0].Grade));
        Assert.Equal(before[1], after[1]);
        Assert.Equal((14800.0, 0), (after[2].Kg, after[2].Resource));
        Assert.Equal((0.5f * 9000 + 0.8f * 5800) / 14800, after[2].Grade, 5);

        // The last bin taken off: the two that stay keep theirs by their place in the tree, the third's ore tops
        // up the first bin, which holds that ore, and the rest is dumped: the other bin holds another ore.
        var two = Build(Content, cockpit, fuselage, Bin(1, 3), Bin(2));
        after = new OreBin[2];
        Assert.Equal(9000.0 - 3800.0, PartOre.Transfer(from, before, two, after), 6);
        Assert.Equal(from.Bins[0].Capacity, after[0].Kg);
        Assert.Equal(0, after[0].Resource);
        Assert.Equal(before[1], after[1]);

        // A part put on a truss's port end comes before the bins on its starboard end in the tree's order, so every
        // bin has another number, and a bin of another length now stands where the first one's number was: the ore
        // goes with the bin, by its path, and never by its number.
        PartInstance adapter = new("adapter", "S", 0, 0, new("tail", "nose")), truss = new("truss", "M", 2, 1, new("tail", "nose"));
        PartInstance Side(int parent, int steps) => new("oreBin", "S", steps, parent, new("tailStarboard", "nose"));
        var forked = Build(Content, cockpit, adapter, truss, Side(2, 3), Bin(3), Bin(4));
        var renumbered = Build(Content, cockpit, adapter, truss, new("oreBin", "S", 2, 2, new("tailPort", "nose")), Side(2, 3), Bin(4), Bin(5));
        Assert.Equal(forked.Bins[0].Block, renumbered.Bins[0].Block);
        Assert.Equal(19200.0, renumbered.Bins[0].Capacity);
        after = new OreBin[4];
        Assert.Equal(0.0, PartOre.Transfer(forked, before, renumbered, after));
        Assert.Equal(OreBin.Empty, after[0]);
        Assert.Equal(before, after[1..]);

        // A ship with no bin left dumps it all.
        Assert.Equal(41000.0, PartOre.Transfer(from, before, Build(Content, cockpit, fuselage), []));
    }

    [Fact]
    public void ARepairKeepsTheOreAndEachLasersHeatAndAnEditKeepsTheOreItHasBinsFor()
    {
        using var yard = new PartYard(edit: files => files.Replace("ships/fleet.json", "\"file\": \"skiff\"", "\"file\": \"miner\""));
        var rig = yard.Rig;
        var states = rig.Hulls.BlockStates;
        OreBin[] held = [new() { Kg = 5000, Resource = 0, Grade = 0.8f }, new() { Kg = 7000, Resource = 1, Grade = 0.6f }, new() { Kg = 9000, Resource = 2, Grade = 0.9f }];
        Assert.True(states.TrySetOre(rig.Info.BlockState, held, yard.Content.Galaxy.Resources.Length));
        rig.Field.Refit(rig.Slot);
        Assert.True(states.Hit(rig.Info.BlockState, PartShipSaveTests.PartOf(rig.Design, "thruster"), float.MaxValue));
        yard.Step(90);

        // Repair: the hull is replaced by its own design. Every bin keeps its ore and each laser its own heat.
        var edit = yard.Open(0);
        rig.Info.Lasers.Heat[1] = 0.9f;
        rig.Clients[0].Input.RepairEdit(edit.Token);
        Assert.True(yard.Until(() => yard.Editor(0).Phase == EditorPhase.Applied), yard.Editor(0).ToString());
        Assert.True(yard.Until(() => yard.Own(0) != rig.Own));
        var repaired = PartYard.Index(yard.Own(0));
        Assert.Equal(held, Bins(rig, repaired));
        Assert.True(rig.Hulls.Info(repaired).Lasers.Heat[1] > 0.5f);
        Assert.Equal(0f, rig.Hulls.Info(repaired).Lasers.Heat[0]);
        Assert.True(yard.Until(() => rig.View().Ore.Length == 3));
        Assert.Equal(held, rig.View().Ore.ToArray());

        // An edit that takes the last bin off: the other two keep theirs, and the third's ore, which no bin left has
        // room for, is dumped. Every laser of an edited hull starts as hot as the old hull's hottest.
        yard.Step(80);
        yard.Open(0);
        rig.Hulls.Info(repaired).Lasers.Heat[1] = 0.9f;
        var design = yard.DesignOf(yard.Own(0));
        var parts = design.Parts!.Parts.ToArray();
        var last = design.Bins[2].Block;
        var behind = Array.FindIndex(parts, p => p.Parent == last);
        Assert.True(behind > last);
        var fewer = new List<PartInstance>();
        for (var i = 0; i < parts.Length; i++)
        {
            if (i == last) continue;
            var parent = parts[i].Parent;
            if (parent == last) parent = parts[last].Parent;
            fewer.Add(parts[i] with { Parent = parent > last ? parent - 1 : parent });
        }

        var changed = PartYard.Index(yard.Apply(0, yard.Tree([.. fewer]), design));
        Assert.Equal(held[..2], Bins(rig, changed));
        Assert.True(rig.Hulls.Info(changed).Lasers.Heat[0] > 0.5f);
        Assert.True(rig.Hulls.Info(changed).Lasers.Heat[1] > 0.5f);
        var mass = rig.Hulls.Flight(changed).Mass;
        Assert.True(yard.Until(() => rig.View().Ore.Length == 2 && MathF.Abs(rig.View().Stats.Mass - mass) < 0.01f));
    }

    // ---------------------------------------------------------------- limits and refusals

    [Fact]
    public void AShipMayCarryOnlyAsManyLasersBinsAndHoppersAsTheWireAndTheFieldHold()
    {
        var tree = Content.PartShip!.Tree;
        var limits = Content.Blocks.Limits;
        Assert.Equal(PartRefusal.None, PartAdmission.Check(tree, out _, limits));

        // A beam and two lasers are three mounts.
        Assert.Equal(PartRefusal.None, PartAdmission.Check(tree, out _, limits with { MaxMounts = 3 }));
        Assert.Equal(PartRefusal.TooManyLasers, PartAdmission.Check(tree, out _, limits with { MaxMounts = 2 }));
        Assert.Equal(PartRefusal.TooManyTractors, PartAdmission.Check(tree, out _, limits with { MaxMounts = 0 }));
        Assert.Equal(PartRefusal.None, PartAdmission.Check(tree, out _, limits with { MaxBins = 3 }));
        Assert.Equal(PartRefusal.TooManyBins, PartAdmission.Check(tree, out _, limits with { MaxBins = 2 }));
        Assert.Equal(PartRefusal.None, PartAdmission.Check(tree, out _, limits with { MaxHoppers = 1 }));
        Assert.Equal(PartRefusal.TooManyHoppers, PartAdmission.Check(tree, out _, limits with { MaxHoppers = 0 }));
        Assert.Throws<InvalidDataException>(() => HullDesign.OfParts("Miner", HullClass.Ship, Vector3.One, tree, Content.Rules, limits with { MaxBins = 2 }));
    }

    public static TheoryData<string, string, string> BadCatalogues => new()
    {
        // A laser's figures outside what a block's laser is held to, and outside what the rock rules cut.
        { "miningLaser", "laser.range", "0" },
        { "miningLaser", "laser.range", "1001" },
        { "miningLaser", "laser.cutRadius", "0" },
        { "miningLaser", "laser.cutRadius", "2.5" },
        // Inside a laser's own bounds, but narrower than a scrape may be and than the bite.
        { "miningLaser", "laser.cutRadius", "0.1" },
        { "miningLaser", "laser.cutRadius", "0.2" },
        { "miningLaser", "laser.cutRate", "0" },
        { "miningLaser", "laser.power", "0" },
        { "miningLaser", "laser.gimbalDegrees", "90" },
        { "miningLaser", "laser.heatSeconds", "0.1" },
        { "miningLaser", "laser.coolSeconds", "4000" },
        { "miningLaser", "laser.unlockHeat", "1" },
        { "miningLaser", "laser", "null" },
        { "thruster", "laser", """{"range":60,"cutRadius":1,"cutRate":0.25,"power":6,"gimbalDegrees":40,"heatSeconds":20,"coolSeconds":15,"unlockHeat":0.3}""" },
        { "oreHopper", "hopper", "null" },
        { "oreBin", "hopper", """{"face":"up"}""" },
        { "oreBin", "figures.ore", "null" },
        { "oreBin", "figures.ore", """{"perStep":0}""" },
        { "oreBin", "figures.ore", """{"perStep":600000}""" },
        { "tank", "figures.ore", """{"perStep":5}""" },
    };

    [Theory]
    [MemberData(nameof(BadCatalogues))]
    public void ACatalogueThatGivesMiningDataToTheWrongPartOrOutsideItsBoundsIsRefused(string id, string path, string json)
    {
        var failure = Record.Exception(() => Variant(parts =>
        {
            var node = Entry(parts, id, "S");
            var keys = path.Split('.');
            for (var k = 0; k < keys.Length - 1; k++) node = node[keys[k]]!;
            var value = JsonNode.Parse(json);
            if (value is null) node.AsObject().Remove(keys[^1]);
            else node[keys[^1]] = value;
        }));
        Assert.True(failure is InvalidDataException or System.Text.Json.JsonException, $"{id} {path} = {json}: {failure}");
    }

    [Fact]
    public void TheShippedCatalogueLoadsWithTheMinerAndEveryExampleShipKeepsToItsOwnKey()
    {
        Assert.Equal("Miner", Content.PartShip!.Name);
        Assert.Equal(32, Content.PartShip.Tree.Parts.Length);
        Assert.Equal("Skiff", GameContent.Load().PartShip!.Name);
        Assert.Equal("Freighter", GameContent.Load(AppPaths.Content(), GameContent.CargoShipKey).PartShip!.Name);

        // The example ship is no part of what both sides simulate from: the catalogue is.
        Assert.Equal(GameContent.Load().Identity, Content.Identity);
        Assert.Equal(GameContent.Load().SaveIdentity, Content.SaveIdentity);
    }
}
