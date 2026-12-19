using System.Numerics;
using System.Text.Json.Nodes;
using Prospect.Game.Client;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// Stage nine of the part ships, the scanners: a gas scanner, an asteroid scanner and an asteroid locator fitted as
/// surface parts scan by the rules a ship of blocks has. The example is the Surveyor
/// (<see cref="PartDroneTests"/>), which carries one of each, its locator the advanced kind.
/// </summary>
public sealed class PartScannerTests(ITestOutputHelper output)
{
    private static GameContent Content => PartDroneTests.Content;

    private static uint Owner(PartShipRig rig, int client = 0) => rig.Snap(client).PlayerId;

    private static ModuleScanView Scan(PartShipRig rig, int client = 0) => rig.Snap(client).Modules.Scan;

    private static void Until(PartShipRig rig, Func<bool> done, float seconds, string what)
    {
        // A scan is prepared on a worker, so a tick may have to wait for it.
        for (var i = 0; i < seconds * 60 && !done(); i++)
        {
            rig.Step();
            Thread.Sleep(1);
        }

        Assert.True(done(), what);
    }

    /// <summary>The Surveyor's design file with one part's id changed.</summary>
    private static GameContent Swapped(string from, string to, Action<JsonArray>? parts = null) =>
        PartDroneTests.Variant(parts, copy => copy.Replace("parts/surveyor.json", $"\"type\": \"{from}\"", $"\"type\": \"{to}\""));

    private static GasCloudPlacement Cloud(Galaxy galaxy)
    {
        for (var x = -150; x < 150; x++)
            if (galaxy.GasClouds!.TryGetCloud(galaxy, new(x, 0, -77), out var cloud))
                return new(new(x, 0, -77), cloud);
        throw new InvalidOperationException("no cloud on the test row");
    }

    // ---------------------------------------------------------------- scans

    [Fact]
    public void AnAsteroidScanFromAPartRunsItsTimeBillsItsPowerOnBothSidesAndKeepsWhatItFound()
    {
        using var rig = new PartShipRig(2, content: Content);
        var rock = PartMiningTests.AtRock(rig, standoff: 200);
        var equipment = rig.View().Stats.AsteroidScanner;
        Assert.Equal(PartDroneTests.Part(rig.Design, "asteroidScanner") + 1, equipment.Mount);

        // Drained a little, so the scan's draw shows in the battery on both sides instead of against a full one.
        rig.State.Energy *= 0.5f;
        rig.Step(30);
        rig.Reset();
        rig.Clients[0].Input.StartAsteroidScan(rock);
        Until(rig, () => Scan(rig).State == ModuleScanState.Scanning, 10, "the scan started");
        var scan = Scan(rig);
        Assert.Equal(rig.Own, scan.Hull);
        Assert.Equal(300, scan.CompletesTick - scan.StartedTick);
        Assert.Empty(rig.Server.ModuleKnowledge(Owner(rig)).ToArray());

        // The server bills the scanner's own draw each tick of the scan, and the predicting client the same. The
        // client hears of a scan's start as of any server event, the three ticks it flies ahead late: what it then
        // predicts is the scan's own bill, to the end of the scan and past it.
        rig.Step(60);
        Assert.True(rig.Energy <= 3 * 9f / 60 + 1e-3f, $"the start cost the client {rig.Energy} MJ of correction");
        rig.Reset();
        Assert.Equal((float)equipment.PowerDraw, rig.Info.Power.Modules);
        Assert.Equal((float)equipment.PowerDraw, rig.Near.Info(0).Power.Modules);
        Assert.Equal(9f, rig.Info.Power.Modules);

        Until(rig, () => Scan(rig).State == ModuleScanState.Completed, 10, "the scan completed");
        var knowledge = rig.Server.ModuleKnowledge(Owner(rig));
        Assert.Equal(1, knowledge.Length);
        Assert.True(knowledge[0].Mass > 0 && knowledge[0].Radius > 0);
        Assert.Equal((rock.Sector, rock.Index), (knowledge[0].Sector, knowledge[0].Index));
        Assert.Empty(rig.Server.ModuleKnowledge(Owner(rig, 1)).ToArray());
        Until(rig, () => rig.Snap().Modules.Count == 1, 2, "the client was told");
        Assert.Equal(knowledge[0].Mass, rig.Snap().Modules.Records[0].Mass);
        Assert.Equal(0, rig.Snap(1).Modules.Count);
        rig.Step(30);
        Assert.Equal(0f, rig.Info.Power.Modules);
        output.WriteLine(rig.Figures);
        rig.AssertNeverCorrected("through an asteroid scan");
        Assert.Equal(0f, rig.Energy);

        // It cools for the part's own ten seconds, and only its own family cools.
        rig.Clients[0].Input.StartAsteroidScan(rock);
        Until(rig, () => Scan(rig).State == ModuleScanState.Cooldown, 2, "a second scan waits");
        Assert.Equal(scan.CompletesTick + 600, Scan(rig).AsteroidCooldownUntilTick);
        Assert.Equal(0, Scan(rig).GasCooldownUntilTick);
        Assert.Equal(0, Scan(rig).LocatorCooldownUntilTick);
    }

