using System.Numerics;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// The rule that breaks joints (docs/roadmap/ships-rework.md, "P12a as built"), by itself: what each joint of a rigid
/// ship carries of a blow, and which break. What comes of it in a crash is in <see cref="RamBalanceTests"/> and in a
/// session in <see cref="JointSessionTests"/>.
/// </summary>
public sealed class PartJointTests(ITestOutputHelper output)
{
    private static readonly GameContent Content = GameContent.Load();

    private static HullDesign Dumbbell => TestShips.Chain(Content, "oreBin", "fuselage", "fuselage", "fuselage", "fuselage", "oreBin");

    /// <summary>A ship as a blow finds it: its parts, what they carry, and room to work.</summary>
    private sealed class Struck
    {
        internal readonly HullDesign Design;
        internal readonly ulong[] Alive, Torn;
        internal readonly double[] Tanks;
        internal readonly OreBin[] Ore;
        internal readonly JointScratch Scratch;

        internal Struck(HullDesign design)
        {
            Design = design;
            Alive = design.FullSet.ToArray();
            Torn = new ulong[Alive.Length];
            Tanks = design.Tanks.ToArray().Select(tank => (double)tank.Capacity).ToArray();
            Ore = Enumerable.Range(0, design.Bins.Length).Select(_ => new OreBin { Resource = -1 }).ToArray();
            Scratch = new JointScratch(design.BlockCount);
        }

        internal double[] Loads(Vector3 shock, params (int Part, Vector3 Point)[] contacts)
        {
            Design.PartSums.Factors(Alive, Tanks, default, Ore, Scratch.Factor);
            Design.Joints.Load(Alive, Torn, Contacts(contacts), new Double3(shock.X, shock.Y, shock.Z), Scratch);
            return Scratch.Loads.ToArray();
        }

        internal int[] Tear(Vector3 shock, int most, params (int Part, Vector3 Point)[] contacts)
        {
            Array.Clear(Torn);
            var count = Design.Joints.Tear(Alive, Tanks, default, Ore, Contacts(contacts), shock, most, Torn, Scratch);
            var torn = new List<int>();
            foreach (var part in BlockSet.Each(Torn)) torn.Add(part);
            Assert.Equal(count, torn.Count);
            return [.. torn];
        }

        private static VisualContact[] Contacts((int Part, Vector3 Point)[] contacts) =>
            contacts.Select(c => new VisualContact { Block = c.Part, Point = c.Point }).ToArray();

        internal Vector3 Centre
        {
            get
            {
                Design.PartSums.Factors(Alive, Tanks, default, Ore, Scratch.Factor);
                var sum = default(PartMass);
                foreach (var part in BlockSet.Each(Alive)) sum = sum.Merge(Design.PartSums.Dry(part).Scale(Scratch.Factor[part]));
                return new((float)sum.Center.X, (float)sum.Center.Y, (float)sum.Center.Z);
            }
        }
    }

