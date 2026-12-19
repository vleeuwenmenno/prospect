using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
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
        // In open space: the manoeuvre is 1,200 m long, and in the home sector it ended nose first on a rock, which
        // costs a ship of parts its command part and so the ship.
        using var rig = new PartShipRig(configure: PartShipRig.OpenSpace);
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
        Assert.Equal(rig.Design.BlockCount, BlockSet.Count(rig.Hulls.Blocks(rig.Slot)));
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
        // Let the client hear the scripted relocation before measuring the predicted approach.
        rig.Step(8);
        rig.Reset();
        var deepest = double.MaxValue;
        var struck = -1L;
        for (var n = 0; n < 360; n++)
        {
            rig.Fly(new PlayerControls { Vertical = n < 120 ? -1 : 1 }, 1);
            Assert.True(rig.Hulls.IsAliveAt(rig.Slot), "the ship outlives an eight metre a second touch");
            deepest = Math.Min(deepest, (rig.State.Position - centre).Length - surface);
            if (struck < 0 && rig.State.Shield < rig.Design.Flight.ShieldCapacity) struck = n;
        }

        Assert.True(struck >= 0, "the rock stopped the hull and cost shield charge");
        Assert.Equal(hull, rig.State.Hull);
        Assert.True(rig.State.ShieldHit.Strength > 0);
        Assert.Equal(rig.State.Shield, rig.View().Shield);
        rig.AssertNeverCorrected("through the shield hit");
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
        using var rig = new PartShipRig(configure: (clock, players) => new ServerConfig { MaxPlayers = players, Clock = clock, FirstShip = FirstShipChoice.Example, ScriptedEscorts = 1 });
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

        // Leave room for the turn below. With the lighter emitter the rolling Skiff otherwise clips
        // the other ship again, so the supposed free flight still includes four contacts.
        rig.Fly(new PlayerControls { Strafe = -1 }, 360);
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
        Assert.Equal(0, rig.Contacts);
        rig.AssertNeverCorrected("after two part ships struck");
    }

    [Fact]
    public void APartWithNothingBelowItIsLostAloneAndAHullWithNoPartLeftIsGone()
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

        // The engine is shot away. Nothing hangs below it, so nothing leaves with it: the hull flies on without it
        // and no wreck is made, and the tank it hung on stays. What a lost part takes with it is in PartShipLossTests.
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

        // Every part gone in one tick: the hull is, no wreck is left of it, the pilot is in the drone and the server
        // and the client go on.
        for (var i = 0; i < design.BlockCount; i++)
            if (BlockSet.Has(rig.Hulls.Blocks(rig.Slot), i)) states.Hit(rig.Info.BlockState, i, 1e9f);
        rig.Step(60);
        Assert.False(rig.Hulls.IsAlive(new HullHandle(rig.Slot, (int)(rig.Own >> 16))));
        Assert.Null(rig.Seen(rig.Own));
        Assert.True(rig.Snap().OwnIsDrone);
        for (var i = 0; i < rig.Hulls.Slots; i++)
            Assert.False(rig.Hulls.IsAliveAt(i) && rig.Hulls.Info(i).Wreck, "a hull with no part left leaves no wreck");
        rig.Step(120);
    }

    [Fact]
    public void AnEditOfAPartShipOpensAndOneThatHasLostAPartIsRepairedFirst()
    {
        using var rig = new PartShipRig();
        Assert.Equal(EditorPhase.Closed, rig.Snap().Editor.Phase);
        rig.Clients[0].Input.RequestEdit(rig.Own);
        for (var n = 0; n < 240 && rig.Snap().Editor.Phase != EditorPhase.Open && rig.Snap().Editor.Reason == EditorReason.None; n++) rig.Step();
        Assert.Equal((EditorPhase.Open, EditorReason.None), (rig.Snap().Editor.Phase, rig.Snap().Editor.Reason));
        Assert.Equal(rig.Own, rig.Snap().Editor.Hull);

        // Given up, nothing has changed: the hull is the one it was.
        rig.Clients[0].Input.CancelEdit();
        for (var n = 0; n < 240 && rig.Snap().Editor.Phase != EditorPhase.Closed; n++) rig.Step();
        Assert.Equal(EditorPhase.Closed, rig.Snap().Editor.Phase);
        Assert.True(rig.Hulls.IsAliveAt(rig.Slot));
        Assert.NotNull(rig.Design.Parts);

        // A ship that has lost a part is edited as a damaged ship of blocks is: the edit opens, and the editor asks
        // for a repair before anything else. The repair itself is in PartShipLossTests.
        var last = rig.Design.BlockCount - 1;
        rig.Hulls.BlockStates.Hit(rig.Info.BlockState, last, 1e9f);
        rig.Step(30);
        Assert.False(BlockSet.Has(rig.Hulls.Blocks(rig.Slot), last));
        Assert.True(rig.Design.NeedsRepair(rig.Hulls.Revision(rig.Slot), rig.State.Hull));
        var serial = rig.Snap().Editor.Serial;
        rig.Clients[0].Input.RequestEdit(rig.Own);
        for (var n = 0; n < 240 && rig.Snap().Editor.Serial == serial; n++) rig.Step();
        Assert.Equal((EditorPhase.Open, EditorReason.None), (rig.Snap().Editor.Phase, rig.Snap().Editor.Reason));
        Assert.True(rig.Hulls.IsAliveAt(rig.Slot));
        rig.Step(120);
    }

    [Fact]
    public void ACommitThatNamesThePartShipsBytesNeverTurnsABlockShipIntoOne()
    {
        // A commit that names bytes the catalogue already has is checked against the edited hull by name, class,
        // block size and colour alone. In the shipped content the example differs from the pod in name and colour;
        // a player may name a ship anything, so here the two agree in all four.
        using var copy = new ContentCopy();
        var content = copy.Replace(
            "ships/fleet.json",
            "\"name\": \"Skiff\", \"class\": \"ship\", \"color\": [0.46, 0.48, 0.52]",
            "\"name\": \"Prospector\", \"class\": \"ship\", \"color\": [0.42, 0.38, 0.30]").Load();
        using var rig = new PartShipRig(configure: (clock, players) => new ServerConfig { MaxPlayers = players, Clock = clock, FirstShip = FirstShipChoice.Example, ScriptedEscorts = 1 }, content: content);
        var escort = rig.Escort();
        var block = rig.Hulls.HandleAt(escort).Packed;
        var blocks = rig.Hulls.Info(escort).Design;
        var pod = rig.Field.Designs[blocks];
        Assert.Null(pod.Parts);
        Assert.Equal((pod.Name, pod.Class, pod.BlockSize, pod.Color), (rig.Design.Name, rig.Design.Class, rig.Design.BlockSize, rig.Design.Color));

        // The player takes the block ship beside the part ship and opens an edit of it, as anyone may.
        rig.Clients[0].Input.RequestControl(block);
        for (var n = 0; n < 240 && (rig.Snap().OwnHull < 0 || rig.View().Id != block); n++) rig.Step();
        Assert.Equal(block, rig.View().Id);
        rig.Clients[0].Input.RequestEdit(block);
        for (var n = 0; n < 240 && rig.Snap().Editor.Phase != EditorPhase.Open; n++) rig.Step();
        Assert.Equal((EditorPhase.Open, EditorReason.None), (rig.Snap().Editor.Phase, rig.Snap().Editor.Reason));

        // Then it commits the part ship's bytes by their hash and length: nothing is uploaded, nothing is decoded.
        var bytes = DesignBytes.Encode(rig.Design);
        var request = new byte[EditorRequestMessage.MaxWireSize];
        var writer = new NetWriter(request);
        new EditorRequestMessage { Kind = EditorRequestKind.Commit, Token = rig.Snap().Editor.Token, Total = bytes.Length }.Write(ref writer, SHA256.HashData(bytes));
        rig.Raw(0, NetChannel.Reliable, writer.Written);
        for (var n = 0; n < 600 && rig.Snap().Editor.Reason == EditorReason.None; n++)
        {
            rig.Step();
            rig.Clients[0].Input.ReportInstalledDesigns(rig.Snap().Content.Designs.Length);
        }

        // The block ship is the hull it was, of the design it had, and the edit is still open for a real design.
        Assert.Equal((EditorPhase.Open, EditorReason.WrongKind), (rig.Snap().Editor.Phase, rig.Snap().Editor.Reason));
        Assert.True(rig.Hulls.IsAlive(new HullHandle(escort, (int)(block >> 16))), "the block ship was replaced");
        Assert.Equal(blocks, rig.Hulls.Info(escort).Design);
        for (var i = 0; i < rig.Hulls.Slots; i++)
            Assert.True(i == rig.Slot || !rig.Hulls.IsAliveAt(i) || rig.Field.Designs[rig.Hulls.Info(i).Design].Parts is null, $"hull {i} became a part ship");
        rig.Step(120);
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
            // The shipped content has no such ship: its only ships of parts are its two drones.
            Assert.DoesNotContain(PartShipRig.Shipped.Designs, d => d.Name == rig.Design.Name);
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
        // The keys are let go first: held, they fly the drone on at full thrust into whatever lies ahead, and a drone
        // of one part that strikes a rock at 150 m/s is lost whole and its pilot set down in a new one by the ship.
        rig.Clients[0].Input.Submit(default);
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
    public void TheClientsCopyOfItsOwnNearbyPartShipKeepsToTheServersWhileItSteadiesItselfAndFliesAnOrder()
    {
        using var rig = new PartShipRig();

        // Out into the drone, which the server sets just above the ship: the ship is now a hull near the one flown,
        // the player's own, so the client flies it forward as the server does, dampeners on and under its order.
        rig.Clients[0].Input.RequestControl(0);
        for (var n = 0; n < 200 && !rig.Snap().OwnIsDrone; n++) rig.Step();
        Assert.True(rig.Snap().OwnIsDrone, "the client flies the drone");
        rig.Step(180);

        // The ship has flown: its tanks are well under full, which the client hears of as it hears of the hull.
        var burned = rig.Drain(rig.Slot);
        Assert.True(burned > 1000, $"{burned:0} kg of fuel gone");
        var watch = new NearWatch(rig, rig.Slot);

        // Thrown away from the drone and set spinning, where only the server knows of it: left alone the ship brakes
        // and steadies itself on its jets and wheels.
        rig.State.Velocity = Vector3.Transform(new Vector3(3, -4, -2), rig.State.Orientation);
        rig.State.AngularVelocity = new Vector3(0.5f, -0.7f, 0.4f);
        watch.Skip(12);
        for (var n = 0; n < 240; n++) watch.Step();
        watch.AssertAgreed("steadying itself", least: 200);
        output.WriteLine($"own part ship, steadying itself: {watch.Figures}");

        // An order: the autopilot turns the ship and flies it off on its engine until it is too far to meet the drone
        // soon. The engine burns a fifth of a kilogram a tick, and the copy burns the same from the tanks it was told
        // of through the ticks it is flown ahead. Flown without its order the copy would be most of a metre a second
        // off; flown on full tanks, millimetres a second.
        watch = new NearWatch(rig, rig.Slot);
        var target = rig.State.Position + Vector3.Transform(new Vector3(40, -60, -300), rig.State.Orientation);
        rig.Clients[0].Input.IssueFleetOrder(rig.Own, new HullOrder { Kind = OrderKind.MoveTo, Target = target });
        watch.Skip(20);
        for (var n = 0; n < 300; n++) watch.Step();
        Assert.True(rig.State.Velocity.Length() > 5, $"the ship flew off under its order: {rig.State.Velocity.Length():0.0} m/s");
        watch.AssertAgreed("under an order", least: 60);
        output.WriteLine($"own part ship, under an order: {watch.Figures}");
    }

    [Fact]
    public void AClientsCopyOfItsOwnPartShipRemadeAfterALossFliesOnTheFuelItsTanksHold()
    {
        using var rig = new PartShipRig();
        rig.Clients[0].Input.RequestControl(0);
        for (var n = 0; n < 200 && !rig.Snap().OwnIsDrone; n++) rig.Step();
        Assert.True(rig.Snap().OwnIsDrone, "the client flies the drone");
        rig.Step(60);

        // The ship has flown: the client is told its tanks, well under full.
        var burned = rig.Drain(rig.Slot);
        Assert.True(burned > 1000, $"{burned:0} kg of fuel gone");
        rig.Step(30);

        // The client's copy of the ship among the hulls near the drone, and the state it was made from.
        var world = (ClientWorld)typeof(ClientSession).GetField("_world", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(rig.Clients[0])!;
        var sources = (BlockStateHandle[])typeof(ClientWorld).GetField("_nearSources", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(world)!;
        var near = rig.Near;
        var copy = -1;
        for (var i = 1; i < near.Slots && copy < 0; i++)
            if (near.IsAliveAt(i) && near.Info(i).Owner == rig.Info.Owner && rig.Field.Designs[near.Info(i).Design].Parts is not null) copy = i;
        Assert.True(copy > 0, "the ship is among the hulls near the drone");
        var server = rig.State.Fuel.Bipropellant;
        Assert.True(server < near.Flight(copy).FuelCapacity.Bipropellant - 1000, $"{server:0} kg left");

        // Made again, as after a part the server says is lost (RefitNear, from a record of the snapshot's tick):
        // the ship's order is flown on what the copy says it holds, so it must hold what its tanks hold.
        var record = new HullRecord { Id = rig.Own, Owner = rig.Info.Owner, Design = rig.Info.Design, State = rig.State, Order = rig.Info.Order };
        record.State.Fuel = default;
        typeof(ClientWorld).GetMethod("RefitNear", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(world, [sources[copy], record, rig.PredictedTick]);
        Assert.Equal(server, near.State(copy).Fuel.Bipropellant, 0.01f);
    }

    [Fact]
    public void TheClientsCopyOfAnotherPlayersCoastingPartShipKeepsToTheServers()
    {
        using var rig = new PartShipRig(clients: 2);
        var other = (int)(rig.View(1).Id & 0xFFFF);
        Assert.NotNull(rig.Field.Designs[rig.Hulls.Info(other).Design].Parts);

        // The second player's ship is set near the first's, well clear of it, and its pilot lets go of everything
        // with the dampeners off: all a client can say of another player's hull is that it keeps going.
        var right = Vector3.Transform(Vector3.UnitX, rig.State.Orientation);
        rig.Hulls.State(other).Orientation = rig.State.Orientation;
        rig.Hulls.State(other).Position = rig.State.Position + right * 30f;
        rig.Hulls.State(other).Velocity = Vector3.Zero;
        rig.Hulls.State(other).AngularVelocity = Vector3.Zero;
        rig.Clients[1].Input.Submit(new PlayerControls { ToggleDampeners = true });
        rig.Step(4);
        rig.Clients[1].Input.Submit(default);
        rig.Step(60);

        // Its flight computer still stops a tumble, on wheels and jets, and the jets burn, from tanks that are well
        // under full: the first client is told what they hold with every record of the ship.
        var burned = rig.Drain(other);
        Assert.True(burned > 1000, $"{burned:0} kg of fuel gone");
        var watch = new NearWatch(rig, other);
        var drift = Vector3.Transform(new Vector3(0, 0.5f, -0.4f), rig.State.Orientation);
        for (var round = 0; round < 3; round++)
        {
            // Drifting past and tumbling, where only the server knows of it.
            rig.Hulls.State(other).Velocity = drift;
            rig.Hulls.State(other).AngularVelocity = new Vector3(0.6f, 0.5f, -0.4f) * (round + 1);
            watch.Skip(12);
            for (var n = 0; n < 120; n++) watch.Step();
        }

        Assert.True(rig.Hulls.State(other).Velocity.Length() > 0.3f, $"nothing braked the ship: {rig.Hulls.State(other).Velocity.Length():0.00} m/s");
        watch.AssertAgreed("coasting and tumbling", least: 300);
        output.WriteLine($"another player's part ship, coasting: {watch.Figures}");

        // Its engine is shot away: the copy is made again from the parts that are left, and brought forward as they fly.
        var design = rig.Field.Designs[rig.Hulls.Info(other).Design];
        var engine = Array.FindIndex(design.Parts!.Resolved.ToArray(), part => part.Definition.Role == "engine");
        Assert.True(engine > 0);
        Assert.True(rig.Hulls.BlockStates.Hit(rig.Hulls.Info(other).BlockState, engine, 1e9f));
        watch = new NearWatch(rig, other);
        rig.Hulls.State(other).Velocity = -drift;
        rig.Hulls.State(other).AngularVelocity = new Vector3(-0.8f, 0.3f, 0.6f);
        watch.Skip(12);
        for (var n = 0; n < 120; n++) watch.Step();
        Assert.False(BlockSet.Has(rig.Near.Blocks(1), engine), "the client's copy has lost the engine too");
        watch.AssertAgreed("without its engine", least: 100);
        output.WriteLine($"another player's part ship, without its engine: {watch.Figures}");
    }

    [Fact]
    public void APartShipWithNoOwnerDriftsOnTheServerAndInTheClientsCopyOfItWithNothingWorking()
    {
        using var rig = new PartShipRig();
        rig.Clients[0].Input.RequestControl(0);
        for (var n = 0; n < 200 && !rig.Snap().OwnIsDrone; n++) rig.Step();
        Assert.True(rig.Snap().OwnIsDrone, "the client flies the drone");
        rig.Step(180);
        rig.Drain(rig.Slot);

        // A server makes no wreck of a part ship yet, so the owner is taken away by hand: what a client is told is
        // a hull with no owner, and it must fly what it is told, as the server does, whoever made the hull so.
        rig.Info.Owner = 0;
        rig.Info.Wreck = true;
        rig.State.Velocity = Vector3.Transform(new Vector3(1.5f, -2f, -1f), rig.State.Orientation);
        rig.State.AngularVelocity = new Vector3(0.5f, -0.7f, 0.4f);
        var velocity = rig.State.Velocity;
        var spin = rig.State.AngularVelocity.Length();
        var fuel = rig.Hulls.BlockStates.Tanks(rig.Info.BlockState).ToArray();
        var watch = new NearWatch(rig, rig.Slot);
        watch.Skip(12);
        for (var n = 0; n < 240; n++) watch.Step();

        // Left alone with an owner the ship would have braked and steadied itself (the test of its order above).
        Assert.Equal(velocity, rig.State.Velocity);
        Assert.InRange(rig.State.AngularVelocity.Length(), 0.5f * spin, 2f * spin);
        Assert.Equal(0f, rig.State.Energy);
        Assert.Equal(default, rig.State.Thrust);
        Assert.True(fuel.AsSpan().SequenceEqual(rig.Hulls.BlockStates.Tanks(rig.Info.BlockState)), "a hull with no owner burns nothing");
        watch.AssertAgreed("with no owner", least: 200);
        output.WriteLine($"a part ship with no owner: {watch.Figures}");
    }

    [Fact]
    public void PartsLostInTheMiddleOfAManoeuvreAreReplayedByAClientThatFliesAheadAndTheTwoAgreeAgain()
    {
        using var rig = new PartShipRig();
        var design = rig.Design;
        var states = rig.Hulls.BlockStates;
        int PartOf(string role, int skip = 0)
        {
            for (var i = 0; i < design.BlockCount; i++)
                if (design.Parts!.Resolved[i].Definition.Role == role && skip-- == 0) return i;
            throw new InvalidOperationException($"no {role}");
        }

        // The controls are held across each loss: the client has flown some ticks on with the part when it hears.
        // Returns the least number of ticks it was ahead of a snapshot in the stretch.
        int Hold(PlayerControls controls, int ticks)
        {
            rig.Clients[0].Input.Submit(controls);
            var least = int.MaxValue;
            for (var n = 0; n < ticks; n++)
            {
                var seen = rig.LastCorrection.Count;
                rig.Step();
                if (rig.LastCorrection.Count != seen) least = Math.Min(least, rig.LastCorrection.Ahead);
            }

            return least;
        }

        void Lose(string what, int part, PlayerControls held, PlayerControls after)
        {
            var lead = Hold(held, 90);
            rig.AssertNeverCorrected($"before the {what} went");
            Assert.True(lead >= 3, $"the client flew {lead} ticks ahead of the server");
            var parts = BlockSet.Count(rig.Hulls.Blocks(rig.Slot));

            // Shot away between two ticks, with the manoeuvre going on: every input the client had sent for the
            // ticks after the snapshot that tells it is flown again, without the part.
            Assert.True(states.Hit(rig.Info.BlockState, part, 1e9f));
            rig.Reset();
            lead = Hold(held, 12);
            output.WriteLine($"the {what} went: {rig.Figures}, {lead} ticks ahead at least");
            Assert.True(lead >= 3, $"the client flew {lead} ticks ahead of the server as it heard");
            Assert.True(rig.Corrected >= 1, $"the client had flown on with its {what}: {rig.Figures}");
            Assert.True(rig.Corrected <= 4, $"the loss was taken in at once: {rig.Figures}");
            Assert.Equal(parts - 1, BlockSet.Count(rig.Hulls.Blocks(rig.Slot)));
            Assert.Equal(rig.Hulls.Blocks(rig.Slot).ToArray(), rig.View().Blocks.ToArray());

            // From then on both fly what is left, the manoeuvre still going on.
            rig.Reset();
            lead = Math.Min(Hold(held, 120), Hold(after, 180));
            Assert.True(lead >= 3);
            rig.AssertNeverCorrected($"after the {what} went");
            output.WriteLine($"after the {what}: {rig.Figures}");
        }

        // A fore thruster, lost while the ship slides and rolls on its thrusters; the gyro, lost in a turn the
        // wheels were making; the engine, lost under boost; and the tank with all the fuel, lost while it burns.
        Lose("thruster", PartOf("thruster"), new PlayerControls { Strafe = 1, Roll = 1 }, new PlayerControls { Strafe = -1, Vertical = 1, Forward = 1 });
        Lose("gyro", PartOf("gyro"), new PlayerControls { Align = true, Aim = rig.Aim(2.4f, 0.5f), Forward = 1 }, new PlayerControls { Roll = -1, Forward = 1 });
        Lose("engine", PartOf("engine"), new PlayerControls { Forward = 1, Boost = true, Roll = 1 }, new PlayerControls { Forward = -1, Strafe = 1 });
        Lose("tank", PartOf("tank"), new PlayerControls { Vertical = -1, Strafe = -1, Roll = -1 }, new PlayerControls { Align = true, Aim = rig.Aim(-1.6f, -0.3f), Forward = 1 });
        rig.Fly(default, 300);
        rig.AssertNeverCorrected("coming to rest on what is left");
        Assert.Equal(0, rig.Contacts);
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

        // Each is a key or a button a player in a part ship still has. The Skiff has no scanner, rack, laser, bay or
        // edit to answer with, so the server must refuse each and fly on as if nothing was asked. Its drive and its
        // cockpit's sensor do answer (a jump, a sector scan): PartShipJumpTests and PartShipSensorTests hold those.
        // A ship of parts that carries the part answers as a ship of blocks does: racks and beams in PartCargoTests,
        // lasers, hoppers and bins in PartMiningTests, drone bays in PartDroneTests, scanners in PartScannerTests.
        Action[] asks =
        [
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

    [Fact]
    public void TwoClientsTakeTheTanksOfManyBurningPartShipsWithoutTakingMemory()
    {
        // Forty-eight ships of parts near both players, each under an order whose goal swaps every 40 ticks, so they
        // burn all the while and every snapshot of the remote hulls has a tank section for both clients to read. A
        // ship of parts sees only its proximity radius, 250 m, which is raised here so both players see all of them.
        using var files = new ContentCopy();
        files.Replace("rules/exploration.json", "\"proximityRadius\": 250", "\"proximityRadius\": 4000");
        using var rig = new PartShipRig(clients: 2, content: files.Load());
        const int Ships = 48;
        var design = rig.Info.Design;
        var ids = new uint[Ships];
        var goals = new Double3[Ships];
        for (var i = 0; i < Ships; i++)
        {
            var at = rig.State.Position + new Double3(i % 8 * 90.0 - 315.0, i / 8 * 90.0 + 800.0, 600.0);
            var handle = rig.Hulls.Create((uint)(1000 + i), design, rig.Design, at);
            ids[i] = handle.Packed;
            goals[i] = at;
        }

        Swap(0);
        for (var n = 0; n < 240; n++) Step(n);
        var before = ToldTotals(0);
        var beforeSecond = ToldTotals(1);
        var serverBefore = ServerTotals();

        var probe = new AllocationProbe();
        for (var n = 0; n < 600; n++)
            while (probe.Measuring()) Step(n);
        Assert.Equal(0, probe.Bytes);

        // Every ship burned on the server, and each client was told what its tanks hold while the memory was measured.
        var after = ToldTotals(0);
        var afterSecond = ToldTotals(1);
        var serverAfter = ServerTotals();
        for (var i = 0; i < Ships; i++)
        {
            Assert.True(serverAfter[i] < serverBefore[i], $"ship {i} burned nothing");
            Assert.True(after[i] < before[i], $"the first client was not told ship {i}'s tanks: {before[i]} then {after[i]}");
            Assert.True(afterSecond[i] < beforeSecond[i], $"the second client was not told ship {i}'s tanks: {beforeSecond[i]} then {afterSecond[i]}");
        }

        output.WriteLine($"{Ships} ships burned {serverBefore.Sum() - serverAfter.Sum():F0} kg in 600 ticks; both clients told every ship's tanks");

        void Step(int n)
        {
            if (n % 40 == 0) Swap(n / 40);
            rig.Step();
        }

        // Each ship's goal 1.5 km ahead of its start or 1.5 km behind it.
        void Swap(int turn)
        {
            for (var i = 0; i < Ships; i++)
            {
                ref var info = ref rig.Hulls.Info((int)(ids[i] & 0xFFFF));
                info.Order = new HullOrder { Kind = OrderKind.MoveTo, Target = goals[i] + new Double3(0, 0, turn % 2 == 0 ? 1500.0 : -1500.0) };
            }
        }

        double[] ServerTotals()
        {
            var totals = new double[Ships];
            for (var i = 0; i < Ships; i++)
            {
                foreach (var kilograms in rig.Hulls.BlockStates.Tanks(rig.Hulls.Info((int)(ids[i] & 0xFFFF)).BlockState))
                    totals[i] += kilograms;
            }

            return totals;
        }

        // What a client's copy of each ship holds, as its world keeps it.
        double[] ToldTotals(int client)
        {
            const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var world = (ClientWorld)typeof(ClientSession).GetField("_world", Hidden)!.GetValue(rig.Clients[client])!;
            var blocks = (BlockStateStore)typeof(ClientWorld).GetField("_blocks", Hidden)!.GetValue(world)!;
            var remotes = (Array)typeof(ClientWorld).GetField("_remotes", Hidden)!.GetValue(world)!;
            var totals = new double[Ships];
            Array.Fill(totals, double.NaN);
            foreach (var remote in remotes)
            {
                var type = remote!.GetType();
                if (!(bool)type.GetField("Used")!.GetValue(remote)!) continue;
                var at = Array.IndexOf(ids, (uint)type.GetField("Id")!.GetValue(remote)!);
                if (at < 0) continue;
                totals[at] = 0;
                foreach (var kilograms in blocks.Tanks((BlockStateHandle)type.GetField("Blocks")!.GetValue(remote)!))
                    totals[at] += kilograms;
            }

            Assert.All(totals, total => Assert.False(double.IsNaN(total), "a client does not know every ship"));
            return totals;
        }
    }
}
