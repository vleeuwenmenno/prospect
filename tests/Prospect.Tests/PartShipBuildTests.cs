using System.Numerics;
using System.Security.Cryptography;
using Prospect.Engine.Net;
using Prospect.Game.Client;
using Prospect.Game.Persistence;
using Prospect.Game.Protocol;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// A ship of parts built by a player (docs/roadmap/ships-rework.md, stage P3): asked for from the escape drone, built
/// on in an edit, applied, flown, edited again, seen by another player, saved and loaded. A real server and real
/// clients, ticked by hand. What a hostile client may send in place of a design is in <see cref="PartShipUploadTests"/>.
/// </summary>
public sealed class PartShipBuildTests(ITestOutputHelper output)
{
    [Fact]
    public void AShipOfPartsIsBuiltFromTheDroneAppliedAndFlownWithNoCorrection()
    {
        using var yard = new PartYard();
        var rig = yard.Rig;
        var hulls = rig.Hulls.Count;
        var drone = yard.ToDrone(0);

        // The server makes a hull of the one command part and opens an edit on it; the drone is still flown.
        var created = yard.NewShip(0, "Kestrel");
        Assert.Equal(hulls + 2, rig.Hulls.Count);
        Assert.Equal(drone, yard.Own(0));
        var lone = yard.DesignOf(created);
        Assert.NotNull(lone.Parts);
        Assert.Equal(1, lone.Parts!.Parts.Length);
        Assert.Equal("cockpit", lone.Parts.Parts[0].Type);
        Assert.Equal("Kestrel", lone.Name);
        Assert.Equal((EditorPhase.Open, created), (yard.Editor(0).Phase, yard.Editor(0).Hull));
        Assert.False(rig.Hulls.Info(PartYard.Index(created)).Piloted);
        var place = rig.Hulls.State(PartYard.Index(created)).Position;
        var heading = rig.Hulls.State(PartYard.Index(created)).Orientation;

        // The player's tree goes up as bytes and comes back as a hull where the lone part stood.
        var built = yard.Apply(0, yard.Skiff, lone);
        Assert.NotEqual(created, built);
        Assert.Equal(created, yard.Editor(0).ReplacedHull);
        Assert.Equal(drone, yard.Own(0));
        Assert.False(rig.Hulls.IsAlive(PartYard.Handle(created)));
        var design = yard.DesignOf(built);
        Assert.Equal(yard.Skiff.Parts.Length, design.Parts!.Parts.Length);
        Assert.Equal("Kestrel", design.Name);
        Assert.Equal(place, rig.Hulls.State(PartYard.Index(built)).Position);
        Assert.Equal(heading, rig.Hulls.State(PartYard.Index(built)).Orientation);
        Assert.Equal(default, rig.Hulls.State(PartYard.Index(built)).Fuel);

        // Closing the edit of a ship just built hands it to its builder, as the client asks for it.
        rig.Clients[0].Input.RequestControl(built);
        Assert.True(yard.Until(() => yard.Own(0) == built), "the builder flies the ship");
        Assert.False(rig.Snap().OwnIsDrone);
        Assert.False(rig.Hulls.IsAlive(PartYard.Handle(drone)));

        // Nothing refuels a ship: an unfuelled one turns on its wheels and its thrusters are dry.
        rig.Step(60);
        rig.Reset();
        rig.Fly(new PlayerControls { Roll = 1, Forward = 1 }, 240);
        rig.Fly(default, 240);
        rig.AssertNeverCorrected("dry, on the wheels");
        Assert.True(rig.Hulls.State(PartYard.Index(built)).Velocity.Length() < 0.01f, "a dry ship does not thrust");

        // Fuelled, it flies a long manoeuvre and the client is never corrected.
        yard.Fill(built);
        rig.Step(60);
        rig.Reset();
        rig.Fly(new PlayerControls { Forward = 1, Boost = true }, 300);
        rig.Fly(new PlayerControls { Forward = 1, Strafe = 1, Roll = 1 }, 300);
        rig.Fly(new PlayerControls { Align = true, Aim = Vector3.Transform(new Vector3(0.6f, 0.3f, -0.7f), rig.Hulls.State(PartYard.Index(built)).Orientation), Vertical = 1 }, 300);
        rig.Fly(new PlayerControls { Forward = -1, Strafe = -1, Roll = -1 }, 300);
        rig.Fly(default, 600);
        rig.AssertNeverCorrected("a ship a player built");
        Assert.True((rig.Hulls.State(PartYard.Index(built)).Position - place).Length > 500, "the ship went somewhere");
        output.WriteLine($"built and flown: {rig.Figures}");
    }

    [Fact]
    public void AnotherPlayerIsSentTheDesignAndSeesTheShipOnlyOnceItsClientIsReadyForIt()
    {
        using var yard = new PartYard(clients: 2, peerWait: 1);
        var rig = yard.Rig;
        var designs = yard.Designs;
        yard.ToDrone(0);

        // The second client is sent every new design, and no hull of one before it has said the design is installed.
        yard.Held[1] = true;
        var created = yard.NewShip(0, "Kestrel");
        Assert.Equal(designs + 1, yard.Designs);
        Assert.True(yard.Until(() => rig.Snap(1).Content.Designs.Length == designs + 1), "the other player should be sent the lone part's design");
        yard.Step(120);
        Assert.NotNull(rig.Seen(created, 0));
        Assert.Null(rig.Seen(created, 1));
        yard.Held[1] = false;
        Assert.True(yard.Until(() => rig.Seen(created, 1) is not null), "ready for the design, the other player sees the hull");
        var lone = yard.DesignOf(created);
        Assert.Equal(DesignBytes.Encode(lone), DesignBytes.Encode(rig.Snap(1).Content.Designs[rig.Seen(created, 1)!.Value.Design]));

        // The same for the ship as it is built: the server waits a moment for the other client, then goes on without it.
        yard.Held[1] = true;
        var built = yard.Apply(0, yard.Skiff, lone);
        Assert.Equal(designs + 2, yard.Designs);
        Assert.True(yard.Until(() => rig.Snap(1).Content.Designs.Length == designs + 2), "the other player should be sent the built ship's design");
        yard.Step(120);
        Assert.Null(rig.Seen(built, 1));
        Assert.Null(rig.Seen(created, 1));
        yard.Held[1] = false;
        Assert.True(yard.Until(() => rig.Seen(built, 1) is not null), "ready for the design, the other player sees the built ship");
        var theirs = rig.Snap(1).Content.Designs[rig.Seen(built, 1)!.Value.Design];
        Assert.NotNull(theirs.Parts);
        Assert.Equal(DesignBytes.Encode(yard.DesignOf(built)), DesignBytes.Encode(theirs));
        Assert.Equal(yard.DesignOf(built).Flight, theirs.Flight);

        // The builder flies it off, and the other player sees it go where the server has it.
        yard.Board(0, built);
        yard.Fill(built);
        yard.Step(60);
        rig.Reset();
        var before = rig.Seen(built, 1)!.Value.Position;
        rig.Fly(new PlayerControls { Forward = 1 }, 300);
        var seen = rig.Seen(built, 1);
        Assert.NotNull(seen);
        var state = rig.Hulls.State(PartYard.Index(built));
        var gone = (seen.Value.Position - before).Length;
        Assert.True(gone > 100, $"the other player saw the ship move {gone:0} m");
        var off = (seen.Value.Position - state.Position).Length;
        Assert.True(off < state.Velocity.Length() * 0.25 + 1, $"it shows the ship {off:0.0} m from where the server has it");
        rig.AssertNeverCorrected("with another player watching");
        output.WriteLine($"second client: saw {gone:0} m of flight, {off:0.00} m off at {state.Velocity.Length():0} m/s; {rig.Figures}");
    }

