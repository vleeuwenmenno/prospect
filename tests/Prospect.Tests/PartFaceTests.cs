using System.Numerics;
using System.Text.Json.Nodes;
using Prospect.Engine.IO;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

public sealed class PartFaceTests
{
    private static readonly string Industrial = File.ReadAllText(AppPaths.Content("parts", "industrial.json"));
    private static readonly PartCatalog Catalog = PartCatalog.Load(Industrial);
    private static readonly PartInstance Cab = new("cockpit", "S");
    private static readonly PartInstance Body = new("fuselage", "S", 3, 0, new("tail", "nose"));

    private static PartTree Tree(params PartInstance[] parts)
    {
        Assert.True(PartRules.TryCreate(Catalog, parts, out var tree, out var reason), reason);
        return tree!;
    }

    private static PartInstance Laser(string on, int u = 0, int v = 0) => new("miningLaser", "S", 0, 1, new(on, "base", U: u, V: v));

    [Fact]
    public void FacesHaveTheCollisionSideOrderAndRoundTripWithTheirOffsets()
    {
        Vector3[] normals = [Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ];
        for (int side = 0; side < 6; side++)
        {
            var tree = Tree(Cab, Body, Laser($"face:0:{side}", 123, -456));
            Assert.Equal(normals[side], tree.Poses[2].Z.RelativeTo(default));
            var bytes = PartBytes.Encode(tree, out var hash);
            Assert.Equal(8 + 3 * 28, bytes.Length);
            Assert.Equal(3, bytes[0]);
            Assert.Equal(tree.Resolved[1].Definition.Nodes.Length + side, BitConverter.ToUInt16(bytes, 8 + 2 * 28 + 4));
            Assert.True(PartBytes.TryDecode(Catalog, bytes, hash, out var decoded, out var error), error);
            Assert.Equal(tree.Parts.ToArray(), decoded!.Parts.ToArray());
            Assert.True(PartBytes.TryJson(Catalog, PartBytes.ToJson(tree), out var loaded, out error), error);
            Assert.Equal(bytes, PartBytes.Encode(loaded!, out _));
        }

        Assert.True(PartBytes.TryJson(Catalog, """{"version":2,"parts":[{"type":"cockpit","size":"S"},{"type":"miningLaser","size":"S","parent":0,"join":{"on":"top","using":"base","u":32},"options":{"group":"3"}}]}"""u8,
            out var old, out var message), message);
        Assert.Equal(32, old!.Parts[1].Join.U);
        Assert.Equal("3", old.Resolved[1].Chosen("group"));
    }

    [Fact]
    public void SlideAndRotationStopAtTheFootprintAndIdentityFollowsTheWholePlace()
    {
        var original = Tree(Cab, Body, Laser("face:0:3"));
        var d = new PartDraft(original);
        Assert.Equal(PartEdit.Done, d.BeginAdjust(2));
        Assert.Equal(PartEdit.Done, d.Slide(true, 5000, 5));
        Assert.Equal(620, d.Tree.Parts[2].Join.U);
        Assert.Equal(PartEdit.Done, d.Adjust(u: 620, v: 1120));
        Assert.Equal(PartEdit.Outside, d.Adjust(u: 621));
        Assert.Equal(PartEdit.Outside, d.Adjust(v: -1121));
        Assert.Equal(PartEdit.Done, d.EndAdjust());
        Assert.Equal((620, 1120), (d.Tree.Parts[2].Join.U, d.Tree.Parts[2].Join.V));
        Assert.Equal(PartEdit.Outside, d.Rotate(2, new(Z: 45)));
        Assert.True(d.Undo());
        Assert.Equal(PartEdit.Done, d.Rotate(2, new(15, 10, 45)));
        int[] same = new int[3];
        PartFuel.Match(original, d.Tree, same);
        Assert.Equal(2, same[2]);
        foreach (var moved in new[] { Laser("face:0:2"), Laser("face:0:3", 1), Laser("face:0:3", v: 1) })
        {
            PartFuel.Match(original, Tree(Cab, Body, moved), same);
            Assert.Equal(-1, same[2]);
        }
    }