    /// <summary>
    /// The rule against a second copy written the long way: for each joint, everything on its far side is summed on its
    /// own, what it gains less what the blow gave it, about the joint.
    /// </summary>
    [Theory]
    [InlineData("skiff")]
    [InlineData("miner")]
    [InlineData("starter")]
    [InlineData("outrigger")]
    public void AJointCarriesWhatItsFarSideGainsLessWhatTheBlowGaveIt(string file)
    {
        var design = TestShips.Example(Content, file);
        var ship = new Struck(design);
        for (var i = 0; i < ship.Ore.Length; i++) ship.Ore[i] = new OreBin { Resource = 0, Kg = design.Bins[i].Capacity * (i + 1) / 4, Grade = 0.5f };
        var tree = design.Parts;
        var random = new Random(7);
        for (var run = 0; run < 40; run++)
        {
            Vector3 Draw() => new(random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1);
            var shock = Draw() * 2000;
            var contacts = Enumerable.Range(0, 1 + run % 3).Select(_ => random.Next(design.BlockCount))
                .Select(part => (part, design.BlockOffsets[part] + Draw() * design.BlockHalfExtents[part])).ToArray();
            var loads = ship.Loads(shock, contacts);

            var masses = Enumerable.Range(0, design.BlockCount).Select(i => design.PartSums.Dry(i).Scale(ship.Scratch.Factor[i])).ToArray();
            var whole = masses.Aggregate(default(PartMass), (a, b) => a.Merge(b));
            var given = new Double3(shock.X, shock.Y, shock.Z) * (1.0 / contacts.Length);
            var push = new Double3(shock.X, shock.Y, shock.Z) * (1 / whole.Mass);
            var turn = default(Double3);
            foreach (var (_, point) in contacts) turn += PartPose.Cross(new Double3(point.X, point.Y, point.Z) - whole.Center, given);
            var spin = whole.Inertia.Solve(turn);
            for (var j = 1; j < design.BlockCount; j++)
            {
                if (tree.Parts[j].Join.Using is not { } face)
                {
                    Assert.Equal((0d, 0d), (loads[j], design.Joints.Holds(j)));
                    continue;
                }

                var frame = tree.Poses[j].Compose(tree.Resolved[j].Node(tree.Resolved[j].Definition.Index(face)).Frame());
                bool Far(int part)
                {
                    while (part > j) part = tree.Parts[part].Parent;
                    return part == j;
                }

                var impulse = default(Double3);
                var moment = default(Double3);
                for (var i = 0; i < design.BlockCount; i++)
                {
                    if (!Far(i)) continue;
                    var gains = (push + PartPose.Cross(spin, masses[i].Center - whole.Center)) * masses[i].Mass;
                    impulse += gains;
                    moment += PartPose.Cross(masses[i].Center - frame.Origin, gains) + masses[i].Inertia.Times(spin);
                }

                foreach (var (part, point) in contacts)
                {
                    if (!Far(part)) continue;
                    impulse -= given;
                    moment -= PartPose.Cross(new Double3(point.X, point.Y, point.Z) - frame.Origin, given);
                }

                var pressed = -(impulse.X * frame.Z.X + impulse.Y * frame.Z.Y + impulse.Z * frame.Z.Z);
                if (pressed > 0) impulse += frame.Z * (pressed * (1 - (double)Content.Rules.JointPushShare));
                var sizes = Content.Parts.Sizes;
                var size = new[] { tree.Resolved[j], tree.Resolved[tree.Parts[j].Parent] }.Select(p => sizes[p.Definition.Size]).MinBy(s => s.WidthMm)!;
                var expected = (impulse.Length + moment.Length / (size.WidthMm / 2000.0)) / size.JointStrength;
                Assert.True(Math.Abs(expected - loads[j]) <= 1e-9 * (1 + expected), $"{file}, run {run}, joint {j}: {loads[j]} should be {expected}");
            }
        }
    }

    /// <summary>
    /// Two heavy ends on a thin spine, struck side on in the middle: the ends want to stay where they are, so the spine is
    /// loaded most beside the blow and evenly on both sides, and more by the weight the ends carry.
    /// </summary>
    [Fact]
    public void ADumbbellSnapsInTheMiddle()
    {
        var ship = new Struck(Dumbbell);
        ship.Ore[0] = new OreBin { Resource = 0, Kg = ship.Design.Bins[0].Capacity, Grade = 0.5f };
        ship.Ore[1] = new OreBin { Resource = 0, Kg = ship.Design.Bins[1].Capacity, Grade = 0.5f };
        var middle = new Vector3(1, 0, ship.Centre.Z);
        var loads = ship.Loads(new Vector3(-1000, 0, 0), (3, middle));
        output.WriteLine(string.Join(", ", loads.Select(load => load.ToString("0.000"))));

        // The joints beside the struck place carry the most, and it falls off to both ends.
        var worst = Array.IndexOf(loads, loads.Max());
        Assert.InRange(worst, 3, 4);
        for (var i = 2; i <= worst; i++) Assert.True(loads[i] > loads[i - 1]);
        for (var i = worst + 2; i < loads.Length; i++) Assert.True(loads[i] < loads[i - 1]);

        // Empty ends weigh less on it, for the same change of speed.
        var mass = ship.Design.Flight.Mass + ship.Ore.Sum(bin => bin.Kg) / 1000;
        var empty = new Struck(Dumbbell);
        var light = empty.Loads(new Vector3((float)(-1000 * ship.Design.Flight.Mass / mass), 0, 0), (3, new Vector3(1, 0, empty.Centre.Z)));
        Assert.True(light.Max() < loads.Max() * 0.6, $"{light.Max()} against {loads.Max()}");
        Assert.Equal([worst], ship.Tear(new Vector3((float)(-1100 / loads.Max()), 0, 0), 1, (3, middle)));
        Assert.Empty(ship.Tear(new Vector3((float)(-900 / loads.Max()), 0, 0), 1, (3, middle)));
    }