    [Fact]
    public void AShipEditedAgainKeepsItsPlaceItsMotionAndItsFuelByPart()
    {
        using var yard = new PartYard();
        var rig = yard.Rig;
        yard.ToDrone(0);
        var created = yard.NewShip(0, "Kestrel");
        var built = yard.Apply(0, yard.Skiff, yard.DesignOf(created));
        yard.Board(0, built);
        var skiff = yard.Skiff.Parts.ToArray();
        var tank = Array.FindIndex(skiff, part => part.Type == "tank");
        Assert.Equal(1, yard.DesignOf(built).Tanks.Length);
        var capacity = yard.DesignOf(built).Tanks[0].Capacity;

        // Under way and turning, with the tank three quarters full, the player opens the workshop on the ship again.
        yard.SetLevels(built, capacity * 0.75);
        rig.Fly(new PlayerControls { Forward = 1, Roll = 1 }, 180);

        // The flight computer off and the keys let go: the ship is a body left to itself, so what an edit does
        // to its motion is the edit's doing and nothing else's.
        rig.Fly(new PlayerControls { ToggleComputer = true }, 45);
        Assert.True(rig.Snap().ComputerOff);
        Assert.Equal((EditorPhase.Open, EditorReason.None), (yard.Open(0).Phase, yard.Editor(0).Reason));

        // The tank twice as long: the same part, where it was, so it keeps every kilogram it held.
        var longer = (PartInstance[])skiff.Clone();
        longer[tank] = longer[tank] with { Steps = 4 };
        var change = Rebuild(yard, built, yard.Tree(longer));
        var second = change.Hull;
        Near(change.Held, yard.Levels(second));
        Assert.True(change.Dumped < Burnt, $"{change.Dumped:0.000} kg went missing");
        Assert.Equal(capacity * 2, yard.DesignOf(second).Tanks[0].Capacity);

        // Filled further and cut back to the length it had: still the same part. It keeps what it has room for
        // and the rest is dumped, there being no other tank to pump it into.
        yard.SetLevels(second, capacity * 1.5);
        Assert.Equal(EditorPhase.Open, yard.Open(0).Phase);
        change = Rebuild(yard, second, yard.Tree(skiff));
        var third = change.Hull;
        Assert.True(capacity < change.Held[0], $"the short tank holds {capacity:0} kg of the {change.Held[0]:0} kg");
        Near([capacity], yard.Levels(third));
        Assert.True(Math.Abs(change.Held[0] - capacity - change.Dumped) < Burnt, $"{change.Dumped:0.0} kg was dumped of the {change.Held[0] - capacity:0.0} kg the short tank could not keep");

        // A truss where the tank stood, with two small tanks on its end and no engine: the tank's place is the
        // truss's now, so no tank is the same part, and what the old tank held is pumped into the new ones in the
        // tree's order: the port one full, the rest in the starboard one.
        Assert.Equal(EditorPhase.Open, yard.Open(0).Phase);
        var engine = Array.FindIndex(skiff, part => part.Parent == tank);
        Assert.Equal("engine", skiff[engine].Type);
        var moved = new List<PartInstance>();
        for (var i = 0; i < skiff.Length; i++)
        {
            if (i == engine) continue;
            var part = i == tank ? new PartInstance("truss", "M", 1, skiff[i].Parent, skiff[i].Join) : skiff[i];
            moved.Add(part.Parent > engine ? part with { Parent = part.Parent - 1 } : part);
        }

        moved.Add(new PartInstance("tank", "S", 2, tank, new PartAttachment("tailPort", "nose")));
        moved.Add(new PartInstance("tank", "S", 8, tank, new PartAttachment("tailStarboard", "nose")));
        change = Rebuild(yard, third, yard.Tree([.. moved]));
        var fourth = change.Hull;
        var tanks = yard.DesignOf(fourth).Tanks;
        Assert.Equal(2, tanks.Length);
        Assert.Equal("tailPort", yard.DesignOf(fourth).Parts!.Parts[tanks[0].Block].Join.On);
        var had = change.Held[0];
        Assert.True(tanks[0].Capacity < had && had < tanks[0].Capacity + tanks[1].Capacity);
        Near([tanks[0].Capacity, had - tanks[0].Capacity], yard.Levels(fourth));
        Assert.True(change.Dumped < Burnt, $"{change.Dumped:0.000} kg went missing");

        // The same design committed again is no change, and the ship that came out of three edits flies as the
        // server flies it.
        Assert.Equal(EditorPhase.Open, yard.Open(0).Phase);
        Assert.Equal(EditorReason.NoChange, yard.Commit(0, PartYard.Bytes(yard.DesignOf(fourth).Parts!, yard.DesignOf(fourth))).Reason);
        rig.Clients[0].Input.CancelEdit();
        yard.Step(60);
        rig.Reset();
        rig.Fly(new PlayerControls { ToggleComputer = true }, 45);
        Assert.False(rig.Snap().ComputerOff);
        rig.Fly(new PlayerControls { Forward = 1, Strafe = 1, Roll = -1 }, 300);
        rig.Fly(default, 300);
        rig.AssertNeverCorrected("after three edits");
        output.WriteLine($"edited three times: {rig.Figures}");
    }

