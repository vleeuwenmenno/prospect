using System.Numerics;
using System.Security.Cryptography;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// What block ships do when they run into things, to the bit. Each scenario is a seeded sweep of generated block
/// hulls flown into rocks, each other, loose containers and ore chunks through the shared simulation; every figure
/// that comes out is hashed and compared with the hash recorded from the code before the collision code learnt
/// oriented boxes (commit d9c7313, Release and Debug alike). The server and a predicting client must get the same
/// bits from this code, so a difference here is a desync.
/// <para>
/// The records hang on the shipped collision rules and the galaxy's rocks as well as on the code. After a content
/// retune, record again from a build whose collision code is unchanged: set <c>PROSPECT_COLLISION_RECORD</c> to a
/// file and run this class; it writes the hashes there and compares nothing.
/// </para>
/// </summary>
public sealed class CollisionRecordTests
{
    private static readonly GameContent Content = GameContent.Load();
    private static readonly Lazy<RockField> Rocks = new(() => new RockField(Content.Galaxy.WithSeed(11)));

    /// <summary>
    /// A hull grown block by block from its core: boxes of one to three cells a side set against a face of a block
    /// already there, between cells where asked, a share of them wedges of every slant.
    /// </summary>
    internal static HullDesign Grow(ref CollisionDraws draws, int blocks, float blockSize, int wedgePercent, float hull, bool quarters)
    {
        var boxes = new List<DesignBox>();
        Span<int> low = stackalloc int[3];
        Span<int> size = stackalloc int[3];
        for (var attempt = 0; boxes.Count < blocks && attempt < blocks * 40; attempt++)
        {
            for (var axis = 0; axis < 3; axis++) size[axis] = 1 + draws.Below(3);
            if (boxes.Count == 0)
            {
                low.Clear();
            }
            else
            {
                var parent = boxes[draws.Below(boxes.Count)];
                var along = draws.Below(3);
                var positive = draws.Below(2) == 1;
                for (var axis = 0; axis < 3; axis++)
                {
                    if (axis == along)
                    {
                        low[axis] = positive ? parent.High4(axis) : parent.Low4(axis) - 4 * size[axis];
                        continue;
                    }

                    // Somewhere along the face that still shares a strip of it.
                    var reach = parent.High4(axis) - parent.Low4(axis) + 4 * size[axis] - 4;
                    var step = draws.Below(reach / (quarters ? 1 : 4) + 1) * (quarters ? 1 : 4);
                    low[axis] = parent.Low4(axis) - 4 * size[axis] + 4 + step;
                }
            }

            var overlaps = false;
            foreach (var other in boxes)
            {
                var apart = false;
                for (var axis = 0; axis < 3; axis++)
                    apart |= low[axis] >= other.High4(axis) || low[axis] + 4 * size[axis] <= other.Low4(axis);
                overlaps |= !apart;
            }

            if (overlaps) continue;
            var shape = draws.Below(100) < wedgePercent ? (BlockShape)(1 + draws.Below(12)) : BlockShape.Box;
            var type = new BlockType { Id = "test", Name = "Hull", Core = boxes.Count == 0, Mass = 10, Hull = hull };
            boxes.Add(new DesignBox(GridPoint.Quarters(low[0], low[1], low[2]), new GridSize(size[0], size[1], size[2]), type, shape));
        }

        return HullDesign.Of(new BoxDesign("Record", blockSize, boxes.ToArray(), Content.Blocks.Limits, "test"), Content.Rules);
    }

    private sealed class Record : IDisposable
    {
        private readonly MemoryStream _stream = new();
        private readonly BinaryWriter _writer;

        public Record() => _writer = new BinaryWriter(_stream);

        /// <summary>How many steps changed a hull's velocity by more than rounding: nothing here thrusts, so each is a contact.</summary>
        public int Contacts;

        public void Count(Vector3 before, Vector3 after)
        {
            if ((after - before).LengthSquared() > 1e-4f) Contacts++;
        }

