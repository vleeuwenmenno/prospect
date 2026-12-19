using System.Numerics;
using System.Security.Cryptography;
using Brutal.Numerics;
using Prospect.Client.Render;
using Prospect.Client.World;
using Prospect.Game.Client;
using Prospect.Game.World;
using Xunit;
using static Prospect.Tests.PartShipSaveTests;

namespace Prospect.Tests;

/// <summary>Live emitters, their shared power bill and the shells a client draws for them.</summary>
public sealed class PartShipShieldTests(ITestOutputHelper output)
{
    private static readonly GameContent Content = PartShipRig.Shipped;

    [Fact]
    public void TwoEmittersShareOneRestartAndSpendOnlyWhatPropulsionLeft()
    {
        var parts = Content.PartShip!.Tree.Parts.ToArray();
        var battery = Array.FindIndex(parts, p => p.Type == "battery");
        parts[battery] = parts[battery] with { Type = "shield" };
        var bytes = HostileParts.Design(Content.Parts, parts);
        var design = DesignBytes.Decode(bytes, SHA256.HashData(bytes), Content, parts: true);
        var flight = design.Flight;
        Assert.Equal(3000f, flight.ShieldCapacity);
        Assert.Equal(75f, flight.ShieldRecharge);
        Assert.Equal(6f, flight.ShieldPower);
        Assert.Equal(27f, flight.ShieldRestartPower);
        Assert.Equal(0f, flight.EnergyStorage);
        Assert.Equal(4f, flight.IdlePower);
        using var hulls = new HullStore(1);
        var field = new HullField(hulls, [design]);
        hulls.Create(1, 0, design, default);
        ref var state = ref hulls.State(0);
        state.ShieldOffline = true;
        state.Shield = 0;
        field.BeginRound();
        field.Step(0, new FlightInput { ComputerOff = true });
        Assert.Equal(flight.ShieldRecharge * HullSim.Dt, state.Shield);
        Assert.Equal(27f, hulls.Info(0).Power.Shield, 4);
        Assert.Equal(0f, state.Energy);

        var alive = design.FullSet.ToArray();
        BlockSet.Remove(alive, battery);
        design.PartFigures(alive, default, out var one, out var sheet);
        Assert.Equal(1500f, sheet.ShieldCapacity);
        Assert.Equal(37.5f, one.ShieldRecharge);
        Assert.Equal(3f, one.ShieldPower);
        Assert.Equal(13.5f, one.ShieldRestartPower);
        var available = one.ShieldRestartPower * HullSim.Dt / 2;
        var power = default(PowerFlow);
        var before = state.Shield;
        FlightModel.Recharge(ref state, one, HullSim.Dt, ref available, ref power);
        Assert.Equal(before + one.ShieldRecharge * HullSim.Dt / 2, state.Shield, 5);
        Assert.Equal(0, available, 6);
        Assert.Equal(one.ShieldRestartPower / 2, power.Shield, 4);
    }

