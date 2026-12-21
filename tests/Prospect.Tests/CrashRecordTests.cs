using System.Numerics;
using System.Reflection;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// One ram from its first touch to its last (docs/roadmap/ships-rework.md, "P12a as built"): what it may do in all,
/// what does not change that, and what a jump makes of it.
/// </summary>
public class CrashRecordTests(ITestOutputHelper output)
{
    private static readonly GameContent Content = PartShipRig.Shipped;
    private static readonly HullDesign Skiff = TestShips.Example(Content, "skiff");
    private static readonly HullDesign Starter = TestShips.Example(Content, "starter");
    private static readonly HullDesign Giant = TestShips.Of(Content, RamBalanceTests.GiantJson(), "Giant");

    /// <summary>Sets a jump up so that the hull's next step ends its charge.</summary>
    private static void LastTickOfTheCharge(HullStore hulls, int slot, Double3 target, JumpPhase phase = JumpPhase.Charge)
    {
        ref var state = ref hulls.State(slot);
        ref var flight = ref hulls.Flight(slot);
        state.Jump = phase;
        state.JumpTimer = phase == JumpPhase.Charge ? flight.FtlEnergy : 0;
        state.JumpCalculation = phase == JumpPhase.Charge ? flight.FtlCalculateSeconds : 0;
        state.JumpTunnelElapsed = 0;
        state.JumpTunnelSeconds = HullSim.JumpTravelSeconds(state.Position, target, flight);
        hulls.Info(slot).Order = new HullOrder { Kind = OrderKind.Jump, Target = target };
    }

    /// <summary>Where the Skiff stands a tick before it strikes the Starter side on: both at rest but for its speed.</summary>
    private static (Double3 From, Vector3 Velocity) JustBefore(int part, float speed, float side)
    {
        using var hulls = new HullStore(2);
        var field = new HullField(hulls, [Skiff, Starter]);
        var met = false;
        field.ContactObserved = (_, _, _) => met = true;
        var at = Starter.BlockOffsets[part];
        hulls.Create(1, 0, Skiff, new Double3(at.X + side * 40, at.Y, at.Z));
        hulls.Create(2, 1, Starter, Double3.Zero);
        hulls.State(0).Orientation = PartHull.Settle(Quaternion.CreateFromAxisAngle(Vector3.UnitY, side * MathF.PI / 2));
        hulls.State(0).Velocity = new Vector3(-side * speed, 0, 0);
        for (var tick = 0; tick < 200; tick++)
        {
            var before = hulls.State(0).Position;
            field.BeginRound();
            field.Step(0, default, tick: tick);
            if (met) return (before, hulls.State(0).Velocity);
            field.Step(1, default, tick: tick);
        }

        throw new InvalidOperationException("they never met");
    }