    [Fact]
    public void OnlyAnOuterFaceWithPermissionTakesTheFoot()
    {
        foreach (var on in new[] { "face:1:4", "face:1:6", "face:2:0", "face:0:-1", "face:00:0" })
            Assert.False(PartRules.TryCreate(Catalog, [Cab, Laser(on) with { Parent = 0 }], out _, out _));
        Assert.False(PartRules.TryCreate(Catalog, [Cab, Body, Laser("face:0:0"), Laser("face:0:4") with { Parent = 2 }], out _, out _));
        var d = new PartDraft(Tree(Cab, Body));
        Assert.Equal(PartEdit.Done, d.Attach(1, new("face:0:3", "base"), "miningLaser", "M"));
        Assert.Equal(PartEdit.Collides, d.Attach(1, new("face:0:3", "base", U: 1), "thruster", "S"));
        Assert.Equal(PartEdit.WrongKind, d.Attach(1, new("face:0:0", "nose"), "engine", "S"));
    }

    [Fact]
    public void ATankNeedsASeatAndTheSeatTakesTheLaser()
    {
        var json = JsonNode.Parse(Industrial)!;
        var parts = json["parts"]!.AsArray();
        var plate = PartMiningTests.Entry(parts, "battery", "S").DeepClone();
        plate["id"] = "seat";
        plate["role"] = "seat";
        plate.AsObject().Remove("module");
        plate["plate"] = true;
        plate["faces"] = "all";
        plate["boxes"]![0]!["max"]!["z"] = 100;
        parts.Add(plate);
        var catalog = PartCatalog.Load(json.ToJsonString());
        Assert.True(PartRules.TryCreate(catalog, [Cab, Body with { Type = "tank" }], out var tree, out var reason), reason);
        var d = new PartDraft(tree!);
        PartAttachment place = new("face:0:0", "base");
        Assert.Equal(PartEdit.NeedsPlate, d.Attach(1, place, "miningLaser", "S"));
        Assert.Equal(PartEdit.Done, d.Attach(1, place, "seat", "S"));
        Assert.Equal(PartEdit.Done, d.Attach(2, new("face:0:4", "base"), "miningLaser", "S"));
        Assert.Equal(1.1, d.Tree.Poses[3].Origin.X, 8);
        plate["faces"] = "plates";
        Assert.Throws<InvalidDataException>(() => PartCatalog.Load(json.ToJsonString()));
        plate["faces"] = "all";
        plate["nodes"]![0]!["onSurface"] = false;
        Assert.Throws<InvalidDataException>(() => PartCatalog.Load(json.ToJsonString()));
        plate["plate"] = false;
        plate["faces"] = "anything";
        Assert.Throws<InvalidDataException>(() => PartCatalog.Load(json.ToJsonString()));
    }

    [Fact]
    public void MovingAFreeLaserAndItsMirrorTakesNoMemory()
    {
        var d = new PartDraft(Tree(Cab, Body));
        Assert.Equal(PartEdit.Done, d.Hold("miningLaser", "S"));
        Assert.Equal(PartEdit.Done, d.SetSymmetry(PartSymmetry.Mirror()));
        PartSnap Aim(int i) => d.Snap(new(4, 0, 1 + i % 10 * .01f), -Vector3.UnitX, .05f, default, false);
        Assert.Equal(PartEdit.Done, Aim(0).Result);
        var probe = new AllocationProbe();
        bool fits = true;
        for (int i = 0; i < 500; i++)
            while (probe.Measuring()) fits &= Aim(i).Result == PartEdit.Done && d.GhostCount == 2 && d.GhostResult(1) == PartEdit.Done;
        Assert.True(fits);
        Assert.Equal(0, probe.Bytes);
    }

    [Fact]
    public void OppositeFacesMirrorAndRadialCopiesSkipBlockedSides()
    {
        var d = new PartDraft(Tree(Cab, Body));
        PartAttachment at = new("face:0:0", "base", U: 225, V: -50);
        Assert.Equal(PartEdit.Done, d.Attach(1, at, "thruster", "S", symmetry: PartSymmetry.Mirror()));
        Assert.Equal(4, d.Count);
        Assert.Equal("face:0:1", d.Tree.Parts[3].Join.On);
        Assert.Equal(-225, d.Tree.Parts[3].Join.U);
        Assert.Equal(PartEdit.Done, d.Copy(1));
        Assert.Equal(PartEdit.Done, d.Paste());
        Assert.Equal(PartEdit.Done, d.Park());
        Assert.True(d.Undo());
        Assert.True(d.Undo());
        Assert.Equal(2, d.Count);
        Assert.Equal(PartEdit.Done, d.Attach(1, new("face:0:1", "base"), "thruster", "S"));
        Assert.Equal(PartEdit.Done, d.Attach(1, at, "thruster", "S", symmetry: new(Radial: 4)));
        Assert.Equal(1, d.Skipped);
        Assert.Equal(6, d.Count);
    }

