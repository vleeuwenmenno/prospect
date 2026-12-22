using System.Numerics;
using System.Text;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>Ships rammed through the real collision step, and what each is left with.</summary>
public sealed class RamBalanceTests(ITestOutputHelper output)
{
    private static readonly GameContent Content = GameContent.Load();

    internal static string GiantJson()
    {
        var parts = new List<string> { """{ "type": "cockpit", "size": "M" }""" };
        int Add(string type, string size, int steps, int parent, string on, string face, int u = 0)
        {
            var length = steps > 0 ? $", \"steps\": {steps}" : "";
            parts.Add($$"""{ "type": "{{type}}", "size": "{{size}}"{{length}}, "parent": {{parent}}, "join": { "on": "{{on}}", "using": "{{face}}", "u": {{u}} } }""");
            return parts.Count - 1;
        }

        // Preorder: a segment's arms come before the segment behind it.
        var at = 0;
        foreach (var arm in new[] { 12, 9, 6, 3 })
        {
            at = Add("fuselage", "M", 8, at, "tail", "nose");
            foreach (var side in new[] { 0, 1 })
                foreach (var u in new[] { -2500, 2500 })
                    Add("fuselage", "S", arm, Add("hardpoint", "S", 0, at, $"face:0:{side}", "base", u), "out", "nose");
            at = Add("oreBin", "M", 6, at, "tail", "nose");
            at = Add("oreBin", "M", 6, at, "tail", "nose");
        }

        Add("tailCap", "M", 0, at, "tail", "nose");
        var text = new StringBuilder("{ \"version\": 3, \"parts\": [ ");
        text.AppendJoin(", ", parts);
        return text.Append(" ] }").ToString();
    }

    private static readonly HullDesign Giant = TestShips.Of(Content, GiantJson(), "Giant");
    private static readonly HullDesign Skiff = TestShips.Example(Content, "skiff");
    private static readonly HullDesign Starter = TestShips.Example(Content, "starter");

    /// <summary>The rated top speed without boost of the ships here, and that under boost, in metres a second.</summary>
    private const float Rated = 178, Boosted = 356;

    /// <summary>
    /// The figures the balance is tuned by, in full: every ship under the giant's ram, from the safe speed to double the
    /// rated speed, and what is left of both.
    /// </summary>
    [Fact]
    public void Table()
    {
        foreach (var d in new[] { Giant, Skiff, Starter })
            output.WriteLine($"{d.Name}: {d.BlockCount} parts, {d.Flight.Mass:0.0} t, extent {d.PartExtent}, top {d.Flight.MaxSpeed:0}, boost {d.Flight.BoostMaxSpeed:0}, shield {d.Flight.ShieldCapacity}, cockpit {d.IntactHitPoints[0]} hp");
        foreach (var victim in new[] { Starter, Skiff, Giant })
            foreach (var shield in Shields(victim))
                foreach (var (name, dir, aim, offset) in Ways(victim))
                    foreach (var speed in new[] { 5f, 20f, 50f, 100f, Rated, Boosted })
                    {
                        var r = Ram(Giant, victim, dir, aim, offset, speed, shield);
                        output.WriteLine($"{victim.Name,-8} {(shield ? "shield" : "bare"),-6} {name,-14} {speed,4:0}: {r.Victim} | ram {r.Ram} | contacts {r.Contacts} over {r.Lasted / 60f:0.0} s");
                    }
    }

