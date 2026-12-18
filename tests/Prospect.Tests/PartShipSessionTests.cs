using System.Numerics;
using Prospect.Engine.Net;
using Prospect.Engine.Time;
using Prospect.Game.Client;
using Prospect.Game.Persistence;
using Prospect.Game.Protocol;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// A ship built of parts as a hull in a real session (docs/roadmap/ships-rework.md, "Into play: stages", stage one):
/// the server makes it and flies it, a client is sent its design, predicts it with the same step and is corrected by
/// snapshots, and another client sees it.
/// </summary>
public sealed class PartShipSessionTests(ITestOutputHelper output)
{
    [Fact]
    public void AServerAndAPredictingClientAgreeOnAPartShipThroughALongManoeuvre()
    {
        using var rig = new PartShipRig();
        Assert.NotNull(rig.Design.Parts);
        Assert.Equal(rig.Design.Parts!.Parts.Length, rig.Design.BlockCount);

        var start = rig.State.Position;
        rig.Fly(default, 300);
        rig.AssertNeverCorrected("at rest");
        Assert.Equal(start, rig.State.Position);

        rig.Fly(new PlayerControls { Forward = 1 }, 240);
        var speed = rig.State.Velocity.Length();
        Assert.True(speed > 5f, $"the engine pushed the ship to {speed:0.0} m/s");
        rig.Fly(default, 300);
        rig.Fly(new PlayerControls { Forward = -1 }, 240);
        rig.Fly(default, 300);
        rig.AssertNeverCorrected("forward, back and braking");
        output.WriteLine($"thrust: {rig.Figures}");

        rig.Fly(new PlayerControls { Forward = 1, Boost = true }, 150);
        rig.Fly(new PlayerControls { Forward = -1, Boost = true }, 150);
        rig.Fly(default, 420);
        rig.AssertNeverCorrected("boosting");
        rig.Fly(new PlayerControls { Strafe = 1 }, 150);
        rig.Fly(new PlayerControls { Strafe = -1 }, 150);
        rig.Fly(new PlayerControls { Vertical = 1 }, 150);
        rig.Fly(new PlayerControls { Vertical = -1 }, 150);
        rig.Fly(default, 300);
        rig.AssertNeverCorrected("sideways, up and down");
        rig.Fly(new PlayerControls { Roll = 1 }, 150);
        rig.Fly(new PlayerControls { Align = true, Aim = rig.Aim(1.2f, 0.3f) }, 240);
        rig.Fly(new PlayerControls { Align = true, Aim = rig.Aim(-2.2f, -0.4f), Forward = 1 }, 180);
        rig.Fly(new PlayerControls { Align = true, Aim = rig.Aim(3f, 0.2f), Forward = 1 }, 180);
        rig.Fly(default, 360);
        rig.AssertNeverCorrected("rolling and swinging onto the view");
        Assert.Equal(0, rig.Contacts);
        output.WriteLine($"whole manoeuvre: {rig.Figures}");
    }

    [Fact]
    public void AKnockOnlyTheServerKnowsOfIsCorrectedAndThenTheTwoAgreeAgain()
    {
        using var rig = new PartShipRig();
        rig.Fly(new PlayerControls { Forward = 1 }, 120);
        rig.AssertNeverCorrected("before the knock");

        // What a client cannot have predicted: the hull thrown sideways and set turning, and half a tank gone.
        rig.State.Velocity += new Vector3(4f, 1f, 0f);
        rig.State.AngularVelocity += new Vector3(0f, 0.2f, 0f);
        var tanks = rig.Hulls.BlockStates.TankLevels(rig.Info.BlockState);
        var kept = tanks[0] * 0.5;
        tanks[0] = kept;
        rig.Reset();
        rig.Fly(new PlayerControls { Forward = 1 }, 12);
        output.WriteLine($"the knock: {rig.Figures}");
        Assert.True(rig.Corrected >= 1, "a snapshot corrected the hull");
        Assert.True(rig.Velocity > 2f && rig.Spin > 0.1f, $"the correction was the knock: {rig.Figures}");

        // From then on the client flies the hull the server has, with the fuel it has now: lighter, so quicker.
        rig.Reset();
        rig.Fly(new PlayerControls { Forward = 1 }, 180);
        rig.Fly(new PlayerControls { Roll = 1, Strafe = -1 }, 180);
        rig.Fly(new PlayerControls { Align = true, Aim = rig.Aim(-1.4f, 0.5f) }, 240);
        rig.Fly(default, 420);
        rig.AssertNeverCorrected("after the knock");
        output.WriteLine($"after it: {rig.Figures}");

        // What the client shows of the tanks is what the server holds, less what the ticks it runs ahead burn.
        var served = rig.Hulls.BlockStates.Tanks(rig.Info.BlockState);
        var shown = rig.View().Tanks.Span;
        Assert.Equal(served.Length, shown.Length);
        for (var i = 0; i < served.Length; i++) Assert.InRange(shown[i], (float)served[i] - 5f, (float)served[i]);
        Assert.True(served[0] < kept, "the engine burned from the tank that was halved");
    }

