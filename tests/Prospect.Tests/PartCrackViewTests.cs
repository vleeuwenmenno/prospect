using System.Numerics;
using System.Text;
using Prospect.Client.Input;
using Prospect.Client.Render;
using Prospect.Client.Screens;
using Prospect.Client.World;
using Prospect.Game.Client;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// What the player sees of cracked parts (docs/roadmap/ships-rework.md, "P12b as built"): which parts are drawn with
/// fractures, where a tank vents, the words of the Ship window and the notice, and that none of it takes memory.
/// </summary>
public sealed class PartCrackViewTests(ITestOutputHelper output)
{
    private static readonly GameContent Content = PartShipRig.Shipped;
    private static readonly HullDesign Skiff = TestShips.Example(Content, "skiff");
    private static readonly HullDesign Starter = Content.Designs[Content.StarterDesign];
    private static readonly PropulsionLook Look = PropulsionLook.Load();
    private static readonly ShipPartLook Parts = ShipPartLook.Current;

    private static ulong[] Set(HullDesign design, params int[] parts)
    {
        var set = new ulong[BlockSet.WordCount(design.BlockCount)];
        foreach (var part in parts) BlockSet.Add(set, part);
        return set;
    }

    private static NoticeBoard Board() => new(NoticeCatalogue.Load(Path.Combine(AppContext.BaseDirectory, "content", "visuals", "notices.json"),
        ActionMap.Load(Path.Combine(AppContext.BaseDirectory, "content", "input", "bindings.json"))));

    private static List<string> Words(ShipDamage damage)
    {
        var lines = new List<string>();
        var words = new byte[48];
        foreach (var row in damage.Rows)
            for (var i = 0; ShipDamage.Words(row, i, Content.Rules, words, out var length); i++)
                lines.Add($"{Encoding.UTF8.GetString(damage.Name(row.Kind))} {row.Kind.Size} x{row.Count}: {Encoding.UTF8.GetString(words, 0, length)}");
        return lines;
    }

    [Fact]
    public void OnlyCrackedPartsAreDrawnWithFracturesAndEachTheSameWayEveryTime()
    {
        var list = WorldView.ListPartHulls([Skiff], out _, out var longest)[0]!;
        var left = new ShipPartDraw[longest];
        var alive = new ulong[BlockSet.WordCount(list.Length)];
        Array.Fill(alive, ulong.MaxValue);
        var count = WorldView.PartsLeft(list, Skiff.Parts, alive, left);
        Assert.All(left[..count], part => Assert.Equal(0f, part.Crack));

        var cracked = Set(Skiff, 0, 7);
        Assert.Equal(count, WorldView.PartsLeft(list, Skiff.Parts, alive, left, cracked));
        Assert.Equal(2, left[..count].Count(part => part.Crack > 0));
        Assert.Equal(ShipPartDraw.CrackSeed(7), left[..count].Single(part => part.Position == list[7].Position).Crack);

        // A seed is never zero, which would draw the part whole, and parts beside each other crack in their own ways.
        for (var i = 0; i < PartAdmission.MaxParts; i++)
        {
            Assert.InRange(ShipPartDraw.CrackSeed(i), 0.0005f, 1f);
            Assert.NotEqual(ShipPartDraw.CrackSeed(i), ShipPartDraw.CrackSeed(i + 1));
        }

        var figures = Parts.Cracks.Figures(0.5f, 0.25f);
        Assert.Equal((Parts.Cracks.Spacing * 0.5f, Parts.Cracks.Width * 0.5f, 0.25f), (figures.X, figures.Y, figures.W));
    }

    [Theory]
    [InlineData("spacing", 0.05f)]
    [InlineData("spacing", float.NaN)]
    [InlineData("width", 0.2f)]
    [InlineData("depth", 1.5f)]
    [InlineData("ventRadius", 0f)]
    public void AFractureLookOutOfRangeIsRefused(string figure, float value)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "content", "visuals", "ship_parts.json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        json["cracks"]![figure] = float.IsNaN(value) ? null : value;
        var copy = Path.Combine(Path.GetTempPath(), "prospect-parts-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(copy, json.ToJsonString());
        try { Assert.ThrowsAny<Exception>(() => ShipPartLook.Load(copy)); }
        finally { File.Delete(copy); }
    }