    [Fact]
    public void TheHullThatReplacesAnEditedOneGoesOnAsThePointOfTheOldHullAtItsMassCentreWent()
    {
        using var yard = new PartYard();
        var rig = yard.Rig;
        yard.ToDrone(0);
        var created = yard.NewShip(0, "Kestrel");
        var built = yard.Apply(0, yard.Skiff, yard.DesignOf(created));
        yard.Board(0, built);
        yard.Fill(built);

        // Thrusting and turning onto a heading well off the nose, the computer is switched off in mid-turn and the
        // keys let go: the ship tumbles on, and its tanks are then emptied so that nothing it has can push it.
        var aim = rig.Hulls.State(PartYard.Index(built)).Orientation;
        var held = new PlayerControls { Forward = 1, Roll = 1, Align = true, Aim = Vector3.Transform(Vector3.Normalize(new Vector3(1, 0.6f, -0.2f)), aim) };
        rig.Fly(held, 50);
        held.ToggleComputer = true;
        rig.Fly(held, 1);
        rig.Fly(default, 45);
        Assert.True(rig.Snap().ComputerOff);
        yard.SetLevels(built, 0);
        yard.Step(5);
        Assert.Equal(EditorPhase.Open, yard.Open(0).Phase);

        // Cut back to the parts before its tank in the tree's order, the mass centre lies well forward of where it lay.
        var skiff = yard.Skiff.Parts.ToArray();
        var tank = Array.FindIndex(skiff, part => part.Type == "tank");
        var change = Rebuild(yard, built, yard.Tree(skiff[..tank]));
        var across = Vector3.Cross(change.Before.AngularVelocity, change.Shift);
        Assert.True(change.Shift.Length() > 0.5f && across.Length() > 0.1f, $"the mass centre moved {change.Shift.Length():0.00} m and the spin gives that {across.Length():0.00} m/s");

        // A dry ship's first tick changes its spin by its wheels alone, never its velocity: the new hull has, to
        // the float, the velocity of the old hull's point where its mass centre now is.
        var expected = change.Before.Velocity + Vector3.Transform(across, change.Before.Orientation);
        Assert.Equal(expected, change.After.Velocity);
        Assert.NotEqual(change.Before.Velocity, change.After.Velocity);
        output.WriteLine($"replaced in mid-tumble: mass centre {change.Shift.Length():0.00} m forward, velocity changed by {(change.After.Velocity - change.Before.Velocity).Length():0.000} m/s, as that point's was");

        // And the pilot's client is given the new hull as it is: nothing to correct from there.
        rig.Fly(new PlayerControls { ToggleComputer = true }, 45);
        rig.Reset();
        rig.Fly(new PlayerControls { Roll = -1 }, 240);
        rig.Fly(default, 240);
        rig.AssertNeverCorrected("after the replacement");
    }

    [Fact]
    public void AWorldSavedWithAShipAPlayerBuiltLoadsItAsItWasAndItIsFlownAndEditedAgain()
    {
        // Nothing of a part ship a player built is new to a save: its design is in the world's catalogue as the
        // bytes the server admitted, and its hull is a hull. So the codec is the one it was; this holds that it is enough.
        MemoryWorld folder;
        HullState state;
        double[] tanks;
        ulong[] alive;
        ulong entity;
        byte[] bytes;
        using (var yard = new PartYard(world: content => SaveRig.NewWorld(content)))
        {
            var rig = yard.Rig;
            folder = yard.World!;
            yard.ToDrone(0);
            var created = yard.NewShip(0, "Kestrel");
            var skiff = yard.Skiff.Parts.ToArray();
            var tank = Array.FindIndex(skiff, part => part.Type == "tank");
            skiff[tank] = skiff[tank] with { Steps = 3 };
            var built = yard.Apply(0, yard.Tree(skiff), yard.DesignOf(created));
            yard.Board(0, built);
            yard.SetLevels(built, yard.DesignOf(built).Tanks[0].Capacity * 0.6);
            rig.Fly(new PlayerControls { Forward = 1, Roll = 1, Boost = true }, 180);
            rig.Fly(new PlayerControls { Strafe = 1, Vertical = -1, Roll = -1 }, 150);
            bytes = DesignBytes.Encode(yard.DesignOf(built));
            entity = rig.Hulls.Info(PartYard.Index(built)).Entity;

            // The close freezes the world between two intervals; what is read here is what the final save holds.
            yard.Close();
            state = rig.Hulls.State(PartYard.Index(built));
            tanks = yard.Levels(built);
            alive = rig.Hulls.Blocks(PartYard.Index(built)).ToArray();
            Assert.True(state.Velocity.Length() > 30f && state.AngularVelocity.Length() > 0.3f, "saved in mid-manoeuvre");
        }

        Assert.True(folder.Clean);
        var saved = folder.Decode();

        // The world holds the example ship the player was given and the ship the player built, and the design of
        // each: the built one as the bytes the server admitted.
        Assert.Equal(2, saved.HullCount);
        var kept = saved.Hulls.Take(saved.HullCount).Single(hull => hull.Entity == entity);
        Assert.Equal(bytes, saved.Designs[kept.Design]);
        var keptState = kept.State;
        Assert.Equal(default, keptState.Fuel);
        keptState.Fuel = state.Fuel;
        Assert.Equal(state, keptState);
        Assert.Equal(tanks.Select(BitConverter.DoubleToInt64Bits), saved.TankFuel.Skip(kept.TankStart).Take(kept.Tanks).Select(BitConverter.DoubleToInt64Bits));

        using (var yard = new PartYard(world: _ => folder))
        {
            // The owner finds the ship it flew: the same ship, of the same design, with the parts and fuel it had.
            var rig = yard.Rig;
            Assert.Equal(2, rig.Hulls.Count);
            Assert.Equal(entity, rig.Info.Entity);
            Assert.Equal("Kestrel", rig.Design.Name);
            Assert.Equal(bytes, DesignBytes.Encode(rig.Design));
            Assert.Equal(alive, rig.Hulls.Blocks(rig.Slot).ToArray());
            Assert.True(yard.Levels(rig.Own)[0] <= tanks[0] && yard.Levels(rig.Own)[0] > tanks[0] - 200, "the tank holds what it held, less what was burnt since");
            rig.Fly(new PlayerControls { Forward = -1, Roll = -1 }, 150);
            rig.Fly(new PlayerControls { Strafe = 1, Vertical = 1 }, 120);
            rig.Fly(default, 240);
            rig.AssertNeverCorrected("after the load");
            Assert.Equal(0, rig.Contacts);

            // And it is a part ship like any other: opened in the workshop again, changed and applied.
            Assert.Equal((EditorPhase.Open, EditorReason.None), (yard.Open(0).Phase, yard.Editor(0).Reason));
            var held = yard.Levels(rig.Own);
            var again = yard.Apply(0, yard.Skiff, rig.Design);
            Assert.True(yard.Until(() => yard.Own(0) == again), "the pilot flies the rebuilt ship");
            Assert.Equal(yard.Skiff.Parts.Length, yard.DesignOf(again).Parts!.Parts.Length);
            Assert.True(yard.Levels(again)[0] <= held[0] && yard.Levels(again)[0] > yard.DesignOf(again).Tanks[0].Capacity * 0.5, "its fuel came with it");
            output.WriteLine($"after the load: {rig.Figures}");
        }
    }