        public void Add(int value) => _writer.Write(value);
        public void Add(long value) => _writer.Write(value);
        public void Add(uint value) => _writer.Write(value);
        public void Add(ulong value) => _writer.Write(value);
        public void Add(float value) => _writer.Write(BitConverter.SingleToInt32Bits(value));
        public void Add(double value) => _writer.Write(BitConverter.DoubleToInt64Bits(value));
        public void Add(bool value) => _writer.Write(value);
        public void Add(Vector3 v) { Add(v.X); Add(v.Y); Add(v.Z); }
        public void Add(Quaternion q) { Add(q.X); Add(q.Y); Add(q.Z); Add(q.W); }
        public void Add(Double3 p) { Add(p.X); Add(p.Y); Add(p.Z); }

        public void Add(in HullState s)
        {
            Add(s.Position); Add(s.Velocity); Add(s.Orientation); Add(s.AngularVelocity);
            Add(s.Hull); Add(s.Shield); Add(s.ShieldCooldown); Add(s.ShieldOffline); Add(s.Energy);
            Add(s.ShieldHit.Serial); Add(s.ShieldHit.Strength); Add(s.ShieldHit.X); Add(s.ShieldHit.Y); Add(s.ShieldHit.Z);
        }

        /// <summary>Every hull: its motion, its blocks and their hit points, and the contacts last written for it.</summary>
        public void Add(HullStore hulls, HullField field)
        {
            for (var i = 0; i < hulls.Slots; i++)
            {
                Add(hulls.IsAliveAt(i));
                if (!hulls.IsAliveAt(i)) continue;
                Add(hulls.State(i));
                Add(hulls.Revision(i));
                Add(hulls.Flight(i).Mass); Add(hulls.Flight(i).Radius); Add(hulls.Flight(i).CenterOfMass); Add(hulls.Flight(i).Inertia);
                foreach (var points in hulls.BlockHp(i)) Add(points);
                foreach (var word in hulls.Blocks(i)) Add(word);
                foreach (var count in hulls.BlockStates.CollisionCounts(hulls.Info(i).BlockState)) Add(count);
            }

            // Stale entries are part of the record too: they are the same wherever the code is.
            var scratch = field.Body(0).Scratch!;
            Add(scratch.ContactCount);
            for (var i = 0; i < 24; i++)
            {
                Add(scratch.OwnContacts[i].Block); Add(scratch.OwnContacts[i].Point); Add(scratch.OwnContacts[i].Normal);
                Add(scratch.OtherContacts[i].Block); Add(scratch.OtherContacts[i].Point); Add(scratch.OtherContacts[i].Normal);
            }
        }

        public string Hash()
        {
            _writer.Flush();
            return Convert.ToHexString(SHA256.HashData(_stream.GetBuffer().AsSpan(0, (int)_stream.Length)));
        }

        public void Dispose() => _writer.Dispose();
    }

    private static HullState Place(ref CollisionDraws draws, HullDesign design, Double3 position, Vector3 velocity, bool shield)
    {
        var state = HullState.Spawn(position, design.Flight);
        state.Orientation = draws.Turn();
        state.Velocity = velocity;
        state.AngularVelocity = draws.Vector(0.8f);
        if (!shield)
        {
            state.Shield = 0;
            state.ShieldOffline = true;
        }

        return state;
    }

    /// <summary>Takes blocks from a hull and wears others down, as earlier hits would have, never its core.</summary>
    private static void Wear(ref CollisionDraws draws, HullStore hulls, HullField field, int index, HullDesign design)
    {
        var handle = hulls.Info(index).BlockState;
        for (var b = 1; b < design.BlockCount; b++)
        {
            var draw = draws.Below(10);
            if (draw < 3) hulls.BlockStates.Lose(handle, b);
            else if (draw < 6) hulls.BlockStates.Hit(handle, b, design.BlockHitPoints(b) * draws.Between(0.2f, 0.95f));
        }

        field.Refit(index);
    }

    private static HullDesign Design(ref CollisionDraws draws, string scenario)
    {
        var wedges = scenario.Contains("wedge") ? 100 : draws.Below(3) == 0 ? 35 : 0;
        float[] sizes = [0.5f, 1f, 1f, 2f];
        // A worn hull's blocks are weak, so the sweep also loses blocks to the impacts themselves.
        var hull = scenario.Contains("worn") ? draws.Between(0.5f, 6f) : draws.Between(20f, 200f);
        return Grow(ref draws, 2 + draws.Below(40), sizes[draws.Below(sizes.Length)], wedges, hull, draws.Below(2) == 0);
    }