    /// <summary>
    /// The owner's rule: a crash makes a small ship tumble where all can see it, and its pilot gets it back. The same
    /// rams with no limit on the spin beside it, which is what it was before.
    /// </summary>
    [Fact]
    public void ACrashSpinsAShipNoFasterThanItsPilotRecoversFrom()
    {
        var limit = Content.Rules.CrashSpinLimit;
        var free = Content.Rules with { CrashSpinLimit = float.PositiveInfinity };
        foreach (var file in new[] { "starter", "skiff" })
        {
            var victim = TestShips.Example(Content, file);
            var loose = TestShips.Example(Content, file, free);
            var most = 0f;
            foreach (var (name, dir, aim, offset) in Ways(victim))
                foreach (var speed in new[] { 20f, 50f, 100f, Rated, Boosted })
                {
                    var was = Ram(Giant, loose, dir, aim, offset, speed, false).Victim;
                    var now = Ram(Giant, victim, dir, aim, offset, speed, false).Victim;
                    output.WriteLine($"{file,-8} {name,-14} {speed,4:0}: spin {was.Peak,6:0.0} -> {now.Peak,4:0.0} rad/s, stops after {was.Recovers,5:0.0} -> {now.Recovers,4:0.0} s, joints {was.Torn} -> {now.Torn}, jets {was.Jets} -> {now.Jets}");
                    most = Math.Max(most, now.Peak);

                    // No blow leaves it faster. The turn's axis wanders about a ship that is not round, so one whose gyro
                    // broke off tumbles on at up to a twentieth more. A ship that kept its gyro stops within seconds.
                    Assert.True(now.Struck <= limit * 1.0001f && now.Peak <= limit * (now.Torn == 0 ? 1.05f : 1.1f), $"{file} {name} {speed}: {now}");
                    if (now.Torn == 0) Assert.True(now.Recovers < 15, $"{file} {name} {speed}: {now}");
                }

            Assert.True(most > limit * 0.99f);
        }
    }

    private static bool[] Shields(HullDesign design) => design.Flight.ShieldCapacity > 0 ? [false, true] : [false];

    /// <summary>
    /// The owner's rule: a giant does not kill a small ship in one ram at any speed it is rated for, a blow straight at
    /// the cockpit from anywhere included. It cripples it. It holds under boost as well.
    /// </summary>
    [Fact]
    public void AGiantCripplesASmallShipInOneRamAndDoesNotKillIt()
    {
        foreach (var victim in new[] { Starter, Skiff })
            foreach (var shield in Shields(victim))
                foreach (var speed in new[] { 20f, 50f, 100f, Rated, Boosted })
                {
                    foreach (var (name, dir, aim, offset) in Ways(victim))
                    {
                        var r = Ram(Giant, victim, dir, aim, offset, speed, shield);
                        Assert.True(r.Victim.Alive && r.Victim.Destroyed == 0, $"{victim.Name} {name} {speed}: {r.Victim}");
                        Assert.True(r.Ram.Alive, $"ram, {victim.Name} {name} {speed}: {r.Ram}");

                        // Up to 50 m/s it flies away on its own jets. A ship that snaps leaves its reactor or its tanks
                        // behind, and its pilot has the escape drone (Open 36 in the rework page).
                        if (speed <= 50 || r.Victim.Torn == 0) Assert.True(r.Victim.Flies, $"{victim.Name} {name} {speed}: {r.Victim}");
                        if (speed <= 50) LimpsHome(r.Victim, $"{victim.Name} {name} {speed}");
                        if (speed >= 100 && !shield) Assert.True(r.Victim.Torn > 0 || r.Victim.Weakest < 0.45f, $"{victim.Name} {name} {speed} is hardly hurt: {r.Victim}");
                    }
                }
    }

    /// <summary>
    /// What cracks may cost a small ship that is still whole: more than half its push is left, nearly all its fuel, and
    /// a leak that takes minutes.
    /// </summary>
    private static void LimpsHome(Hurt hurt, string what)
    {
        Assert.True(hurt.Flies && hurt.Push > 0.55f, $"{what}, push: {hurt}");
        Assert.True(hurt.Fuel > 0.95f && hurt.Dry > 5 * 60, $"{what}, fuel: {hurt}");
    }