    [Fact]
    public void BothClientsSeeTheBreakAndThePilotsPredictionAgreesThroughTheRestart()
    {
        using var rig = new PartShipRig(clients: 2, configure: PartShipRig.OpenSpace);
        var flight = rig.Design.Flight;
        var hull = rig.State.Hull;
        var body = rig.Field.Body(rig.Slot);
        Assert.False(HullSim.Damage(ref rig.State, flight, ref body, [1], 1, 1f));
        Assert.Equal(flight.ShieldCapacity - flight.CollisionShieldCost, rig.State.Shield);
        Assert.Equal(hull, rig.State.Hull);
        Assert.False(HullSim.Damage(ref rig.State, flight, ref body, [1], 1, rig.State.Shield / flight.CollisionShieldCost));
        Assert.Equal(hull, rig.State.Hull);
        Assert.True(rig.State.ShieldOffline);
        Assert.Equal(flight.ShieldDelay, rig.State.ShieldCooldown);
        rig.Step(20);
        Assert.True(rig.Seen(rig.Own, 1)!.Value.ShieldOffline);
        Assert.True(rig.View().ShieldOffline);
        Assert.Equal(0, rig.View().Power.Shield);
        rig.Reset();
        var predicted = new Dictionary<long, HullState>();
        int compared = 0, restarting = 0, online = 0;
        for (var tick = 0; tick < 1500; tick++)
        {
            rig.Step();
            if (predicted.TryGetValue(rig.Tick - 1, out var earlier))
            {
                Assert.Equal(earlier.Shield, rig.State.Shield);
                Assert.Equal(earlier.ShieldCooldown, rig.State.ShieldCooldown);
                Assert.Equal(earlier.ShieldOffline, rig.State.ShieldOffline);
                Assert.Equal(earlier.Energy, rig.State.Energy);
                compared++;
            }
            predicted[rig.PredictedTick] = rig.Near.State(0);
            if (rig.State.ShieldCooldown > 0)
            {
                Assert.Equal(0f, rig.State.Shield);
                Assert.Equal(0f, rig.Info.Power.Shield);
            }
            else if (rig.State.ShieldOffline)
            {
                Assert.Equal(flight.ShieldRestartPower, rig.Info.Power.Shield, 4);
                Assert.True(rig.State.Shield < flight.ShieldCapacity * flight.ShieldRestartFraction);
                restarting++;
            }
            else if (++online > 1)
                Assert.Equal(flight.ShieldPower, rig.Info.Power.Shield, 4);
        }
        Assert.True(compared > 1450 && restarting > 550 && online > 300);
        Assert.False(rig.Seen(rig.Own, 1)!.Value.ShieldOffline);
        Assert.Equal(flight.ShieldPower, rig.View().Power.Shield, 3);
        rig.AssertNeverCorrected("restart");
        output.WriteLine($"{compared} predictions, {restarting} restarting, {online} online. {rig.Figures}");
    }

    [Theory]
    [InlineData("shield")]
    [InlineData("serviceBay")]
    public void LosingTheEmitterOrItsBayDropsTheShieldEvenOnASeparatedBranch(string role)
    {
        using var rig = new PartShipRig(clients: 2, configure: PartShipRig.OpenSpace);
        var emitter = PartOf(rig.Design, "shield");
        var part = role == "shield" ? emitter : rig.Design.Parts!.Parts[emitter].Parent;
        Assert.True(rig.Hulls.BlockStates.Hit(rig.Info.BlockState, part, 1e9f));
        rig.Info.DamageTick = rig.Tick;
        rig.Step();
        Assert.Equal(0, rig.State.Shield);
        Assert.Equal(0, rig.Hulls.Flight(rig.Slot).ShieldCapacity);
        rig.Step(30);
        Assert.Equal(0, rig.View().Stats.ShieldCapacity);
        Assert.Equal(0, rig.Seen(rig.Own, 1)!.Value.Stats.ShieldCapacity);
        if (part != emitter)
        {
            var wreck = Enumerable.Range(0, rig.Hulls.Slots).Single(i => rig.Hulls.IsAliveAt(i)
                && rig.Hulls.Info(i).Wreck && BlockSet.Has(rig.Hulls.Blocks(i), emitter));
            Assert.Equal(0, rig.Hulls.Flight(wreck).ShieldCapacity);
            Assert.Equal(0, rig.Hulls.State(wreck).Shield);
            Assert.Equal(0, rig.Hulls.Info(wreck).Power.Shield);
            var seen = rig.Snap(1).Hulls.Take(rig.Snap(1).HullCount).Single(h => (h.Id & 65535) == wreck);
            Assert.Equal(0, seen.Stats.ShieldCapacity);

            // The whole sheet a client reads is an inert hull's, as the figures the server flies the piece by are:
            // the emitter in it draws nothing and recharges nothing, and nothing of it pushes, turns or stores.
            ref readonly var inert = ref rig.Hulls.Flight(wreck);
            Assert.True(inert.Wreck);
            Assert.Equal((inert.ShieldRecharge, inert.PowerRequired, inert.PowerGenerated, inert.EnergyStorage),
                (seen.Stats.ShieldRecharge, seen.Stats.PowerRequired, seen.Stats.PowerGenerated, seen.Stats.EnergyStorage));
            Assert.Equal((0f, 0f, 0f, 0f), (seen.Stats.ShieldRecharge, seen.Stats.PowerRequired, seen.Stats.PowerGenerated, seen.Stats.EnergyStorage));
            Assert.Equal((0f, 0f, Vector3.Zero), (seen.Stats.Acceleration, seen.Stats.MaxSpeed, seen.Stats.TurnRate));
            Assert.Equal(inert.Mass, seen.Stats.Mass, 3);
            Assert.True(seen.Stats.HullPoints > 0 && seen.Stats.Blocks > 0);
        }
        rig.Reset();
        rig.Fly(new PlayerControls { Forward = 1 }, 90);
        rig.AssertNeverCorrected("after emitter loss");
    }