    [Fact]
    public void APartShipStrikesARockOnTheServerAndTheClientAndFliesOnAgreed()
    {
        using var rig = new PartShipRig();
        var rocks = MiningFixtures.Field<RockField>(rig.Server, "_rocks");
        var spawn = MiningFixtures.Field<SectorCoord>(rig.Server, "_spawnSector");
        var sector = rocks.Sector(spawn);
        Assert.True(sector.AsteroidCount > 0, "the home sector has rocks");
        var largest = 0;
        for (var i = 1; i < sector.AsteroidCount; i++)
            if (sector.Asteroids[i].Radius > sector.Asteroids[largest].Radius) largest = i;
        var rock = sector.Asteroids[largest];
        var centre = PartShipRig.Shipped.Galaxy.CenterOf(spawn) + rock.LocalPosition;
        var up = Vector3.UnitY;
        var surface = MiningFixtures.Surface(rock, up);

        // Level above the rock, fifteen metres clear of it, falling at eight metres a second and thrusting down.
        rig.State.Orientation = Quaternion.Identity;
        rig.State.AngularVelocity = Vector3.Zero;
        rig.State.Position = centre + up * (surface + 15f + rig.Design.Flight.Radius * 0.2f);
        rig.State.Velocity = -up * 8f;
        var hull = rig.State.Hull;
        var parts = BlockSet.Count(rig.Hulls.Blocks(rig.Slot));
        var deepest = double.MaxValue;
        var struck = -1L;
        for (var n = 0; n < 360; n++)
        {
            rig.Fly(new PlayerControls { Vertical = n < 120 ? -1 : 1 }, 1);
            Assert.True(rig.Hulls.IsAliveAt(rig.Slot), "the ship outlives an eight metre a second touch");
            deepest = Math.Min(deepest, (rig.State.Position - centre).Length - surface);
            if (struck < 0 && rig.State.Hull < hull) struck = n;
        }

        Assert.True(struck >= 0, "the rock stopped the hull and it cost hit points");
        Assert.True(deepest > 0, $"no part's pivot went under the rock: {deepest:0.00} m");
        Assert.True(Vector3.Dot(rig.State.Velocity, up) > 0f, "the hull left the rock again");
        output.WriteLine($"rock: struck after {struck} ticks, {hull - rig.State.Hull:0.0} of {hull:0} hit points lost, {parts - BlockSet.Count(rig.Hulls.Blocks(rig.Slot))} of {parts} parts lost, nearest {deepest:0.00} m; {rig.Figures}");

        // Clear of the rock both sides fly the same hull again, with the parts it has left.
        rig.Fly(new PlayerControls { Vertical = 1 }, 120);
        rig.Fly(default, 240);
        rig.Reset();
        rig.Fly(new PlayerControls { Forward = 1 }, 180);
        rig.Fly(new PlayerControls { Roll = -1 }, 120);
        rig.Fly(default, 300);
        rig.AssertNeverCorrected("after the rock");
        Assert.Equal(rig.Hulls.Blocks(rig.Slot).ToArray(), rig.View().Blocks.ToArray());
        Assert.Equal(rig.State.Hull, rig.View().Hull);
    }

