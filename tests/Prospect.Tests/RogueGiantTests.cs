using System.Numerics;
using System.Text.Json.Nodes;
using Prospect.Game.World;
using Prospect.Game.World.RockEditing;
using Xunit;

namespace Prospect.Tests;

public sealed class RogueGiantTests
{
    private const ulong Seed = 0x50524F5350454354;
    private static readonly GameContent Content = GameContent.Load();
    private static readonly SectorCoord Example = new(6, 0, 8);

    [Fact]
    public void OnlyEmptySectorsGainOneRichRockClearOfFieldsGasAndArrival()
    {
        using var copy = new ContentCopy();
        var json = JsonNode.Parse(copy.Read("galaxy/galaxy.json"))!;
        json["sectorModules"]![0]!.AsObject().Remove("rogueGiant");
        copy.Write("galaxy/galaxy.json", json.ToJsonString());
        var before = copy.Load().Galaxy.WithSeed(Seed);
        var galaxy = Content.Galaxy.WithSeed(Seed);
        var sector = new SectorContent();
        var old = new SectorContent();
        Span<GasCloudPlacement> clouds = stackalloc GasCloudPlacement[1];
        var giants = 0;
        var mixed = 0;
        for (var x = -50; x < 50; x++)
            for (var z = -50; z < 50; z++)
            {
                var coord = new SectorCoord(x, 0, z);
                var summary = galaxy.Summarize(coord);
                if (summary.RogueGiantRadius == 0)
                {
                    if (Math.Abs(x) > 4 || Math.Abs(z) > 4) continue;
                    galaxy.Generate(coord, sector);
                    before.Generate(coord, old);
                    Assert.Equal(-1, sector.RogueGiantIndex);
                    Assert.True(Sectors.Bytes(old).SequenceEqual(Sectors.Bytes(sector)));
                    continue;
                }

                giants++;
                galaxy.Generate(coord, sector);
                before.Generate(coord, old);
                Assert.Equal(0, old.AsteroidCount);
                Assert.Equal(0, before.Summarize(coord).FieldCount);
                Assert.Equal((0, 1), (summary.FieldCount, summary.AsteroidCount));
                Assert.Equal((0, 1, 1), (sector.Summary.FieldCount, sector.Summary.AsteroidCount, sector.AsteroidCount));
                Assert.Equal(0, sector.RogueGiantIndex);
                var rock = sector.Asteroids[sector.RogueGiantIndex];
                Assert.Equal(summary.RogueGiantRadius, rock.Radius);
                Assert.InRange(rock.Radius, 5000, 6000);
                Assert.InRange(rock.Ore, 0.65f - 1e-6f, galaxy.AsteroidFields!.MaxOre + 1e-6f);
                Assert.True(summary.Character.Has(rock.Resource));
                if (rock.Mix1 >= 0)
                {
                    mixed++;
                    Assert.Contains(rock.Mix1, galaxy.Resources[rock.Resource].Partners);
                    Assert.True(summary.Character.Has(rock.Mix1));
                }

                var p = rock.LocalPosition;
                Assert.True(p.Length() >= rock.Radius + galaxy.AsteroidFields.ArrivalClearance);
                var wall = Math.Max(Math.Abs(p.X), Math.Max(Math.Abs(p.Y), Math.Abs(p.Z)));
                Assert.True(wall + rock.Radius + 8000 <= galaxy.SectorSize / 2);
                Assert.Equal(0, galaxy.GasClouds!.Intersecting(galaxy, galaxy.CenterOf(coord) + p, rock.Radius + 6000, clouds));
                Assert.Equal((p, rock.Radius), (sector.BoundsCenter, sector.BoundsRadius));
                var near = sector.Rocks.Near(p, 1);
                Assert.True(near.Next(out var index));
                Assert.Equal(0, index);
                Assert.False(near.Next(out _));
            }

        Assert.InRange(giants, 100, 250);
        Assert.True(mixed > 0);
    }

    [Fact]
    public void RetuningRogueOreKeepsTheSameRockAndPartners()
    {
        using var copy = new ContentCopy();
        var json = JsonNode.Parse(copy.Read("galaxy/galaxy.json"))!;
        json["sectorModules"]![0]!["rogueGiant"]!["ore"] = new JsonArray(0.5, 0.5);
        copy.Write("galaxy/galaxy.json", json.ToJsonString());
        var original = new SectorContent();
        var retuned = new SectorContent();
        Content.Galaxy.WithSeed(Seed).Generate(Example, original);
        copy.Load().Galaxy.WithSeed(Seed).Generate(Example, retuned);
        var a = original.Asteroids[original.RogueGiantIndex];
        var b = retuned.Asteroids[retuned.RogueGiantIndex];
        Assert.Equal((a.LocalPosition, a.Radius, a.Rotation, a.Shape), (b.LocalPosition, b.Radius, b.Rotation, b.Shape));
        Assert.Equal((a.Resource, a.Mix1, a.Mix2), (b.Resource, b.Mix1, b.Mix2));
        Assert.True(a.Ore > b.Ore);
        Assert.Equal(0.5f, b.Ore, 5);
    }