    private static HullHandle Create(SaveRig rig, uint owner, byte design, Double3 at) =>
        (HullHandle)typeof(ServerHost).GetMethod("CreateHull", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(rig.Server, [owner, design, at, true, 0ul])!;

    /// <summary>
    /// Struck on the last tick of its charge by a hull that steps before it, a ship loses its drive with the branch
    /// that broke off. It must not be in the tunnel when the tick is over: a save of that tick would not load.
    /// </summary>
    [Theory]
    [InlineData(JumpPhase.Charge)]
    [InlineData(JumpPhase.Align)]
    public void AShipThatComesApartAsItsDriveFiresIsNotLeftInTransit(JumpPhase phase)
    {
        var driveless = 0;
        for (var part = 0; part < Starter.BlockCount; part++)
            foreach (var side in new[] { -1f, 1f })
            {
                var folder = SaveRig.NewWorld(Content);
                using var rig = PartShipSaveTests.Open(folder);
                rig.Join();
                var hulls = rig.Hulls;
                Assert.Equal(0, PartShipSaveTests.Flown(rig));
                rig.Tick(5);
                var owner = hulls.Info(0).Owner;
                var starter = Create(rig, owner, (byte)rig.Server.Content.StarterDesign, hulls.State(0).Position + new Double3(0, 5000, 0));
                Assert.Equal(1, starter.Index);
                var (from, _) = JustBefore(part, 178, side);
                var middle = hulls.State(1).Position;
                ref var ram = ref hulls.State(0);
                ram.Position = middle + from;
                ram.Orientation = PartHull.Settle(Quaternion.CreateFromAxisAngle(Vector3.UnitY, side * MathF.PI / 2));
                ram.Velocity = new Vector3(-side * 178, 0, 0);
                ram.AngularVelocity = default;
                hulls.State(1).Velocity = hulls.State(1).AngularVelocity = default;
                LastTickOfTheCharge(hulls, 1, middle + new Double3(0, 0, -50_000), phase);
                rig.Tick();
                var parts = BlockSet.Count(hulls.Blocks(1));
                ref var state = ref hulls.State(1);
                var drive = hulls.Flight(1).Ftl != FtlKind.None;
                output.WriteLine($"part {part} side {side}: {parts} parts left, drive {drive}, {state.Jump}, moved {state.Position.RelativeTo(middle).Length():0.0} m");
                if (!drive) driveless++;
                Assert.True(drive || state.Jump != JumpPhase.Tunnel, "in transit without a drive");

                // What broke off lies where it broke off, not a tick of transit further on.
                for (var i = 2; i < hulls.Slots; i++)
                    if (hulls.IsAliveAt(i) && hulls.Info(i).Design == hulls.Info(1).Design)
                        Assert.InRange(hulls.State(i).Position.RelativeTo(middle).Length(), 0, 20);

                var entity = hulls.Info(1).Entity;
                rig.Autosave();
                using var second = PartShipSaveTests.Open(new MemoryWorld { Bytes = folder.Bytes!.ToArray(), Generation = 1 });
                Assert.Contains(Enumerable.Range(0, second.Hulls.Slots), i => second.Hulls.IsAliveAt(i) && second.Hulls.Info(i).Entity == entity);
            }

        Assert.True(driveless > 0, "no blow took the drive off");
    }

    /// <summary>A scrape along a rock renews no protection: ten full rams, each its own, kill a cockpit whatever else touched it.</summary>
    [Fact]
    public void AScrapeAlongARockProtectsNothing()
    {
        using var hulls = new HullStore(1);
        var field = new HullField(hulls, [Starter]);
        var slot = hulls.Create(1, 0, Starter, default).Index;
        void Hit(float amount, Crash crash)
        {
            var body = field.Body(slot);
            HullSim.Damage(ref hulls.State(slot), hulls.Flight(slot), ref body, [1UL], 1, amount, null, crash);
        }

        // Down to what one ram leaves.
        var whole = Starter.IntactHitPoints[0];
        hulls.BlockStates.SetHitPoints(hulls.Info(slot).BlockState, 0, whole * 0.3f);
        Hit(0.01f, default);
        for (var ram = 0; ram < 10 && hulls.BlockHp(slot)[0] > 0; ram++)
        {
            Hit(3000, new Crash { Partner = (ulong)ram + 1 });
            for (var tick = 0; tick < 60; tick++) { field.BeginRound(); field.Step(slot, default); }
        }

        Assert.Equal(0, hulls.BlockHp(slot)[0]);
    }

    /// <summary>What one ram takes of a ship over every contact until the two part is under the one cap.</summary>
    [Fact]
    public void OneRamCostsNoMoreThanTheCapOverAllItsContacts()
    {
        var (name, dir, aim, offset) = ("cockpit side", Vector3.UnitX, Giant.BlockOffsets[0], Vector3.Zero);
        using var hulls = new HullStore(2);
        var field = new HullField(hulls, [Giant]);
        var contacts = 0;
        field.ContactObserved = (_, _, _) => contacts++;
        hulls.Create(1, 0, Giant, Double3.Zero);
        var tip = 0f;
        for (var i = 0; i < Giant.BlockCount; i++) tip = Math.Max(tip, Giant.BlockOffsets[i].Z + Giant.BlockHalfExtents[i].Z);
        var start = aim + offset - dir * (Giant.Collision.Radius + 1 + tip);
        hulls.Create(2, 0, Giant, new Double3(start.X, start.Y, start.Z));
        hulls.State(1).Orientation = PartHull.Settle(Quaternion.CreateFromRotationMatrix(Matrix4x4.CreateWorld(Vector3.Zero, -dir, Vector3.UnitY)));
        hulls.State(1).Velocity = dir * 178;
        var lost = new double[2];
        for (var tick = 0; tick < 200; tick++)
        {
            field.BeginRound();
            for (var i = 0; i < 2; i++) field.Step(i, default, tick: tick);
            for (var i = 0; i < 2; i++)
            {
                var now = Points(i);
                if (now > 0) output.WriteLine($"tick {tick}, hull {i}: {now:0} hp, {contacts} contacts");
                lost[i] += now;
                field.ShedBranches(i);
                Points(i);
            }
        }

        foreach (var hurt in lost) Assert.InRange(hurt, 1, Content.Rules.CollisionDamageCap * 1.0001);

        // Hit points taken since the last call, by hits alone.
        double Points(int i)
        {
            var total = hulls.BlockStates.HitTotal(hulls.Info(i).BlockState);
            var taken = _before[i] - total;
            _before[i] = total;
            return taken > 1e4 ? 0 : taken;
        }
    }

    private readonly double[] _before = [Giant.IntactHitTotal, Giant.IntactHitTotal];

    /// <summary>A hull in a slot past 255 is a hull like any other: its joints break.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(255)]
    [InlineData(256)]
    [InlineData(700)]
    public void JointsBreakInEverySlot(int slot)
    {
        using var hulls = new HullStore(4);
        var field = new HullField(hulls, [Skiff]);
        for (var i = 0; i <= slot; i++) hulls.Create(1, 0, Skiff, new Double3(0, i * 200, 0));
        field.BeginRound();
        var body = field.Body(slot);
        body.Contacts = new[] { new VisualContact { Block = 1, Point = Skiff.BlockOffsets[1] } };
        hulls.State(slot).Shield = 0;
        hulls.State(slot).ShieldOffline = true;
        HullSim.Damage(ref hulls.State(slot), hulls.Flight(slot), ref body, [2UL], 1, 1000, null, new Crash { Shock = new Vector3(6000, 0, 0) });
        Assert.True(field.Torn(slot));
        Assert.True(field.ShedBranches(slot));
        Assert.InRange(BlockSet.Count(hulls.Blocks(slot)), 1, Skiff.BlockCount - 1);
    }

    /// <summary>One blow on a part of a hull of the field, as a contact of a ram with a ship gives it.</summary>
    private static float Strike(HullField field, HullStore hulls, int slot, ulong partner, float amount, int part = 0, Vector3 shock = default)
    {
        var before = hulls.BlockHp(slot)[part];
        var body = field.Body(slot);
        body.Contacts = new[] { new VisualContact { Block = (ushort)part, Point = body.Design.BlockOffsets[part] } };
        Span<ulong> touching = stackalloc ulong[body.Alive.Length];
        BlockSet.Add(touching, part);
        HullSim.Damage(ref hulls.State(slot), hulls.Flight(slot), ref body, touching, 1, amount, null, new Crash { Partner = partner, Shock = shock });
        return before - hulls.BlockHp(slot)[part];
    }

    private static void Pass(HullField field, HullStore hulls, int ticks)
    {
        for (var tick = 0; tick < ticks; tick++)
        {
            field.BeginRound();
            for (var i = 0; i < hulls.Slots; i++) if (hulls.IsAliveAt(i)) field.Step(i, default);
        }
    }

    /// <summary>A ram ends a fixed time after it opened: touching all the while makes it no longer, and then a new one is whole.</summary>
    [Fact]
    public void ContactsDoNotMakeARamLastLonger()
    {
        using var hulls = new HullStore(1);
        var field = new HullField(hulls, [Skiff]);
        var slot = hulls.Create(1, 0, Skiff, default).Index;
        hulls.State(slot).ShieldOffline = true;
        hulls.State(slot).Shield = 0;
        var lasts = (int)(Content.Rules.RamSeconds * 60);
        var whole = Skiff.IntactHitPoints[0];
        Assert.Equal(whole * Content.Rules.RamPartShare, Strike(field, hulls, slot, 5, 3000), 1e-3f);
        for (var tick = 1; tick < lasts; tick++)
        {
            Pass(field, hulls, 1);
            Assert.Equal(0, Strike(field, hulls, slot, 5, 3000));
        }

        Pass(field, hulls, 1);
        Assert.False(RamTable.Any(hulls.Info(slot).Rams));
        Assert.Equal(0u, hulls.BlockStates.RamShares(hulls.Info(slot).BlockState)[0]);
        Assert.True(Strike(field, hulls, slot, 5, 3000) > 0);
        Assert.Equal(0, hulls.BlockHp(slot)[0]);
    }

    /// <summary>Another ship's ram is its own crash with its own budget, at the same moment too.</summary>
    [Fact]
    public void TwoShipsThatRamAtOnceEachHaveARamOfTheirOwn()
    {
        using var hulls = new HullStore(1);
        var field = new HullField(hulls, [Giant]);
        var slot = hulls.Create(1, 0, Giant, default).Index;
        var whole = Giant.IntactHitPoints[0];
        Assert.Equal(whole * 0.6f, Strike(field, hulls, slot, 5, 3000), 1e-2f);
        Assert.Equal(0, Strike(field, hulls, slot, 5, 3000));
        Assert.Equal(whole * 0.4f, Strike(field, hulls, slot, 6, 3000), 1e-2f);
        Assert.Equal(0, hulls.BlockHp(slot)[0]);
    }

    /// <summary>
    /// More ships than a hull keeps rams for. Light touches that fill the table spare the ship nothing of the next ram,
    /// and a ship whose ram is spent does not get a new one for as long as any other in the table has spent less.
    /// </summary>
    [Fact]
    public void AFullTableNeitherSparesAShipNorGivesARammerANewBudget()
    {
        using var hulls = new HullStore(1);
        var field = new HullField(hulls, [Giant]);
        var slot = hulls.Create(1, 0, Giant, default).Index;
        ref var info = ref hulls.Info(slot);
        for (var touch = 1ul; touch <= 20; touch++) Strike(field, hulls, slot, touch, 0.01f);
        Assert.Equal(Giant.IntactHitPoints[0] * 0.6f, Strike(field, hulls, slot, 100, 3000), 0.1f);

        // Twenty more light touches: the spent ram is still there, and still spent.
        for (var touch = 21ul; touch <= 40; touch++)
        {
            Strike(field, hulls, slot, touch, 0.01f, part: 1);
            Assert.True(RamTable.Find(info.Rams, 1, 100) >= 0, $"after {touch}");
            Assert.Equal(0, Strike(field, hulls, slot, 100, 3000));
            Assert.Equal(0, Strike(field, hulls, slot, 100, 3000, part: 2));
        }

        // The one that gives way took the least, and its mark on the parts goes with it.
        var shares = hulls.BlockStates.RamShares(info.BlockState);
        var open = 0u;
        for (var i = 0; i < RamTable.Places; i++) open |= info.Rams[i].Ticks > 0 ? 0xFFu << i * 8 : 0;
        Assert.Equal(uint.MaxValue, open);
        Assert.True(RamTable.Valid(info.Rams, shares, hulls.Blocks(slot), Content.Rules));
    }

    /// <summary>What a rammer breaks into is that rammer still, and a ship struck by its own tail is still in the crash that broke it off.</summary>
    [Fact]
    public void APieceOfAShipIsThatShipInARam()
    {
        using var hulls = new HullStore(4);
        var field = new HullField(hulls, [Giant]);
        for (var i = 0; i < 4; i++) hulls.Create(1, 0, Giant, new Double3(0, i * 500, 0));
        (hulls.Info(0).Entity, hulls.Info(1).Entity, hulls.Info(2).Entity, hulls.Info(3).Entity) = (10, 11, 12, 13);
        hulls.Info(2).Family = 11;
        hulls.Info(3).Family = 10;
        Assert.Equal([10ul, 11, 11, 10], Enumerable.Range(0, 4).Select(field.Family));
        Assert.True(Strike(field, hulls, 0, field.Family(1), 3000) > 0);
        Assert.Equal(0, Strike(field, hulls, 0, field.Family(2), 3000));
        Assert.Equal(0, Strike(field, hulls, 0, field.Family(3), 3000));
        Assert.True(Strike(field, hulls, 1, field.Family(3), 3000) > 0, "to another ship it is a ship like any other");
        Assert.True(Strike(field, hulls, 3, field.Family(0), 3000) > 0, "with no crash open a hull can be struck by its own piece");
    }

    /// <summary>The shock and the breaks are one budget too, drawn on by every contact.</summary>
    [Fact]
    public void ShockAndBreaksRunOutOverACrash()
    {
        using var hulls = new HullStore(1);
        var field = new HullField(hulls, [Starter]);
        var slot = hulls.Create(1, 0, Starter, default).Index;
        ref var info = ref hulls.Info(slot);
        var torn = 0;
        for (var touch = 0; touch < 8; touch++)
        {
            field.BeginRound();
            Strike(field, hulls, slot, 7, 1, part: 1 + touch, shock: new Vector3(Content.Rules.CollisionShockCap / 4, 0, 0));
            torn += BlockSet.Count(field.Body(slot).Torn);
            Assert.Equal(Math.Max(0, Content.Rules.CollisionShockCap * (3 - touch) / 4f), info.Rams[0].Shock, 1f);
            field.Mend(slot);
        }

        output.WriteLine($"{torn} joints broken, {info.Rams[0].Breaks} left");
        Assert.InRange(torn, 1, Content.Rules.JointBreaks);
        Assert.Equal(Content.Rules.JointBreaks - torn, info.Rams[0].Breaks);
    }

    /// <summary>
    /// The drive goes in the tick it fires, however it goes: it is lost, what it hangs on is lost, or a joint breaks
    /// under it. In no phase does the tick end in transit without a drive, on the server or in a prediction.
    /// </summary>
    [Theory]
    [InlineData(JumpPhase.Align)]
    [InlineData(JumpPhase.Charge)]
    [InlineData(JumpPhase.Tunnel)]
    public void NoTickEndsInTransitWithoutADrive(JumpPhase phase)
    {
        foreach (var gone in new[] { "drive", "parent", "joint", "other joint", "other part" })
            foreach (var wounded in new[] { false, true })
                DriveGoes(phase, gone, wounded);
    }

    private static void DriveGoes(JumpPhase phase, string gone, bool wounded)
    {
        using var hulls = new HullStore(1);
        var design = Starter;
        var drive = PartShipSaveTests.PartOf(design, "ftl");
        var tree = design.Parts!;
        var parents = Enumerable.Range(0, design.BlockCount).Select(p => tree.Parts[p].Parent).ToArray();
        Assert.True(parents[drive] > 0);
        var field = new HullField(hulls, [design]);
        var slot = hulls.Create(1, 0, design, default).Index;
        LastTickOfTheCharge(hulls, slot, new Double3(0, 0, -50_000), phase);
        var states = hulls.BlockStates;
        var state = hulls.Info(slot).BlockState;
        var other = Enumerable.Range(1, design.BlockCount - 1).First(p => p != drive && !Above(p, drive) && !Above(drive, p) && !parents.Contains(p));
        if (wounded) states.Lose(state, Enumerable.Range(1, design.BlockCount - 1).Last(p => p != other && p != drive && !Above(p, drive) && !parents.Contains(p)));
        field.BeginRound();
        switch (gone)
        {
            case "drive": states.Lose(state, drive); break;
            case "parent": states.Lose(state, parents[drive]); break;
            case "other part": states.Lose(state, other); break;
            default:
                BlockSet.Add(states.Torn(state), gone == "joint" ? drive : other);
                hulls.Info(slot).Tears = true;
                break;
        }

        field.Refit(slot);
        Tick();
        var keeps = gone is "other joint" or "other part";
        Assert.Equal(keeps, hulls.Flight(slot).Ftl != FtlKind.None);
        for (var tick = 0; tick < 3; tick++) { field.BeginRound(); Tick(); }

        // Whoever still has the drive goes, a tick later at most.
        if (phase != JumpPhase.Align) Assert.Equal(keeps ? JumpPhase.Tunnel : JumpPhase.None, hulls.State(slot).Jump);

        void Tick()
        {
            field.Step(slot, default);
            field.ShedBranches(slot);
            Assert.True(hulls.State(slot).Jump != JumpPhase.Tunnel || hulls.Flight(slot).Ftl != FtlKind.None, "in transit without a drive");
        }

        bool Above(int part, int below)
        {
            for (var p = below; p > 0; p = parents[p]) if (p == part) return true;
            return part == 0;
        }
    }

    /// <summary>Opening, sharing and ending rams takes no memory.</summary>
    [Fact]
    public void RamsTakeNoMemory()
    {
        using var hulls = new HullStore(1);
        var field = new HullField(hulls, [Giant]);
        var slot = hulls.Create(1, 0, Giant, default).Index;
        var probe = new AllocationProbe();
        VisualContact[] contacts = [new VisualContact { Block = 1, Point = Giant.BlockOffsets[1] }];
        ulong[] touching = [2];
        for (var n = 0; n < 400; n++)
        {
            if (n < 200) Once((ulong)n);
            else while (probe.Measuring()) Once((ulong)n);
        }

        Assert.Equal(0, probe.Bytes);

        void Once(ulong n)
        {
            field.BeginRound();
            var body = field.Body(slot);
            body.Contacts = contacts;
            HullSim.Damage(ref hulls.State(slot), hulls.Flight(slot), ref body, touching, 1, 0.01f, null, new Crash { Partner = n % 7 + 2, Shock = new Vector3(1, 0, 0) });
            field.Mend(slot);
        }
    }
}