    [Fact]
    public void APartShipAndABlockShipStrikeEachOtherAndBothClientsSeeIt()
    {
        using var rig = new PartShipRig(configure: (clock, players) => new ServerConfig { MaxPlayers = players, Clock = clock, PartShips = true, ScriptedEscorts = 1 });
        var escort = rig.Escort();
        var other = rig.Hulls.HandleAt(escort).Packed;
        Assert.Null(rig.Field.Designs[rig.Hulls.Info(escort).Design].Parts);

        // The block ship is set at rest beside the part ship's middle, a gap of ten metres between their spheres'
        // nearest boxes at most, and the part ship is thrown at it and thrusts that way.
        var right = Vector3.Transform(Vector3.UnitX, rig.State.Orientation);
        var middle = rig.State.Position + Vector3.Transform(rig.Hulls.Flight(rig.Slot).CenterOfMass, rig.State.Orientation);
        rig.Hulls.State(escort).Position = middle + right * 18f;
        rig.Hulls.State(escort).Velocity = Vector3.Zero;
        rig.State.Velocity = right * 5f;
        rig.Step(6);
        rig.Reset();
        var placed = rig.Hulls.State(escort).Position;
        var pushed = 0f;
        for (var n = 0; n < 420 && (rig.Contacts == 0 || n < 30); n++)
        {
            rig.Fly(new PlayerControls { Strafe = 1 }, 1);
            pushed = Math.Max(pushed, Vector3.Dot(rig.Hulls.State(escort).Velocity, right));
        }

        Assert.True(rig.Contacts > 0, "the two hulls touched");
        for (var n = 0; n < 30; n++)
        {
            rig.Fly(new PlayerControls { Strafe = 1 }, 1);
            pushed = Math.Max(pushed, Vector3.Dot(rig.Hulls.State(escort).Velocity, right));
        }

        // An unpiloted hull brakes itself, so it is the push at its strongest and the way it was moved that tell.
        Assert.True(pushed > 0.2f, $"the block ship was pushed away at {pushed:0.00} m/s");
        Assert.True((rig.Hulls.State(escort).Position - placed).Length > 0.05, "and moved from where it lay");
        Assert.True(Vector3.Dot(rig.State.Velocity, right) < 5f, "and the part ship gave up speed for it");
        Assert.True(rig.Hulls.IsAliveAt(rig.Slot) && rig.Hulls.IsAliveAt(escort));
        output.WriteLine($"block ship: {rig.Contacts} contact ticks, pushed to {pushed:0.00} m/s, part ship at {Vector3.Dot(rig.State.Velocity, right):0.00} m/s; {rig.Figures}");

        // The pilot's client shows the block ship moving as the server has it.
        rig.Fly(new PlayerControls { Strafe = -1 }, 240);
        rig.Fly(default, 300);
        var seen = rig.Seen(other);
        Assert.NotNull(seen);
        Assert.True((seen.Value.Position - rig.Hulls.State(escort).Position).Length < 0.5, "the client has the block ship where the server has it");

        // And apart again the part ship is predicted as before.
        rig.Reset();
        rig.Fly(new PlayerControls { Forward = 1 }, 180);
        rig.Fly(default, 300);
        rig.AssertNeverCorrected("after the block ship");
    }