    /// <summary>
    /// An escape drone edited into another design is still the pilot's escape drone (docs/hosting.md, protocol 42),
    /// and a world saved while it is flown loads again: the load rule takes an escape drone of any design the drone
    /// may be edited into, the edit's own rule, not only the drone's design.
    /// </summary>
    [Fact]
    public void AnEscapeDroneEditedIntoAnotherDesignIsSavedAndLoadsAgainAsTheEscapeDrone()
    {
        MemoryWorld folder;
        byte[] bytes;
        ulong entity;
        using (var yard = new PartYard(world: content => SaveRig.NewWorld(content)))
        {
            var rig = yard.Rig;
            folder = yard.World!;
            var drone = yard.ToDrone(0);
            Assert.Equal((EditorPhase.Open, EditorReason.None), (yard.Open(0).Phase, yard.Editor(0).Reason));
            var edited = yard.Apply(0, yard.Skiff, yard.DesignOf(drone));
            Assert.True(yard.Until(() => yard.Own(0) == edited && rig.Snap(0).OwnIsDrone), "the pilot flies the edited drone, still the escape drone");
            Assert.NotEqual(rig.Server.Content.DroneDesign, rig.Hulls.Info(PartYard.Index(edited)).Design);
            bytes = DesignBytes.Encode(yard.DesignOf(edited));
            entity = rig.Hulls.Info(PartYard.Index(edited)).Entity;
            yard.Close();
        }

        Assert.True(folder.Clean);
        using (var yard = new PartYard(world: _ => folder))
        {
            var rig = yard.Rig;
            Assert.Equal(entity, rig.Info.Entity);
            Assert.True(rig.Info.EscapeDrone, "the edited drone is loaded as the escape drone");
            Assert.Equal(bytes, DesignBytes.Encode(rig.Design));
            Assert.True(yard.Until(() => rig.Snap(0).OwnIsDrone), "the client is told it flies its drone");
        }
    }

    // The Skiff with every bay's cover closed, as a player closes them in the workshop's draft.
    private static PartTree Covered(PartTree tree)
    {
        var draft = new PartDraft(tree, 8);
        for (var i = 0; i < draft.Count; i++)
            if (draft.Option(i, PartOption.Cover) == PartOption.Open)
                Assert.Equal(PartEdit.Done, draft.SetOption(i, PartOption.Cover, PartOption.Closed));
        Assert.Equal(3, PartCovers.Count(draft.Tree));
        return draft.Tree;
    }

    /// <summary>
    /// A bay's cover is in the design a player launches (docs/roadmap/ships-rework.md, "A part's options"): the
    /// server admits it with the figures of the open ship, another player's client is sent it and lists the modules
    /// under it as covered, and an edit that only opens a cover keeps every tank's fuel.
    /// </summary>
    [Fact]
    public void ABaysClosedCoverReachesTheServerAndAnotherPlayerAndAnEditOfItMovesNoFuel()
    {
        using var yard = new PartYard(clients: 2);
        var rig = yard.Rig;
        var given = rig.Design;
        Assert.Equal(0, PartCovers.Count(given.Parts!));
        yard.ToDrone(0);
        var created = yard.NewShip(0, "Kestrel");
        var built = yard.Apply(0, Covered(yard.Skiff), yard.DesignOf(created));
        var design = yard.DesignOf(built);
        Assert.Equal(3, PartCovers.Count(design.Parts!));
        var bytes = DesignBytes.Encode(design);

        // Look only: the server's figures are those of the open ship it gave the player.
        Assert.Equal(given.Flight, design.Flight);
        Assert.Equal(given.Stats, design.Stats);
        Assert.Equal(given.ShellStep, design.ShellStep);
        Assert.Equal(given.BlockOffsets.ToArray(), design.BlockOffsets.ToArray());
        Assert.Equal(given.BlockHalfExtents.ToArray(), design.BlockHalfExtents.ToArray());

        // Both players have the design with its covers closed, to the byte, and draw its modules as covered.
        Assert.True(yard.Until(() => rig.Seen(built, 1) is not null), "the other player sees the built ship");
        for (var client = 0; client < 2; client++)
        {
            var theirs = rig.Snap(client).Content.Designs[rig.Seen(built, client)!.Value.Design];
            Assert.Equal(bytes, DesignBytes.Encode(theirs));
            Assert.Equal(3, PartCovers.Count(theirs.Parts!));
            var list = Prospect.Client.World.WorldView.ListPartHulls([theirs], out _, out _)[0]!;
            var covered = list.Count(part => part.Covered);
            Assert.True(covered >= 3, $"client {client} hides {covered} modules");
            for (var i = 0; i < list.Length; i++)
                Assert.Equal(PartCovers.Over(design.Parts!, i) >= 0, list[i].Covered);
        }

        // Flown, then edited again with one cover opened: the same parts, so the tank keeps what it held.
        yard.Board(0, built);
        var capacity = design.Tanks[0].Capacity;
        yard.SetLevels(built, capacity * 0.5);
        Assert.Equal((EditorPhase.Open, EditorReason.None), (yard.Open(0).Phase, yard.Editor(0).Reason));
        var again = new PartDraft(design.Parts!, 8);
        var bay = Array.FindIndex(design.Parts!.Parts.ToArray(), part => part.Type == "serviceBay");
        Assert.Equal(PartEdit.Done, again.SetOption(bay, PartOption.Cover, PartOption.Open));
        var rebuilt = yard.Apply(0, again.Tree, design);
        Assert.True(yard.Until(() => yard.Own(0) == rebuilt), "the pilot flies the rebuilt ship");
        Assert.Equal(2, PartCovers.Count(yard.DesignOf(rebuilt).Parts!));
        Assert.InRange(yard.Levels(rebuilt)[0], capacity * 0.5 - Burnt, capacity * 0.5);
        Assert.True(yard.Until(() => rig.Seen(rebuilt, 1) is { } seen && PartCovers.Count(rig.Snap(1).Content.Designs[seen.Design].Parts!) == 2),
            "the other player sees the ship with one bay open");
        output.WriteLine($"covers: {bytes.Length} bytes of design, {yard.Designs} designs in the catalogue");
    }