    private static void Rock(ref CollisionDraws draws, Record record, string scenario)
    {
        var design = Design(ref draws, scenario);
        var rocks = Rocks.Value;
        var sector = rocks.Sector(default);
        Asteroid rock = default;
        for (var tries = 0; tries < 1000; tries++)
        {
            rock = sector.Asteroids[draws.Below(sector.AsteroidCount)];
            if (rock.Radius is >= 12 and <= 600) break;
        }

        var outward = draws.Direction();
        var surface = rock.Radius * AsteroidShape.RadiusAlong(rock.Shape, HullRotation.Unrotate(outward, rock.Rotation));
        var authoritative = draws.Below(4) != 0;
        using var hulls = new HullStore(1);
        var field = new HullField(hulls, [design], authoritative);
        hulls.Create(1, 0, design, default);
        var speed = draws.Below(3) == 0 ? draws.Between(60, 240) : draws.Between(1, 40);
        hulls.State(0) = Place(ref draws, design, rocks.Galaxy.CenterOf(default) + rock.LocalPosition + outward * (surface + draws.Between(-0.2f, 1f) * design.Flight.Radius),
            outward * -speed + draws.Vector(4), draws.Below(2) == 0);
        if (scenario.Contains("worn")) Wear(ref draws, hulls, field, 0, design);
        var impulses = new RockImpulses();
        for (var tick = 0; tick < 8; tick++)
        {
            impulses.Count = 0;
            var before = hulls.State(0).Velocity;
            field.BeginRound();
            var destroyed = field.Step(0, default, rocks, tick, authoritative ? impulses : null);
            record.Count(before, hulls.State(0).Velocity);
            record.Add(destroyed);
            record.Add(hulls, field);
            record.Add(impulses.Count); record.Add(impulses.Refused);
            for (var i = 0; i < impulses.Count; i++)
            {
                record.Add(impulses.Items[i].Rock.Index); record.Add(impulses.Items[i].Offset); record.Add(impulses.Items[i].Velocity); record.Add(impulses.Items[i].StartTick);
            }

            if (destroyed) break;
        }
    }

    private static void Pair(ref CollisionDraws draws, Record record, string scenario)
    {
        var count = 2 + draws.Below(2);
        var designs = new HullDesign[count];
        for (var i = 0; i < count; i++) designs[i] = Design(ref draws, scenario);
        using var hulls = new HullStore(count);
        var field = new HullField(hulls, designs, draws.Below(4) != 0);
        var origin = Content.Galaxy.CenterOf(new(0, 100, 0));
        for (var i = 0; i < count; i++)
        {
            hulls.Create((uint)(i + 1), (byte)i, designs[i], default);
            var away = draws.Direction();
            var reach = i == 0 ? 0 : (designs[0].Flight.Radius + designs[i].Flight.Radius) * draws.Between(0.25f, 0.95f);
            var speed = draws.Below(3) == 0 ? draws.Between(60, 300) : draws.Between(0, 30);
            hulls.State(i) = Place(ref draws, designs[i], origin + away * reach, i == 0 ? draws.Vector(3) : away * -speed + draws.Vector(3), draws.Below(2) == 0);
            if (scenario.Contains("worn")) Wear(ref draws, hulls, field, i, designs[i]);
        }

        var over = false;
        for (var tick = 0; tick < 8 && !over; tick++)
        {
            field.BeginRound();
            for (var i = 0; i < count && !over; i++)
            {
                var before = hulls.State(i).Velocity;
                over = field.Step(i, default, null, tick);
                record.Count(before, hulls.State(i).Velocity);
                record.Add(over);
                record.Add(field.Lost.Length);
                foreach (var lost in field.Lost) record.Add(lost);
                over |= field.Lost.Length > 0;
                record.Add(hulls, field);
            }
        }
    }