    [Fact]
    public void TwoPlayersPartShipsStrikeEachOtherAndBothFlyOnAgreed()
    {
        using var rig = new PartShipRig(clients: 2);
        var otherId = rig.View(1).Id;
        var other = (int)(otherId & 0xFFFF);
        Assert.NotNull(rig.Field.Designs[rig.Hulls.Info(other).Design].Parts);

        // The second player's ship is set at rest alongside the first's, a few metres of space between their sides,
        // and the first is thrown at it and thrusts that way: hidden boxes against hidden boxes.
        var right = Vector3.Transform(Vector3.UnitX, rig.State.Orientation);
        rig.Hulls.State(other).Orientation = rig.State.Orientation;
        rig.Hulls.State(other).Position = rig.State.Position + right * 12f;
        rig.Hulls.State(other).Velocity = Vector3.Zero;
        rig.Hulls.State(other).AngularVelocity = Vector3.Zero;
        rig.State.Velocity = right * 5f;
        rig.Step(6);
        rig.Reset();
        var points = rig.State.Hull + rig.Hulls.State(other).Hull;
        var placed = rig.Hulls.State(other).Position;
        var pushed = 0f;
        for (var n = 0; n < 420 && (rig.Contacts == 0 || n < 30); n++)
        {
            rig.Fly(new PlayerControls { Strafe = 1 }, 1);
            pushed = Math.Max(pushed, Vector3.Dot(rig.Hulls.State(other).Velocity, right));
        }

        Assert.True(rig.Contacts > 0, "the two part ships touched");
        for (var n = 0; n < 30; n++)
        {
            rig.Fly(new PlayerControls { Strafe = 1 }, 1);
            pushed = Math.Max(pushed, Vector3.Dot(rig.Hulls.State(other).Velocity, right));
        }

        Assert.True(pushed > 0.2f, $"the other ship was pushed away at {pushed:0.00} m/s");
        Assert.True((rig.Hulls.State(other).Position - placed).Length > 0.05, "and moved from where it lay");
        Assert.True(Vector3.Dot(rig.State.Velocity, right) < 5f, "and the first gave up speed for it");
        Assert.True(rig.Hulls.IsAliveAt(rig.Slot) && rig.Hulls.IsAliveAt(other));
        var lost = points - rig.State.Hull - rig.Hulls.State(other).Hull;
        output.WriteLine($"part ship on part ship: {rig.Contacts} contact ticks, pushed to {pushed:0.00} m/s, {lost:0.0} hit points lost between them; {rig.Figures}");

        // Apart again and at rest, each client has both ships where the server has them, and flies on uncorrected.
        rig.Fly(new PlayerControls { Strafe = -1 }, 240);
        rig.Fly(default, 600);
        for (var client = 0; client < 2; client++)
        {
            foreach (var id in new[] { rig.Own, otherId })
            {
                var seen = rig.Seen(id, client);
                Assert.NotNull(seen);
                var off = (seen.Value.Position - rig.Hulls.State((int)(id & 0xFFFF)).Position).Length;
                Assert.True(off < 0.5, $"client {client} shows hull {id & 0xFFFF} {off:0.00} m from where the server has it");
                Assert.Equal(rig.Hulls.State((int)(id & 0xFFFF)).Hull, seen.Value.Hull);
            }
        }

        rig.Reset();
        rig.Fly(new PlayerControls { Forward = 1, Roll = 1 }, 240);
        rig.Fly(default, 240);
        rig.AssertNeverCorrected("after two part ships struck");
    }

