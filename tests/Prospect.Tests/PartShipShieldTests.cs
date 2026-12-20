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
        var design = DesignBytes.Decode(bytes, SHA256.HashData(bytes), Content);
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
        var limits = Content.ShipRules.Limits with { SurfaceIndices = 3 };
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
        // The shipped escape drone is a shielded ship of parts the content admits as it loads: a work limit it no
        // longer fits refuses the content itself, though the coarse load above admitted the same drone.
        Assert.Contains("tiles", Assert.Throws<InvalidDataException>(() => files.Load()).Message);
        grid["steps"] = new System.Text.Json.Nodes.JsonArray(1, 0.5);
        files.Write(parts, json.ToJsonString());
        Assert.Throws<InvalidDataException>(() => files.Load());
    }

    [Fact]
    public void DamageUsesTheIntactGridAndTheWarmDrawTakesNoMemory()
    {
        var ship = Content.WithPartShip().Designs[^1];
        Assert.Equal(Content.ShipRules.Limits.Shield, ship.ShellShape);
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
        foreach (var ship in new[] { content.Designs[^1], content.Designs[content.DroneDesign] })
        {
            Assert.True(GeometryAdmission.Shell(ship));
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
    public void AWrecksSheetIsAnInertHullsWhateverItsPartsCouldDo()
    {
        var content = Content.WithPartShip();
        foreach (var ship in new[] { content.Designs[^1], content.Designs[content.DroneDesign] })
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

    [Theory]
    [InlineData(0.25f)]
    [InlineData(2f)]
    [InlineData(4f)]
    public void TheWorldsRechargeSettingScalesAPartShipsRateAndBothDrawsTogether(float factor)
    {
        var plain = Content.WithPartShip().Designs[^1];
        var world = Content.WithSettings(Content.SettingCatalog.Build(null, [FormattableString.Invariant($"shieldRecharge={factor}")])).WithPartShip();
        var ship = world.Designs[^1];
        var (before, after) = (plain.Flight, ship.Flight);
        Assert.True(before.ShieldRecharge > 0 && before.ShieldPower > 0 && before.ShieldRestartPower > before.ShieldPower);
        Assert.Equal(before.ShieldRecharge * factor, after.ShieldRecharge, 3);
        Assert.Equal(before.ShieldPower * factor, after.ShieldPower, 3);
        Assert.Equal(before.ShieldRestartPower * factor, after.ShieldRestartPower, 3);
        Assert.Equal(before.ShieldRecharge * factor, ship.Stats.ShieldRecharge, 3);

        // A point of shield costs what it did: the setting changes how fast, not how dear.
        Assert.Equal(before.ShieldPower / before.ShieldRecharge, after.ShieldPower / after.ShieldRecharge, 5);
        Assert.Equal(before.ShieldRestartPower / before.ShieldRecharge, after.ShieldRestartPower / after.ShieldRecharge, 4);

        // What it holds and how long it waits are not this setting's.
        Assert.Equal((before.ShieldCapacity, before.ShieldDelay, before.ShieldRestartFraction), (after.ShieldCapacity, after.ShieldDelay, after.ShieldRestartFraction));

        // And the step restores and bills by those figures, running and restarting.
        foreach (var offline in new[] { false, true })
        {
            using var hulls = new HullStore(1);
            var field = new HullField(hulls, [ship]);
            hulls.Create(1, 0, ship, default);
            ref var state = ref hulls.State(0);
            state.Shield = 0;
            state.ShieldOffline = offline;
            state.Energy = after.EnergyStorage;
            field.BeginRound();
            field.Step(0, new FlightInput { ComputerOff = true });
            Assert.Equal(after.ShieldRecharge * HullSim.Dt, state.Shield, 4);
            Assert.Equal(offline ? after.ShieldRestartPower : after.ShieldPower, hulls.Info(0).Power.Shield, 3);
        }
    }

    [Fact]
    public void ADamagedShellIsBuiltAtTheSpacingItsDesignWasAdmittedAt()
    {
        var ship = Content.WithPartShip().Designs[^1];
        Assert.True(GeometryAdmission.Shell(ship));
        var alive = ship.FullSet.ToArray();
        BlockSet.Remove(alive, PartOf(ship, "engine"));

        // The shell the spacing of admission gives for these parts, and the one twice as coarse: they differ, so
        // the count says which spacing a shell was built at.
        var builder = new PartShieldSurface();
        var vertices = new ShellVertex[ShieldVisuals.ShellVertices];
        var indices = new ushort[ShieldVisuals.ShellIndices];
        var grid = ship.Parts!.Catalog.ShieldGrid;
        var coarse = builder.Build(ship.Colliders.Span, alive, ship.ShellShape, vertices, indices, out var coarseIndices, ship.ShellStep * 2, grid, admitted: true);
        Assert.Equal(ship.ShellStep * 2, builder.Step);
        var admitted = builder.Build(ship.Colliders.Span, alive, ship.ShellShape, vertices, indices, out var admittedIndices, ship.ShellStep, grid, admitted: true);
        Assert.Equal(ship.ShellStep, builder.Step);
        Assert.True(coarse > 0 && admitted > coarse * 2 && admittedIndices > coarseIndices * 2);

        // What the damage worker hands the drawn hull is that shell, vertex for vertex.
        var shields = new ShieldVisuals(ShieldLook.Load());
        var draws = new ShieldDraw[1];
        var instances = new ShieldInstance[1];
        var drawn = new MeshVertex[ShieldVisuals.ShellVertices];
        var drawnIndices = new ushort[ShieldVisuals.ShellIndices];
        HullView[] views = [new() { Id = 1, Orientation = Quaternion.Identity, Blocks = alive, Revision = 1, Stats = ship.Stats, Shield = 1500 }];
        shields.Update(views, [ship], 1, HullSim.Dt);
        shields.Begin(draws);
        shields.Add(1, Vector3.Zero, Quaternion.Identity, 1, 1, instances, drawn, drawnIndices);
        Assert.Equal(1, shields.Builds);
        Assert.Equal((admitted, admittedIndices), (shields.Draws[0].VertexCount, shields.Draws[0].IndexCount));
        var shell = System.Runtime.InteropServices.MemoryMarshal.Cast<MeshVertex, ShellVertex>(drawn.AsSpan(0, admitted));
        for (var i = 0; i < admitted; i++)
            Assert.Equal(vertices[i].Position, shell[i].Position);
        Assert.True(indices.AsSpan(0, admittedIndices).SequenceEqual(drawnIndices.AsSpan(0, admittedIndices)));
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1.6f)]
    public void ThePartShellsSphereHoldsEveryVertexOfItHoweverCoarseItsGrid(float stretch)
    {
        // On a coarse grid the shell stands off the hull by more than the margin a block ship's sphere allows for.
        // Another ship's plume asks the sphere first: one that left a tip of the shell out would let the plume
        // through it there.
        using var files = new ContentCopy();
        var parts = "parts/industrial.json";
        var json = System.Text.Json.Nodes.JsonNode.Parse(files.Read(parts))!;
        json["shieldGrid"]!["steps"] = new System.Text.Json.Nodes.JsonArray(4);
        files.Write(parts, json.ToJsonString());
        var ship = files.Load().WithPartShip().Designs[^1];
        Assert.Equal(4f, ship.ShellStep);
        Assert.True(GeometryAdmission.Shell(ship));

        var shields = new ShieldVisuals(ShieldLook.Load());
        var draws = new ShieldDraw[1];
        var instances = new ShieldInstance[1];
        var vertices = new MeshVertex[ShieldVisuals.ShellVertices];
        var indices = new ushort[ShieldVisuals.ShellIndices];
        HullView[] views = [new() { Id = 1, Orientation = Quaternion.Identity, Blocks = ship.FullSet.ToArray(), Stats = ship.Stats, Shield = 1500 }];
        shields.Update(views, [ship], 1, HullSim.Dt);
        shields.Begin(draws);
        shields.Add(1, Vector3.Zero, Quaternion.Identity, stretch, 1, instances, vertices, indices);
        var draw = shields.Draws[0];
        var farthest = 0f;
        foreach (var vertex in ship.IntactShell.Span)
            farthest = Math.Max(farthest, vertex.Position.Length());

        // The sphere a block ship would get does not reach: this is the case the wider one is for.
        Assert.True(farthest > ship.Flight.Radius + 0.6f, $"{farthest} m against {ship.Flight.Radius + 0.6f} m");
        Assert.True(draw.Radius >= farthest * stretch, $"{draw.Radius} m against {farthest * stretch} m");
        // It is the bound of groups of triangles, not of single vertices, so it stands a little wide: never by a
        // group's own size more.
        Assert.True(draw.Radius < (farthest + 2f * ship.ShellStep) * stretch, $"{draw.Radius} m against {farthest * stretch} m");

        // A plume aimed at the farthest tip from outside is stopped by it.
        var tip = default(Vector3);
        foreach (var vertex in ship.IntactShell.Span)
            if (vertex.Position.Length() >= farthest) tip = vertex.Position;
        if (stretch == 1f)
        {
            var from = tip * 1.2f + Vector3.Normalize(tip) * 2f;
            var aim = Vector3.Normalize(tip * 0.98f - from);
            ExhaustCapsule[] sources = [new(2, from, aim, (tip * 0.98f - from).Length() + 1f, 0.2f, 1, Vector3.One)];
            PlumeInstance[] plumes = [new()
            {
                ExitRadius = new float4(0, 0, 0, 0.2f),
                AxisLength = new float4(0, 0, 1, sources[0].Length),
                EdgeKind = new float4(1, 1, 1, 2),
                Shape = new float4(1, 0, 0, 0),
                Flow = new float4(-1, 10, 1, 1),
            }];
            var splash = new float4[ShieldExhaust.VectorsPerShield];
            ShieldExhaust.Apply(sources, plumes, shields.Draws, shields.ExhaustInstances, shields.ExhaustVertices, shields.ExhaustIndices, splash, 1, shields.Bounds);
            Assert.NotEqual(default, plumes[0].ShieldClip);
        }
    }

    [Fact]
    public void APartHullWithNoEmitterLeftHoldsNoChargeWhoeverStepsIt()
    {
        // A copy a client flies forward is handed a state from one moment and the parts of another: a charge the
        // hull had before it lost its emitter. The field's own step clamps it when it reads the hull's figures; a
        // hull aged outside a round is not refitted first, and its step must leave no charge on a hull that has no
        // shield, as the server's hull has none.
        var ship = Content.WithPartShip().Designs[^1];
        using var hulls = new HullStore(1);
        var field = new HullField(hulls, [ship]);
        hulls.Create(1, 0, ship, default);
        hulls.BlockStates.Lose(hulls.Info(0).BlockState, PartOf(ship, "shield"));
        ref var state = ref hulls.State(0);
        state.Shield = 900f;
        state.ShieldOffline = true;
        field.AgeParts(0, new FlightInput { Dampeners = true }, 1);
        Assert.Equal(0f, hulls.Flight(0).ShieldCapacity);
        Assert.Equal(0f, state.Shield);
        Assert.False(state.ShieldOffline);
        Assert.Equal(0f, hulls.Flight(0).ShieldRecharge);
    }
}
