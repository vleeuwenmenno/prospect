using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using Prospect.Engine.Net;
using Prospect.Game.Protocol;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// The rules of a ship built of parts as a design a hull can be made of: its bytes, its figures, its step through a
/// field and what a snapshot's header carries for it. The session is in <see cref="PartShipSessionTests"/>.
/// </summary>
public sealed class PartShipTests(ITestOutputHelper output)
{
    private static readonly GameContent Shipped = PartShipRig.Shipped;
    private static readonly GameContent Fitted = Shipped.WithPartShip();

    private static HullDesign Ship => Fitted.Designs[^1];

    private static ulong[] Full(HullDesign design)
    {
        var alive = new ulong[BlockSet.WordCount(design.BlockCount)];
        BlockSet.Fill(alive, design.BlockCount);
        return alive;
    }

    private static int PartOf(HullDesign design, string role)
    {
        var parts = design.Parts!;
        for (var i = 0; i < parts.Resolved.Length; i++)
            if (parts.Resolved[i].Definition.Role == role) return i;
        throw new InvalidOperationException($"no {role}");
    }

    [Fact]
    public void TheExamplePartShipIsOneMoreDesignAndItFlies()
    {
        // The shipped catalogue is without it (its only ships of parts are the two drones); with it every earlier
        // design keeps its number and is the same object.
        for (var i = 0; i < Shipped.Designs.Length; i++)
            Assert.Equal(i == Shipped.DroneDesign || i == Shipped.WorkDroneDesign, Shipped.Designs[i].Parts is not null);
        Assert.Equal(Shipped.Designs.Length + 1, Fitted.Designs.Length);
        for (var i = 0; i < Shipped.Designs.Length; i++)
            Assert.Same(Shipped.Designs[i], Fitted.Designs[i]);

        var ship = Ship;
        var tree = ship.Parts!;
        Assert.Same(Fitted.Parts, Shipped.Parts);
        Assert.Equal(tree.Parts.Length, ship.BlockCount);
        Assert.True(ship.HasPartSolids);
        Assert.Equal(tree.BoxCount, ship.Colliders.Length);

        var flight = ship.Flight;
        foreach (var way in new[] { BlockFacing.Right, BlockFacing.Left, BlockFacing.Up, BlockFacing.Down, BlockFacing.Back, BlockFacing.Front })
            Assert.True(flight.Push(way) > 0.2f, $"{way}: {flight.Push(way)} m/s²");
        Assert.True(flight.TurnRate.X > 0.1f && flight.TurnRate.Y > 0.1f && flight.TurnRate.Z > 0.1f, $"turn {flight.TurnRate}");
        Assert.True(flight.PowerGenerated > flight.IdlePower && flight.EnergyStorage > 0f);
        Assert.True(flight.FuelCapacity.Bipropellant > 0f);
        // The drive on the cockpit's back: the catalogue's S hyperspace drive, by the rule a ship of blocks has.
        Assert.Equal(FtlKind.Hyperspace, flight.Ftl);
        Assert.Equal(8f * Fitted.Rules.FtlChargeMultiplier, flight.FtlPower);
        Assert.Equal(10f * Fitted.Rules.SectorSize, flight.FtlMaxDistance);
        Assert.Equal(Fitted.Rules.FtlEnergyPerTonne * flight.Mass, flight.FtlEnergy);
        // Its reactor carries the drive beside everything that idles and a shield coming back, so the battery stays
        // full through the charge: the drive takes its fill in about as long as the course takes to work out.
        Assert.True(flight.PowerGenerated - flight.IdlePower - flight.ShieldRestartPower >= flight.FtlPower,
            $"{flight.PowerGenerated} MW made, {flight.IdlePower} idle, {flight.ShieldRestartPower} shield, {flight.FtlPower} drive");
        Assert.InRange(flight.FtlEnergy / flight.FtlPower, flight.FtlCalculateSeconds, flight.FtlCalculateSeconds + 2f);
        Assert.Equal(1500f, flight.ShieldCapacity);
        Assert.True(ship.Tanks.Length > 0);
        Assert.Equal(flight.HullPoints, ship.IntactHitPoints.ToArray().Sum(), 1f);
        Assert.Equal(ship.Collision.Radius, flight.Radius);

        // A part's hit points are its dry mass times the catalogue's figure, times the world's hull strength.
        var cockpit = tree.Resolved[0];
        Assert.Equal((float)(cockpit.Figure("mass") * Fitted.Parts.HullPerTonne), ship.IntactHitPoints[0], 3);

        output.WriteLine($"PARTSHIP {ship.Name}: {tree.Parts.Length} parts, {tree.BoxCount} boxes, {DesignBytes.Encode(ship).Length} bytes");
        output.WriteLine($"PARTSHIP mass {flight.Mass:0.0} t full, fuel {flight.FuelCapacity.Bipropellant:0} kg, radius {flight.Radius:0.0} m, size {ship.Stats.Size}");
        output.WriteLine($"PARTSHIP push forward {flight.Push(BlockFacing.Front):0.00}, back {flight.Push(BlockFacing.Back):0.00}, right {flight.Push(BlockFacing.Right):0.00}, left {flight.Push(BlockFacing.Left):0.00}, up {flight.Push(BlockFacing.Up):0.00}, down {flight.Push(BlockFacing.Down):0.00} m/s²");
        output.WriteLine($"PARTSHIP speed {flight.MaxSpeed:0} m/s (boost {flight.BoostMaxSpeed:0}), turn {flight.TurnRate * (180f / MathF.PI)} deg/s, turn acceleration {flight.TurnAcceleration}");
        output.WriteLine($"PARTSHIP power {flight.PowerGenerated:0.0} MW made, {flight.IdlePower:0.0} idle, {flight.ThrustPower:0.0} all jets, battery {flight.EnergyStorage:0} MJ, hull {flight.HullPoints:0}");
        output.WriteLine($"PARTSHIP drive {flight.Ftl}: {flight.FtlPower:0.0} MW charging, {flight.FtlEnergy:0.0} MJ a jump, {flight.FtlMaxDistance / 1000:0} km; sensor {PartHull.SensorReach(ship, default) / 1000:0.0} km");
    }