    /// <summary>
    /// A cracked part's joints hold less, and that alone snaps next to no ship that would have held: a crash decides
    /// which joints break before its blow cracks anything, so only its later contacts find them weaker.
    /// </summary>
    [Fact]
    public void WeakerJointsSnapNoShipThatWouldHaveHeld()
    {
        foreach (var file in new[] { "starter", "skiff" })
        {
            var weak = TestShips.Example(Content, file);
            var firm = TestShips.Example(Content, file, Content.Rules with { CrackedJointShare = 1 });
            foreach (var speed in new[] { 50f, 100f })
            {
                var ways = new List<Vector3>();
                for (var n = 0; n < 125; n++)
                    if (new Vector3(n % 5 - 2, n / 5 % 5 - 2, n / 25 - 2) is var way && way.LengthSquared() >= 4) ways.Add(Vector3.Normalize(way));
                var snapped = new int[2];
                Spread(ways.Count * 2, i =>
                {
                    var victim = i % 2 == 0 ? weak : firm;
                    if (Ram(Giant, victim, ways[i / 2], victim.BlockOffsets[0], default, speed, false).Victim.Torn > 0) Interlocked.Increment(ref snapped[i % 2]);
                });
                output.WriteLine($"{file} at {speed} m/s, {ways.Count} ways: {snapped[0]} snapped, {snapped[1]} with joints that never weaken");
                Assert.True(snapped[0] <= snapped[1] + ways.Count / 50, $"{file} {speed}: {snapped[0]} against {snapped[1]}");
            }
        }
    }

    /// <summary>
    /// The same rule from every side: along every face, edge and corner of a cube and ways between, at the cockpit and at
    /// the middle of the ship. A crash that drags on, as the struck ship turns its tail into the ram seconds later, is one
    /// ram, or a second one would take what the first left.
    /// </summary>
    [Fact]
    public void AGiantKillsNoSmallShipFromAnySide()
    {
        var jobs = new List<(HullDesign Victim, float Speed, Vector3 Way, Vector3 Aim, bool Shield)>();
        foreach (var victim in new[] { Starter, Skiff })
            foreach (var speed in new[] { 20f, 35f, 50f, 100f, Rated, Boosted })
                for (var n = 0; n < 125; n++)
                {
                    var way = new Vector3(n % 5 - 2, n / 5 % 5 - 2, n / 25 - 2);
                    if (way.LengthSquared() < 4) continue;
                    jobs.Add((victim, speed, way, victim.BlockOffsets[0], false));
                    jobs.Add((victim, speed, way, victim.Flight.CenterOfMass, false));
                }

        // A shield takes its share first, and what is behind it is held to the same rule.
        foreach (var speed in new[] { 20f, 50f, 100f, Rated, Boosted })
            for (var n = 0; n < 27; n++)
                if (new Vector3(n % 3 - 1, n / 3 % 3 - 1, n / 9 - 1) is var way && way != Vector3.Zero) jobs.Add((Skiff, speed, way, Skiff.BlockOffsets[0], true));

        var results = new Outcome[jobs.Count];
        Spread(jobs.Count, i => results[i] = Ram(Giant, jobs[i].Victim, Vector3.Normalize(jobs[i].Way), jobs[i].Aim, default, jobs[i].Speed, jobs[i].Shield));
        for (var i = 0; i < jobs.Count; i++)
            Assert.True(results[i].Victim is { Alive: true, Destroyed: 0 }, $"{jobs[i].Victim.Name}{(jobs[i].Shield ? ", shielded," : "")} along {jobs[i].Way} at {jobs[i].Speed}, {results[i].Contacts} contacts over {results[i].Lasted} ticks: {results[i].Victim}");

        // Under 50 m/s no ship snaps from any side, and each flies home. At 50 a bare Skiff struck from a corner no pilot
        // chose may snap, but from no more than one side in twenty: the S joint is strong enough for that (decided
        // 2026-12-22). A real hard crash still snaps a bare Skiff from some sides.
        var (hard, at50, snapped50) = (0, 0, 0);
        for (var i = 0; i < jobs.Count; i++)
        {
            var bare = jobs[i] is { Shield: false } && jobs[i].Victim == Skiff;
            if (bare && jobs[i].Speed == Rated && results[i].Victim.Torn > 0) hard++;
            if (bare && jobs[i].Speed == 50) (at50, snapped50) = (at50 + 1, snapped50 + (results[i].Victim.Torn > 0 ? 1 : 0));
            if (jobs[i].Speed > 50 || (jobs[i].Speed == 50 && results[i].Victim.Torn > 0)) continue;
            LimpsHome(results[i].Victim, $"{jobs[i].Victim.Name} along {jobs[i].Way} at {jobs[i].Speed}");
        }

        output.WriteLine($"a bare Skiff at 50 m/s snaps from {snapped50} of {at50} sides, at {Rated} m/s from {hard}");
        Assert.True(snapped50 * 20 <= at50, $"a bare Skiff at 50 m/s snaps from {snapped50} of {at50} sides");
        Assert.True(hard > 0, "no bare Skiff snaps at its rated speed");
        output.WriteLine($"{jobs.Count} rams, the longest {results.Max(r => r.Lasted) / 60f:0.0} s, {results.Count(r => r.Victim.Torn > 0)} snapped the ship");
    }