    [Fact]
    public void EvenAnUnshieldedDesignMustFitItsIntactShell()
    {
        var tree = PartShieldCostProbe.LimitTree("spineS");
        var limits = Content.Blocks.Limits with { SurfaceIndices = 3 };
        var error = Assert.Throws<InvalidDataException>(() => HullDesign.OfParts("Spine", HullClass.Ship, Vector3.One, tree, Content.Rules, limits));
        Assert.Contains("shield", error.Message);
    }

    [Fact]
    public void ChangingGridOrWorkLimitCannotReuseAnEarlierAdmission()
    {
        using var files = new ContentCopy();
        var parts = "parts/industrial.json";
        var json = System.Text.Json.Nodes.JsonNode.Parse(files.Read(parts))!;
        var grid = json["shieldGrid"]!;
        grid["steps"] = new System.Text.Json.Nodes.JsonArray(2);
        files.Write(parts, json.ToJsonString());
        var coarse = files.Load().WithPartShip().Designs[^1];
        Assert.Equal(2f, coarse.ShellStep);
        Assert.True(GeometryAdmission.Shell(coarse));
        Assert.NotEmpty(coarse.IntactShell.ToArray());
        grid["tiles"] = 1;
        files.Write(parts, json.ToJsonString());
        var tight = files.Load();
        Assert.Contains("tiles", Assert.Throws<InvalidDataException>(() => tight.WithPartShip()).Message);
        grid["steps"] = new System.Text.Json.Nodes.JsonArray(1, 0.5);
        files.Write(parts, json.ToJsonString());
        Assert.Throws<InvalidDataException>(() => files.Load());
    }