    /// <summary>
    /// A straight push from the nose presses a chain together: each joint carries the mass behind it, at the share a
    /// push counts for. The same push from the tail, pulling, would be ten times the load.
    /// </summary>
    [Fact]
    public void ALongChainStruckOnTheNoseIsPressedAndHolds()
    {
        var types = Enumerable.Repeat("fuselage", 12).ToArray();
        var ship = new Struck(TestShips.Chain(Content, types));
        var design = ship.Design;
        var centre = ship.Centre;
        var nose = centre with { Z = design.BlockOffsets[0].Z - design.BlockHalfExtents[0].Z };
        var strength = Content.Parts.Sizes["S"].JointStrength;
        var total = design.Flight.Mass;
        var pressed = ship.Loads(new Vector3(0, 0, 1000), (0, nose));
        var pulled = ship.Loads(new Vector3(0, 0, -1000), (0, nose));
        var behind = 0f;
        for (var i = design.BlockCount - 1; i > 0; i--)
        {
            behind += (float)design.PartSums.Dry(i).Mass;

            // The parts' centres lie on the line of the push but for the cockpit's own, which bends the chain a little.
            Assert.Equal(1000 * behind / total / strength, pulled[i], 0.06);
            Assert.Equal(pulled[i] - pressed[i], 1000 * behind / total / strength * (1 - Content.Rules.JointPushShare), 1e-5);
        }

        // The hardest crash there is straight on the nose leaves it whole; from the side, at the nose, it snaps.
        Assert.Empty(ship.Tear(new Vector3(0, 0, Content.Rules.CollisionShockCap), 3, (0, nose)));
        Assert.NotEmpty(ship.Tear(new Vector3(Content.Rules.CollisionShockCap, 0, 0), 3, (0, nose)));
    }

    /// <summary>A branch struck side on breaks at its own root, and the ship it stood on is out of the crash.</summary>
    [Fact]
    public void ABranchStruckSideOnBreaksAtItsRootAndSparesTheRest()
    {
        var ship = new Struck(TestShips.Example(Content, "outrigger"));
        var tree = ship.Design.Parts;
        var arm = Enumerable.Range(1, ship.Design.BlockCount - 1).First(i => tree.Resolved[i].Definition.Role == "hardpoint");
        var tip = arm;
        while (Enumerable.Range(tip + 1, ship.Design.BlockCount - tip - 1).FirstOrDefault(i => tree.Parts[i].Parent == tip) is > 0 and var next) tip = next;
        Assert.True(tip > arm);
        var point = ship.Design.BlockOffsets[tip];
        var along = new Vector3(0, 0, 1);
        var loads = ship.Loads(along * 1000, (tip, point));
        var worst = Array.IndexOf(loads, loads.Max());
        output.WriteLine($"arm {arm} to {tip}, worst {worst}: {string.Join(", ", loads.Select(load => load.ToString("0.00")))}");
        Assert.Equal(arm, worst);

        // Twice what the root holds would have broken more in one go; with the arm gone the rest carries nothing.
        var hard = along * (float)(2000 / loads[arm]);
        Assert.Equal([arm], ship.Tear(hard, 8, (tip, point)));
        Array.Clear(ship.Torn);
        BlockSet.Add(ship.Torn, arm);
        var after = ship.Loads(hard, (tip, point));
        for (var i = 1; i < after.Length; i++)
            if (i < arm || i > tip) Assert.Equal(0, after[i]);
    }