    [Fact]
    public void APartThatIsLostIsGoneAloneAndAHullWithNoPartLeftIsGone()
    {
        using var rig = new PartShipRig();
        var design = rig.Design;
        var states = rig.Hulls.BlockStates;
        var count = rig.Hulls.Count;
        var engine = -1;
        for (var i = 0; i < design.BlockCount; i++)
            if (design.Parts!.Resolved[i].Definition.Role == "engine") engine = i;
        Assert.True(engine > 0);
        var push = rig.Hulls.Flight(rig.Slot).Push(BlockFacing.Front);
        var mass = rig.Hulls.Flight(rig.Slot).Mass;

        // The engine is shot away. The hull flies on without it: no wreck is made of the part, and the tank it hung
        // on stays, though a block ship would have lost what the part alone held on.
        Assert.True(states.Hit(rig.Info.BlockState, engine, 1e9f));
        rig.Fly(default, 30);
        Assert.Equal(count, rig.Hulls.Count);
        Assert.True(rig.Hulls.IsAliveAt(rig.Slot));
        Assert.False(BlockSet.Has(rig.Hulls.Blocks(rig.Slot), engine));
        Assert.Equal(design.BlockCount - 1, BlockSet.Count(rig.Hulls.Blocks(rig.Slot)));
        Assert.True(rig.Hulls.Flight(rig.Slot).Push(BlockFacing.Front) < push * 0.5f);
        Assert.True(rig.Hulls.Flight(rig.Slot).Mass < mass);
        Assert.Equal(rig.Hulls.Blocks(rig.Slot).ToArray(), rig.View().Blocks.ToArray());
        Assert.Equal(rig.Hulls.Flight(rig.Slot).Push(BlockFacing.Front), rig.View().Stats.Acceleration);

        // Both sides fly what is left with the same figures.
        rig.Reset();
        rig.Fly(new PlayerControls { Forward = 1 }, 240);
        rig.Fly(new PlayerControls { Roll = 1, Vertical = 1 }, 180);
        rig.Fly(default, 300);
        rig.AssertNeverCorrected("without the engine");

        // The command part goes too: the hull is not destroyed for it, as a block ship is not for its core.
        Assert.True(states.Hit(rig.Info.BlockState, 0, 1e9f));
        rig.Fly(default, 30);
        Assert.True(rig.Hulls.IsAliveAt(rig.Slot));

        // Every part gone: the hull is, and the server and the client go on.
        for (var i = 1; i < design.BlockCount; i++)
            if (BlockSet.Has(rig.Hulls.Blocks(rig.Slot), i)) states.Hit(rig.Info.BlockState, i, 1e9f);
        rig.Step(60);
        Assert.False(rig.Hulls.IsAlive(new HullHandle(rig.Slot, (int)(rig.Own >> 16))));
        Assert.Null(rig.Seen(rig.Own));
        rig.Step(120);
    }

    [Fact]
    public void AnEditOfAPartShipIsRefusedByTheServer()
    {
        using var rig = new PartShipRig();
        Assert.Equal(EditorPhase.Closed, rig.Snap().Editor.Phase);
        rig.Clients[0].Input.RequestEdit(rig.Own);
        for (var n = 0; n < 240 && rig.Snap().Editor.Reason == EditorReason.None; n++) rig.Step();
        Assert.Equal(EditorReason.PartShip, rig.Snap().Editor.Reason);
        Assert.Equal(EditorPhase.Closed, rig.Snap().Editor.Phase);
        Assert.True(rig.Hulls.IsAliveAt(rig.Slot));
        Assert.NotNull(rig.Design.Parts);
    }

    [Fact]
    public void ASecondClientIsSentTheDesignAndSeesTheFirstPlayersPartShipFly()
    {
        using var rig = new PartShipRig(clients: 2);

        // Each client started from content without the design and was sent the server's: the same parts, to the byte.
        for (var client = 0; client < 2; client++)
        {
            var content = rig.Snap(client).Content;
            var own = rig.View(client);
            var design = content.Designs[own.Design];
            Assert.NotNull(design.Parts);
            Assert.Equal(DesignBytes.Encode(rig.Design), DesignBytes.Encode(design));
            Assert.Equal(rig.Design.Flight, design.Flight);
            Assert.Null(PartShipRig.Shipped.Designs.FirstOrDefault(d => d.Parts is not null));
        }

        Assert.NotEqual(rig.View(0).Id, rig.View(1).Id);
        var before = rig.Seen(rig.Own, client: 1);
        Assert.NotNull(before);
        Assert.False(before.Value.IsOwn);
        Assert.NotNull(rig.Snap(1).Content.Designs[before.Value.Design].Parts);

        // The first player flies off; the second sees the hull go, where the server has it and with its plumes' thrust.
        rig.Fly(new PlayerControls { Forward = 1 }, 300);
        var seen = rig.Seen(rig.Own, client: 1);
        Assert.NotNull(seen);
        var gone = (seen.Value.Position - before.Value.Position).Length;
        Assert.True(gone > 100, $"the second client saw the ship move {gone:0} m");
        var off = (seen.Value.Position - rig.State.Position).Length;
        Assert.True(off < rig.State.Velocity.Length() * 0.25 + 1, $"it shows the ship {off:0.0} m from where the server has it");
        Assert.True(seen.Value.Thrust.Burning(FuelKind.Bipropellant), "and that its engine fires");
        rig.AssertNeverCorrected("with another player in the game");
        output.WriteLine($"second client: saw {gone:0} m of flight, {off:0.00} m from the server's place at {rig.State.Velocity.Length():0} m/s; {rig.Figures}");
    }