    /// <summary>A saved world gives a ship back with the covers its builder closed: the design's bytes hold them.</summary>
    [Fact]
    public void AWorldSavedWithClosedBaysLoadsThemClosed()
    {
        MemoryWorld folder;
        byte[] bytes;
        ulong entity;
        using (var yard = new PartYard(world: content => SaveRig.NewWorld(content)))
        {
            var rig = yard.Rig;
            folder = yard.World!;
            yard.ToDrone(0);
            var created = yard.NewShip(0, "Kestrel");
            var built = yard.Apply(0, Covered(yard.Skiff), yard.DesignOf(created));
            yard.Board(0, built);
            bytes = DesignBytes.Encode(yard.DesignOf(built));
            entity = rig.Hulls.Info(PartYard.Index(built)).Entity;
            yard.Close();
        }

        Assert.True(folder.Clean);
        var saved = folder.Decode();
        var kept = saved.Hulls.Take(saved.HullCount).Single(hull => hull.Entity == entity);
        Assert.Equal(bytes, saved.Designs[kept.Design]);

        using (var yard = new PartYard(world: _ => folder))
        {
            var rig = yard.Rig;
            Assert.Equal(entity, rig.Info.Entity);
            Assert.Equal(bytes, DesignBytes.Encode(rig.Design));
            Assert.Equal(3, PartCovers.Count(rig.Design.Parts!));
            var theirs = rig.Snap().Content.Designs[rig.Seen(rig.Own)!.Value.Design];
            Assert.Equal(3, PartCovers.Count(theirs.Parts!));
            Assert.Equal(bytes, DesignBytes.Encode(theirs));
            rig.Fly(new PlayerControls { Roll = 1 }, 120);
            rig.AssertNeverCorrected("after the load, covers closed");
        }
    }

    // The most a ship burns in the one tick its new hull has flown when it is read: its dampeners, at the least.
    private const double Burnt = 1.5;

    [Fact]
    public void ARepairOfAWholePartShipIsNoChangeAndAContainerIsRefusedAsAPartShipAndTheEditStaysOpen()
    {
        using var yard = new PartYard();
        var rig = yard.Rig;
        var own = yard.Own(0);
        Assert.NotNull(yard.DesignOf(own).Parts);
        var view = yard.Open(0);
        Assert.Equal(EditorPhase.Open, view.Phase);

        // A ship of parts is repaired as a ship of blocks is (PartShipLossTests), so a whole one has nothing to
        // repair; and it has no rack a container could go in.
        var asks = new (Action Ask, EditorReason Answer)[]
        {
            (() => rig.Clients[0].Input.RepairEdit(view.Token), EditorReason.NoChange),
            (() => rig.Clients[0].Input.AddContainer(view.Token, 0, 1, -1), EditorReason.NoRack),
        };
        foreach (var (ask, answer) in asks)
        {
            var serial = yard.Editor(0).Serial;
            ask();
            Assert.True(yard.Until(() => yard.Editor(0).Serial != serial), "the server should answer");
            Assert.Equal((EditorPhase.Open, answer), (yard.Editor(0).Phase, yard.Editor(0).Reason));
        }

        Assert.Equal(own, yard.Own(0));
    }

    [Fact]
    public void AnEditThatGrowsAPartShipPastWhatTheSavedWorldHasRoomForIsRefusedAndTheShipStaysAsItWas()
    {
        // One owner, and blocks enough for the example ship, its drone, the lone cockpit and the drone the save
        // keeps back for the owner, but one short of the cockpit growing into a second example ship.
        using var yard = new PartYard(world: content => SaveRig.NewWorld(content), limits: content =>
        {
            var ship = content.PartShip!.Tree.Parts.Length;
            var drone = content.Designs[content.DroneDesign].BlockCount;
            return SaveLimits.Default with { MaxOwners = 1, MaxBlocks = 2 * ship + 2 * drone - 1 };
        });
        var rig = yard.Rig;
        yard.ToDrone(0);
        var created = yard.NewShip(0, "Kestrel");
        var lone = yard.DesignOf(created);
        var designs = yard.Designs;

        var view = yard.Commit(0, PartYard.Bytes(yard.Skiff, lone));
        Assert.Equal(EditorReason.HullLimit, view.Reason);
        Assert.Equal(EditorPhase.Closed, view.Phase);
        Assert.True(rig.Hulls.IsAlive(PartYard.Handle(created)), "the ship that was edited is still there");
        Assert.Same(lone, yard.DesignOf(created));
        Assert.True(yard.Designs >= designs);
    }

    [Fact]
    public void ASecondShipOfPartsAskedBeforeTheCommitCooldownHasRunIsRefusedAsTooSoon()
    {
        using var yard = new PartYard(commit: 60);
        yard.ToDrone(0);
        yard.NewShip(0, "Kestrel");
        yard.Rig.Clients[0].Input.CancelEdit();
        Assert.True(yard.Until(() => yard.Editor(0).Phase == EditorPhase.Closed), "the edit should close");

        var hulls = yard.Rig.Hulls.Count;
        var answer = yard.AskNewShip(0, "Merlin");
        Assert.Equal((NewShipStatus.Refused, EditorReason.TooSoon), (answer.Status, answer.Reason));
        Assert.Equal(hulls, yard.Rig.Hulls.Count);
    }