    /// <summary>
    /// Runs work on a few threads of its own. The pool's are left alone: other tests wait on work that needs them, and
    /// a sweep of seconds would hold every one.
    /// </summary>
    private static void Spread(int count, Action<int> work)
    {
        var next = -1;
        var failed = default(Exception);
        var threads = new Thread[Math.Clamp(Environment.ProcessorCount / 4, 1, 4)];
        for (var t = 0; t < threads.Length; t++)
        {
            threads[t] = new Thread(() =>
            {
                try
                {
                    for (int i; (i = Interlocked.Increment(ref next)) < count;) work(i);
                }
                catch (Exception e)
                {
                    Interlocked.CompareExchange(ref failed, e, null);
                }
            });
            threads[t].Start();
        }

        foreach (var thread in threads) thread.Join();
        if (failed is not null) throw new InvalidOperationException("a ram failed", failed);
    }

    /// <summary>The shock runs through both: struck side on a giant snaps, and at an angle the ram snaps its own spine.</summary>
    [Fact]
    public void TheShockRunsThroughBothShips()
    {
        var (struck, ramming) = (0, 0);
        foreach (var (name, dir, aim, offset) in Ways(Giant))
            foreach (var speed in new[] { 20f, 50f, 100f, Rated })
            {
                var r = Ram(Giant, Giant, dir, aim, offset, speed, false);
                Assert.True(r.Victim.Alive && r.Ram.Alive, $"{name} {speed}: {r.Victim} | {r.Ram}");
                struck += r.Victim.Torn;
                ramming += r.Ram.Torn;
                if (name == "side on") Assert.True(r.Victim.Torn > 0, $"{speed}: {r.Victim}");
                if (name == "glancing") Assert.True(r.Ram.Torn > 0, $"{speed}: {r.Ram}");
            }

        output.WriteLine($"joints torn over all runs: struck {struck}, ram {ramming}");
    }

    /// <summary>Past the caps a crash is the same crash: more speed or more mass costs neither ship more.</summary>
    [Fact]
    public void PastTheCapMoreSpeedOrMassAddsNothing()
    {
        var (name, dir, aim, offset) = Ways(Giant).First(w => w.Name == "side on");
        var at = Ram(Giant, Giant, dir, aim, offset, 50, false, contacts: 1);
        foreach (var speed in new[] { 100f, Rated, Boosted })
        {
            var r = Ram(Giant, Giant, dir, aim, offset, speed, false, contacts: 1);
            Assert.Equal((at.Victim.HitPoints, at.Victim.Torn, at.Victim.Left), (r.Victim.HitPoints, r.Victim.Torn, r.Victim.Left));
            Assert.Equal((at.Ram.HitPoints, at.Ram.Torn, at.Ram.Left), (r.Ram.HitPoints, r.Ram.Torn, r.Ram.Left));
        }

        // The same blow in the same place by the same tip, from a ram whose holds are full.
        var full = Ram(Giant, Giant, dir, aim, offset, 100, false, contacts: 1, load: 100_000);
        output.WriteLine($"{name}: {at.Victim} | loaded ram {full.Victim}");
        Assert.Equal((at.Victim.HitPoints, at.Victim.Torn, at.Victim.Left), (full.Victim.HitPoints, full.Victim.Torn, full.Victim.Left));
    }