    private static void Loose(ref CollisionDraws draws, Record record, string scenario)
    {
        var design = Design(ref draws, scenario);
        using var hulls = new HullStore(1);
        var field = new HullField(hulls, [design]);
        var origin = Content.Galaxy.CenterOf(new(0, 100, 0));
        hulls.Create(1, 0, design, default);
        hulls.State(0) = Place(ref draws, design, origin, draws.Vector(5), draws.Below(2) == 0);
        if (scenario.Contains("worn")) Wear(ref draws, hulls, field, 0, design);
        var rocks = new RockField(Content.Galaxy);
        var cargo = new FreeContainers();
        var chunks = new OreChunks();
        var bodies = 4 + draws.Below(8);
        for (var i = 0; i < bodies; i++)
        {
            var away = draws.Direction();
            var position = origin + away * (design.Flight.Radius * draws.Between(0.1f, 1.1f));
            var velocity = away * -draws.Between(0, 45) + draws.Vector(2);
            if (scenario.Contains("ore"))
            {
                Assert.True(chunks.Add(Content, new OreChunk
                {
                    Mass = draws.Between(60, 530),
                    Grade = 0.8f,
                    Position = position,
                    Velocity = velocity,
                    AngularVelocity = draws.Vector(1),
                    Orientation = draws.Turn(),
                }, out _));
            }
            else
            {
                var size = draws.Below(Content.Cargo.Sizes.Length);
                var resource = draws.Below(2) == 0 ? -1 : draws.Below(Content.Galaxy.Resources.Length);
                var unit = (double)Content.Cargo.UnitSize;
                var room = resource < 0 ? 0 : Content.Cargo.Sizes[size].Units * unit * unit * unit * Content.Cargo.Density(Content.Galaxy.Resources[resource].Id);
                Assert.True(cargo.Add(Content, new FreeContainer
                {
                    Size = size,
                    Resource = resource,
                    Amount = room * draws.Share(),
                    Hull = Content.Cargo.Sizes[size].Hull * draws.Between(0.1f, 1f),
                    Position = position,
                    Velocity = velocity,
                    AngularVelocity = draws.Vector(1),
                    Orientation = draws.Turn(),
                }, out _));
            }
        }

        Span<Vector3> before = stackalloc Vector3[bodies];
        var containers = new ContainerSimulation(Content.Galaxy);
        var ore = new OreChunkSimulation(Content.Galaxy);
        for (var tick = 0; tick < 6; tick++)
        {
            // A loose body only drifts, so a change of its velocity is a contact.
            for (var i = 0; i < bodies; i++)
                before[i] = i < cargo.Items.Length ? cargo.Items[i].Velocity : i < chunks.Items.Length ? chunks.Items[i].Velocity : default;
            if (scenario.Contains("ore")) ore.Step(chunks, Content, field, rocks, tick);
            else containers.Step(cargo, Content, field, rocks, tick);
            for (var i = 0; i < bodies; i++)
                record.Count(before[i], i < cargo.Items.Length ? cargo.Items[i].Velocity : i < chunks.Items.Length ? chunks.Items[i].Velocity : before[i]);
            record.Add(hulls, field);
            record.Add(cargo.Items.Length);
            foreach (ref readonly var c in cargo.Items)
            {
                record.Add(c.Id); record.Add(c.Position); record.Add(c.Velocity); record.Add(c.AngularVelocity); record.Add(c.Orientation); record.Add(c.Hull);
            }

            record.Add(chunks.Items.Length);
            foreach (ref readonly var c in chunks.Items)
            {
                record.Add(c.Id); record.Add(c.Position); record.Add(c.Velocity); record.Add(c.AngularVelocity); record.Add(c.Orientation);
            }
        }
    }

    private static (string Hash, int Contacts) Run(string scenario)
    {
        using var record = new Record();
        for (var seed = 0; seed < 48; seed++)
        {
            ulong salt = 0;
            foreach (var letter in scenario) salt = salt * 131 + letter;
            var draws = new CollisionDraws(salt * 1000003UL + (ulong)seed);
            if (scenario.StartsWith("rock", StringComparison.Ordinal)) Rock(ref draws, record, scenario);
            else if (scenario.StartsWith("pair", StringComparison.Ordinal)) Pair(ref draws, record, scenario);
            else Loose(ref draws, record, scenario);
        }

        return (record.Hash(), record.Contacts);
    }