    /// <summary>A vent lies on its tank's skin and its gas goes out into the open, on every ship the game ships.</summary>
    [Fact]
    public void EveryTankHasAVentOnItsSkinThatBlowsIntoTheOpen()
    {
        Assert.True(Look.Plumes[Parts.Cracks.Vent].IsPuff);
        foreach (var name in new[] { "skiff", "freighter", "miner", "surveyor", "starter" })
        {
            var design = name == "starter" ? Starter : TestShips.Example(Content, name);
            var vents = MeshBuilder.PartHull(design, Look, Parts).Vents;
            Assert.Equal(design.Tanks.Length, vents.Length);
            Assert.NotEmpty(vents);
            Assert.Equal(vents, MeshBuilder.PartHull(design, Look, Parts).Vents);
            var solids = PartSolid.Expand(design.Parts);
            for (var i = 0; i < vents.Length; i++)
            {
                var vent = vents[i];
                Assert.Equal(design.Tanks[i].Block, vent.Part);
                Assert.Equal(1f, vent.Out.Length(), 4);
                Assert.True(vent.Radius > 0.005f);
                Assert.Contains(solids, s => s.Owner == vent.Part && Outside(s, vent.Exit) is > -0.001 and < 0.001);
                for (var far = 0.05f; far <= 1.5f; far += 0.05f)
                    Assert.DoesNotContain(solids, s => Outside(s, vent.Exit + vent.Out * far) < 0);
                output.WriteLine($"VENT {name} part {vent.Part} at {vent.Exit} out {vent.Out}");
            }
        }

        static double Outside(PartSolid s, Vector3 at)
        {
            var d = new Double3(at.X, at.Y, at.Z) - s.Center;
            double Along(Double3 axis, double half) => Math.Abs(d.X * axis.X + d.Y * axis.Y + d.Z * axis.Z) - half;
            return Math.Max(Along(s.X, s.Half.X), Math.Max(Along(s.Y, s.Half.Y), Along(s.Z, s.Half.Z)));
        }
    }

    [Fact]
    public void OnlyATankThatLeaksVentsAndNoneInAJumpsTunnel()
    {
        var vents = MeshBuilder.PartHull(Skiff, Look, Parts).Vents;
        var effects = new ThrustEffects(Look);
        var plumes = new PlumeInstance[PropulsionLook.PlumeCapacity];
        var tank = Skiff.Tanks[0].Block;
        int Drawn(ulong[] leaking, JumpPhase jump = JumpPhase.None)
        {
            var hull = new HullView { Id = 7, Leaking = leaking, Jump = jump };
            effects.Begin(10, Vector3.UnitX, Vector3.UnitY, -Vector3.UnitZ, 0.6f, 1.6f, 1080);
            effects.AddLeaks(hull, vents, new Vector3(0, 0, -30), Quaternion.Identity, 1, plumes);
            return effects.End();
        }

        Assert.Equal(0, Drawn(Set(Skiff)));
        Assert.Equal(1, Drawn(Set(Skiff, tank)));
        Assert.Equal(vents[0].Radius, plumes[0].ExitRadius.W);
        Assert.Equal(1f, plumes[0].EdgeKind.W);
        Assert.Equal(0, Drawn(Set(Skiff, tank == 0 ? 1 : 0)));
        Assert.Equal(1, Drawn(Set(Skiff, tank), JumpPhase.Charge));
        Assert.Equal(0, Drawn(Set(Skiff, tank), JumpPhase.Tunnel));

        var leaking = Set(Skiff, tank);
        var view = new HullView { Id = 7, Leaking = leaking };
        var probe = new AllocationProbe();
        while (probe.Measuring())
            effects.AddLeaks(view, vents, new Vector3(0, 0, -30), Quaternion.Identity, 1, plumes);
        Assert.Equal(0, probe.Bytes);
    }