    [Fact]
    public void AHullDamagedWhileItsDesignIsSentEndsTheEditWhenTheLastByteIsInAndNothingIsDecoded()
    {
        using var yard = new PartYard();
        var rig = yard.Rig;
        yard.ToDrone(0);
        var created = yard.NewShip(0, "Kestrel");
        var bytes = PartYard.Bytes(yard.Skiff, yard.DesignOf(created));
        Assert.True(bytes.Length <= EditorDataMessage.MaxChunk, "one chunk is the last one");

        var token = yard.Editor(0).Token;
        var request = new byte[EditorRequestMessage.MaxWireSize];
        var writer = new NetWriter(request);
        new EditorRequestMessage { Kind = EditorRequestKind.Commit, Token = token, Total = bytes.Length }.Write(ref writer, SHA256.HashData(bytes));
        rig.Raw(0, NetChannel.Reliable, writer.Written);
        Assert.True(yard.Until(() => yard.Editor(0).Phase == EditorPhase.Receiving), "the server should take the announcement");

        // Hit between the last tick's check and the last byte: only the check when the bytes are complete sees it.
        rig.Hulls.Info(PartYard.Index(created)).DamageTick = long.MaxValue;
        var data = new byte[EditorDataMessage.HeaderBytes + EditorDataMessage.MaxChunk];
        writer = new NetWriter(data);
        EditorDataMessage.Write(ref writer, token, 0, bytes);
        rig.Raw(0, NetChannel.Bulk, writer.Written);
        rig.Deliver(0);

        var connection = ((Array)typeof(ServerHost).GetField("_connections", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(rig.Server)!).GetValue(0)!;
        Assert.Equal(EditorPhase.Closed, (EditorPhase)connection.GetType().GetField("EditPhase")!.GetValue(connection)!);
        Assert.Null(connection.GetType().GetField("EditUpload")!.GetValue(connection));
        Assert.True(yard.Until(() => yard.Editor(0).Phase == EditorPhase.Closed), "the builder is told");
        Assert.Equal(EditorReason.Damaged, yard.Editor(0).Reason);
    }

    [Fact]
    public void ADesignWhoseColourIsANegativeZeroWhereTheHullsIsZeroIsAnotherKind()
    {
        // -0 and +0 compare equal as floats, but they are other bytes, another hash and another design: the kind an
        // edit keeps is the very colour, bit for bit.
        using var yard = new PartYard(edit: files => files.Replace("ships/fleet.json", "\"name\": \"Starter\", \"class\": \"ship\", \"color\": [0.46, 0.48, 0.52]", "\"name\": \"Starter\", \"class\": \"ship\", \"color\": [0.46, 0.48, 0]"));
        yard.ToDrone(0);
        var created = yard.NewShip(0, "Kestrel");
        var lone = yard.DesignOf(created);
        Assert.Equal(0, BitConverter.SingleToInt32Bits(lone.Color.Z));

        var negative = PartDesigns.Encode(lone.Name, lone.Class, lone.Color with { Z = -0f }, yard.Skiff);
        var view = yard.Commit(0, negative);
        Assert.Equal((EditorPhase.Open, EditorReason.WrongKind), (view.Phase, view.Reason));
        Assert.True(yard.Rig.Hulls.IsAlive(PartYard.Handle(created)), "the hull was not replaced");

        // The very colour is applied.
        Assert.NotEqual(created, yard.Apply(0, yard.Skiff, lone));
    }

    [Fact]
    public void TanksFilledByTheDebugFillAreWeighedAtOnce()
    {
        // A ship of parts weighs what its tanks hold, and between ticks its figures are those of the tanks it has:
        // a hull that strikes it before it steps again, and a save, read them.
        using var yard = new PartYard();
        var rig = yard.Rig;
        var own = yard.Own(0);
        var slot = PartYard.Index(own);
        var design = yard.DesignOf(own);
        yard.SetLevels(own, new double[design.Tanks.Length]);
        yard.Step(2);
        var view = yard.Open(0);
        var dry = rig.Hulls.Flight(slot).Mass;

        var request = new EditorRequestMessage { Kind = EditorRequestKind.FillTank, Token = view.Token, FillCount = design.Tanks.Length };
        for (var i = 0; i < design.Tanks.Length; i++) request.Blocks[i] = design.Tanks[i].Block;
        var bytes = new byte[EditorRequestMessage.MaxWireSize];
        var writer = new NetWriter(bytes);
        request.Write(ref writer, default);
        rig.Raw(0, NetChannel.Reliable, writer.Written);
        rig.Deliver(0);

        Assert.All(yard.Levels(own), (level, i) => Assert.Equal((double)design.Tanks[i].Capacity, level));
        rig.Hulls.BlockStates.Figures(design, rig.Hulls.Info(slot).BlockState, out var full, out _);
        Assert.True(full.Mass > dry + 10, $"full {full.Mass} t, dry {dry} t");
        Assert.Equal(full.Mass, rig.Hulls.Flight(slot).Mass);
        Assert.Equal(full.CenterOfMass, rig.Hulls.Flight(slot).CenterOfMass);
    }

    private static void Near(double[] expected, double[] actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (var i = 0; i < expected.Length; i++)
            Assert.True(actual[i] <= expected[i] + 1e-9 && actual[i] > expected[i] - Burnt, $"tank {i} holds {actual[i]:0.000} kg, {expected[i]:0.000} kg was carried into it");
    }

    /// <summary>What an applied edit made of a flown hull: its state the tick before, the new hull's a tick on.</summary>
    private readonly record struct Change(uint Hull, HullState Before, HullState After, Vector3 Shift, double[] Held, double Dumped);

    /// <summary>
    /// Applies a tree to the flown hull and holds the new hull against the old one: the same ship and pilot, the
    /// command part where it stood, turned as it was, and no fuel made. The new hull has flown one tick when it is
    /// read, on the input every hull has before its pilot's first: dampeners on, which a ship with fuel fires.
    /// </summary>
    private static Change Rebuild(PartYard yard, uint old, PartTree tree)
    {
        var rig = yard.Rig;
        var from = yard.DesignOf(old);
        var entity = rig.Hulls.Info(PartYard.Index(old)).Entity;
        Assert.True(rig.Clients[0].Input.CommitEdit(yard.Editor(0).Token, PartYard.Bytes(tree, from)));

        // The hull flies on while its design goes up; what it was is read in the tick before it is replaced.
        HullState before = default;
        Vector3 centre = default;
        double[] held = [];
        for (var n = 0; n < 2400 && rig.Hulls.IsAlive(PartYard.Handle(old)); n++)
        {
            before = rig.Hulls.State(PartYard.Index(old));
            centre = rig.Hulls.Flight(PartYard.Index(old)).CenterOfMass;
            held = yard.Levels(old);
            yard.Settle();
            yard.Step();
        }

        Assert.False(rig.Hulls.IsAlive(PartYard.Handle(old)), $"the edit should be applied: {yard.Editor(0).Phase}, {yard.Editor(0).Reason}");
        Assert.True(before.AngularVelocity.Length() > 0.05f && before.Velocity.Length() > 5f, "the ship was edited under way and turning");

        // The same ship: the hull that has its durable name. It was made before the hulls stepped and has stepped once.
        var slot = -1;
        for (var i = 0; i < rig.Hulls.Slots; i++)
            if (rig.Hulls.IsAliveAt(i) && rig.Hulls.Info(i).Entity == entity) slot = i;
        Assert.True(slot >= 0, "the ship is still there");
        Assert.True(rig.Hulls.Info(slot).Piloted);
        var after = rig.Hulls.State(slot);
        var shift = rig.Hulls.Flight(slot).CenterOfMass - centre;
        const float tick = 1f / 60;

        // The command part stands where it stood and the ship is turned as it was, but for the one tick flown since.
        var spin = before.AngularVelocity.Length();
        var went = (float)(after.Position - before.Position).Length;
        Assert.True(went < (before.Velocity.Length() + spin * centre.Length()) * tick * 1.5f + 0.01f, $"the command part jumped {went:0.000} m");
        var turned = 2 * MathF.Acos(Math.Min(1, MathF.Abs(Quaternion.Dot(before.Orientation, after.Orientation))));
        Assert.True(turned < spin * tick * 1.5f + 1e-3f, $"the ship was turned {turned:0.0000} rad");
        var slowed = (after.AngularVelocity - before.AngularVelocity).Length();
        Assert.True(slowed < 0.15f, $"the ship turns as it turned: {slowed:0.000} rad/s off");
        var pushed = (after.Velocity - before.Velocity - Vector3.Transform(Vector3.Cross(before.AngularVelocity, shift), before.Orientation)).Length();
        Assert.True(pushed < 0.6f, $"the ship goes on as it went: {pushed:0.000} m/s off");

        Assert.True(yard.Until(() => yard.Editor(0).Phase == EditorPhase.Applied && yard.Own(0) == yard.Editor(0).Hull), "the pilot should fly the rebuilt hull");
        var next = yard.Editor(0).Hull;
        Assert.Equal(slot, PartYard.Index(next));
        Assert.Equal(old, yard.Editor(0).ReplacedHull);
        Assert.Equal(from.Name, yard.DesignOf(next).Name);
        var dumped = held.Sum() - yard.Levels(next).Sum();
        Assert.True(dumped > -1e-6, $"an edit made {-dumped:0.000} kg of fuel");
        return new Change(next, before, after, shift, held, dumped);
    }
}

/// <summary>
/// A server that hands out part ships with quick editor rules and the debug fill allowed, and its clients. Every step
/// each client says it has installed the designs it knows, as its renderer does, unless the test holds one back.
/// </summary>
internal sealed class PartYard : IDisposable
{
    private readonly ContentCopy _files = new();
    internal readonly PartShipRig Rig;
    internal readonly GameContent Content;