    /// <summary>
    /// The caps hold for the crash and not for each touch: from the first until the ships have parted neither loses
    /// more than the damage of one, more joints than one breaks or more of a part than one may take. A crash that
    /// drags on past a ram's time is two, and none of these does.
    /// </summary>
    [Fact]
    public void AllTheContactsOfACrashTogetherStayUnderItsCaps()
    {
        var rules = Content.Rules;
        var (many, most) = (0, 0d);
        foreach (var victim in new[] { Starter, Skiff, Giant })
            foreach (var (name, dir, aim, offset) in Ways(victim))
                foreach (var speed in new[] { 20f, 50f, 100f, Rated, Boosted })
                {
                    var r = Ram(Giant, victim, dir, aim, offset, speed, false);
                    if (r.Contacts > 1) many++;
                    foreach (var hurt in new[] { r.Victim, r.Ram })
                    {
                        most = Math.Max(most, hurt.Taken);
                        Assert.True(hurt.Taken <= rules.CollisionDamageCap * 1.0001 && hurt.Torn <= rules.JointBreaks && hurt.Weakest >= 1 - rules.RamPartShare - 1e-4f,
                            $"{victim.Name} {name} {speed}, {r.Contacts} contacts over {r.Lasted} ticks: {hurt}");
                    }
                }

        output.WriteLine($"{many} crashes of several contacts, at most {most:0} points taken of one ship");
        Assert.True(many >= 10);
    }

    /// <summary>Docking, leaning and bumping under the safe speed load no joint and cost nothing.</summary>
    [Fact]
    public void AGentleBumpHurtsNothing()
    {
        foreach (var victim in new[] { Starter, Skiff, Giant })
            foreach (var (name, dir, aim, offset) in Ways(victim))
                foreach (var speed in new[] { 1f, 5f })
                {
                    var r = Ram(Giant, victim, dir, aim, offset, speed, false);
                    foreach (var hurt in new[] { r.Victim, r.Ram })
                        Assert.True(hurt is { Alive: true, Torn: 0, Destroyed: 0, Weakest: 1 }, $"{victim.Name} {name} {speed}: {hurt}");
                }
    }

    /// <summary>A drone is one part and has no joint to break; one ram leaves it flying too.</summary>
    [Fact]
    public void ADroneHasNoJoints()
    {
        foreach (var drone in new[] { Content.Designs[Content.DroneDesign], Content.Designs[Content.WorkDroneDesign] })
        {
            Assert.Equal(1, drone.BlockCount);
            var r = Ram(Giant, drone, Vector3.UnitX, default, default, 100, false);
            Assert.True(r.Victim is { Alive: true, Torn: 0 }, r.Victim.ToString());
        }
    }