    /// <summary>By size class alone, the smaller of the two that are joined; a module in its bay hangs on no joint that breaks.</summary>
    [Fact]
    public void AJointHoldsWhatTheSmallerSizeClassHoldsHoweverHeavyTheParts()
    {
        var sizes = Content.Parts.Sizes;
        Assert.True(sizes["XS"].JointStrength < sizes["S"].JointStrength && sizes["S"].JointStrength < sizes["M"].JointStrength && sizes["M"].JointStrength < sizes["L"].JointStrength);
        foreach (var file in new[] { "starter", "skiff", "miner", "freighter", "surveyor", "outrigger" })
        {
            var design = TestShips.Example(Content, file);
            for (var i = 1; i < design.BlockCount; i++)
            {
                var part = design.Parts.Parts[i];
                var own = sizes[part.Size];
                var other = sizes[design.Parts.Parts[part.Parent].Size];
                Assert.Equal(part.Join.Using is null ? 0 : Math.Min(own.JointStrength, other.JointStrength), design.Joints.Holds(i));
            }

            Assert.Equal(0, design.Joints.Holds(0));
        }
    }

    [Fact]
    public void ACrashBreaksTheWorstFirstAndNoMoreThanItMayAndAlwaysTheSame()
    {
        var ship = new Struck(TestShips.Example(Content, "miner"));
        var hit = (Part: 0, Point: ship.Design.BlockOffsets[0]);
        var shock = new Vector3(60000, 9000, -4000);
        var loads = ship.Loads(shock, hit);
        var first = ship.Tear(shock, 1, hit);
        Assert.Equal([Array.IndexOf(loads, loads.Max())], first);
        for (var most = 0; most <= 6; most++)
        {
            var torn = ship.Tear(shock, most, hit);
            Assert.True(torn.Length <= most);
            if (most > 0) Assert.Contains(first[0], torn);
            for (var again = 0; again < 3; again++) Assert.Equal(torn, ship.Tear(shock, most, hit));
        }

        // Nothing at all of a shock that is none or no number.
        foreach (var none in new[] { Vector3.Zero, new Vector3(float.NaN, 0, 0), new Vector3(float.PositiveInfinity, 0, 0) })
            Assert.Empty(ship.Tear(none, 3, hit));
        Assert.Empty(ship.Tear(shock, 3));
        var drone = new Struck(Content.Designs[Content.DroneDesign]);
        Assert.Empty(drone.Tear(shock, 3, (0, Vector3.UnitX)));
    }

    [Fact]
    public void TearingTakesNoMemory()
    {
        var ship = new Struck(TestShips.Example(Content, "miner"));
        VisualContact[] contacts = [new VisualContact { Block = 0, Point = ship.Design.BlockOffsets[0] }];
        var probe = new AllocationProbe();
        var torn = 0;
        for (var n = 0; n < 400; n++)
        {
            if (n < 200) Tear();
            else while (probe.Measuring()) Tear();
        }

        Assert.True(torn > 400);
        Assert.Equal(0, probe.Bytes);

        void Tear()
        {
            ship.Torn.AsSpan().Clear();
            torn += ship.Design.Joints.Tear(ship.Alive, ship.Tanks, default, ship.Ore, contacts, new Vector3(60000, 0, 0), 3, ship.Torn, ship.Scratch);
        }
    }