    [Fact]
    public void TheShipWindowSaysWhatEachCrackedPartCosts()
    {
        var damage = new ShipDamage(WorkshopLook.ReadCards());
        damage.Read(Skiff, Set(Skiff), Set(Skiff), Content.Rules);
        Assert.Equal((0, 0, 0), (damage.Count, damage.Cracked, damage.JointsOnly));

        var tank = Skiff.Tanks[0].Block;
        var all = Enumerable.Range(0, Skiff.BlockCount).ToArray();
        damage.Read(Skiff, Set(Skiff, all), Set(Skiff, tank), Content.Rules);
        var lines = Words(damage);
        foreach (var line in lines) output.WriteLine(line);
        Assert.Equal(Skiff.BlockCount, damage.Cracked);
        Assert.Contains("Engine M x1: 60 % thrust", lines);
        Assert.Contains("Tank M x1: leaks 34.7 kg/s", lines);
        Assert.Contains(lines, line => line.StartsWith("Reactor M x1: 60 % power", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.StartsWith("Gyro", StringComparison.Ordinal) && line.EndsWith("60 % turning", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.EndsWith("60 % shield recharge", StringComparison.Ordinal));
        Assert.Equal(Skiff.BlockCount, damage.JointsOnly + damage.Unlisted + damage.Rows.ToArray().Sum(row => row.Count));
        Assert.Equal(Skiff.Tanks[0].Capacity / (double)Content.Rules.CrackedTankSeconds, damage.Leaking, 6);

        // One part with several works: the Starter's drive unit is engine and tank; dry, it only pushes less.
        damage.Read(Starter, Set(Starter, 1), Set(Starter, 1), Content.Rules);
        Assert.Equal(["Drive unit XS x1: 60 % thrust", "Drive unit XS x1: leaks 0.92 kg/s"], Words(damage));
        damage.Read(Starter, Set(Starter, 1), Set(Starter), Content.Rules);
        Assert.Equal(["Drive unit XS x1: 60 % thrust"], Words(damage));

        Assert.False(ShipSheet.Shows(ShipSheet.Section.Damage, default, Skiff, true));
        Assert.True(ShipSheet.Shows(ShipSheet.Section.Damage, default, Skiff, false, cracked: true));
    }

    [Fact]
    public void ACrackIsToldOnceAndACrashLeavesOneNotice()
    {
        var board = Board();
        var damage = new ShipDamage(WorkshopLook.ReadCards());
        void Track(uint hull, ulong[] cracked, ulong[] leaking) => damage.Track(board, hull, Starter, cracked, leaking, Content.Rules);

        // A ship seen for the first time is taken as it is.
        Track(5, Set(Starter, 3), Set(Starter));
        Assert.Equal(0, board.Visible);
        Track(5, Set(Starter, 3), Set(Starter));
        Assert.Equal(0, board.Visible);

        Track(5, Set(Starter), Set(Starter));
        Track(5, Set(Starter, 1), Set(Starter, 1));
        Assert.Equal(1, board.Visible);
        Assert.Equal(NoticeKinds.PartsCracked, board.NoticeAt(0).Id);
        Assert.Equal(NoticeAction.OpenShipWindow, board.NoticeAt(0).Action);
        Assert.Equal("Drive unit cracked: 60 % thrust, leaks 0.92 kg/s. Click for the damage.", Encoding.UTF8.GetString(board.TextAt(0)));

        // It stays cracked and runs dry: nothing new.
        for (var i = 0; i < 30; i++) { Track(5, Set(Starter, 1), Set(Starter)); board.Update(1f / 60f); }
        Assert.Equal(1, board.Visible);

        // More crack a moment later: the notice before gives way to one that counts them all.
        Track(5, Set(Starter, 0, 1, 2), Set(Starter, 1));
        for (var i = 0; i < 60; i++) board.Update(1f / 60f);
        Assert.Equal(1, board.Visible);
        Assert.Equal("3 parts cracked: they work worse and tear off sooner. Fuel leaks at 0.92 kg/s. Click for the damage.", Encoding.UTF8.GetString(board.TextAt(0)));

        // Another ship, and none at all, are not news.
        var sample = board.Visible;
        Track(6, Set(Starter, 4), Set(Starter));
        Track(0, [], []);
        Assert.Equal(sample, board.Visible);

        var whole = Set(Starter);
        var hurt = Set(Starter, 0, 1, 2);
        var leak = Set(Starter, 1);
        damage.Track(board, 5, Starter, whole, whole, Content.Rules);
        var probe = new AllocationProbe();
        while (probe.Measuring())
        {
            damage.Track(board, 5, Starter, hurt, leak, Content.Rules);
            damage.Track(board, 5, Starter, whole, whole, Content.Rules);
        }

        Assert.Equal(0, probe.Bytes);
    }

    [Fact]
    public void TheFuelReadoutCountsALeakInItsFlowAndItsMinutes()
    {
        var fuel = new FuelFlow();
        fuel.Amount.Bipropellant = 600;
        fuel.Capacity.Bipropellant = 1000;
        fuel.Leak.Bipropellant = 1;
        Assert.Equal(-1f, ConsoleFuel.Flow(fuel, FuelKind.Bipropellant));
        Assert.Equal(10f, ConsoleFuel.MinutesLeft(fuel, FuelKind.Bipropellant), 3);
        fuel.Burn.Bipropellant = 4;
        Assert.Equal(-5f, ConsoleFuel.Flow(fuel, FuelKind.Bipropellant));
        Assert.Equal(2f, ConsoleFuel.MinutesLeft(fuel, FuelKind.Bipropellant), 3);
        Assert.Equal(1f, ConsoleFuel.Leak(fuel, FuelKind.Bipropellant));
        Assert.Equal(0f, ConsoleFuel.Leak(fuel, FuelKind.Hydrazine));
    }
}
