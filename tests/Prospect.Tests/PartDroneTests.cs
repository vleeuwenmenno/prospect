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
/// Stage nine of the part ships: a ship built of parts keeps drones and scans by the rules a ship of blocks has. The
/// example is the Surveyor (<c>content/parts/surveyor.json</c>): a sensor mast on its cockpit, a gas scanner, an
/// asteroid scanner and an advanced locator on its first fuselage, a drone bay behind that, then a tractor beam over
/// a cargo rack.
/// </summary>
public sealed class PartDroneTests(ITestOutputHelper output)
{
    internal static readonly GameContent Content = GameContent.Load(AppPaths.Content(), GameContent.SurveyShipKey);

    /// <summary>The Surveyor as a design, built as a server builds it.</summary>
    internal static HullDesign Surveyor(GameContent? content = null) => Build(content ?? Content, (content ?? Content).PartShip!.Tree);

    internal static HullDesign Build(GameContent content, PartTree tree) =>
        HullDesign.OfParts("Surveyor", HullClass.Ship, Vector3.One, tree, content.Rules, content.Blocks.Limits);

    internal static HullDesign Build(GameContent content, params PartInstance[] parts)
    {
        Assert.True(PartRules.TryCreate(content.Parts, parts, preorder: false, out var tree, out _, out var error), error);
        return Build(content, tree!);
    }

    /// <summary>The shipped content with the Surveyor as its part ship and the part catalogue changed by <paramref name="parts"/>.</summary>
    internal static GameContent Variant(Action<JsonArray>? parts = null, Action<ContentCopy>? other = null)
    {
        using var copy = new ContentCopy();
        copy.Replace("ships/fleet.json", "\"file\": \"skiff\"", "\"file\": \"surveyor\"");
        if (parts is not null)
        {
            var node = JsonNode.Parse(copy.Read("parts/industrial.json"))!;
            parts(node["parts"]!.AsArray());
            copy.Write("parts/industrial.json", node.ToJsonString());
        }

        other?.Invoke(copy);
        return copy.Load();
    }

    /// <summary>The first part of a role in a design, in the tree's order.</summary>
    internal static int Part(HullDesign design, string role, int nth = 0)
    {
        var parts = design.Parts!.Resolved;
        for (var i = 0; i < parts.Length; i++)
            if (parts[i].Definition.Role == role && nth-- == 0) return i;
        throw new InvalidOperationException($"no {role}");
    }

    internal static List<int> Drones(PartShipRig rig)
    {
        var found = new List<int>();
        for (var i = 0; i < rig.Hulls.Slots; i++)
            if (rig.Hulls.IsAliveAt(i) && rig.Hulls.Info(i).WorkDrone) found.Add(i);
        return found;
    }

    internal static BayView Bays(PartShipRig rig, int client = 0) => rig.Snap(client).Bays;

    /// <summary>Ticks until <paramref name="done"/> holds, at most <paramref name="seconds"/> of play.</summary>
    internal static void Until(PartShipRig rig, Func<bool> done, float seconds, string what)
    {
        for (var i = 0; i < seconds * 60 && !done(); i++) rig.Step();
        Assert.True(done(), what);
    }

    // ---------------------------------------------------------------- the design