    /// <summary>Clients that do not say a design is installed until the test lets them.</summary>
    internal readonly bool[] Held;

    /// <summary>The saved world the server keeps, when the yard was given one.</summary>
    internal readonly MemoryWorld? World;

    /// <summary>
    /// <paramref name="world"/> gives the saved world the server opens, from the yard's content: a new one, or one
    /// an earlier yard closed. <paramref name="escorts"/> gives each player that many block ships beside the part ship.
    /// <paramref name="limits"/> gives that world's save limits. <paramref name="firstShip"/> is the ship a new owner
    /// is given: the example ship of parts unless a test asks for the starter.
    /// </summary>
    internal PartYard(int clients = 1, int quiet = 1, int commit = 0, int peerWait = 0, int ready = 5, int partBytes = 3869,
        int escorts = 0, Action<ContentCopy>? edit = null, Func<GameContent, MemoryWorld>? world = null, Func<GameContent, SaveLimits>? limits = null,
        FirstShipChoice firstShip = FirstShipChoice.Example)
    {
        _files.Write("net/editor.json", $$"""{ "quietSeconds": {{quiet}}, "uploads": 2, "uploadSeconds": 5, "readySeconds": {{ready}}, "peerWaitSeconds": {{peerWait}}, "commitSeconds": {{commit}}, "partDesignBytes": {{partBytes}} }""");
        edit?.Invoke(_files);
        Content = _files.Load();
        Held = new bool[clients];
        World = world?.Invoke(Content);
        WorldPersistence? kept = null;
        if (World is not null)
        {
            var open = MemoryWorldStore.Open(World, SaveCompatibility.Of(Content));
            Assert.Equal(OpenOutcome.Opened, open.Outcome);
            kept = new WorldPersistence(open.Store!, open.Snapshot!, open.Generation) { FinalRetryMilliseconds = 1, Limits = limits?.Invoke(Content) ?? SaveLimits.Default };
        }

        Rig = new PartShipRig(clients, (clock, players) => new ServerConfig
        {
            MaxPlayers = players,
            Clock = clock,
            FirstShip = firstShip,

            // Open space: a ship that flies a long manoeuvre blind meets a rock in the home sector, and is lost there.
            // A saved world keeps its own.
            SpawnSector = kept is null ? new SectorCoord(-5, 0, 0) : default,
            AllowDebugFill = kept is null,
            ScriptedEscorts = escorts,
            World = kept,
        }, Content);
    }

    /// <summary>Closes the server's world as a player leaving does, and waits for the final save.</summary>
    internal void Close()
    {
        Rig.Server.BeginClose();
        for (var n = 0; n < 20000 && !Rig.Server.Close.Completed; n++)
        {
            Rig.Step();
            Thread.Sleep(1);
        }

        Assert.True(Rig.Server.Close.Clean, "the world should close clean");
    }

    /// <summary>The example ship's tree under the server's catalogue: a tree known to be a ship.</summary>
    internal PartTree Skiff => Content.PartShip!.Tree;

    internal static int Index(uint hull) => (int)(hull & 0xFFFF);

    internal static HullHandle Handle(uint hull) => new((int)(hull & 0xFFFF), (int)(hull >> 16));

    internal uint Own(int client)
    {
        var snapshot = Rig.Snap(client);
        return snapshot.Hulls[snapshot.OwnHull].Id;
    }

    internal EditorView Editor(int client) => Rig.Snap(client).Editor;

    /// <summary>The design the server has for a hull.</summary>
    internal HullDesign DesignOf(uint hull) => Rig.Field.Designs[Rig.Hulls.Info(Index(hull)).Design];

    internal void Step(int count = 1)
    {
        for (var n = 0; n < count; n++)
        {
            Rig.Step();
            for (var i = 0; i < Rig.Clients.Length; i++)
                if (!Held[i]) Rig.Clients[i].Input.ReportInstalledDesigns(Rig.Snap(i).Content.Designs.Length);
        }
    }

    /// <summary>Steps until a condition holds, waiting each step for the checks and decodes that are running.</summary>
    internal bool Until(Func<bool> condition, int steps = 2400)
    {
        for (var n = 0; n < steps && !condition(); n++)
        {
            Settle();
            Step();
        }

        return condition();
    }

    internal void Settle()
    {
        TestWorkers.Settle(Rig.Server);
        for (var i = 0; i < Rig.Clients.Length; i++)
            TestWorkers.Settle(Rig.Clients[i], "client " + i);
    }

    /// <summary>Steps out of the hull into the escape drone and returns the drone.</summary>
    internal uint ToDrone(int client)
    {
        var ship = Own(client);
        Rig.Clients[client].Input.RequestControl(0);
        Assert.True(Until(() => Own(client) != ship && Rig.Snap(client).OwnIsDrone), "the player should be in the drone");
        return Own(client);
    }

    /// <summary>Asks for a new ship of parts from the drone and returns the hull the server made and opened an edit on.</summary>
    internal uint NewShip(int client, string name)
    {
        var serial = Rig.Snap(client).NewShip.Serial;
        Assert.True(Rig.Clients[client].Input.RequestNewShip(name));
        Assert.True(Until(() => Rig.Snap(client).NewShip.Serial != serial && Rig.Snap(client).NewShip.Status is NewShipStatus.Created or NewShipStatus.Refused), "the server should answer a new ship");
        var answer = Rig.Snap(client).NewShip;
        Assert.True(answer.Status == NewShipStatus.Created, $"new ship refused: {answer.Reason}");
        Assert.True(Until(() => Rig.Seen(answer.Hull, client) is not null), "the builder should see the new hull");
        return answer.Hull;
    }