    /// <summary>
    /// A rock is no weapon, so the limit on what a ram takes of a part does not hold for one: a ship that flies
    /// into a rock nose first at half its speed has lost its cockpit, as before joints broke.
    /// </summary>
    [Fact]
    public void ARockIsStillDeadlyAtSpeed()
    {
        var rocks = new RockField(Content.Galaxy);
        var sector = rocks.Sector(default);
        var pick = 0;
        for (var i = 0; i < sector.AsteroidCount; i++)
            if (sector.Asteroids[i].Radius > sector.Asteroids[pick].Radius) pick = i;
        ref readonly var rock = ref sector.Asteroids[pick];
        foreach (var design in new[] { Starter, Skiff })
            foreach (var (speed, side) in new[] { (4f, false), (20f, false), (100f, false), (Rated, false), (100f, true), (Rated, true) })
            {
                using var hulls = new HullStore(1);
                var field = new HullField(hulls, [design]);
                hulls.Create(1, 0, design, Content.Galaxy.CenterOf(default) + rock.LocalPosition + Vector3.UnitZ * (rock.Radius * 1.5f + 40));
                Strip(hulls, 0);
                if (side) hulls.State(0).Orientation = PartHull.Settle(Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2));
                hulls.State(0).Velocity = -Vector3.UnitZ * speed;
                var torn = 0;
                var input = default(FlightInput);
                input.Dampeners = false;
                for (var t = 0; t < 60 * 60 && hulls.State(0).ShieldCooldown == 0 && BlockSet.Has(hulls.Blocks(0), 0); t++)
                {
                    field.BeginRound();
                    field.Step(0, input, rocks, t);
                    torn += BlockSet.Count(field.Body(0).Torn);
                    if (hulls.State(0).Velocity.Z >= 0) break;
                    field.ShedBranches(0);
                }

                Assert.True(hulls.State(0).AngularVelocity.Length() <= Content.Rules.CrashSpinLimit * 1.05f, $"{design.Name} {speed} {side}: {hulls.State(0).AngularVelocity}");
                var alive = BlockSet.Has(hulls.Blocks(0), 0);
                output.WriteLine($"{design.Name} into a rock of {rock.Radius:0} m at {speed} m/s, {(side ? "side on" : "nose first")}: {(alive ? "alive" : "KILLED")}, {BlockSet.Count(hulls.Blocks(0))} parts left, {torn} joints torn");
                if (speed < 5) Assert.True(alive && torn == 0 && BlockSet.Count(hulls.Blocks(0)) == design.BlockCount);
                else if (!side && speed >= 100) Assert.False(alive);
                else if (side) Assert.True(torn > 0 || BlockSet.Count(hulls.Blocks(0)) < design.BlockCount);
            }
    }

    private static IEnumerable<(string Name, Vector3 Direction, Vector3 Aim, Vector3 Offset)> Ways(HullDesign victim)
    {
        var box = victim.PartExtent * 0.5f;
        var middle = Vector3.Zero;
        for (var i = 0; i < victim.BlockCount; i++) middle += victim.BlockOffsets[i] / victim.BlockCount;
        yield return ("nose on", Vector3.UnitZ, victim.BlockOffsets[0], default);
        yield return ("cockpit side", Vector3.UnitX, victim.BlockOffsets[0], default);
        yield return ("side on", Vector3.UnitX, victim.Flight.CenterOfMass, default);
        yield return ("tail side", Vector3.UnitX, new Vector3(0, 0, middle.Z + (victim.Flight.CenterOfMass.Z - victim.BlockOffsets[0].Z) * 0.8f), default);
        yield return ("glancing", Vector3.Normalize(new Vector3(0.5f, 0, 1)), victim.BlockOffsets[0], new Vector3(1.5f + victim.BlockHalfExtents[0].X, 0, 0));
    }

    /// <summary>
    /// What a crash left of one ship. <c>Push</c> is what is left of its strongest push and <c>Fuel</c> of its full
    /// tanks as the crash ends; <c>Struck</c> is the fastest it turned in a tick with a contact, <c>Peak</c> in any; <c>Dry</c> is the seconds its leaks leave it if it burns nothing.
    /// </summary>
    internal sealed record Hurt(bool Alive, float Cockpit, float Weakest, double HitPoints, double Taken, int Destroyed, int Torn, int Left, int Jets, float Spin, float Struck, float Peak, float Recovers, bool Flies, int Cracked, float Push, float Fuel, float Dry)
    {
        public override string ToString() =>
            $"{(Alive ? "alive" : "KILLED"),-6} cockpit {Cockpit,4:0} hp, weakest part {Weakest,4:P0}, taken {Taken,5:0}, destroyed {Destroyed,2}, joints torn {Torn,2}, parts left {Left,2}, jets {Jets,2} {(Flies ? "that fire" : "dead     ")}, spin {Peak,5:0.0} at most, {Recovers,4:0.0} s to stop, {Cracked} cracked, push {Push:P0}, fuel {Fuel:P0}{(float.IsFinite(Dry) ? $", dry in {Dry / 60:0.0} min" : "")}";
    }

    internal sealed record Outcome(Hurt Victim, Hurt Ram, int Contacts, int Lasted);

    /// <summary>How long two ships must have been apart for a crash to be over, and the longest one is watched, in ticks.</summary>
    private const int Parted = 180, Longest = 60 * 60;

    internal static Outcome Ram(HullDesign ram, HullDesign victim, Vector3 direction, Vector3 aim, Vector3 offset, float speed, bool shield, int contacts = int.MaxValue, double load = 0)
    {
        using var hulls = new HullStore(4);
        var field = new HullField(hulls, [ram, victim]);
        var met = 0;
        field.ContactObserved = (_, _, _) => met++;

        // The ram's tip is the far end of its spine, +Z in its own frame.
        var turn = Quaternion.CreateFromRotationMatrix(Matrix4x4.CreateWorld(Vector3.Zero, -direction, MathF.Abs(direction.Y) > 0.9f ? Vector3.UnitX : Vector3.UnitY));
        var tip = 0f;
        for (var i = 0; i < ram.BlockCount; i++) tip = Math.Max(tip, ram.BlockOffsets[i].Z + ram.BlockHalfExtents[i].Z);
        var struck = hulls.Create(1, 1, victim, Double3.Zero).Index;
        var gap = victim.Collision.Radius + 1;
        var start = aim + offset - direction * (gap + tip);
        var rammer = hulls.Create(2, 0, ram, new Double3(start.X, start.Y, start.Z)).Index;
        hulls.State(rammer).Orientation = PartHull.Settle(turn);
        hulls.State(rammer).Velocity = direction * speed;
        int[] both = [struck, rammer];
        foreach (var i in both)
        {
            if (!shield) Strip(hulls, i);
        }

        if (load > 0)
        {
            var bins = new OreBin[ram.Bins.Length];
            for (var i = 0; i < bins.Length; i++) bins[i] = new OreBin { Resource = 0, Kg = Math.Min(load, ram.Bins[i].Capacity), Grade = 0.5f };
            Assert.True(hulls.BlockStates.TrySetOre(hulls.Info(rammer).BlockState, bins, Content.Galaxy.Resources.Length));
        }

        // The whole of the crash: from the first touch until they have not touched for three seconds.
        var ticks = 0;
        var (seen, first, last) = (0, -1, (int)(gap / speed * 60) + 60);
        var taken = new double[2];
        var destroyed = new int[2];
        var torn = new int[2];
        var gone = new bool[2];
        var peak = new float[2];
        var spun = new float[2];
        var health = new double[2];
        for (; ticks < last + Parted && ticks < Longest && met < contacts; ticks++)
        {
            var t = ticks;
            for (var at = 0; at < 2; at++) health[at] = hulls.BlockStates.HitTotal(hulls.Info(both[at]).BlockState);
            int[] before = [BlockSet.Count(hulls.Blocks(struck)), BlockSet.Count(hulls.Blocks(rammer))];
            field.BeginRound();
            for (var at = 0; at < 2; at++)
                if (!gone[at]) field.Step(both[at], default, tick: t);
            for (var at = 0; at < 2; at++)
            {
                taken[at] += health[at] - (health[at] = hulls.BlockStates.HitTotal(hulls.Info(both[at]).BlockState));
                destroyed[at] += before[at] - BlockSet.Count(hulls.Blocks(both[at]));
                torn[at] += BlockSet.Count(field.Body(both[at]).Torn);
                gone[at] |= !BlockSet.Has(hulls.Blocks(both[at]), 0);
                if (!gone[at]) field.ShedBranches(both[at]);
                peak[at] = Math.Max(peak[at], hulls.State(both[at]).AngularVelocity.Length());
                if (met != seen) spun[at] = Math.Max(spun[at], hulls.State(both[at]).AngularVelocity.Length());
            }

            if (met == seen) continue;
            (seen, last) = (met, t);
            if (first < 0) first = t;
        }

        Hurt Of(int at)
        {
            var alive = hulls.Blocks(both[at]);
            var design = at == 0 ? victim : ram;
            var jets = 0;
            foreach (var nozzle in design.PartNozzles) if (BlockSet.Has(alive, nozzle.Part)) jets++;
            var points = hulls.BlockStates.HitPoints(hulls.Info(both[at]).BlockState);
            var weakest = 1f;
            foreach (var part in BlockSet.Each(alive)) weakest = Math.Min(weakest, points[part] / design.IntactHitPoints[part]);
            return new Hurt(!gone[at], points[0], weakest, health[at], taken[at], destroyed[at], torn[at], BlockSet.Count(alive), jets,
                hulls.State(both[at]).AngularVelocity.Length(), spun[at], peak[at], 0, false, BlockSet.Count(hulls.BlockStates.Cracked(hulls.Info(both[at]).BlockState)),
                Strongest(hulls.Flight(both[at])) / Strongest(design.Flight), Held(both[at], design) / Full(design), Dry(both[at], design));
        }

        static float Strongest(in FlightParams flight)
        {
            var most = 0f;
            for (var facing = 0; facing < Facings.Count; facing++) most = Math.Max(most, flight.Push((BlockFacing)facing));
            return most * flight.Mass;
        }

        static float Full(HullDesign design)
        {
            var kilograms = 0f;
            foreach (var tank in design.Tanks) kilograms += tank.Capacity;
            return Math.Max(kilograms, 1);
        }

        float Held(int slot, HullDesign design)
        {
            var kilograms = 0d;
            foreach (var level in hulls.BlockStates.Tanks(hulls.Info(slot).BlockState)) kilograms += level;
            return (float)kilograms;
        }

        // The last of the leaking tanks to empty, and never while one is whole.
        float Dry(int slot, HullDesign design)
        {
            var state = hulls.Info(slot).BlockState;
            var levels = hulls.BlockStates.Tanks(state);
            var last = float.PositiveInfinity;
            for (var i = 0; i < levels.Length; i++)
            {
                if (levels[i] == 0) continue;
                if (!BlockSet.Has(hulls.BlockStates.Cracked(state), design.Tanks[i].Block)) return float.PositiveInfinity;
                var seconds = (float)(levels[i] / design.Tanks[i].Capacity) * design.CollisionRules.CrackedTankSeconds;
                last = float.IsFinite(last) ? Math.Max(last, seconds) : seconds;
            }

            return last;
        }

        // How long the pilot takes to stop the turn with what is left of the ship, hands off and the computer on.
        float Recovers(int slot, bool lost)
        {
            if (lost) return float.PositiveInfinity;
            for (var tick = 0; tick < 60 * 60; tick++)
            {
                if (hulls.State(slot).AngularVelocity.Length() < 0.05f) return tick / 60f;
                field.BeginRound();
                field.Step(slot, new FlightInput { Dampeners = true }, tick: ticks + tick);
            }

            return float.PositiveInfinity;
        }

        // Five seconds on, with whatever power and fuel is left on it: does a push still light a jet?
        bool Flies(int slot, bool lost)
        {
            if (lost) return false;
            var lit = false;
            for (var tick = 0; tick < 300; tick++)
            {
                field.BeginRound();
                field.Step(slot, new FlightInput { Forward = 127, Strafe = 127, Dampeners = true }, tick: ticks + tick);
                if (tick >= 290) lit |= hulls.State(slot).Thrust is { X: not 0 } or { Y: not 0 } or { Z: not 0 };
            }

            return lit;
        }

        // What they are left with first, then each on its own, far from the other.
        var (one, other) = (Of(0), Of(1));
        hulls.State(rammer).Position += new Double3(0, 1e6, 0);
        one = one with { Recovers = Recovers(struck, gone[0]) };
        return new Outcome(one with { Flies = Flies(struck, gone[0]) }, other with { Flies = Flies(rammer, gone[1]) }, met, last - first);
    }

    /// <summary>Takes the hull's shield down, as a hit that emptied it long ago leaves it.</summary>
    private static void Strip(HullStore hulls, int hull)
    {
        hulls.State(hull).Shield = 0;
        hulls.State(hull).ShieldOffline = true;
    }
}