    /// <summary>A shield takes the shock first: a joint feels the share of the blow the shield let through.</summary>
    [Fact]
    public void AShieldTakesTheShockFirst()
    {
        var design = TestShips.Example(Content, "skiff");
        using var hulls = new HullStore(1);
        var field = new HullField(hulls, [design]);
        int Torn(float shield, float amount)
        {
            hulls.Clear();
            var slot = hulls.Create(1, 0, design, default).Index;
            field.BeginRound();
            ref var state = ref hulls.State(slot);
            state.Shield = shield;
            state.ShieldOffline = shield <= 0;
            var body = field.Body(slot);
            body.Contacts = new[] { new VisualContact { Block = 1, Point = design.BlockOffsets[1] } };
            HullSim.Damage(ref state, hulls.Flight(slot), ref body, [2UL], 1, amount, null, new Crash { Shock = new Vector3(6000, 0, 0) });
            Assert.Equal(BlockSet.Count(body.Torn) > 0, field.Torn(slot));
            return BlockSet.Count(body.Torn);
        }

        Assert.True(Torn(0, 1000) > 0);
        Assert.Equal(0, Torn(1000, 1000));
        Assert.Equal(0, Torn(900, 1000));
        Assert.True(Torn(100, 1000) > 0);
    }

    /// <summary>One ram takes its share of a part however often the two touch in it; the next one can finish it.</summary>
    [Fact]
    public void ASecondRamCanKillWhatOneOnlyCripples()
    {
        var design = TestShips.Example(Content, "starter");
        using var hulls = new HullStore(1);
        var field = new HullField(hulls, [design]);
        var slot = hulls.Create(1, 0, design, default).Index;
        void Touch()
        {
            var body = field.Body(slot);
            HullSim.Damage(ref hulls.State(slot), hulls.Flight(slot), ref body, [1UL], 1, 1e6f, null, new Crash { Partner = 7 });
        }

        float Cockpit() => hulls.BlockHp(slot)[0] / design.IntactHitPoints[0];
        for (var touch = 0; touch < 5; touch++)
        {
            Touch();
            Assert.Equal(1 - Content.Rules.RamPartShare, Cockpit(), 1e-5f);
            for (var tick = 0; tick < 10; tick++) { field.BeginRound(); field.Step(slot, default); }
        }

        for (var tick = 0; tick < (int)(Content.Rules.RamSeconds * 60) + 2; tick++) { field.BeginRound(); field.Step(slot, default); }
        Touch();
        Assert.Equal(0, Cockpit());
    }

    [Theory]
    [InlineData("rules/ships.json", "\"collisionDamageCap\": 3000", "\"collisionDamageCap\": 0")]
    [InlineData("rules/ships.json", "\"collisionShockCap\": 6000", "\"collisionShockCap\": -1")]
    [InlineData("rules/ships.json", "\"ramPartShare\": 0.6", "\"ramPartShare\": 1")]
    [InlineData("rules/ships.json", "\"ramSeconds\": 5", "\"ramSeconds\": 61")]
    [InlineData("rules/ships.json", "\"jointPushShare\": 0.1", "\"jointPushShare\": 1.1")]
    [InlineData("rules/ships.json", "\"jointBreaks\": 3", "\"jointBreaks\": 65")]
    [InlineData("rules/ships.json", "\"crashSpinLimit\": 3", "\"crashSpinLimit\": 0")]
    [InlineData("rules/ships.json", "\"crashSpinLimit\": 3", "\"crashSpinLimit\": 101")]
    [InlineData("rules/ships.json", "\"escapeDroneWaitSeconds\": 1.5", "\"escapeDroneWaitSeconds\": -1")]
    [InlineData("rules/ships.json", "\"escapeDroneWaitSeconds\": 1.5", "\"escapeDroneWaitSeconds\": 61")]
    [InlineData("rules/ships.json", "\"crackedBelow\": 0.5", "\"crackedBelow\": 1")]
    [InlineData("rules/ships.json", "\"crackedBelow\": 0.5", "\"crackedBelow\": -0.1")]
    [InlineData("rules/ships.json", "\"crackedOutput\": 0.6", "\"crackedOutput\": 0")]
    [InlineData("rules/ships.json", "\"crackedOutput\": 0.6", "\"crackedOutput\": 1.1")]
    [InlineData("rules/ships.json", "\"crackedJointShare\": 0.75", "\"crackedJointShare\": 0")]
    [InlineData("rules/ships.json", "\"crackedJointShare\": 0.75", "\"crackedJointShare\": 1.5")]
    [InlineData("rules/ships.json", "\"crackedTankSeconds\": 600", "\"crackedTankSeconds\": 59")]
    [InlineData("parts/industrial.json", "\"jointStrength\": 150", "\"jointStrength\": 0")]
    [InlineData("parts/industrial.json", "\"jointStrength\": 150", "\"jointStrength\": -5")]
    [InlineData("parts/industrial.json", "\"jointStrength\": 150, ", "")]
    public void ContentWithAFigureThatMakesNoSenseIsRefused(string file, string old, string changed)
    {
        using var copy = new ContentCopy();
        copy.Replace(file, old, changed);
        Assert.Throws<InvalidDataException>(copy.Load);
    }