    [Fact]
    public void TheSurveyorListsItsBayScannersMastBeamAndRackAsTheCatalogueGivesThem()
    {
        var design = Surveyor();
        var tree = design.Parts!;
        for (var i = 0; i < tree.Parts.Length; i++)
            output.WriteLine($"PART {i,2} {tree.Resolved[i].Definition.Id} {tree.Resolved[i].Definition.Size} centre {design.BlockOffsets[i]} half {design.BlockHalfExtents[i]}");

        Assert.Single(design.Bays);
        var bay = design.Bays[0];
        Assert.Equal("droneBay", tree.Resolved[bay].Definition.Role);
        var spec = design.Types[bay].Bay!;
        Assert.Equal(new BaySpec(4, 2, 90, ModuleQuality.Common, 5000), spec);
        Assert.Equal(BlockFacing.Up, design.BayFace(bay));
        Assert.Equal(BlockFacing.Up, DroneBayRules.Hatch(design, bay));

        // The M bay keeps twice the drones and lets twice as many out at once; its drones carry what an S bay's do.
        var m = Content.Parts.Parts.ToArray().First(p => p.Role == "droneBay" && p.Size == "M").Bay!;
        Assert.Equal(new BaySpec(8, 4, 90, ModuleQuality.Common, 5000), m.Spec());

        Assert.Single(design.Tractors.ToArray());
        Assert.Empty(design.Lasers.ToArray());
        Assert.Empty(design.Hoppers);
        Assert.Equal(0, design.Bins.Length);
        Assert.True(design.Types[Part(design, "cargoRack")].Cargo > 0);
        Assert.True(TractorReach.PartOpening(design, design.FullSet, design.Tractors[0], Part(design, "cargoRack")));

        // The scanners are equipment by their parts: one more than the part's index, as a block ship's by its mount.
        PartHull.Figures(design, Content.Rules, design.FullSet, default, out _, out var stats);
        Assert.Equal(Part(design, "gasScanner") + 1, stats.GasScanner.Mount);
        Assert.Equal(Part(design, "asteroidScanner") + 1, stats.AsteroidScanner.Mount);
        Assert.Equal(Part(design, "advancedLocator") + 1, stats.AsteroidLocator.Mount);
        Assert.True(stats.AsteroidLocator.Filter);
        Assert.False(stats.GasScanner.Filter);

        // The figures a block ship's scanners have, to the digit.
        foreach (var (family, id) in new[] { (ModuleFamily.GasScanner, "gasScanner"), (ModuleFamily.AsteroidScanner, "asteroidScanner"), (ModuleFamily.AsteroidLocator, "advancedLocator") })
        {
            var block = Content.Blocks.Get(id).Module;
            var part = stats.Module(family);
            Assert.Equal((block.Quality, block.Mark, block.Range, block.Accuracy, block.ScanSeconds, block.PowerDraw, block.CooldownSeconds, block.Filter),
                (part.Quality, part.Mark, part.Range, part.Accuracy, part.ScanSeconds, part.PowerDraw, part.CooldownSeconds, part.Filter));
        }

        // What drones go round is the ship itself: a capsule along its length that just holds every part, not the
        // flight radius, which for a ship of parts is measured from its first part and is nearly its length.
        var keep = design.KeepOut;
        output.WriteLine($"KEEP OUT {keep.Radius:0.00} m round {keep.Half:0.00} m either way of {keep.Centre} along {keep.Axis}; flight radius {design.Flight.Radius:0.00} m");
        Assert.Equal(Vector3.UnitZ, keep.Axis);
        Assert.True(keep.Half > 2f * keep.Radius, "a long ship is a long capsule");
        Assert.True(design.Flight.Radius > 3f * keep.Radius);
        for (var i = 0; i < design.BlockCount; i++)
            for (var corner = 0; corner < 8; corner++)
            {
                var sign = new Vector3((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1);
                var point = design.BlockOffsets[i] + sign * design.BlockHalfExtents[i] - keep.Centre;
                var along = Math.Clamp(Vector3.Dot(point, keep.Axis), -keep.Half, keep.Half);
                Assert.True((point - keep.Axis * along).Length() <= keep.Radius + 1e-3f, $"part {i} sticks out of the capsule");
            }

        // A ship of blocks no longer than it is wide is the sphere through its box's corners.
        var pod = Content.Pod;
        Assert.True(pod.KeepOut.Radius <= pod.Flight.Radius + 1e-3f);

        // The mast senses farther than the cockpit, and only the cockpit charts.
        Assert.Equal(8000.0, design.PartSensorReach(design.FullSet));
        var mast = Part(design, "sensorMast");
        Assert.True(design.Types[mast].Sensor);
        Assert.False(design.Types[mast].Charting);
        Span<ulong> without = stackalloc ulong[design.FullSet.Length];
        design.FullSet.CopyTo(without);
        BlockSet.Remove(without, mast);
        Assert.Equal(5000.0, design.PartSensorReach(without));
    }
    // ---------------------------------------------------------------- launch, hold, recall

    internal static PartShipRig Rig(int clients = 1, GameContent? content = null) => new(clients, PartShipRig.OpenSpace, content ?? Content);

    [Fact]
    public void DronesLeaveAPartShipsBayHoldStationAboveItsHatchAndComeHomeWhileTheClientIsNeverCorrected()
    {
        using var rig = Rig();
        var design = rig.Design;
        Assert.Equal("droneBay", design.Parts!.Resolved[design.Bays[0]].Definition.Role);
        var bays = Bays(rig);
        Assert.Equal(rig.Own, bays.Hull);
        Assert.Equal(1, bays.Count);
        Assert.Equal((design.Bays[0], 4, 4, 0, 0, true, true), (bays.Bays[0].Block, bays.Bays[0].Capacity, bays.Bays[0].Stocked, bays.Bays[0].Out, bays.Bays[0].Pending, bays.Bays[0].Live, bays.Bays[0].HatchClear));

        rig.Reset();
        rig.Clients[0].Input.LaunchDrones(rig.Own, 3);
        Until(rig, () => Drones(rig).Count == 3 && Bays(rig).Bays[0].Out == 3, 20, "three drones came out");
        Assert.Equal(1, Bays(rig).Bays[0].Stocked);

        // They hold station on the hatch's side of the ship: above it, as the hatch faces up.
        rig.Step(600);
        var up = Vector3.Transform(Vector3.UnitY, rig.State.Orientation);
        foreach (var slot in Drones(rig))
        {
            var offset = rig.Hulls.State(slot).Position.RelativeTo(rig.State.Position);
            output.WriteLine($"DRONE {slot} up {Vector3.Dot(offset, up):0.00} m, {offset.Length():0.00} m off, {rig.Hulls.State(slot).Velocity.Length():0.000} m/s");
            Assert.True(Vector3.Dot(offset, up) > design.BlockHalfExtents[design.Bays[0]].Y, "a drone holds above the hatch");
            Assert.True(rig.Hulls.State(slot).Velocity.Length() < 0.5f, "a holding drone is at rest");
            Assert.Equal(rig.Info.Owner, rig.Hulls.Info(slot).Owner);
        }

        // Each is a ship of one part, the work drone craft, and the client shows them as hulls of that design.
        foreach (var slot in Drones(rig))
            Assert.Equal(PartDefinition.WorkDroneRole, Assert.Single(rig.Field.Designs[rig.Hulls.Info(slot).Design].Parts!.Resolved.ToArray()).Definition.Role);
        var seen = 0;
        var snapshot = rig.Snap();
        for (var i = 0; i < snapshot.HullCount; i++)
            if (snapshot.Hulls[i].Design == Content.WorkDroneDesign) seen++;
        Assert.Equal(3, seen);

        rig.Clients[0].Input.RecallDrones(rig.Own);
        Until(rig, () => Drones(rig).Count == 0 && Bays(rig).Bays[0].Stocked == 4, 60, "every drone docked");
        Assert.Equal(0, Bays(rig).Bays[0].Out);
        output.WriteLine(rig.Figures);
        rig.AssertNeverCorrected("with drones launched, holding and docking");
        Assert.Equal(0, rig.Contacts);
    }
    // ---------------------------------------------------------------- fetch

    internal static FreeContainers Loose(PartShipRig rig) => MiningFixtures.Field<FreeContainers>(rig.Server, "_containers");

    internal static int Resource(GameContent content, string id)
    {
        for (var i = 0; i < content.Galaxy.Resources.Length; i++) if (content.Galaxy.Resources[i].Id == id) return i;
        throw new InvalidOperationException(id);
    }

    /// <summary>A full container at <paramref name="offset"/> (the ship's own frame) from the flown hull, at rest with it.</summary>
    internal static uint Place(PartShipRig rig, GameContent content, Vector3 offset, int size, string resource = "iron", uint claim = 0)
    {
        var r = Resource(content, resource);
        var units = content.Cargo.Sizes[size].Units;
        var unit = (double)content.Cargo.UnitSize;
        Assert.True(Loose(rig).Add(content, new FreeContainer
        {
            Position = rig.State.Position + Vector3.Transform(offset, rig.State.Orientation),
            Velocity = rig.State.Velocity,
            Orientation = Quaternion.Identity,
            Size = size,
            Resource = r,
            Amount = units * unit * unit * unit * content.Cargo.Density(content.Galaxy.Resources[r].Id),
            Hull = content.Cargo.Sizes[size].Hull,
            ClaimOwner = claim,
        }, out var id));
        return id;
    }

    internal static int Held(PartShipRig rig) => rig.Hulls.BlockStates.Cargo(rig.Info.BlockState).Length;

    /// <summary>
    /// True once every drone out is on a hold order, at rest and at the place it holds as the autopilot counts
    /// arriving (<see cref="Autopilot.ArrivalDistance"/>: a drone at rest nearer than that is there).
    /// </summary>
    internal static bool Parked(PartShipRig rig)
    {
        var drones = Drones(rig);
        if (drones.Count == 0) return false;
        var orders = MiningFixtures.Field<TaskOrder[]>(rig.Server, "_orders");
        var count = MiningFixtures.Field<int>(rig.Server, "_orderCount");
        var parked = 0;
        for (var i = 0; i < count; i++)
        {
            if (orders[i].Task != OrderTask.Hold || !drones.Contains(orders[i].Actor.Index)) continue;
            var home = rig.Hulls.State(orders[i].Base.Index);
            var place = home.Position + HullRotation.Rotate(orders[i].Point, home.Orientation);
            if (rig.Hulls.State(orders[i].Actor.Index).Position.RelativeTo(place).Length() > Autopilot.ArrivalDistance) return false;
            if ((rig.Hulls.State(orders[i].Actor.Index).Velocity - home.Velocity).Length() > 0.05f) return false;
            parked++;
        }

        return parked == drones.Count;
    }

    [Fact]
    public void DronesFetchAContainerFromBeyondTheBeamAndHandItToThePartShipsOwnTractorWhichStowsIt()
    {
        using var rig = Rig();
        var design = rig.Design;
        var id = Place(rig, Content, new Vector3(-150, 20, 40), size: 2);
        var mass = TractorSimulation.Mass(Content.Cargo, Loose(rig).Items[0]);
        var needed = DroneFetch.Needed(mass, design.Types[design.Bays[0]].Bay!.CarryKg);
        output.WriteLine($"FETCH {mass:0} kg, {needed} drone(s)");
        rig.Step();
        rig.Reset();
        rig.Clients[0].Input.FetchContainer(rig.Own, id);
        Until(rig, () => Bays(rig).Reply == DroneReply.Fetching, 2, "the fetch was taken");
        Assert.Equal(needed, Bays(rig).ReplyCount);
        Until(rig, () => Drones(rig).Count == needed, 5, "the carriers launched");

        // While the drones carry it the client is told which drone holds which body, and no beam has it.
        var carried = false;
        Until(rig, () =>
        {
            carried |= rig.Snap().DroneCarryCount > 0;
            return Loose(rig).Items.Length == 0 || Loose(rig).Items[0].Position.RelativeTo(rig.State.Position).Length() < 30;
        }, 120, "the container brought close");
        Assert.True(carried, "the client was told of the carry");
        Assert.Equal(0u, Loose(rig).Items[0].TractorHull);

        // The hand-over point lies straight out from the beam, which sees it and the rack.
        var beam = design.Tractors[0];
        var handover = DroneFetch.Handover(design, beam, Content.Drones.HandoverMetres);
        Assert.Equal(design.MountOffsets[beam] + PartMining.Outward(design, beam) * Content.Drones.HandoverMetres, handover);

        Until(rig, () => Loose(rig).Items.Length == 0, 90, "the container stowed");
        Assert.Equal(1, Held(rig));
        Assert.Equal(Part(design, "cargoRack"), rig.Hulls.BlockStates.Cargo(rig.Info.BlockState)[0].Rack);
        Until(rig, () => Bays(rig).Reply == DroneReply.Delivered, 2, "the owner was told");
        Until(rig, () => Parked(rig), 60, "the drones parked at their hold points");
        Until(rig, () => Bays(rig).Fetching == 0 && rig.View().Cargo.Length == 1, 5, "the client shows the hold");
        Assert.Equal(needed, Bays(rig).Bays[0].Out);
        output.WriteLine(rig.Figures);
        rig.AssertNeverCorrected("through a fetch, the hand-over and the stow");
    }
    // ---------------------------------------------------------------- auto pickup, caps, a named point, a jump

    [Fact]
    public void AutoPickupSendsAPartShipsDronesForLooseContainersOnItsOwnAndItsBeamStowsThem()
    {
        using var rig = Rig();
        rig.Clients[0].Input.SetDroneAutoPickup(rig.Own, true);
        Until(rig, () => Bays(rig).AutoPickup, 2, "the setting came back from the server");
        Place(rig, Content, new Vector3(-120, 10, 30), size: 1);
        Place(rig, Content, new Vector3(140, -20, -10), size: 1, resource: "nickel");
        Until(rig, () => Bays(rig).Fetching > 0, 5, "a fetch started on its own");
        Until(rig, () => Loose(rig).Items.Length == 0, 240, "both containers stowed");
        Assert.Equal(2, Held(rig));
        Until(rig, () => Parked(rig) && Bays(rig).Fetching == 0, 60, "the drones wait for the next");
        rig.Clients[0].Input.SetDroneAutoPickup(rig.Own, false);
        Until(rig, () => !Bays(rig).AutoPickup, 2, "the setting was turned off");
        Place(rig, Content, new Vector3(0, 150, 0), size: 1);
        rig.Step(600);
        Assert.Equal(0, Bays(rig).Fetching);
        Assert.Single(Loose(rig).Items.ToArray());
    }

    [Fact]
    public void ABayLaunchesAtItsRateKeepsToItsCapacityHoldsANamedPointAndAJumpCallsItsDronesHome()
    {
        using var rig = Rig();
        var design = rig.Design;
        var spec = design.Types[design.Bays[0]].Bay!;

        // More than the bay keeps is asked for: every drone it has goes, two at a time as its rate says.
        var point = new Vector3(30, 5, -20);
        rig.Clients[0].Input.LaunchDrones(rig.Own, 9, point);
        Until(rig, () => Drones(rig).Count == spec.LaunchRate, 5, "the first pair left");
        Assert.Equal(spec.LaunchRate, Drones(rig).Count);
        Until(rig, () => Drones(rig).Count == spec.Capacity, 10, "the bay emptied");
        rig.Step(900);
        Assert.Equal((0, 4, 0), (Bays(rig).Bays[0].Stocked, Bays(rig).Bays[0].Out, Bays(rig).Bays[0].Pending));

        // They hold round the named point, which is in the ship's own frame: it turns with the ship.
        foreach (var slot in Drones(rig))
        {
            var offset = Vector3.Transform(rig.Hulls.State(slot).Position.RelativeTo(rig.State.Position), Quaternion.Conjugate(rig.State.Orientation));
            Assert.True((offset - point).Length() < 2 * Content.Drones.HoldSpacingMetres + Content.Drones.HoldSlackMetres, $"a drone holds {(offset - point).Length():0.0} m from the point");
        }

        // Nothing is rebuilt while every drone lives, and a lost one is rebuilt in the bay's own time.
        Assert.Equal(0, Bays(rig).Bays[0].RebuildDone);
        rig.Hulls.Destroy(rig.Hulls.HandleAt(Drones(rig)[0]));
        Until(rig, () => Bays(rig).Bays[0].RebuildDone != 0, 2, "the rebuild started");
        Assert.InRange(Bays(rig).Bays[0].RebuildDone - rig.Tick, spec.RebuildTicks - 130, spec.RebuildTicks);
        Assert.Equal(3, Bays(rig).Bays[0].Out);

        // The drive charges: the drones are called home and dock before the ship is gone.
        var destination = rig.State.Position + new Double3(0, 0, -20000);
        rig.Clients[0].Input.IssueOrder(new HullOrder { Kind = OrderKind.Jump, Target = destination });
        Until(rig, () => rig.State.Jump != JumpPhase.None, 5, "the jump began");
        Until(rig, () => Drones(rig).Count == 0, 30, "the drones docked during the charge");
        Assert.Equal(3, Bays(rig).Bays[0].Stocked);
        rig.Clients[0].Input.LaunchDrones(rig.Own, 1);
        Until(rig, () => Bays(rig).Reply == DroneReply.InTransit, 2, "no launch in a jump");
        Assert.Empty(Drones(rig));
    }
}