    [Fact]
    public void AGasScanFromAPartSamplesTheCloudItSitsInAndGoesOutOfRangeWhenTheShipLeaves()
    {
        using var rig = new PartShipRig(content: Content);
        var galaxy = rig.Server.Galaxy;
        var placement = Cloud(galaxy);
        rig.State.Position = GasCloudQuery.CenterOf(galaxy, placement);
        rig.State.Velocity = Vector3.Zero;
        rig.Step(30);
        rig.Clients[0].Input.StartGasScan(placement.Anchor);
        Until(rig, () => Scan(rig).State == ModuleScanState.Scanning, 10, "the scan started");
        Assert.Equal(240, Scan(rig).CompletesTick - Scan(rig).StartedTick);
        rig.Step(30);
        Assert.Equal(6f, rig.Info.Power.Modules);
        Until(rig, () => Scan(rig).State == ModuleScanState.Completed, 10, "the scan completed");
        var record = rig.Server.ModuleKnowledge(Owner(rig))[0];
        Assert.Equal(ModuleFamily.GasScanner, record.Family);
        Assert.Equal(placement.Anchor, record.Sector);
        Assert.True(record.Gas.Density > 0);
        Assert.InRange(record.Gas.Purity, 0, 1);

        Until(rig, () => rig.Tick > Scan(rig).GasCooldownUntilTick, 15, "the scanner cooled");
        rig.Clients[0].Input.StartGasScan(placement.Anchor);
        Until(rig, () => Scan(rig).State == ModuleScanState.Scanning, 10, "a second scan started");
        rig.State.Position += new Double3(10000, 0, 0);
        Until(rig, () => Scan(rig).State == ModuleScanState.OutOfRange, 10, "the ship left the cloud's reach");
        Assert.Equal(record.RecordedTick, rig.Server.ModuleKnowledge(Owner(rig))[0].RecordedTick);
    }

    [Fact]
    public void AnAdvancedLocatorPartPulsesWithItsFilterAndABasicOneRefusesAFilter()
    {
        int ore;
        float radius;
        using (var rig = new PartShipRig(content: Content))
        {
            PartMiningTests.AtRock(rig, standoff: 200);
            var locator = rig.View().Stats.AsteroidLocator;
            Assert.True(locator.Filter);
            Assert.Equal(PartDroneTests.Part(rig.Design, "advancedLocator") + 1, locator.Mount);

            // No filter: every rock in reach, each with its radius, as an advanced pulse words it.
            rig.Clients[0].Input.PulseAsteroidLocator();
            Until(rig, () => Scan(rig).State == ModuleScanState.Scanning, 10, "the pulse started");
            Assert.Equal(120, Scan(rig).CompletesTick - Scan(rig).StartedTick);
            rig.Step(10);
            Assert.Equal(18f, rig.Info.Power.Modules);
            Until(rig, () => Scan(rig).State == ModuleScanState.Completed, 10, "the pulse completed");
            var records = rig.Server.ModuleKnowledge(Owner(rig)).ToArray();
            Assert.NotEmpty(records);
            Assert.All(records, record => Assert.True(record.Radius > 0 && record.Mass == 0 && record.Grade == 0));
            Assert.All(records, record => Assert.True(ModuleScanRules.InRange(Scan(rig).Origin, record.Position, 0, locator.Range)));
            var first = Array.Find(records, record => record.Resource >= 0);
            ore = first.Resource;
            radius = first.Radius;
            Assert.True(radius > 0);
        }

        // One ore and a width in a fresh world: only rocks that answer both.
        var filter = new LocatorFilter((ushort)Math.Max(1, radius * 2 - 1), (ushort)Math.Ceiling(radius * 2 + 1), LocatorFilter.BitOf(ore));
        using (var rig = new PartShipRig(content: Content))
        {
            PartMiningTests.AtRock(rig, standoff: 200);
            rig.Clients[0].Input.PulseAsteroidLocator(filter);
            Until(rig, () => Scan(rig).State == ModuleScanState.Completed, 20, "the filtered pulse completed");
            var seen = rig.Snap().Modules;
            Assert.True(seen.Count > 0);
            for (var i = 0; i < seen.Count; i++)
            {
                Assert.Equal(ore, seen.Records[i].Resource);
                Assert.True(filter.WithinDiameter(seen.Records[i].Radius));
            }

            // An ore this galaxy has not is refused before dispatch and cools nothing more.
            Until(rig, () => rig.Tick > Scan(rig).LocatorCooldownUntilTick, 20, "the locator cooled");
            var cooled = Scan(rig).LocatorCooldownUntilTick;
            rig.Server.RequestModuleScan(Owner(rig), new(ModuleFamily.AsteroidLocator, default, 0, new LocatorFilter(0, 0, LocatorFilter.BitOf(rig.Server.Galaxy.Resources.Length))));
            Until(rig, () => Scan(rig).State == ModuleScanState.InvalidTarget, 2, "an unknown ore is refused");
            Assert.Equal(cooled, Scan(rig).LocatorCooldownUntilTick);
        }

        // The same ship with the basic locator in that place: its pulse is coarse and a filter is refused.
        var basic = Swapped("advancedLocator", "asteroidLocator");
        using (var rig = new PartShipRig(content: basic))
        {
            PartMiningTests.AtRock(rig, standoff: 200);
            Assert.False(rig.View().Stats.AsteroidLocator.Filter);
            Assert.Equal(PartDroneTests.Part(rig.Design, "asteroidLocator") + 1, rig.View().Stats.AsteroidLocator.Mount);
            rig.Server.RequestModuleScan(Owner(rig), new(ModuleFamily.AsteroidLocator, default, 0, filter));
            Until(rig, () => Scan(rig).State == ModuleScanState.InvalidTarget, 2, "a basic locator takes no filter");
            Assert.Equal(0, Scan(rig).LocatorCooldownUntilTick);
            rig.Clients[0].Input.PulseAsteroidLocator();
            Until(rig, () => Scan(rig).State == ModuleScanState.Completed, 20, "the basic pulse completed");
            Assert.Equal(12f, (float)rig.View().Stats.AsteroidLocator.PowerDraw);
            var records = rig.Server.ModuleKnowledge(Owner(rig)).ToArray();
            Assert.NotEmpty(records);
            Assert.All(records, record => Assert.Equal(0, record.Radius));
        }
    }
}