    /// <summary>
    /// The limit on the spin of a crash: it takes away only from what a blow adds, in any direction and however often
    /// the hull is struck, and leaves alone a spin the pilot has, faster than the limit or not.
    /// </summary>
    [Fact]
    public void ABlowAddsSpinOnlyUpToTheLimitAndBrakesNone()
    {
        const float limit = 3;
        Assert.Equal(new Vector3(1, 2, 0), HullSim.Tumble(new Vector3(1, 0, 0), new Vector3(0, 2, 0), limit));
        Assert.Equal(new Vector3(0, 5, 0), HullSim.Tumble(new Vector3(0, 5, 0), new Vector3(0, 9, 0), limit));
        Assert.Equal(new Vector3(0, 4, 0), HullSim.Tumble(new Vector3(0, 5, 0), new Vector3(0, -1, 0), limit));
        Assert.Equal(new Vector3(0, -3, 0), HullSim.Tumble(new Vector3(0, 1, 0), new Vector3(0, -100, 0), limit));

        var random = new Random(5);
        Vector3 Any(float size) => new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f) * size;
        for (var hull = 0; hull < 200; hull++)
        {
            var spin = Any(8);
            for (var blow = 0; blow < 50; blow++)
            {
                var most = Math.Max(spin.Length(), limit);
                var added = Any(random.Next(2) == 0 ? 1 : 400);
                var after = HullSim.Tumble(spin, added, limit);
                Assert.True(after.Length() <= most * (1 + 1e-5f), $"{spin} + {added} = {after}");

                // What is left of the blow lies along it, and only as much was taken as had to be.
                var given = after - spin;
                Assert.True(Vector3.Cross(given, added).Length() <= 1e-3f * added.Length() && Vector3.Dot(given, added) >= -1e-3f * added.Length());
                if ((spin + added).Length() < most) Assert.Equal(spin + added, after);
                else Assert.True(after.Length() >= most * (1 - 1e-4f), $"{spin} + {added} = {after}");
                spin = after;
            }
        }
    }

    /// <summary>Nothing flying does loads a joint: full thrust, boost and a hard tumble leave every one of them.</summary>
    [Fact]
    public void FlyingAndTurningNeverTear()
    {
        var design = TestShips.Example(Content, "miner");
        using var hulls = new HullStore(1);
        var field = new HullField(hulls, [design]);
        var slot = hulls.Create(1, 0, design, default).Index;
        hulls.State(slot).AngularVelocity = new Vector3(8, -9, 6);
        for (var tick = 0; tick < 900; tick++)
        {
            field.BeginRound();
            field.Step(slot, new FlightInput { Forward = 127, Strafe = (sbyte)(tick % 200 < 100 ? 127 : -127), Roll = 127, Boost = true, Dampeners = tick % 300 < 150 }, tick: tick);
            Assert.False(field.Torn(slot));
        }

        Assert.Equal(design.BlockCount, BlockSet.Count(hulls.Blocks(slot)));
    }
}