    /// <summary>
    /// A block ship's collisions come out as they did before the collision code learnt oriented boxes: ramming a
    /// rock, hulls running into each other, wedge hulls, loose containers and ore chunks against a hull, and all of
    /// those with a worn hull that has lost blocks and loses more.
    /// </summary>
    [Theory]
    [InlineData("rock", "787A080241E2E87E990CEDFD956D4003F022A901A8B53D4B8046DF39A31919FD", 67)]
    [InlineData("rock wedge", "563DDB7EFB521DA5316FDCFB1A9B6CC94E5A31BB46363E71E4F8E543A7E6D44D", 60)]
    [InlineData("rock worn", "5130D4F559F934C88EC1F087504CCC734C7FD3E41849856E17D6DF0B3694F475", 70)]
    [InlineData("pair", "A1F89672A60ECB3DDBD1E84498173D378C5AE3E0CE79D55AE1180F1E786FFED6", 128)]
    [InlineData("pair wedge", "89FE7F4D9E6DCF2BFC0F3D4DA08B777CEC6302776D35C863AA91ADC677FDD8B3", 121)]
    [InlineData("pair worn", "9096FD7ED895E7476A46C37FAA22BC38FC386E47092303570135F32A749AE883", 113)]
    [InlineData("cargo", "F81C720EB7758C7AAB47B348B7FEEE5B3A86657E99E2B24971BF32F74F9605F8", 292)]
    [InlineData("cargo wedge", "9C5E8AFCDB12CB1D80E38C5B74BAA1F5BF609000BC88334936691E6A3FD7DC5C", 278)]
    [InlineData("cargo worn", "380B8F389B30A6430258E64C2983848B3894ADFCD823FEDF1011FF0E7A1C2CF5", 236)]
    [InlineData("ore", "8402AD5D19554D3ED47050E56714FA9DA28DA114391BCDC3A8143EE8FF4B6082", 287)]
    [InlineData("ore wedge worn", "5B04ADD50046CB9F191496E5B46283F12C8830D2F1D595B7131C5DE3FED55A74", 169)]
    public void ABlockShipCollidesToTheBitAsItDidBeforeOrientedBoxes(string scenario, string expected, int contacts)
    {
        var (hash, seen) = Run(scenario);
        if (Environment.GetEnvironmentVariable("PROSPECT_COLLISION_RECORD") is { Length: > 0 } file)
        {
            lock (Content) File.AppendAllText(file, $"    [InlineData(\"{scenario}\", \"{hash}\", {seen})]\n");
            return;
        }

        Assert.Equal(contacts, seen);
        Assert.True(seen >= 20, $"Only {seen} contacts: the record proves little.");
        Assert.Equal(expected, hash);
    }
}

/// <summary>Whole-number random draws, so a scenario is the same on every machine and in every build.</summary>
internal struct CollisionDraws(ulong seed)
{
    private ulong _state = seed;

    public ulong Next()
    {
        var z = _state += 0x9E3779B97F4A7C15UL;
        z = (z ^ z >> 30) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ z >> 27) * 0x94D049BB133111EBUL;
        return z ^ z >> 31;
    }

    public int Below(int count) => (int)(Next() % (ulong)count);

    /// <summary>A share in [0, 1): 24 bits, exact in single precision.</summary>
    public float Share() => (Next() >> 40) * (1f / (1 << 24));

    public float Between(float low, float high) => low + (high - low) * Share();

    public Vector3 Vector(float reach) => new(Between(-reach, reach), Between(-reach, reach), Between(-reach, reach));

    public Vector3 Direction()
    {
        while (true)
        {
            var v = Vector(1);
            var squared = v.X * v.X + v.Y * v.Y + v.Z * v.Z;
            if (squared is < 0.01f or > 1f) continue;
            var scale = 1f / MathF.Sqrt(squared);
            return new(v.X * scale, v.Y * scale, v.Z * scale);
        }
    }

    public Quaternion Turn()
    {
        while (true)
        {
            var q = new Quaternion(Between(-1, 1), Between(-1, 1), Between(-1, 1), Between(-1, 1));
            var squared = q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W;
            if (squared is < 0.01f or > 1f) continue;
            var scale = 1f / MathF.Sqrt(squared);
            return new(q.X * scale, q.Y * scale, q.Z * scale, q.W * scale);
        }
    }
}