    /// <summary>Asks for a new ship from the drone and returns the server's answer, a refusal included.</summary>
    internal NewShipView AskNewShip(int client, string name)
    {
        var serial = Rig.Snap(client).NewShip.Serial;
        Assert.True(Rig.Clients[client].Input.RequestNewShip(name));
        Assert.True(Until(() => Rig.Snap(client).NewShip.Serial != serial && Rig.Snap(client).NewShip.Status is NewShipStatus.Created or NewShipStatus.Refused), "the server should answer a new ship");
        return Rig.Snap(client).NewShip;
    }

    /// <summary>
    /// Announces and sends bytes for the open edit as a client's link would, whatever its own code would have
    /// refused to send, and returns where the edit stands once the server has said something final about them.
    /// <paramref name="total"/> is the length announced, <paramref name="hash"/> the hash, when they are to lie;
    /// <paramref name="skew"/> sends the second chunk at an offset that is not where the first one ended.
    /// </summary>
    internal EditorView Raw(int client, byte[] bytes, byte[]? hash = null, int? total = null, int chunk = EditorDataMessage.MaxChunk, bool skew = false)
    {
        var token = Editor(client).Token;
        var serial = Editor(client).Serial;
        var request = new byte[EditorRequestMessage.MaxWireSize];
        var writer = new NetWriter(request);
        new EditorRequestMessage { Kind = EditorRequestKind.Commit, Token = token, Total = total ?? bytes.Length }.Write(ref writer, hash ?? SHA256.HashData(bytes));
        Rig.Raw(client, NetChannel.Reliable, writer.Written);
        Assert.True(Until(() => Editor(client).Serial != serial), "the server should answer an announcement");
        if (Editor(client).Phase != EditorPhase.Receiving) return Editor(client);
        var data = new byte[EditorDataMessage.HeaderBytes + EditorDataMessage.MaxChunk];
        for (var at = 0; at < bytes.Length; at += chunk)
        {
            writer = new NetWriter(data);
            EditorDataMessage.Write(ref writer, token, skew && at > 0 ? at + 1 : at, bytes.AsSpan(at, Math.Min(chunk, bytes.Length - at)));
            Rig.Raw(client, NetChannel.Bulk, writer.Written);
        }

        Assert.True(Until(() => Editor(client).Reason != EditorReason.None || Editor(client).Phase is EditorPhase.Applied or EditorPhase.Closed), "the server should decide an upload");
        return Editor(client);
    }

    /// <summary>The bytes a workshop sends for a tree, as a design of the hull's name, class and colour.</summary>
    internal static byte[] Bytes(PartTree tree, HullDesign like) => PartDesigns.Encode(like.Name, like.Class, like.Color, tree);

    /// <summary>Commits a tree for the open edit and returns the hull that replaced the edited one.</summary>
    internal uint Apply(int client, PartTree tree, HullDesign like)
    {
        var view = Commit(client, Bytes(tree, like));
        Assert.True(view.Phase == EditorPhase.Applied, $"the edit should be applied: {view.Phase}, {view.Reason}");
        Assert.True(Until(() => Rig.Seen(view.Hull, client) is not null), "the builder should see the rebuilt hull");
        return view.Hull;
    }

    /// <summary>Commits bytes for the open edit and returns where the edit stands once the server has decided.</summary>
    internal EditorView Commit(int client, byte[] bytes)
    {
        var token = Editor(client).Token;
        Assert.True(Rig.Clients[client].Input.CommitEdit(token, bytes));
        var serial = Editor(client).Serial;
        Assert.True(Until(() => Editor(client).Serial != serial && (Editor(client).Reason != EditorReason.None || Editor(client).Phase is EditorPhase.Applied or EditorPhase.Closed)), "the server should decide a commit");
        return Editor(client);
    }

    /// <summary>Asks to edit a hull, the one the client flies unless another is named, and returns the answer.</summary>
    internal EditorView Open(int client, uint hull = 0)
    {
        var serial = Editor(client).Serial;
        Rig.Clients[client].Input.RequestEdit(hull == 0 ? Own(client) : hull);
        Assert.True(Until(() => Editor(client).Serial != serial), "the server should answer a request to edit");
        return Editor(client);
    }

    /// <summary>Fills every tank a hull still has, as the server's own debug fill does.</summary>
    internal void Fill(uint hull)
    {
        var slot = Index(hull);
        var design = DesignOf(hull);
        var levels = Rig.Hulls.BlockStates.TankLevels(Rig.Hulls.Info(slot).BlockState);
        for (var i = 0; i < levels.Length; i++)
            if (BlockSet.Has(Rig.Hulls.Blocks(slot), design.Tanks[i].Block)) levels[i] = design.Tanks[i].Capacity;
        Rig.Hulls.State(slot).Fuel = TankFuel.Total(levels, design.Tanks);
    }

    /// <summary>What each tank of a hull holds on the server, in kilograms.</summary>
    internal double[] Levels(uint hull) => Rig.Hulls.BlockStates.TankLevels(Rig.Hulls.Info(Index(hull)).BlockState).ToArray();

    /// <summary>Sets what each tank of a hull holds on the server.</summary>
    internal void SetLevels(uint hull, params double[] kilograms)
    {
        var slot = Index(hull);
        var levels = Rig.Hulls.BlockStates.TankLevels(Rig.Hulls.Info(slot).BlockState);
        Assert.Equal(levels.Length, kilograms.Length);
        kilograms.CopyTo(levels);
        Rig.Hulls.State(slot).Fuel = TankFuel.Total(levels, DesignOf(hull).Tanks);
    }

    /// <summary>Takes control of a hull the player owns and waits until the client flies it.</summary>
    internal void Board(int client, uint hull)
    {
        Rig.Clients[client].Input.RequestControl(hull);
        Assert.True(Until(() => Own(client) == hull), "the player should fly the hull");
    }

    /// <summary>The server's catalogue of designs.</summary>
    internal int Designs => Rig.Server.Content.Designs.Length;

    /// <summary>A tree from part records, each after its parent in any order, under the server's catalogue.</summary>
    internal PartTree Tree(params PartInstance[] parts)
    {
        Assert.True(PartRules.TryCreate(Content.Parts, parts, preorder: false, out var tree, out _, out var error), error);
        return tree!;
    }

    public void Dispose()
    {
        Rig.Dispose();
        _files.Dispose();
    }
}