    [Fact]
    public void APartDesignTravelsAsItsTreeAndOnlyWhereOneIsTaken()
    {
        var ship = Ship;
        var bytes = DesignBytes.Encode(ship);
        var hash = SHA256.HashData(bytes);
        Assert.Equal(DesignBytes.PartsVersion, BinaryPrimitives.ReadInt32LittleEndian(bytes));

        // The same bytes give the same design: tree, figures and hit points.
        var back = DesignBytes.Decode(bytes, hash, Shipped, parts: true);
        Assert.Equal(bytes, DesignBytes.Encode(back));
        Assert.Equal(PartBytes.Encode(ship.Parts!, out _), PartBytes.Encode(back.Parts!, out _));
        Assert.Equal(ship.Name, back.Name);
        Assert.Equal(ship.Class, back.Class);
        Assert.Equal(ship.Flight.Mass, back.Flight.Mass);
        Assert.Equal(ship.Flight.Thrust, back.Flight.Thrust);
        Assert.Equal(ship.IntactHitPoints.ToArray(), back.IntactHitPoints.ToArray());

        // A player's upload and a saved world's catalogue do not take one.
        Assert.Throws<InvalidDataException>(() => DesignBytes.Decode(bytes, hash, Shipped));

        // A block design is what it was, and reads the same whether or not parts are taken.
        var pod = DesignBytes.Encode(Shipped.Pod);
        Assert.Equal(DesignBytes.Version, BinaryPrimitives.ReadInt32LittleEndian(pod));
        Assert.Equal(pod, DesignBytes.Encode(DesignBytes.Decode(pod, SHA256.HashData(pod), Shipped, parts: true)));
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("short")]
    [InlineData("long")]
    [InlineData("length")]
    [InlineData("class")]
    [InlineData("colour")]
    [InlineData("type")]
    [InlineData("order")]
    [InlineData("boxes")]
    [InlineData("name")]
    public void PartDesignBytesThatAreNotTheCanonicalOnesAreRefused(string fault)
    {
        var bytes = DesignBytes.Encode(Ship);
        var name = 4;
        var afterName = name + 1 + bytes[name];
        var records = afterName + 1 + 12 + 4;
        byte[]? hash = null;
        switch (fault)
        {
            case "hash":
                hash = SHA256.HashData(bytes);
                hash[0] ^= 1;
                break;
            case "short":
                bytes = bytes[..^1];
                break;
            case "long":
                bytes = [.. bytes, 0];
                break;
            case "length":
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(records - 4), bytes.Length - records - 24);
                break;
            case "class":
                bytes[afterName] = 9;
                break;
            case "colour":
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(afterName + 1), float.NaN);
                break;
            case "type":
                // The first record's place in the catalogue, after the tree's own eight bytes of header.
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(records + 8), ushort.MaxValue);
                break;
            case "order":
                // The last two records, both children of earlier parts, the other way round.
                var a = bytes.AsSpan(bytes.Length - 48, 24).ToArray();
                bytes.AsSpan(bytes.Length - 24, 24).CopyTo(bytes.AsSpan(bytes.Length - 48));
                a.CopyTo(bytes.AsSpan(bytes.Length - 24));
                break;
            case "boxes":
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(records + 4), BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(records + 4)) + 1);
                break;
            case "name":
                bytes[name + 1] = 0xFF;
                break;
        }

        hash ??= SHA256.HashData(bytes);
        Assert.Throws<InvalidDataException>(() => DesignBytes.Decode(bytes, hash, Shipped, parts: true));
    }

    [Fact]
    public void FiguresFollowThePartsAHullStillHasAndTheFuelInItsTanks()
    {
        var ship = Ship;
        var alive = Full(ship);
        ship.PartFigures(alive, default, out var full, out var sheet);
        Assert.Equal(ship.Flight.Mass, full.Mass);
        Assert.Equal(ship.BlockCount, sheet.Blocks);

        // Empty tanks: lighter by the fuel, quicker by it, and no less rated.
        var empty = new double[ship.Tanks.Length];
        ship.PartFigures(alive, empty, out var dry, out _);
        Assert.Equal(full.FuelCapacity.Bipropellant / 1000f, full.Mass - dry.Mass, 2);
        Assert.True(dry.Push(BlockFacing.Front) > full.Push(BlockFacing.Front));
        Assert.Equal(full.FuelCapacity, dry.FuelCapacity);

        // Each part that goes takes what it gave.
        var engine = PartOf(ship, "engine");
        BlockSet.Remove(alive, engine);
        ship.PartFigures(alive, default, out var noEngine, out _);
        Assert.True(noEngine.Push(BlockFacing.Front) < full.Push(BlockFacing.Front) * 0.5f);
        Assert.Equal(full.HullPoints - ship.IntactHitPoints[engine], noEngine.HullPoints, 2);
        Assert.True(noEngine.Mass < full.Mass);

        BlockSet.Remove(alive, PartOf(ship, "tank"));
        ship.PartFigures(alive, default, out var noTank, out _);
        Assert.Equal(0f, noTank.FuelCapacity.Bipropellant);

        foreach (var role in (string[])["reactor", "gyro", "battery"])
            for (var i = 0; i < ship.BlockCount; i++)
                if (ship.Parts!.Resolved[i].Definition.Role == role) BlockSet.Remove(alive, i);
        ship.PartFigures(alive, default, out var dead, out _);
        Assert.Equal(0f, dead.PowerGenerated);
        Assert.Equal(0f, dead.EnergyStorage);
        Assert.Equal(0f, dead.IdlePower);

        // Nothing left: figures that are numbers, and nothing in them.
        Array.Clear(alive);
        ship.PartFigures(alive, default, out var none, out var nothing);
        Assert.Equal(0f, none.HullPoints);
        Assert.Equal(0, nothing.Blocks);
        Assert.True(float.IsFinite(none.Mass) && none.Mass > 0f && float.IsFinite(none.MaxSpeed) && float.IsFinite(none.TurnRate.X));
    }

    [Fact]
    public void TheMassReadWithoutMemoryIsTheMassFlightKeeps()
    {
        var ship = Ship;
        var sums = new PartMassSums(ship.Parts!);
        var other = new PartMassSums(ship.Parts!);
        var random = new Random(71);
        var alive = Full(ship);
        var fills = new double[sums.TankCount];
        for (var round = 0; round < 400; round++)
        {
            if (round % 7 == 3) BlockSet.Remove(alive, random.Next(ship.BlockCount));
            if (round % 50 == 49) BlockSet.Fill(alive, ship.BlockCount);
            for (var i = 0; i < fills.Length; i++) fills[i] = random.NextDouble();
            var read = ship.PartSums!.Evaluate(alive, fills);
            Assert.Equal(sums.Refresh(alive, fills), read);
            Assert.Equal(other.Rebuild(alive, fills), read);
        }
    }

    [Fact]
    public void AnAttitudeGoesToFlightsFrameAndBack()
    {
        Assert.Equal(PartPose.Frame(default, default), PartHull.Pose(Quaternion.Identity));
        Assert.Equal(Quaternion.Identity, HullCollider.TurnOf(PartHull.Pose(Quaternion.Identity)));
        var random = new Random(5);
        for (var n = 0; n < 500; n++)
        {
            var q = Quaternion.Normalize(new Quaternion(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f));
            var pose = PartHull.Pose(q);
            var back = HullCollider.TurnOf(pose);
            Assert.True(MathF.Abs(MathF.Abs(Quaternion.Dot(q, back)) - 1f) < 1e-6f, $"{q} came back as {back}");

            // The frame turns a vector as the quaternion does.
            var v = new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle());
            var turned = pose.Turn(new Double3(v.X, v.Y, v.Z));
            var expected = Vector3.Transform(v, q);
            Assert.True((new Vector3((float)turned.X, (float)turned.Y, (float)turned.Z) - expected).Length() < 1e-5f);
        }
    }

    private static bool SameBits(Quaternion a, Quaternion b) =>
        BitConverter.SingleToInt32Bits(a.X) == BitConverter.SingleToInt32Bits(b.X) && BitConverter.SingleToInt32Bits(a.Y) == BitConverter.SingleToInt32Bits(b.Y)
        && BitConverter.SingleToInt32Bits(a.Z) == BitConverter.SingleToInt32Bits(b.Z) && BitConverter.SingleToInt32Bits(a.W) == BitConverter.SingleToInt32Bits(b.W);

    // The turn between two attitudes, by the vector part: an arc cosine cannot tell a hundredth of a degree from none.
    private static float Between(Quaternion a, Quaternion b)
    {
        var turn = Quaternion.Conjugate(Quaternion.Normalize(a)) * b;
        return 2f * MathF.Asin(MathF.Min(1f, new Vector3(turn.X, turn.Y, turn.Z).Length()));
    }

    [Fact]
    public void ASettledAttitudeIsOneThatNormalisingLeavesAloneToTheBit()
    {
        var random = new Random(11);
        float Tiny() => (random.NextSingle() - 0.5f) * MathF.Pow(10f, -random.Next(1, 30));
        float Wide() => random.NextSingle() * 2f - 1f;
        var checkedCount = 0;
        var moved = 0f;
        void Check(Quaternion q)
        {
            // What the settling is proved for: the runtime brings a quaternion to unit length by the root of its
            // squares summed in pairs. A machine that sums them otherwise fails here, not in a session.
            var root = MathF.Sqrt(q.X * q.X + q.Y * q.Y + (q.Z * q.Z + q.W * q.W));
            Assert.True(SameBits(Quaternion.Normalize(q), new Quaternion(q.X / root, q.Y / root, q.Z / root, q.W / root)), $"{q} is normalised another way here");

            var settled = PartHull.Settle(q);
            Assert.True(SameBits(Quaternion.Normalize(settled), settled), $"{q} settled as {settled}, which normalising makes {Quaternion.Normalize(settled)}");
            Assert.True(SameBits(PartHull.Settle(settled), settled), $"{settled} did not stay settled");
            var off = Between(q, settled);
            Assert.True(off < 2e-6f, $"{q} settled {off} rad away, as {settled}");
            moved = Math.Max(moved, off);
            checkedCount++;
        }

        for (var n = 0; n < 600_000; n++)
        {
            // Any attitude, as a step leaves one: rounded from doubles, a rounding from unit length.
            double x = Wide(), y = Wide(), z = Wide(), w = Wide();
            var length = Math.Sqrt(x * x + y * y + z * z + w * w);
            if (length < 0.05) continue;
            Check(new Quaternion((float)(x / length), (float)(y / length), (float)(z / length), (float)(w / length)));
            if (n % 4 != 0) continue;

            // As the wire may carry one: anything from half to twice unit length.
            var scale = 0.75f + random.NextSingle();
            Check(new Quaternion((float)(x / length) * scale, (float)(y / length) * scale, (float)(z / length) * scale, (float)(w / length) * scale));

            // A hull nearly on its axes, and one a hair from where it lay.
            var axis = random.Next(4);
            var one = random.Next(2) == 0 ? 1f : -1f;
            Check(Quaternion.Normalize(new Quaternion(axis == 0 ? one : Tiny(), axis == 1 ? one : Tiny(), axis == 2 ? one : Tiny(), axis == 3 ? one : Tiny())));
            Check(new Quaternion(axis == 0 ? one : Tiny(), axis == 1 ? one : Tiny(), axis == 2 ? one : Tiny(), axis == 3 ? one : Tiny()));

            // Every component a half, where the largest sits on the edge of its binade, and two of them at the root of a half.
            Check(Quaternion.Normalize(new Quaternion(0.5f + Tiny() * 1e-3f, -0.5f + Tiny() * 1e-3f, 0.5f + Tiny() * 1e-3f, 0.5f + Tiny() * 1e-3f)));
            var half = MathF.Sqrt(0.5f);
            Check(Quaternion.Normalize(new Quaternion(half + Tiny() * 1e-3f, Tiny(), -half + Tiny() * 1e-3f, Tiny())));
            Check(Quaternion.Normalize(new Quaternion(Tiny(), half + Tiny() * 1e-3f, Tiny(), half + Tiny() * 1e-3f)));
        }

        foreach (var q in new[]
        {
            Quaternion.Identity, new Quaternion(1, 0, 0, 0), new Quaternion(0, -1, 0, 0), new Quaternion(0.5f, 0.5f, 0.5f, 0.5f), new Quaternion(-0.5f, 0.5f, -0.5f, 0.5f),
            new Quaternion(MathF.Sqrt(0.5f), 0, 0, MathF.Sqrt(0.5f)), new Quaternion(0, 0.6f, 0.8f, 0), new Quaternion(0, 0, 0, MathF.BitDecrement(1f)), new Quaternion(float.Epsilon, 0, 0, 1),
        })
            Check(q);

        // What is no attitude settles as none, as a record that carries one is read.
        foreach (var q in new[]
        {
            default, new Quaternion(float.NaN, 0, 0, 1), new Quaternion(float.PositiveInfinity, 0, 0, 1), new Quaternion(0, float.NegativeInfinity, 0, 0),
        })
            Assert.Equal(Quaternion.Identity, PartHull.Settle(q));
        output.WriteLine($"{checkedCount} attitudes settled, {moved * 180 / MathF.PI:0.0000000} degrees from where they were at most");
    }

    private static FlightInput Turning(int tick) => (tick / 47 % 11) switch
    {
        0 => new FlightInput { Yaw = 127, Dampeners = true },
        1 => new FlightInput { Pitch = -90, Roll = 60, Forward = 127, Dampeners = true },
        2 => new FlightInput { Dampeners = true },
        3 => new FlightInput { Roll = -127, Yaw = 30 },
        4 => new FlightInput { Pitch = 127, Yaw = -127, Strafe = 60, Dampeners = true },
        5 => default,
        6 => new FlightInput { Yaw = 7, Pitch = 3, Dampeners = true },
        7 => new FlightInput { Roll = 127, Pitch = 127, Yaw = 127, Boost = true, Forward = 127, Dampeners = true },
        8 => new FlightInput { Dampeners = true },
        9 => new FlightInput { Yaw = -1, Dampeners = true },
        _ => new FlightInput { Pitch = -127, Vertical = 100, Dampeners = true },
    };

    [Fact]
    public void EveryAttitudeAPartHullEndsATickWithIsOneTheWireCarriesUnchanged()
    {
        using var flown = new Flown();
        var bytes = new byte[HullRecord.MaxWireSize];
        var loose = 0;
        var changed = 0;
        var turned = 0;
        var last = flown.State.Orientation;
        const int Ticks = 12_000;
        for (var tick = 0; tick < Ticks; tick++)
        {
            // The tanks are kept from running dry, so the jets turn the hull to the end.
            if (tick % 600 == 0)
                for (var i = 0; i < flown.Tanks.Length; i++) flown.Tanks[i] = flown.Design.Drives!.Tanks[i].Capacity;
            flown.Step(Turning(tick));
            var q = flown.State.Orientation;
            if (!SameBits(q, last)) turned++;
            last = q;

            // Normalising it, which a hull record's reader does to every attitude, leaves it as it is.
            if (!SameBits(Quaternion.Normalize(q), q)) loose++;
            var record = new HullRecord { Id = 1 << 16, Owner = 1, State = flown.State };
            var writer = new NetWriter(bytes);
            record.Write(ref writer);
            var reader = new NetReader(writer.Written);
            Assert.True(HullRecord.TryRead(ref reader, out var read));
            if (!SameBits(read.State.Orientation, q)) changed++;
        }

        Assert.True(turned > Ticks / 2, $"the hull turned in {turned} of {Ticks} ticks");
        Assert.True(loose == 0 && changed == 0, $"of {turned} attitudes a turning hull ended a tick with, normalising changed {loose} and the wire {changed}");
        output.WriteLine($"{turned} of {Ticks} ticks turned the hull; every attitude went through a record unchanged");
    }

    [Fact]
    public void AFieldOfPartShipsReadsTheirFiguresOnlyWhenWhatTheyAreMadeOfChanges()
    {
        // 254 of the example ship 5 km apart, so nothing runs into anything: first at rest, then all burning. A ship
        // at rest has the figures it had, and is never worked out again; a burning one empties its tanks a little each
        // tick, and is worked out once a tick, though its figures are read before and after its step. Each phase
        // prints its time a tick and a hash of every state, figure and tank for the shielded Skiff.
        const int Ships = 254, Ticks = 300;
        using var hulls = new HullStore(Ships);
        var field = new HullField(hulls, Fitted.Designs);
        var number = (byte)(Fitted.Designs.Length - 1);
        for (var i = 0; i < Ships; i++)
            hulls.Create((uint)(i + 1), number, Ship, new Double3(i % 16 * 5000.0, i / 16 * 5000.0, 0));

        var idle = new FlightInput { Dampeners = true };
        var burn = new FlightInput { Forward = 127, Yaw = 40, Dampeners = true };
        Run(idle, 30);
        var worked = field.FiguresWorked;
        var (restMicros, restHash) = Run(idle, Ticks);
        var restWorked = field.FiguresWorked - worked;
        worked = field.FiguresWorked;
        var (burnMicros, burnHash) = Run(burn, Ticks);
        var burnWorked = field.FiguresWorked - worked;
        output.WriteLine($"FIGURES {Ships} ships: at rest {restMicros:F1} us a tick ({restHash}, {restWorked} worked out), " +
            $"burning {burnMicros:F1} us a tick ({burnHash}, {burnWorked} worked out)");
        Assert.Equal("8B68139100257445", restHash);
        Assert.Equal("B72DBB88A2B02F7D", burnHash);
        Assert.Equal(0, restWorked);
        Assert.Equal(Ships * Ticks, burnWorked);

        (double Micros, string Hash) Run(in FlightInput input, int ticks)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (var tick = 0; tick < ticks; tick++)
            {
                field.BeginRound();
                for (var i = 0; i < Ships; i++)
                    field.Step(i, input);
            }

            var micros = clock.Elapsed.TotalMicroseconds / ticks;
            var options = new System.Text.Json.JsonSerializerOptions { IncludeFields = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            for (var i = 0; i < Ships; i++)
            {
                sha.AppendData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(hulls.State(i), options));
                sha.AppendData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(hulls.Flight(i), options));
                sha.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(hulls.BlockStates.TankLevels(hulls.Info(i).BlockState)));
            }

            return (micros, Convert.ToHexString(sha.GetHashAndReset())[..16]);
        }
    }

    /// <summary>A hull of the example ship in a field of its own, as the server and a predicting client hold one.</summary>
    private sealed class Flown : IDisposable
    {
        internal readonly HullStore Hulls = new(2);
        internal readonly HullField Field;
        internal readonly HullDesign Design = Ship;

        internal Flown()
        {
            Field = new HullField(Hulls, [Design]);
            Hulls.Create(1, 0, Design, new Double3(1000, -2000, 3000));
        }

        internal ref HullState State => ref Hulls.State(0);

        internal Span<double> Tanks => Hulls.BlockStates.TankLevels(Hulls.Info(0).BlockState);

        internal void Step(in FlightInput input)
        {
            Field.BeginRound();
            Field.Step(0, input);
        }

        public void Dispose() => Hulls.Dispose();
    }

    private static FlightInput Input(int tick) => (tick / 40 % 9) switch
    {
        0 => new FlightInput { Forward = 127, Dampeners = true },
        1 => new FlightInput { Forward = 127, Boost = true, Dampeners = true },
        2 => new FlightInput { Strafe = 90, Yaw = 60, Dampeners = true },
        3 => new FlightInput { Vertical = -127, Pitch = -80, Roll = 40, Dampeners = true },
        4 => new FlightInput { Forward = -127, Dampeners = true },
        5 => new FlightInput { Roll = 127 },
        6 => new FlightInput { Pitch = 127, Yaw = -127, Forward = 50 },
        7 => new FlightInput { Dampeners = true },
        _ => default,
    };

    [Fact]
    public void AFieldFliesAPartHullWithPartFlightsStepRoundedOnceATick()
    {
        using var flown = new Flown();
        var reference = new PartFlight(flown.Design.Drives!, flown.Design.CollisionRules);
        var alive = Full(flown.Design);
        var tanks = flown.Tanks.ToArray();
        var burnt = false;
        for (var tick = 0; tick < 720; tick++)
        {
            var before = flown.State;
            var input = Input(tick);
            flown.Step(input);

            // The same tick by hand: the hull's state into flight's own, one step, and out again.
            var pose = PartHull.Pose(before.Orientation);
            reference.Restore(new PartMotion(before.Position, new Double3(before.Velocity.X, before.Velocity.Y, before.Velocity.Z),
                new Double3(before.AngularVelocity.X, before.AngularVelocity.Y, before.AngularVelocity.Z), pose,
                before.Energy, before.Heat, before.Boosting, before.BoostLocked), alive, tanks);
            reference.Step(input);
            reference.Kilograms.CopyTo(tanks);

            ref var state = ref flown.State;
            Assert.Equal(reference.Position, state.Position);
            Assert.Equal(new Vector3((float)reference.Velocity.X, (float)reference.Velocity.Y, (float)reference.Velocity.Z), state.Velocity);
            Assert.Equal(new Vector3((float)reference.Spin.X, (float)reference.Spin.Y, (float)reference.Spin.Z), state.AngularVelocity);
            Assert.Equal((float)reference.Energy, state.Energy);
            Assert.Equal((float)reference.Heat, state.Heat);
            Assert.Equal(reference.Boosting, state.Boosting);
            Assert.True(MathF.Abs(MathF.Abs(Quaternion.Dot(HullCollider.TurnOf(reference.Orientation), state.Orientation)) - 1f) < 1e-6f);
            Assert.True(tanks.AsSpan().SequenceEqual(flown.Tanks));
            Assert.Equal(TankFuel.Total(tanks, flown.Design.Tanks), state.Fuel);
            Assert.Equal((float)reference.Mass.Mass, flown.Hulls.Flight(0).Mass);
            burnt |= reference.Fuel.Burn.Bipropellant > 0f;
            Assert.Equal(reference.Fuel.Burn.Bipropellant > 0f, state.Thrust.Burning(FuelKind.Bipropellant));
            Assert.Equal(reference.Power.Thrust, flown.Hulls.Info(0).Power.Thrust);
        }

        Assert.True(burnt);
        Assert.True(flown.State.Position.RelativeTo(new Double3(1000, -2000, 3000)).Length() > 50f);
    }

    [Fact]
    public void TwoHullsOfOneDesignShareTheFieldsScratchAndFlyAsEachWouldAlone()
    {
        // Each tick starts from the hull's own state alone, so stepping another hull of the design in between changes nothing.
        using var alone = new Flown();
        using var hulls = new HullStore(4);
        var field = new HullField(hulls, [Ship]);
        hulls.Create(1, 0, Ship, new Double3(1000, -2000, 3000));
        hulls.Create(2, 0, Ship, new Double3(9000, 0, 0));
        hulls.BlockStates.Lose(hulls.Info(1).BlockState, PartOf(Ship, "thruster"));
        for (var tick = 0; tick < 400; tick++)
        {
            alone.Step(Input(tick));
            field.BeginRound();
            field.Step(0, Input(tick));
            field.Step(1, Input(tick + 120));
            Assert.Equal(alone.State.Position, hulls.State(0).Position);
            Assert.Equal(alone.State.Velocity, hulls.State(0).Velocity);
            Assert.Equal(alone.State.Orientation, hulls.State(0).Orientation);
            Assert.Equal(alone.State.AngularVelocity, hulls.State(0).AngularVelocity);
            Assert.Equal(alone.State.Energy, hulls.State(0).Energy);
        }
    }

    [Fact]
    public void APartHullAtRestStaysExactlyWhereItIsAndFiresNothing()
    {
        using var flown = new Flown();
        var start = flown.State;
        var fuel = flown.Tanks.ToArray();
        for (var tick = 0; tick < 600; tick++)
        {
            flown.Step(new FlightInput { Dampeners = true });
            Assert.Equal(start.Position, flown.State.Position);
            Assert.Equal(start.Orientation, flown.State.Orientation);
            Assert.Equal(default, flown.State.Thrust);
            Assert.Equal(0f, flown.Hulls.Info(0).Power.Thrust);
        }

        Assert.True(fuel.AsSpan().SequenceEqual(flown.Tanks));

        // Turned and stopped again, it comes to rest and fires nothing, as a block ship must.
        for (var tick = 0; tick < 120; tick++)
            flown.Step(new FlightInput { Yaw = 127, Pitch = 90, Dampeners = true });
        for (var tick = 0; tick < 900; tick++)
            flown.Step(new FlightInput { Dampeners = true });
        var rest = flown.State;
        fuel = flown.Tanks.ToArray();
        for (var tick = 0; tick < 300; tick++)
        {
            flown.Step(new FlightInput { Dampeners = true });
            Assert.Equal(rest.Position, flown.State.Position);
            Assert.Equal(rest.Orientation, flown.State.Orientation);
            Assert.Equal(default, flown.State.Thrust);
        }

        Assert.True(fuel.AsSpan().SequenceEqual(flown.Tanks));
    }

    [Fact]
    public void LosingAPartMidFlightChangesTheFiguresAtOnceAndTheHullFliesOn()
    {
        using var flown = new Flown();
        for (var tick = 0; tick < 60; tick++)
            flown.Step(new FlightInput { Forward = 127, Roll = 60, Dampeners = true });
        var mass = flown.Hulls.Flight(0).Mass;
        var points = flown.Hulls.Flight(0).HullPoints;
        var state = flown.Hulls.Info(0).BlockState;
        var tank = PartOf(flown.Design, "tank");
        Assert.True(flown.Hulls.BlockStates.Lose(state, tank));
        flown.Step(new FlightInput { Forward = 127, Dampeners = true });

        // The tank went with its fuel: lighter, no fuel left, and no thrust that needs it.
        Assert.True(flown.Hulls.Flight(0).Mass < mass - 5f);
        Assert.Equal(points - flown.Design.IntactHitPoints[tank], flown.Hulls.Flight(0).HullPoints, 1);
        Assert.Equal(0f, flown.State.Fuel.Bipropellant);
        Assert.Equal(0.0, flown.Tanks[0]);
        Assert.False(flown.State.Thrust.Burning(FuelKind.Bipropellant));
        for (var tick = 0; tick < 200; tick++)
            flown.Step(new FlightInput { Forward = 127, Yaw = 50, Dampeners = true });
        Assert.True(double.IsFinite(flown.State.Position.X) && float.IsFinite(flown.State.Velocity.X) && float.IsFinite(flown.State.Orientation.W));

        // Every part gone: nothing to fly, and still numbers.
        for (var part = 0; part < flown.Design.BlockCount; part++)
            flown.Hulls.BlockStates.Lose(state, part);
        for (var tick = 0; tick < 30; tick++)
            flown.Step(new FlightInput { Forward = 127, Yaw = 50, Boost = true, Dampeners = true });
        Assert.True(double.IsFinite(flown.State.Position.X) && float.IsFinite(flown.State.Velocity.X) && float.IsFinite(flown.State.AngularVelocity.X));
    }

    [Fact]
    public void APartHullWithNoOwnerHasNoWorkingSystemAndDriftsOn()
    {
        using var flown = new Flown();

        // Flown hard, so it moves, turns, is hot and has charge and fuel left; then nobody's, as a wreck is.
        for (var tick = 0; tick < 90; tick++)
            flown.Step(new FlightInput { Forward = 127, Boost = true, Roll = 90, Yaw = 60, Dampeners = true });
        Assert.True(flown.State.Energy > 0f && flown.State.Heat > 0.1f && flown.State.Fuel.Bipropellant > 0f);
        flown.Hulls.Info(0).Owner = 0;
        flown.Hulls.Info(0).Wreck = true;

        var from = flown.State;
        var spin = from.AngularVelocity.Length();
        var fuel = flown.Tanks.ToArray();
        Assert.True(from.Velocity.Length() > 5f && spin > 0.2f, $"{from.Velocity.Length():0.0} m/s, {spin:0.00} rad/s");
        const int Ticks = 600;
        for (var tick = 0; tick < Ticks; tick++)
        {
            // Whatever is asked of it, a tick at a time: every key, the boost, and the dampeners on and off.
            var input = (tick / 60 % 3) switch
            {
                0 => new FlightInput { Dampeners = true },
                1 => new FlightInput { Forward = -127, Strafe = 127, Vertical = 127, Pitch = 127, Yaw = -127, Roll = 127, Boost = true, Dampeners = true },
                _ => Input(tick),
            };
            flown.Step(input);

            ref var state = ref flown.State;
            ref var info = ref flown.Hulls.Info(0);
            Assert.True(flown.Hulls.Flight(0).Wreck);
            Assert.Equal(from.Velocity, state.Velocity);
            Assert.Equal(default, state.Thrust);
            Assert.False(state.Boosting);
            Assert.Equal(0f, state.Energy);
            Assert.Equal(default, info.Power);
            Assert.Equal(default, info.Fuel.Burn);
            Assert.Equal(from.Fuel, state.Fuel);
            Assert.True(fuel.AsSpan().SequenceEqual(flown.Tanks), "a wreck burns nothing");
        }

        // It kept turning, as nothing steadied it, and went where its speed took it; only its heat went.
        var end = flown.State;
        Assert.InRange(end.AngularVelocity.Length(), 0.5f * spin, 2f * spin);
        Assert.True(Between(from.Orientation, end.Orientation) > 0.05f, "the hull turned on");
        var gone = end.Position.RelativeTo(from.Position);
        var straight = from.Velocity * (Ticks * HullSim.Dt);

        // The position is the command part's, which swings round the centre of mass as the hull turns.
        Assert.True((gone - straight).Length() < 2f * flown.Design.Flight.Radius, $"went {gone.Length():0.0} m, {(gone - straight).Length():0.00} m from the straight line");
        Assert.True(end.Heat < from.Heat);
        Assert.True(flown.Hulls.Flight(0).Mass > 1f, "a wreck keeps its mass");

        // The same hull with an owner, left alone for as long: it steadies itself and brakes.
        using var owned = new Flown();
        for (var tick = 0; tick < 90; tick++)
            owned.Step(new FlightInput { Forward = 127, Boost = true, Roll = 90, Yaw = 60, Dampeners = true });
        for (var tick = 0; tick < Ticks; tick++)
            owned.Step(new FlightInput { Dampeners = true });
        Assert.True(owned.State.AngularVelocity.Length() < 0.01f && owned.State.Velocity.Length() < 0.5f * from.Velocity.Length());
    }

    [Fact]
    public void SteppingAPartHullAndReadingItsFiguresTakesNoMemory()
    {
        using var flown = new Flown();
        using var plain = new Flown();
        flown.State.Shield = plain.State.Shield = 0;
        flown.State.ShieldOffline = plain.State.ShieldOffline = true;
        for (var tick = 0; tick < 400; tick++)
        {
            flown.Step(Input(tick));
            plain.Step(Input(tick));
        }

        var probe = new AllocationProbe();
        var tanks = new double[flown.Tanks.Length];
        for (var tick = 400; tick < 1200; tick++)
        {
            var input = Input(tick);
            var before = flown.State;
            flown.Tanks.CopyTo(tanks);
            while (probe.Measuring())
            {
                // A measurement taken again starts from the same hull: a tick starts from the state and the tanks
                // alone, so putting those back is the whole of it. Putting them back takes no memory either.
                flown.State = before;
                tanks.CopyTo(flown.Tanks);
                flown.Step(input);
            }

            plain.Step(input);
        }

        Assert.Equal(0, probe.Bytes);

        // However often a tick was measured, the hull flew each tick once: it is where a hull stepped plainly is.
        Assert.Equal(plain.State.Position, flown.State.Position);
        Assert.Equal(plain.State.Velocity, flown.State.Velocity);
        Assert.Equal(plain.State.AngularVelocity, flown.State.AngularVelocity);
        Assert.Equal(plain.State.Orientation, flown.State.Orientation);
        Assert.Equal(plain.State.Energy, flown.State.Energy);
        Assert.Equal(plain.State.Heat, flown.State.Heat);
        Assert.True(plain.Tanks.SequenceEqual(flown.Tanks));

        var figures = new AllocationProbe();
        var state = flown.Hulls.Info(0).BlockState;
        for (var n = 0; n < 200; n++)
        {
            while (figures.Measuring())
                flown.Hulls.BlockStates.Figures(flown.Design, state, out _, out _);
        }

        Assert.Equal(0, figures.Bytes);
    }

    [Fact]
    public void ASnapshotTellsThePilotOfAPartShipEachTankToTheLastBit()
    {
        // 127 tanks of eight bytes are no more than 255 of four: the header's ceiling stands.
        Assert.True(TankFuel.MaxPartTanks * sizeof(double) <= TankFuel.MaxTanks * sizeof(float));
        var levels = new double[TankFuel.MaxPartTanks];
        var random = new Random(9);
        for (var i = 0; i < levels.Length; i++) levels[i] = random.NextDouble() * 31200.0;
        levels[3] = Math.BitIncrement(2600.0);
        var header = new SnapshotHeader { ServerTick = 77, OwnHull = 0x10003, OwnLaserCount = (byte)LaserHeat.MaxLasers };
        header.SetTanks(levels, exact: true);
        var buffer = new byte[SnapshotHeader.MaxWireSize + 8];
        var writer = new NetWriter(buffer);
        header.Write(ref writer);
        Assert.Equal(header.WireSize, writer.Written.Length);
        Assert.True(writer.Written.Length <= SnapshotHeader.MaxWireSize);

        var reader = new NetReader(writer.Written[1..]);
        Assert.True(SnapshotHeader.TryRead(ref reader, out var read));
        Assert.True(read.OwnTanksExact);
        Assert.Equal(levels.Length, read.OwnTankCount);
        for (var i = 0; i < levels.Length; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(levels[i]), BitConverter.DoubleToInt64Bits(read.OwnTankKilograms[i]));
            Assert.Equal((float)levels[i], read.OwnTanks[i]);
        }

        // A block ship's header is what it was: four bytes a tank, and no flag.
        var block = new SnapshotHeader { ServerTick = 77 };
        block.SetTanks(levels.AsSpan(0, 5), exact: false);
        var blockWriter = new NetWriter(buffer);
        block.Write(ref blockWriter);
        Assert.Equal(25 + 1 + 5 * sizeof(float) + 1, blockWriter.Written.Length);
        Assert.Equal(0, blockWriter.Written[24] & 4);

        // More tanks than there is room for at eight bytes, or a figure that is no amount, is no header.
        byte[] Sent()
        {
            var w = new NetWriter(buffer);
            header.Write(ref w);
            return w.Written[1..].ToArray();
        }

        var many = Sent();
        many[24] = TankFuel.MaxPartTanks + 1;
        var manyReader = new NetReader([.. many, .. new byte[64]]);
        Assert.False(SnapshotHeader.TryRead(ref manyReader, out _));
        foreach (var bad in new[] { double.NaN, -1.0, double.PositiveInfinity })
        {
            var bytes = Sent();
            BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(25 + 8 * 2), bad);
            var badReader = new NetReader(bytes);
            Assert.False(SnapshotHeader.TryRead(ref badReader, out _));
        }

        var flags = Sent();
        flags[23] |= 8;
        var flagReader = new NetReader(flags);
        Assert.False(SnapshotHeader.TryRead(ref flagReader, out _));
    }

    [Fact]
    public void TheBlockStateTakesAPartShipsTanksAsTheyAreSentAndNoMoreThanATankHolds()
    {
        using var flown = new Flown();
        var states = flown.Hulls.BlockStates;
        var state = flown.Hulls.Info(0).BlockState;
        var capacity = (double)flown.Design.Tanks[0].Capacity;
        var exact = Math.BitDecrement(capacity * 0.37);
        Assert.True(states.SetTanks(state, [exact]));
        Assert.Equal(BitConverter.DoubleToInt64Bits(exact), BitConverter.DoubleToInt64Bits(states.Tanks(state)[0]));
        Assert.True(states.SetTanks(state, [capacity * 2]));
        Assert.Equal(capacity, states.Tanks(state)[0]);
        Assert.True(states.SetTanks(state, [double.NaN]));
        Assert.Equal(0.0, states.Tanks(state)[0]);
        Assert.True(states.SetTanks(state, [-4.0]));
        Assert.Equal(0.0, states.Tanks(state)[0]);
        Assert.False(states.SetTanks(state, [1.0, 2.0]));

        // A lost tank holds nothing whatever is said.
        states.Lose(state, PartOf(flown.Design, "tank"));
        Assert.True(states.SetTanks(state, [capacity]));
        Assert.Equal(0.0, states.Tanks(state)[0]);
    }

    [Fact]
    public void ACatalogueNamesAPartsHitPointsOrItsShipsAreNoHulls()
    {
        // The catalogue's figure is checked when it loads.
        using var negative = new ContentCopy().Replace("parts/industrial.json", "\"hullPerTonne\": 100", "\"hullPerTonne\": -1");
        Assert.Throws<InvalidDataException>(negative.Load);

        // A catalogue without it still lays parts out and draws them; a ship of them is refused as a hull. The test
        // fleet's drones are of blocks, so it loads and only its part ship is refused; the shipped drones are ships
        // of parts, so the shipped files without the figure do not load at all.
        using var none = new ContentCopy(fleet: true).Replace("parts/industrial.json", "\"hullPerTonne\": 100,", "");
        none.Replace("ships/fleet.json", "\"startingFleet\"", "\"partShip\": { \"file\": \"skiff\", \"name\": \"Skiff\", \"class\": \"ship\", \"color\": [0.5, 0.5, 0.5] },\n  \"startingFleet\"");
        var content = none.Load();
        Assert.Equal(0.0, content.Parts.HullPerTonne);
        Assert.NotNull(content.PartShip);
        Assert.Throws<InvalidDataException>(() => content.WithPartShip());
        using var shipped = new ContentCopy().Replace("parts/industrial.json", "\"hullPerTonne\": 100,", "");
        Assert.Throws<InvalidDataException>(shipped.Load);

        // Content that names no part ship has none to give.
        Assert.Null(FleetContent.Value.PartShip);
        Assert.Throws<InvalidDataException>(() => FleetContent.Value.WithPartShip());

        // A part ship file that is no tree of the catalogue stops the content from loading.
        using var broken = new ContentCopy().Replace("parts/skiff.json", "\"type\": \"reactor\", \"size\": \"M\"", "\"type\": \"reactor\", \"size\": \"XL\"");
        Assert.Throws<InvalidDataException>(broken.Load);
    }

    [Fact]
    public void APartShipFollowsTheWorldsSettingsLikeAnyDesign()
    {
        // Hull strength is a world setting: the same tree under other rules has other hit points and the same mass.
        var settings = Shipped.SettingCatalog.Defaults;
        var tougher = Shipped.WithSettings(Shipped.SettingCatalog.Build(null, ["hullStrength=2"], _ => { })).WithPartShip();
        var ship = tougher.Designs[^1];
        Assert.Equal(Ship.Flight.Mass, ship.Flight.Mass);
        Assert.Equal(Ship.Flight.HullPoints * 2f, ship.Flight.HullPoints, 1f);
        Assert.Equal(settings, Shipped.Settings);
    }
}