    [Fact]
    public void APilotStepsOutIntoTheDroneOrdersThePartShipAboutAndStepsBackIn()
    {
        using var rig = new PartShipRig();
        rig.Fly(new PlayerControls { Forward = 1 }, 120);
        var underWay = rig.State.Velocity.Length();
        Assert.True(underWay > 10, $"the ship was under way at {underWay:0.0} m/s");

        // Out into the drone: the ship is still the player's, flown by nobody, and its dampeners bring it to rest.
        rig.Clients[0].Input.RequestControl(0);
        for (var n = 0; n < 200 && !rig.Snap().OwnIsDrone; n++) rig.Step();
        Assert.True(rig.Snap().OwnIsDrone, "the client flies the drone");
        Assert.True(rig.Hulls.IsAliveAt(rig.Slot), "the ship is still there");
        Assert.False(rig.Info.Piloted);
        rig.Step(1200);
        var resting = rig.State.Velocity.Length();
        Assert.True(resting < 0.05f, $"left alone the ship came to rest: {resting:0.000} m/s");
        var seen = rig.Seen(rig.Own);
        Assert.NotNull(seen);
        var off = (seen.Value.Position - rig.State.Position).Length;
        Assert.True(off < 0.5, $"from the drone the client shows the ship {off:0.00} m from where the server has it");

        // An order from the drone: the autopilot every hull has flies the ship there on its own jets and stops it.
        var from = rig.State.Position;
        var target = from + Vector3.Transform(new Vector3(40, 30, -400), rig.State.Orientation);
        rig.Clients[0].Input.IssueFleetOrder(rig.Own, new HullOrder { Kind = OrderKind.MoveTo, Target = target });
        rig.Step(30);
        Assert.Equal(OrderKind.MoveTo, rig.Info.Order.Kind);
        var ticks = 30;
        for (; ticks < 9000 && rig.Info.Order.Kind == OrderKind.MoveTo; ticks++) rig.Step();
        var left = (rig.State.Position - target).Length;
        Assert.True(rig.Info.Order.Kind == OrderKind.None, $"the order was never done: {left:0.0} m left at {rig.State.Velocity.Length():0.00} m/s");
        Assert.True(left < 25, $"the ship arrived {left:0.0} m from where it was sent");
        rig.Step(600);
        Assert.True(rig.State.Velocity.Length() < 0.5f, $"and stopped there: {rig.State.Velocity.Length():0.00} m/s");
        seen = rig.Seen(rig.Own);
        Assert.NotNull(seen);
        off = (seen.Value.Position - rig.State.Position).Length;
        Assert.True(off < 0.5, $"after the order the client shows the ship {off:0.00} m from where the server has it");

        // Back in: the drone lies in the ship's sector, so the server hands the ship over, and prediction agrees again.
        rig.Clients[0].Input.RequestControl(rig.Own);
        for (var n = 0; n < 200 && (rig.Snap().OwnIsDrone || rig.Snap().OwnHull < 0 || rig.View().Id != rig.Own); n++) rig.Step();
        Assert.Equal(rig.Own, rig.View().Id);
        Assert.True(rig.Info.Piloted);
        rig.Step(30);
        rig.Reset();
        rig.Fly(new PlayerControls { Forward = 1, Align = true, Aim = rig.Aim(0.5f, 0.2f) }, 300);
        rig.Fly(new PlayerControls { Strafe = -1, Vertical = 1 }, 300);
        rig.Fly(default, 300);
        rig.AssertNeverCorrected("back in the ship");
        output.WriteLine($"drone and back: at rest {resting:0.000} m/s; the order took {ticks} ticks and ended {left:0.0} m off; {rig.Figures}");
    }