    [Fact]
    public void DamageUsesTheIntactGridAndTheWarmDrawTakesNoMemory()
    {
        var ship = Content.WithPartShip().Designs[^1];
        Assert.Equal(Content.Blocks.Limits.Shield, ship.ShellShape);
        Assert.Equal(1f / 3, ship.ShellStep);
        // As the client's mesh worker does before a hull of the design is drawn.
        Assert.True(GeometryAdmission.Shell(ship));
        var shields = new ShieldVisuals(ShieldLook.Load());
        var draws = new ShieldDraw[1];
        var instances = new ShieldInstance[1];
        var vertices = new MeshVertex[ShieldVisuals.ShellVertices];
        var indices = new ushort[ShieldVisuals.ShellIndices];
        HullDesign[] designs = [ship];
        var blocks = ship.FullSet.ToArray();
        HullView[] views = [new() { Id = 1, Orientation = Quaternion.Identity, Blocks = blocks, Stats = ship.Stats, Shield = 1500 }];
        long frame = 0;
        void Draw()
        {
            shields.Update(views, designs, ++frame, HullSim.Dt);
            shields.Begin(draws);
            shields.Add(1, Vector3.Zero, Quaternion.Identity, 1, 1, instances, vertices, indices);
        }
        Draw();
        Assert.Equal(ship.IntactIndices.Length, shields.Draws[0].IndexCount);
        BlockSet.Remove(blocks, PartOf(ship, "engine"));
        views[0].Revision++;
        Draw();
        Assert.InRange(shields.Draws[0].IndexCount, 1, ship.IntactIndices.Length - 1);
        ExhaustCapsule[] sources = [new(1, new Vector3(0, 0, -6), Vector3.UnitZ, 8, 0.2f, 1, Vector3.One)];
        PlumeInstance[] plumes = [new()
        {
            ExitRadius = new float4(0, 0, 0, 0.2f),
            AxisLength = new float4(0, 0, 1, 8),
            EdgeKind = new float4(1, 1, 1, 2),
            Shape = new float4(1, 0, 0, 0),
            Flow = new float4(-1, 10, 1, 1),
        }];
        var splash = new float4[ShieldExhaust.VectorsPerShield];
        void Contact() => ShieldExhaust.Apply(sources, plumes, shields.Draws, shields.ExhaustInstances,
            shields.ExhaustVertices, shields.ExhaustIndices, splash, 1, shields.Bounds);
        Contact();
        Assert.Equal(0, splash[0].X);
        sources[0] = sources[0] with { Hull = 2 };
        Contact();
        Assert.Equal(1, splash[0].X);
        var probe = new AllocationProbe();
        for (int i = 0; i < 50; i++)
            while (probe.Measuring())
            {
                Draw();
                Contact();
            }
        Assert.Equal(0, probe.Bytes);
    }