    [Fact]
    public void ReusingASectorKeepsTheSameGiantWithoutAllocating()
    {
        var galaxy = Content.Galaxy.WithSeed(Seed);
        var sector = new SectorContent();
        galaxy.Reserve(sector);
        galaxy.Generate(Example, sector);
        Assert.Equal(0, sector.RogueGiantIndex);
        var hash = Sectors.Hash(sector);
        galaxy.Generate(default, sector);
        Assert.Equal(-1, sector.RogueGiantIndex);
        var probe = new AllocationProbe();
        while (probe.Measuring()) galaxy.Generate(Example, sector);
        Assert.Equal(0, probe.Bytes);
        Assert.Equal(hash, Sectors.Hash(sector));
    }

    [Theory]
    [InlineData("asteroidAmount=0")]
    [InlineData("asteroidCap=0")]
    [InlineData("asteroidFrequency=0")]
    [InlineData("asteroidRadiusMax=4000")]
    [InlineData("asteroidOreShare=0")]
    [InlineData("oreGradeMax=0")]
    [InlineData("sectorSize=20")]
    public void NoGiantWithoutRoomOrOre(string setting)
    {
        var galaxy = Content.WithSettings(Content.SettingCatalog.Build(null, [setting])).Galaxy.WithSeed(Seed);
        Assert.Equal(0, galaxy.Summarize(Example).RogueGiantRadius);
    }

    [Fact]
    public void ContactAndMiningUseTheOrdinaryRockAtTheRadiusLimit()
    {
        var galaxy = Content.WithSettings(Content.SettingCatalog.Build(null, ["asteroidSize=2"])).Galaxy.WithSeed(Seed);
        var sector = new SectorContent();
        galaxy.Generate(Example, sector);
        var rock = sector.Asteroids[sector.RogueGiantIndex];
        Assert.Equal(6000, rock.Radius);
        var point = Vector3.UnitX * (rock.Radius * AsteroidShape.RadiusAlong(rock.Shape, Vector3.UnitX));
        var half = new Vector3(0.5f);
        Assert.True(BoxCollision.Rock(Vector3.Transform(point, rock.Rotation), half, rock.Rotation, rock, out _, out var depth, out _));
        Assert.True(depth > 0);
        Assert.False(BoxCollision.Rock(Vector3.Transform(point + Vector3.UnitX * 5, rock.Rotation), half, rock.Rotation, rock, out _, out _, out _));
        Assert.True(RockEditRules.Scrapable(rock.Shape));
        Assert.True(Content.RockEdits.Valid(RockScrape.From(point, point - Vector3.UnitX, 1), rock.Radius));
        RockInterior.Describe(galaxy, new RockRef(Example, 0), rock, out var interior);
        interior.Sample(point * 0.5f, out var sample);
        Assert.True(sample.Inside && sample.Ore > 0);
    }

    [Fact]
    public void ScannerReturnsTheGiantByItsSectorIndex()
    {
        using var rig = new ModuleScanTests.Rig();
        var galaxy = rig.Server.Galaxy;
        var sector = new SectorContent();
        galaxy.Generate(Example, sector);
        Assert.Equal(0, sector.RogueGiantIndex);
        var rock = sector.Asteroids[0];
        rig.Hulls.State(rig.Hull()).Position = galaxy.CenterOf(Example) + rock.LocalPosition + new Double3(0, rock.Radius + 200, 0);
        rig.Server.RequestModuleScan(rig.Owner(), new(ModuleFamily.AsteroidScanner, Example, 0));
        rig.Until(() => rig.Clients[0].AcquireSnapshot().Modules.Count == 1);
        var record = rig.Server.ModuleKnowledge(rig.Owner())[0];
        Assert.Equal((Example, 0, rock.Radius, rock.Resource), (record.Sector, record.Index, record.Radius, record.Resource));
        Assert.Equal(ModuleScanRules.Resolved(rock.Grade, rig.Content.Starter.Stats.AsteroidScanner.Accuracy), record.Grade);
    }
}