    [Fact]
    public void MirroredParentsCarryTheirChildrenAndLosingAFaceParksTheBranch()
    {
        var json = JsonNode.Parse(Industrial)!;
        var parts = json["parts"]!.AsArray();
        var variant = PartMiningTests.Entry(parts, "fuselage", "S").DeepClone();
        variant["id"] = "smooth";
        variant["variant"] = "smooth";
        variant["faces"] = "none";
        parts.Add(variant);
        var catalog = PartCatalog.Load(json.ToJsonString());
        Assert.True(PartRules.TryCreate(catalog, [new("cockpit", "M"), new("truss", "M", 2, 0, new("tail", "nose"))],
            out var tree, out var message), message);
        var d = new PartDraft(tree!);
        Assert.Equal(PartEdit.Done, d.Attach(1, new("tailPort", "nose"), "fuselage", "S", 3, PartSymmetry.Mirror()));
        Assert.Equal(PartEdit.Done, d.Attach(2, new("face:0:1", "base"), "miningLaser", "S", symmetry: PartSymmetry.Mirror()));
        Assert.Equal(6, d.Count);
        Assert.Equal(4, d.Tree.Parts[5].Parent);
        Assert.Equal("face:0:0", d.Tree.Parts[5].Join.On);
        Assert.Equal(PartEdit.Done, d.Replace(2, "smooth"));
        Assert.Equal(2, d.LooseCount);
        Assert.True(d.Undo());
        Assert.Equal(PartEdit.Done, d.Grab(2));
        Assert.Equal(PartEdit.Unchanged, d.Drop(1, new("tailPort", "nose")));
        Assert.Equal(6, d.Count);
    }

    [Fact]
    public void ServerLaunchesABellyLaserAndARackBeamAndUsesBothAtARock()
    {
        using var yard = new PartYard();
        var rig = yard.Rig;
        yard.ToDrone(0);
        var created = yard.NewShip(0, "Gannet");
        var ship = yard.Tree(Cab, Body,
            new("miningLaser", "S", 0, 1, new("face:0:3", "base", new(X: 290), V: -200)),
            new("cargoRack", "S", 2, 1, new("tail", "nose")),
            new("tractorBeam", "S", 0, 3, new("face:0:0", "base", U: 400)),
            new("oreHopper", "S", 0, 3, new("tail", "nose", new(Z: 90))),
            new("oreBin", "S", 2, 5, new("tail", "nose")),
            new("serviceBay", "S", 0, 6, new("tail", "nose")),
            new("reactor", "S", 0, 7, new("S1")),
            new("serviceBay", "S", 0, 7, new("tail", "nose")),
            new("battery", "S", 0, 9, new("S1")));
        Assert.True(PartAdmission.Check(ship, out var issue) == PartRefusal.None, issue);
        var built = yard.Apply(0, ship, yard.DesignOf(created));
        yard.Board(0, built);
        var design = yard.DesignOf(built);
        int laser = Assert.Single(design.Lasers.ToArray()), beam = Assert.Single(design.Tractors.ToArray());
        LaserAim.Local(design, laser, out var grid, out var outward);
        Assert.True(grid.Y < -1 && outward.Z < -.9f);
        Assert.True(design.MountOffsets[beam].X > 1);
        Assert.False(LaserAim.Clear(design, default, laser, grid, Vector3.UnitY, 40));
        Assert.True(TractorReach.PartIntake(design, default, beam, design.Hoppers[0]));
        var rock = PartMiningTests.AtRock(rig, 15, slot: PartYard.Index(built));
        rig.Clients[0].Input.AimLasers(built, MiningFixtures.Mask(1), Vector3.Zero, Vector3.Normalize(new Vector3(2.5f, -1.5f, -15)));
        yard.Step(30);
        Assert.Equal(1, rig.Snap().LaserBeamCount);
        Assert.True(yard.Until(() => MiningFixtures.EditsOn(rig.Server, rock) > 0, 300), "No cut");
        for (int i = 0; i < 2400; i++)
        {
            yard.Step();
            foreach (ref readonly var chunk in PartMiningTests.Chunks(rig.Server).Items)
                if (chunk.TractorHull == built && chunk.TractorPowered) return;
        }
        Assert.Fail("No chunk was pulled by the rack beam.");
    }
}