    [Fact]
    public void EveryRoleAPartShipLacksIsAskedForAndNothingComesOfIt()
    {
        using var rig = new PartShipRig();
        var input = rig.Clients[0].Input;
        var sector = PartShipRig.Shipped.Galaxy.SectorOf(rig.State.Position);
        var rock = new RockRef(sector, 0);
        var hull = rig.Own;
        var parts = BlockSet.Count(rig.Hulls.Blocks(rig.Slot));
        var points = rig.State.Hull;
        rig.Clients[0].Input.Submit(new PlayerControls { Forward = 1 });

        // Each is a key or a button a player in a part ship still has. The ship has no drive, sensor block, scanner,
        // rack, laser, bay or edit to answer with, so the server must refuse each and fly on as if nothing was asked.
        Action[] asks =
        [
            () => input.IssueOrder(new HullOrder { Kind = OrderKind.Jump, Target = rig.State.Position + new Double3(0, 0, -60_000) }),
            () => input.PlotJump(hull, rig.State.Position + new Double3(0, 0, -60_000)),
            () => input.RequestScan(),
            () => input.CancelScan(),
            () => input.StartGasScan(sector),
            () => input.StartAsteroidScan(rock),
            () => input.PulseAsteroidLocator(),
            () => input.JettisonCargo(hull, 0, 0, rig.Tick, JettisonMode.Abandon),
            () => input.AimLasers(hull, 0b10, Vector3.Zero, -Vector3.UnitZ),
            () => input.SetActionGroup(hull, 0, 1),
            () => input.LaunchDrones(hull, 2),
            () => input.RecallDrones(hull),
            () => input.FetchContainer(hull, 1),
            () => input.RequestDroneScan(hull, rock),
            () => input.StartDroneScan(hull),
            () => input.CancelDroneScan(hull),
            () => input.SetDroneSettings(hull, true, true),
            () => input.RepairEdit(1),
            () => input.FillTanks(1, [0]),
            () => input.AddContainer(1, 0, 1, -1),
            () => input.JettisonContainer(1, hull, 0, 0, rig.Tick),
        ];
        foreach (var ask in asks)
        {
            ask();
            rig.Step(20);
            Assert.True(rig.Hulls.IsAliveAt(rig.Slot));
            Assert.Equal(JumpPhase.None, rig.State.Jump);
            Assert.Equal(OrderKind.None, rig.Info.Order.Kind);
        }

        Assert.Equal(parts, BlockSet.Count(rig.Hulls.Blocks(rig.Slot)));
        Assert.Equal(points, rig.State.Hull);
        Assert.True(rig.State.Velocity.Length() > 20, $"the ship flew on: {rig.State.Velocity.Length():0.0} m/s");
        Assert.Equal(rig.Own, rig.View().Id);
        rig.AssertNeverCorrected("with every role asked for");
        output.WriteLine($"{asks.Length} requests refused; {rig.Figures}");
    }

    [Fact]
    public void AServerThatKeepsAWorldRefusesPartShips()
    {
        var folder = SaveRig.NewWorld(PartShipRig.Shipped);
        var open = MemoryWorldStore.Open(folder, SaveCompatibility.Of(PartShipRig.Shipped));
        using var link = new LoopbackLink();
        var config = new ServerConfig { Clock = new ManualTime(), PartShips = true, World = new WorldPersistence(open.Store!, open.Snapshot!, open.Generation) };
        var refusal = Assert.Throws<InvalidDataException>(() => new ServerHost(config, PartShipRig.Shipped, link.Server));
        Assert.Contains("saved world", refusal.Message);
    }

    [Fact]
    public void TheServersTickAndThePredictingClientsTakeNoMemoryWithAPartShipFlying()
    {
        using var rig = new PartShipRig();
        rig.Fly(new PlayerControls { Forward = 1, Roll = 1 }, 240);
        var controls = new PlayerControls { Forward = 1, Strafe = 1, Roll = -1 };
        rig.Clients[0].Input.Submit(controls);
        // The server's tick and the predicting client's, snapshots and their replays included.
        var probe = new AllocationProbe();
        for (var n = 0; n < 600; n++)
            while (probe.Measuring()) rig.Step();
        Assert.Equal(0, probe.Bytes);
        Assert.True(rig.State.Velocity.Length() > 20f, "the ship was flying all the while");
    }
}