    [Fact]
    public void ARayIsAskedOnlyAboutTheGroupsOfTrianglesItCanMeetAndItsAnswerIsTheSame()
    {
        var content = Content.WithPartShip();
        foreach (var ship in new[] { content.Designs[^1], content.Pod })
        {
            Assert.True(GeometryAdmission.Shell(ship) || ship.Parts is null);
            var shields = new ShieldVisuals(ShieldLook.Load());
            var draws = new ShieldDraw[1];
            var instances = new ShieldInstance[1];
            var vertices = new MeshVertex[ShieldVisuals.ShellVertices];
            var indices = new ushort[ShieldVisuals.ShellIndices];
            HullView[] views = [new() { Id = 1, Orientation = Quaternion.Identity, Blocks = ship.FullSet.ToArray(), Stats = ship.Stats, Shield = 1500 }];
            shields.Update(views, [ship], 1, HullSim.Dt);
            shields.Begin(draws);
            shields.Add(1, Vector3.Zero, Quaternion.Identity, 1, 1, instances, vertices, indices);
            var draw = shields.Draws[0];
            Assert.Equal((draw.BoundsCount + ShieldVisuals.ExhaustParentGroups - 1) / ShieldVisuals.ExhaustParentGroups, draw.ParentCount);

            // Every group lies inside the bound it shares, so a ray that misses that bound misses the group.
            for (var g = 0; g < draw.BoundsCount; g++)
            {
                var group = shields.Bounds[draw.BoundsOffset + g];
                var parent = shields.Bounds[draw.ParentOffset + g / ShieldVisuals.ExhaustParentGroups];
                Assert.Equal(parent.Min, Vector3.Min(parent.Min, group.Min));
                Assert.Equal(parent.Max, Vector3.Max(parent.Max, group.Max));
            }

            // Rays of another hull's plumes from all round, through the hull and past it: with the shared bounds and
            // without them, the same plumes are cut at the same planes and the same splashes are kept, to the bit.
            const int rays = 256;
            var random = new Random(84);
            var sources = new ExhaustCapsule[rays];
            for (var i = 0; i < rays; i++)
            {
                var from = Vector3.Normalize(new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f));
                var aside = Vector3.Normalize(Vector3.Cross(from, new Vector3(0.3f, 1f, 0.2f))) * (random.NextSingle() * draw.Radius);
                sources[i] = new ExhaustCapsule(2, from * (draw.Radius + 2f) + aside, i % 7 == 0 ? Vector3.UnitX : -from, draw.Radius * 2f + 4f, 0.2f, 1, Vector3.One);
            }

            PlumeInstance[] Cut(ReadOnlySpan<ShieldDraw> shells, float4[] splash)
            {
                var plumes = new PlumeInstance[rays];
                for (var i = 0; i < rays; i++)
                    plumes[i] = new PlumeInstance
                    {
                        ExitRadius = new float4(0, 0, 0, 0.2f),
                        AxisLength = new float4(0, 0, 1, sources[i].Length),
                        EdgeKind = new float4(1, 1, 1, 2),
                        Shape = new float4(1, 0, 0, 0),
                        Flow = new float4(-1, 10, 1, 1),
                    };
                // A ray at a time, so the frame's budget of triangles ends no search.
                for (var i = 0; i < rays; i++)
                    ShieldExhaust.Apply(sources.AsSpan(i, 1), plumes.AsSpan(i, 1), shells, shields.ExhaustInstances, shields.ExhaustVertices, shields.ExhaustIndices, splash, 1, shields.Bounds);
                return plumes;
            }

            var with = new float4[ShieldExhaust.VectorsPerShield];
            var without = new float4[ShieldExhaust.VectorsPerShield];
            var quick = Cut(shields.Draws, with);
            var plain = Cut([draw with { ParentCount = 0 }], without);
            var cut = 0;
            for (var i = 0; i < rays; i++)
            {
                Assert.Equal(plain[i].ShieldClip, quick[i].ShieldClip);
                cut += quick[i].ShieldClip != default ? 1 : 0;
            }

            Assert.Equal(without, with);
            Assert.InRange(cut, rays / 8, rays - rays / 8);
        }
    }

    [Fact]
    public void AWrecksSheetIsAnInertHullsWhateverItsPartsOrBlocksCouldDo()
    {
        var content = Content.WithPartShip();
        foreach (var ship in new[] { content.Designs[^1], content.Pod })
        {
            var whole = ship.Stats;
            Assert.True(whole.ShieldCapacity > 0 && whole.PowerRequired > 0 && whole.PowerGenerated > 0 && whole.Acceleration > 0);
            var flight = ship.Flight;
            flight.MakeWreck();
            var sheet = whole;
            sheet.MakeWreck();

            // Every figure the sheet shares with the figures a wreck is flown by reads the same: nothing.
            Assert.Equal((flight.ShieldCapacity, flight.ShieldRecharge, flight.PowerRequired, flight.PowerGenerated, flight.EnergyStorage),
                (sheet.ShieldCapacity, sheet.ShieldRecharge, sheet.PowerRequired, sheet.PowerGenerated, sheet.EnergyStorage));
            Assert.Equal((0f, 0f, 0f, 0f, 0f), (sheet.ShieldCapacity, sheet.ShieldRecharge, sheet.PowerRequired, sheet.PowerGenerated, sheet.EnergyStorage));
            Assert.Equal((0f, 0f, 0f, 0f, 0f), (sheet.Acceleration, sheet.Deceleration, sheet.LateralAcceleration, sheet.MaxSpeed, sheet.BoostMaxSpeed));
            Assert.Equal(Vector3.Zero, sheet.TurnRate);
            Assert.Equal((FtlKind.None, 0f, 0f, 0f), (sheet.Ftl, sheet.FtlEnergy, sheet.FtlPower, sheet.FtlMaxDistance));
            Assert.Equal(default, sheet.GasScanner);
            Assert.Equal(default, sheet.AsteroidScanner);
            Assert.Equal(default, sheet.AsteroidLocator);

            // What is left of the hull stays on it.
            Assert.Equal((whole.HullPoints, whole.Mass, whole.Size, whole.Blocks, whole.FuelCapacity, whole.CargoHold),
                (sheet.HullPoints, sheet.Mass, sheet.Size, sheet.Blocks, sheet.FuelCapacity, sheet.CargoHold));
        }
    }
}
