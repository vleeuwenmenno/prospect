using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Prospect.Engine.Net;
using Prospect.Game.Protocol;
using Prospect.Game.World;

using Prospect.Game.World.RockEditing;

namespace Prospect.Game.Persistence;

/// <summary>
/// A <see cref="WorldSnapshot"/> as bytes: every field written by name in a fixed order, little-endian. It is
/// the save's own layout, covered by <see cref="Version"/>: no structure is copied out of memory and no network
/// message is reused, so neither can change a save by changing itself.
/// <para>
/// Reading trusts nothing. The counts come first and are held to the <see cref="SaveLimits"/> and to the bytes
/// that are actually there before any memory is taken for them, every record must fit what its count promised,
/// and nothing may be left over. What only the content can judge (whether a design decodes, whether a block's hit
/// points fit its design, whether an asteroid exists) is judged when a server restores the snapshot, not here.
/// </para>
/// <para>
/// The bytes carry no checksum: the store that keeps them answers for their integrity. Two snapshots of the same
/// world state encode to the same bytes but for <see cref="WorldSnapshot.CapturedUnixMs"/>.
/// </para>
/// </summary>
public static partial class WorldSnapshotCodec
{
    /// <summary>
    /// The layout's version. A save with any other is refused; there are no migrations yet. Version 27 is the first
    /// to keep the rams each hull is in, the ship it came off and what broke it off.
    /// </summary>
    public const int Version = 27;
    internal const int ChartBytes = 4 + 12 + 8;

    /// <summary>"PWS1": tells a save from any other bytes before its version is believed.</summary>
    private const uint Magic = 0x31535750;

    internal const int OwnerBytes = 4 + 1 + 8 + 16 + 1 + SavedAccount.MaxAuthorityBytes;
    internal const int DentBytes = 4 + 1 + 1 + 2 + 2;
    internal const int RockBytes = 12 + 4 + 12 + 12 + 8;

    /// <summary>The bits of a hull's flags byte: it is its owner's escape drone; the last look found it in a cold cloud.</summary>
    private const byte HullEscapeDrone = 1, HullCold = 2;

    /// <summary>One drone bay: drones inside, ticks left on its rebuild.</summary>
    internal const int BayBytes = 1 + 4;

    /// <summary>One ore bin: the wire's record (ore, kilograms, grade).</summary>
    internal const int OreBinBytes = OreBinsMessage.RecordBytes;

    /// <summary>One ram: the ship it is with, the damage and shock left, the ticks and the breaks left.</summary>
    internal const int RamBytes = 8 + 4 + 4 + 2 + 1;

    /// <summary>A hull's record without its dents, lost blocks, hit points, tanks and rams.</summary>
    internal const int HullFixedBytes =
        8 + 4 + 1 + 1 + 8 + 16 // entity, owner, design, flags, damage tick
        + 24 + 12 + 16 + 12 + 4 + 1 + 4 + 4 + 4 + 4 + 4 + 6 + 1 + 1 + 4 + 4 + 4 + 8 // motion state; what the thrust parts did follows the battery
        + 1 + 24 // order
        + 4 + 1 + 4 + 8 + DentBytes // dent version and count, spark
        + 4 + 4 + 8 // blocks, losses, hit total
        + 4 + 4 // tanks and cargo
        + 4 + 1 // drone bays, auto pickup
        + 1 + 4 // ore pickup, ore bins
        + 8 + 8 + 1; // the ship it came off, what broke it off, which places hold a ram

    /// <summary>Everything before the catalogue's designs, at its longest.</summary>
    internal const int HeaderBound =
        4 + 4 + 4 + 4 + ContentIdentity.WireSize
        + 16 + 1 + SaveLimits.MaxNameBytes + 8 + 8 + 12
        + 1 + WorldSettings.Capacity * (1 + WorldSettingCatalog.MaxIdLength + 4)
        + 8 + 8 + 4 + 8
        + 5 + byte.MaxValue
        + 8 * 4 + 4 + 4 + 4 + SavedCargoRules.WireBytes + 8 + 8 + 4;

    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>The exact number of bytes <see cref="Encode(WorldSnapshot, Span{byte})"/> writes for a snapshot.</summary>
    public static long EncodedSize(WorldSnapshot snapshot)
    {
        long size = 4 + 4 + 4 + 4 + ContentIdentity.WireSize + 16 + 1 + Utf8.GetByteCount(snapshot.Name) + 8 + 8 + 12 + 1;
        for (var i = 0; i < snapshot.SettingCount; i++)
            size += 1 + snapshot.SettingIds[i].Length + 4;
        size += 8 + 8 + 4 + 8 + 5 + snapshot.StartingFleet.Length + 8 * 4 + 4 + 4 + 4 + SavedCargoRules.WireBytes + 8 + 8 + RockEditBytes(snapshot) + 4;
        for (var i = 0; i < snapshot.DroneScanCount; i++)
            size += DroneScanCodec.Size(snapshot.DroneScans[i]);
        for (var i = 0; i < snapshot.DesignCount; i++)
            size += 4 + SHA256.HashSizeInBytes + snapshot.Designs[i].Length;
        size += (long)snapshot.OwnerCount * OwnerBytes;
        for (var i = 0; i < snapshot.HullCount; i++)
            size += HullFixedBytes + snapshot.Hulls[i].Visual.Count * DentBytes + RamsSize(snapshot.Hulls[i]);
        size += (long)snapshot.LossCount * sizeof(int) + (long)snapshot.BlockCount * sizeof(float) + (long)snapshot.TankCount * sizeof(double) + (long)snapshot.CargoCount * CargoRecordBytes + (long)snapshot.BayCount * BayBytes + (long)snapshot.BinCount * OreBinBytes;
        return size + MiningBytes(snapshot) + (long)snapshot.FreeContainerCount * FreeContainerBytes + (long)snapshot.RockCount * RockBytes + (long)snapshot.ChartCount * ChartBytes + (long)snapshot.ModuleObservationCount * ModuleObservationBytes;
    }

    /// <summary>Encodes a snapshot into an array of exactly its size.</summary>
    public static byte[] Encode(WorldSnapshot snapshot)
    {
        var bytes = new byte[checked((int)EncodedSize(snapshot))];
        Encode(snapshot, bytes);
        return bytes;
    }

    /// <summary>
    /// Encodes a snapshot into <paramref name="destination"/>, which must hold <see cref="EncodedSize"/> bytes,
    /// and returns how many were written. Allocates nothing. Throws <see cref="InvalidDataException"/> for a
    /// snapshot that could not be read back: it would be a save nobody can load.
    /// </summary>
    public static int Encode(WorldSnapshot snapshot, Span<byte> destination)
    {
        var size = EncodedSize(snapshot);
        if (size > destination.Length)
            throw new ArgumentException("The destination is smaller than the encoded snapshot.", nameof(destination));
        if (snapshot.DesignCount is < 1 or > SaveLimits.MaxDesigns || snapshot.StartingFleet.Length > byte.MaxValue
            || snapshot.SettingCount > WorldSettings.Capacity || Utf8.GetByteCount(snapshot.Name) is < 1 or > SaveLimits.MaxNameBytes)
            throw new InvalidDataException("The snapshot does not fit the save layout.");

        var writer = new NetWriter(destination);
        writer.WriteUInt32(Magic);
        writer.WriteInt32(snapshot.Compatibility.SaveVersion);
        writer.WriteInt32(snapshot.Compatibility.GeneratorVersion);
        writer.WriteInt32(snapshot.Compatibility.DesignEncoding);
        snapshot.Compatibility.Content.Write(ref writer);

        Span<byte> scratch = stackalloc byte[SaveLimits.MaxNameBytes];
        snapshot.WorldId.TryWriteBytes(scratch);
        writer.WriteBytes(scratch[..16]);
        var nameBytes = Utf8.GetBytes(snapshot.Name, scratch);
        writer.WriteByte((byte)nameBytes);
        writer.WriteBytes(scratch[..nameBytes]);
        writer.WriteInt64(snapshot.CreatedUnixMs);
        writer.WriteUInt64(snapshot.Seed);
        Write(ref writer, snapshot.SpawnSector);

        writer.WriteByte((byte)snapshot.SettingCount);
        for (var i = 0; i < snapshot.SettingCount; i++)
        {
            var id = snapshot.SettingIds[i];
            if (id.Length is < 1 or > WorldSettingCatalog.MaxIdLength)
                throw new InvalidDataException("A setting's id does not fit the save layout.");
            writer.WriteByte((byte)id.Length);
            foreach (var c in id)
                writer.WriteByte(c is >= ' ' and <= '~' ? (byte)c : throw new InvalidDataException("A setting's id is not plain text."));
            writer.WriteSingle(snapshot.SettingValues[i]);
        }

        writer.WriteInt64(snapshot.NextWorldTick);
        writer.WriteInt64(snapshot.CapturedUnixMs);
        writer.WriteUInt32(snapshot.NextOwnerId);
        writer.WriteUInt64(snapshot.NextEntityId);

        writer.WriteByte((byte)snapshot.DesignCount);
        writer.WriteByte((byte)snapshot.DroneDesign);
        writer.WriteByte((byte)snapshot.WorkDroneDesign);
        writer.WriteByte((byte)snapshot.StarterDesign);
        writer.WriteByte((byte)snapshot.StartingFleet.Length);
        foreach (var design in snapshot.StartingFleet)
            writer.WriteByte((byte)design);

        writer.WriteInt32(snapshot.OwnerCount);
        writer.WriteInt32(snapshot.HullCount);
        writer.WriteInt32(snapshot.BlockCount);
        writer.WriteInt32(snapshot.LossCount);
        writer.WriteInt32(snapshot.TankCount);
        writer.WriteInt32(snapshot.RockCount);
        writer.WriteInt32(snapshot.ChartCount);
        writer.WriteInt32(snapshot.ModuleObservationCount);
        writer.WriteInt32(snapshot.CargoCount);
        writer.WriteInt32(snapshot.BayCount);
        writer.WriteInt32(snapshot.BinCount);
        snapshot.CargoRules.Write(ref writer);
        writer.WriteInt32(snapshot.FreeContainerCount);
        writer.WriteUInt32(snapshot.NextContainerId);
        writer.WriteInt32(snapshot.EditedRockCount);
        writer.WriteInt32(snapshot.RockEditCount);
        writer.WriteInt32(snapshot.DroneScanCount);

        for (var i = 0; i < snapshot.DesignCount; i++)
        {
            writer.WriteInt32(snapshot.Designs[i].Length);
            writer.WriteBytes(snapshot.DesignHashes[i]);
            writer.WriteBytes(snapshot.Designs[i]);
        }

        if (!SavedOwner.Valid(snapshot.Owners.AsSpan(0, snapshot.OwnerCount), snapshot.NextOwnerId))
            throw new InvalidDataException("The saved owners do not hold together.");
        for (var i = 0; i < snapshot.OwnerCount; i++)
        {
            ref readonly var owner = ref snapshot.Owners[i];
            writer.WriteUInt32(owner.Id);
            writer.WriteByte((byte)owner.Kind);
            writer.WriteUInt64(owner.Controlled);
            owner.Account.Id.TryWriteBytes(scratch);
            writer.WriteBytes(scratch[..16]);
            var authority = owner.Account.Authority ?? "";
            writer.WriteByte((byte)authority.Length);
            for (var j = 0; j < SavedAccount.MaxAuthorityBytes; j++)
                writer.WriteByte(j < authority.Length ? (byte)authority[j] : (byte)0);
        }

        for (var i = 0; i < snapshot.HullCount; i++)
        {
            ref var hull = ref snapshot.Hulls[i];
            writer.WriteUInt64(hull.Entity);
            writer.WriteUInt32(hull.Owner);
            writer.WriteByte(hull.Design);
            writer.WriteByte((byte)((hull.EscapeDrone ? HullEscapeDrone : 0) | (hull.Cold ? HullCold : 0)));
            writer.WriteInt64(hull.DamageTick);
            writer.WriteInt64(hull.WreckBorn);
            writer.WriteInt64(hull.WreckAge);
            Write(ref writer, hull.State);
            writer.WriteByte((byte)hull.Order.Kind);
            Write(ref writer, hull.Order.Target);
            writer.WriteUInt32(hull.Visual.Version);
            writer.WriteByte(hull.Visual.Count);
            for (var d = 0; d < hull.Visual.Count; d++)
                Write(ref writer, hull.Visual.Dents[d]);
            writer.WriteUInt32(hull.Visual.Spark.Sequence);
            writer.WriteInt64(hull.Visual.Spark.Tick);
            Write(ref writer, hull.Visual.Spark.Contact);
            writer.WriteInt32(hull.Blocks);
            writer.WriteInt32(hull.LossCount);
            writer.WriteDouble(hull.HitTotal);
            foreach (var block in snapshot.Losses.AsSpan(hull.LossStart, hull.LossCount))
                writer.WriteInt32(block);
            foreach (var points in snapshot.HitPoints.AsSpan(hull.BlockStart, hull.Blocks))
                writer.WriteSingle(points);
            writer.WriteInt32(hull.Tanks);
            foreach (var kilograms in snapshot.TankFuel.AsSpan(hull.TankStart, hull.Tanks))
                writer.WriteDouble(kilograms);
            writer.WriteInt32(hull.CargoCount);
            foreach (var container in snapshot.Cargo.AsSpan(hull.CargoStart, hull.CargoCount))
                WriteCargo(ref writer, container);
            writer.WriteInt32(hull.Bays);
            for (var b = 0; b < hull.Bays; b++)
            {
                writer.WriteByte(snapshot.BayStocked[hull.BayStart + b]);
                writer.WriteInt32(snapshot.BayRebuild[hull.BayStart + b]);
            }
            writer.WriteByte(hull.AutoPickup ? (byte)1 : (byte)0);
            writer.WriteByte(hull.PickUpOres ? (byte)1 : (byte)0);
            writer.WriteInt32(hull.Bins);
            foreach (ref readonly var bin in snapshot.OreBins.AsSpan(hull.BinStart, hull.Bins))
                OreBinsMessage.WriteRecord(ref writer, bin);
            WriteRams(ref writer, snapshot, hull);
        }

        for (var i = 0; i < snapshot.RockCount; i++)
        {
            ref readonly var rock = ref snapshot.Rocks[i];
            Write(ref writer, rock.Rock.Sector);
            writer.WriteInt32(rock.Rock.Index);
            Write(ref writer, rock.Offset);
            Write(ref writer, rock.Velocity);
            writer.WriteInt64(rock.StartTick);
        }

        foreach (var chart in snapshot.Charts.AsSpan(0, snapshot.ChartCount))
        {
            writer.WriteUInt32(chart.Owner);
            Write(ref writer, chart.Sector);
            writer.WriteInt64(chart.RecordedTick);
        }

        foreach (var record in snapshot.ModuleObservations.AsSpan(0, snapshot.ModuleObservationCount)) WriteModule(ref writer, record);

        foreach (var container in snapshot.FreeContainers.AsSpan(0, snapshot.FreeContainerCount)) WriteFreeContainer(ref writer, container);

        WriteRockEdits(ref writer, snapshot);
        WriteMining(ref writer, snapshot);

        for (var i = 0; i < snapshot.DroneScanCount; i++)
        {
            if (!DroneScanRecordRules.Valid(snapshot.DroneScans[i]))
                throw new InvalidDataException("A drone scan does not fit the save layout.");
            DroneScanCodec.Write(ref writer, snapshot.DroneScans[i]);
        }

        if (writer.Length != size)
            throw new InvalidDataException("The snapshot's counts do not describe its records.");
        return writer.Length;
    }

    /// <summary>
    /// Reads only what a save says it was made with, from its first bytes, so a store can refuse a save of
    /// another build without decoding it. False when the bytes are not a save at all.
    /// </summary>
    public static bool TryReadCompatibility(ReadOnlySpan<byte> bytes, out SaveCompatibility compatibility)
    {
        var reader = new NetReader(bytes);
        var magic = reader.ReadUInt32();
        var version = reader.ReadInt32();
        var generator = reader.ReadInt32();
        var encoding = reader.ReadInt32();
        var read = ContentIdentity.TryRead(ref reader, out var content);
        compatibility = new SaveCompatibility(version, generator, encoding, content);
        return read && magic == Magic;
    }

    /// <summary>
    /// Decodes a save into a snapshot of exactly its counts. False, with the reason, for bytes that are not a
    /// save of this <see cref="Version"/>, that name more than <paramref name="limits"/> allow or more than they
    /// hold, or that are malformed in any other way. Never throws for what the bytes say, and takes no memory
    /// for a count before it has been checked.
    /// </summary>
    public static bool TryDecode(ReadOnlySpan<byte> bytes, SaveLimits limits, [NotNullWhen(true)] out WorldSnapshot? snapshot, out string error)
    {
        snapshot = null;
        if (bytes.Length > limits.MaxEncodedBytes)
        {
            error = "the save is larger than any world this build keeps";
            return false;
        }

        if (!TryReadCompatibility(bytes, out var compatibility))
        {
            error = "not a saved world";
            return false;
        }

        if (compatibility.SaveVersion != Version)
        {
            error = $"save layout {compatibility.SaveVersion}, this build reads {Version}";
            return false;
        }

        var reader = new NetReader(bytes[(16 + ContentIdentity.WireSize)..]);
        var idBytes = reader.ReadBytes(16);
        var worldId = idBytes.Length == 16 ? new Guid(idBytes) : Guid.Empty;
        string name;
        try
        {
            name = Utf8.GetString(reader.ReadBytes(reader.ReadByte()));
        }
        catch (DecoderFallbackException)
        {
            error = "the world's name is not text";
            return false;
        }

        var created = reader.ReadInt64();
        var seed = reader.ReadUInt64();
        var spawn = ReadSector(ref reader);

        int settingCount = reader.ReadByte();
        if (settingCount > WorldSettings.Capacity)
        {
            error = "too many world settings";
            return false;
        }

        var settingIds = new string[settingCount];
        Span<float> settingValues = stackalloc float[WorldSettings.Capacity];
        Span<char> idChars = stackalloc char[WorldSettingCatalog.MaxIdLength];
        for (var i = 0; i < settingCount; i++)
        {
            int length = reader.ReadByte();
            var raw = reader.ReadBytes(length);
            if (length is < 1 or > WorldSettingCatalog.MaxIdLength || raw.Length != length)
            {
                error = "a world setting's id is malformed";
                return false;
            }

            for (var c = 0; c < length; c++)
            {
                if (raw[c] is < (byte)' ' or > (byte)'~')
                {
                    error = "a world setting's id is malformed";
                    return false;
                }

                idChars[c] = (char)raw[c];
            }

            settingIds[i] = new string(idChars[..length]);
            settingValues[i] = reader.ReadSingle();
        }

        var nextTick = reader.ReadInt64();
        var captured = reader.ReadInt64();
        var nextOwner = reader.ReadUInt32();
        var nextEntity = reader.ReadUInt64();

        int designCount = reader.ReadByte();
        int drone = reader.ReadByte();
        int workDrone = reader.ReadByte();
        int starter = reader.ReadByte();
        var fleetBytes = reader.ReadBytes(reader.ReadByte());

        var owners = reader.ReadInt32();
        var hulls = reader.ReadInt32();
        var blocks = reader.ReadInt32();
        var losses = reader.ReadInt32();
        var tanks = reader.ReadInt32();
        var rocks = reader.ReadInt32();
        var charts = reader.ReadInt32();
        var observations = reader.ReadInt32();
        var cargoCount = reader.ReadInt32();
        var bayCount = reader.ReadInt32();
        var binCount = reader.ReadInt32();
        var cargoRules = SavedCargoRules.Read(ref reader);
        var freeCount = reader.ReadInt32();
        var nextContainer = reader.ReadUInt32();
        var editedRocks = reader.ReadInt32();
        var rockEdits = reader.ReadInt32();
        var droneScans = reader.ReadInt32();
        if (!reader.IsValid)
        {
            error = "the save ends inside its header";
            return false;
        }

        if (!ServerNames.TryNormalize(name, out var clean) || clean != name || worldId == Guid.Empty)
        {
            error = "the world's name or identity is malformed";
            return false;
        }

        // Every count against its limit and against the bytes left, before a single array is taken for it.
        if ((uint)freeCount > FreeContainers.Capacity || designCount < 1 || drone >= designCount || workDrone >= designCount || starter >= designCount
            || bayCount < 0 || bayCount > blocks || bayCount > (long)hulls * DroneBayRules.MaxBays
            || binCount < 0 || binCount > blocks || binCount > (long)hulls * OreBins.MaxBins
            || (uint)owners > (uint)limits.MaxOwners || (uint)hulls > (uint)limits.MaxHulls || (uint)blocks > (uint)limits.MaxBlocks
            || (uint)losses > (uint)blocks || (uint)tanks > (uint)blocks || (uint)rocks > (uint)limits.MaxRocks || charts < 0 || charts > limits.MaxCharts
            || observations < 0 || observations > limits.MaxModuleObservations
            || cargoCount < 0 || cargoCount > (long)hulls * BlockStateStore.MaxContainers
            || (uint)editedRocks > (uint)limits.MaxEditedRocks || (uint)rockEdits > (uint)limits.MaxRockEdits || editedRocks > rockEdits
            || droneScans < 0 || droneScans > limits.MaxDroneScans)
        {
            error = "the save names more than a world may hold";
            return false;
        }

        var promised = (long)designCount * (4 + SHA256.HashSizeInBytes) + (long)owners * OwnerBytes + (long)hulls * HullFixedBytes
            + (long)losses * sizeof(int) + (long)blocks * sizeof(float) + (long)tanks * sizeof(double) + (long)rocks * RockBytes + (long)charts * ChartBytes + (long)observations * ModuleObservationBytes + (long)cargoCount * CargoRecordBytes + (long)freeCount * FreeContainerBytes + (long)bayCount * BayBytes + (long)binCount * OreBinBytes
            + (long)editedRocks * EditedRockBytes + (long)rockEdits * RockEditCodec.ScrapeOnBytes + (long)droneScans * DroneScanCodec.MinBytes;
        if (promised > reader.Remaining)
        {
            error = "the save names more than it holds";
            return false;
        }

        var fleet = new int[fleetBytes.Length];
        for (var i = 0; i < fleet.Length; i++)
        {
            fleet[i] = fleetBytes[i];
            if (fleet[i] >= designCount)
            {
                error = "the starting fleet names a design the catalogue does not have";
                return false;
            }
        }

        var designs = new byte[designCount][];
        var hashes = new byte[designCount][];
        long catalogueBytes = 0;
        for (var i = 0; i < designCount; i++)
        {
            var length = reader.ReadInt32();
            var hash = reader.ReadBytes(SHA256.HashSizeInBytes);
            catalogueBytes += length;
            if (length < 1 || catalogueBytes > SaveLimits.MaxCatalogueBytes || length > reader.Remaining || hash.Length != SHA256.HashSizeInBytes)
            {
                error = "the design catalogue is malformed or too large";
                return false;
            }

            hashes[i] = hash.ToArray();
            designs[i] = reader.ReadBytes(length).ToArray();
        }

        var result = new WorldSnapshot(owners, hulls, blocks, rocks, charts, observations, editedRocks, rockEdits, droneScans)
        {
            Compatibility = compatibility,
            WorldId = worldId,
            Name = name,
            CreatedUnixMs = created,
            Seed = seed,
            SpawnSector = spawn,
            SettingIds = settingIds,
            SettingCount = settingCount,
            NextWorldTick = nextTick,
            CapturedUnixMs = captured,
            NextOwnerId = nextOwner,
            NextEntityId = nextEntity,
            Designs = designs,
            DesignHashes = hashes,
            DesignCount = designCount,
            DroneDesign = drone,
            WorkDroneDesign = workDrone,
            StarterDesign = starter,
            StartingFleet = fleet,
            OwnerCount = owners,
            HullCount = hulls,
            CargoRules = cargoRules,
            FreeContainerCount = freeCount,
            NextContainerId = nextContainer,
            RockCount = rocks,
            ChartCount = charts,
            ModuleObservationCount = observations,
        };
        settingValues[..settingCount].CopyTo(result.SettingValues);

        for (var i = 0; i < owners; i++)
        {
            ref var owner = ref result.Owners[i];
            owner.Id = reader.ReadUInt32();
            owner.Kind = (OwnerKind)reader.ReadByte();
            owner.Controlled = reader.ReadUInt64();
            var accountBytes = reader.ReadBytes(16);
            var length = reader.ReadByte();
            var authority = reader.ReadBytes(SavedAccount.MaxAuthorityBytes);
            if (!reader.IsValid || authority[length..].IndexOfAnyExcept((byte)0) >= 0)
            {
                error = "an account binding is truncated or not canonical";
                return false;
            }
            for (var j = 0; j < length; j++)
                if (authority[j] is < 33 or > 126)
                {
                    error = "an account authority is not ASCII";
                    return false;
                }
            owner.Account = new SavedAccount(length == 0 ? null : Encoding.ASCII.GetString(authority[..length]), new Guid(accountBytes));
        }
        if (!SavedOwner.Valid(result.Owners.AsSpan(0, owners), nextOwner))
        {
            error = "the saved owners do not hold together";
            return false;
        }

        for (var i = 0; i < hulls; i++)
        {
            ref var hull = ref result.Hulls[i];
            hull.Entity = reader.ReadUInt64();
            hull.Owner = reader.ReadUInt32();
            hull.Design = reader.ReadByte();
            var flags = reader.ReadByte();
            hull.EscapeDrone = (flags & HullEscapeDrone) != 0;
            hull.Cold = (flags & HullCold) != 0;
            hull.DamageTick = reader.ReadInt64();
            hull.WreckBorn = reader.ReadInt64();
            hull.WreckAge = reader.ReadInt64();
            var stateRead = TryReadState(ref reader, out hull.State);
            var order = reader.ReadByte();
            hull.Order = new HullOrder { Kind = (OrderKind)order, Target = ReadDouble3(ref reader) };
            hull.Visual.Version = reader.ReadUInt32();
            hull.Visual.Count = reader.ReadByte();
            if (flags > (HullEscapeDrone | HullCold) || !stateRead || order > (byte)OrderKind.Jump || hull.Visual.Count > VisualDamageState.Capacity || hull.Design >= designCount)
            {
                error = "a hull's record is malformed";
                return false;
            }

            for (var d = 0; d < hull.Visual.Count; d++)
                hull.Visual.Dents[d] = ReadDent(ref reader);
            hull.Visual.Spark.Sequence = reader.ReadUInt32();
            hull.Visual.Spark.Tick = reader.ReadInt64();
            hull.Visual.Spark.Contact = ReadDent(ref reader);
            hull.Blocks = reader.ReadInt32();
            hull.LossCount = reader.ReadInt32();
            hull.HitTotal = reader.ReadDouble();
            hull.BlockStart = result.BlockCount;
            hull.LossStart = result.LossCount;

            // Against what the header promised, so no hull can claim another's blocks or more than were allowed.
            if (hull.Blocks < 1 || hull.Blocks > blocks - result.BlockCount || (uint)hull.LossCount > (uint)hull.Blocks || hull.LossCount > losses - result.LossCount)
            {
                error = "a hull's blocks do not fit what the save promised";
                return false;
            }

            for (var b = 0; b < hull.LossCount; b++)
                result.Losses[result.LossCount++] = reader.ReadInt32();
            for (var b = 0; b < hull.Blocks; b++)
                result.HitPoints[result.BlockCount++] = reader.ReadSingle();
            hull.Tanks = reader.ReadInt32();
            hull.TankStart = result.TankCount;

            // A tank is one of the hull's blocks, and no hull can claim more tanks than the save promised.
            if ((uint)hull.Tanks > (uint)hull.Blocks || hull.Tanks > tanks - result.TankCount)
            {
                error = "a hull's tanks do not fit what the save promised";
                return false;
            }

            for (var t = 0; t < hull.Tanks; t++)
                result.TankFuel[result.TankCount++] = reader.ReadDouble();
            hull.CargoStart = result.CargoCount;
            hull.CargoCount = reader.ReadInt32();
            if ((uint)hull.CargoCount > BlockStateStore.MaxContainers || hull.CargoCount > cargoCount - result.CargoCount)
            { error = "a hull's cargo exceeds the saved bounds"; return false; }
            for (var c = 0; c < hull.CargoCount; c++)
            {
                var container = ReadCargo(ref reader);
                if (container.Rack < 0 || container.Size >= 8 || container.Resource >= Galaxy.MaxResources
                    || !double.IsFinite(container.Amount) || container.Amount < 0
                    || (container.Resource < 0 && container.Amount != 0) || !float.IsFinite(container.Hull) || container.Hull <= 0)
                { error = "a saved cargo record is malformed"; return false; }
                result.Cargo[result.CargoCount++] = container;
            }
            hull.BayStart = result.BayCount;
            hull.Bays = reader.ReadInt32();
            if ((uint)hull.Bays > DroneBayRules.MaxBays || hull.Bays > hull.Blocks || hull.Bays > bayCount - result.BayCount)
            { error = "a hull's drone bays exceed the saved bounds"; return false; }
            for (var b = 0; b < hull.Bays; b++)
            {
                result.BayStocked[result.BayCount] = reader.ReadByte();
                result.BayRebuild[result.BayCount++] = reader.ReadInt32();
            }
            var autoPickup = reader.ReadByte();
            if (autoPickup > 1 || (autoPickup == 1 && hull.Bays == 0))
            { error = "a hull's auto pickup is set without a drone bay"; return false; }
            hull.AutoPickup = autoPickup == 1;
            var pickUpOres = reader.ReadByte();
            if (pickUpOres > 1 || (pickUpOres == 1 && hull.Bays == 0))
            { error = "a hull's ore pickup is set without a drone bay"; return false; }
            hull.PickUpOres = pickUpOres == 1;
            hull.BinStart = result.BinCount;
            hull.Bins = reader.ReadInt32();
            if ((uint)hull.Bins > OreBins.MaxBins || hull.Bins > hull.Blocks || hull.Bins > binCount - result.BinCount)
            { error = "a hull's ore bins exceed the saved bounds"; return false; }
            for (var b = 0; b < hull.Bins; b++)
            {
                // Structure only: what a bin of this hull's design may hold is the server's to judge at restore.
                var bin = OreBinsMessage.ReadRecord(ref reader);
                if (bin.Kg == 0 ? bin.Resource != -1 || bin.Grade != 0
                    : !(bin.Kg > 0) || !double.IsFinite(bin.Kg) || bin.Resource < 0 || bin.Resource >= Galaxy.MaxResources || !(bin.Grade > 0 && bin.Grade <= 1))
                { error = "a saved ore bin is malformed"; return false; }
                result.OreBins[result.BinCount++] = bin;
            }
            if (!TryReadRams(ref reader, result, ref hull))
            { error = "a hull's rams are malformed"; return false; }
            if (!reader.IsValid)
            {
                error = "the save ends inside a hull";
                return false;
            }
        }

        for (var i = 0; i < rocks; i++)
        {
            ref var rock = ref result.Rocks[i];
            rock.Rock = new RockRef(ReadSector(ref reader), reader.ReadInt32());
            rock.Offset = ReadVector3(ref reader);
            rock.Velocity = ReadVector3(ref reader);
            rock.StartTick = reader.ReadInt64();
        }

        var chartKeys = new HashSet<(uint, SectorCoord)>();
        var chartCounts = new Dictionary<uint, int>();
        for (var i = 0; i < charts; i++)
        {
            var chart = new SectorChart(reader.ReadUInt32(), ReadSector(ref reader), reader.ReadInt64());
            var known = false;
            foreach (var owner in result.Owners) known |= owner.Id == chart.Owner;
            chartCounts.TryGetValue(chart.Owner, out var ownerCharts);
            if (!known || chart.RecordedTick < 0 || chart.RecordedTick >= nextTick
                || !chartKeys.Add((chart.Owner, chart.Sector)) || ownerCharts >= ushort.MaxValue)
            {
                error = "the saved charts have invalid owners, sectors or survey times";
                return false;
            }
            chartCounts[chart.Owner] = ownerCharts + 1;
            result.Charts[i] = chart;
        }

        var observationKeys = new HashSet<(uint, ModuleFamily, SectorCoord, int)>();
        var observationCounts = new Dictionary<uint, int>();
        for (var i = 0; i < observations; i++)
        {
            if (!ReadModule(ref reader, out var record))
            { error = "invalid saved module observation"; return false; }
            var known = false;
            foreach (var owner in result.Owners) known |= owner.Id == record.Owner;
            observationCounts.TryGetValue(record.Owner, out var owned);
            if (!known || record.RecordedTick >= nextTick || owned >= ModuleScanRules.KnowledgePerOwner
                || !observationKeys.Add((record.Owner, record.Family, record.Sector, record.Index)))
            { error = "invalid module observation owner, key or time"; return false; }
            observationCounts[record.Owner] = owned + 1;
            result.ModuleObservations[i] = record;
        }

        for (var i = 0; i < freeCount; i++)
        {
            var c = ReadFreeContainer(ref reader);
            if (!reader.IsValid || !ValidFreeContainer(c, cargoRules, nextTick, nextContainer))
            { error = "invalid saved free container"; return false; }
            for (var j = 0; j < i; j++)
                if (result.FreeContainers[j].Id == c.Id) { error = "duplicate free container identity"; return false; }
            if (c.ClaimOwner != 0)
            {
                var known = false;
                for (var o = 0; o < owners; o++) if (result.Owners[o].Id == c.ClaimOwner) { known = true; break; }
                if (!known) { error = "unknown container claim owner"; return false; }
            }
            result.FreeContainers[i] = c;
        }

        if (!ReadRockEdits(ref reader, result, editedRocks, rockEdits))
        {
            error = "invalid saved rock edits";
            return false;
        }

        if (!ReadMining(ref reader, result, nextTick, out error)) return false;

        // Drone scans: structure, a known owner, a time before the save, each rock once per owner, and no more an
        // owner than the server keeps. Whether the rock and its resources exist is the server's to judge at restore.
        for (var i = 0; i < droneScans; i++)
        {
            if (!DroneScanCodec.Read(ref reader, out result.DroneScans[i]))
            { error = "invalid saved drone scan"; return false; }
            ref readonly var scan = ref result.DroneScans[i];
            var known = false;
            foreach (var owner in result.Owners) known |= owner.Id == scan.Owner;
            var owned = 0;
            for (var j = 0; j < i; j++)
            {
                ref readonly var other = ref result.DroneScans[j];
                if (other.Owner != scan.Owner) continue;
                owned++;
                if (other.Sector == scan.Sector && other.Index == scan.Index) known = false;
            }
            if (!known || scan.RecordedTick >= nextTick || owned >= DroneScanRecordRules.KnowledgePerOwner)
            { error = "invalid drone scan owner, rock or time"; return false; }
        }
        result.DroneScanCount = droneScans;

        if (!reader.IsValid || reader.Remaining != 0 || result.BlockCount != blocks || result.LossCount != losses || result.TankCount != tanks || result.CargoCount != cargoCount || result.BayCount != bayCount)
        {
            error = "the save's records do not add up to what it promised";
            return false;
        }

        snapshot = result;
        error = "";
        return true;
    }

    private static void Write(ref NetWriter writer, in HullState state)
    {
        Write(ref writer, state.Position);
        Write(ref writer, state.Velocity);
        writer.WriteSingle(state.Orientation.X);
        writer.WriteSingle(state.Orientation.Y);
        writer.WriteSingle(state.Orientation.Z);
        writer.WriteSingle(state.Orientation.W);
        Write(ref writer, state.AngularVelocity);
        writer.WriteSingle(state.Heat);
        writer.WriteByte((byte)((state.BoostLocked ? 1 : 0) | (state.Boosting ? 2 : 0) | (state.ShieldOffline ? 4 : 0)));
        writer.WriteSingle(state.Energy);
        writer.WriteByte((byte)state.Thrust.X);
        writer.WriteByte((byte)state.Thrust.Y);
        writer.WriteByte((byte)state.Thrust.Z);
        writer.WriteByte(state.Thrust.Flags);
        writer.WriteSingle(state.Shield);
        writer.WriteSingle(state.Hull);
        writer.WriteSingle(state.ShieldCooldown);
        writer.WriteByte(state.ShieldHit.Serial);
        writer.WriteByte(state.ShieldHit.Strength);
        writer.WriteByte((byte)state.ShieldHit.X);
        writer.WriteByte((byte)state.ShieldHit.Y);
        writer.WriteByte((byte)state.ShieldHit.Z);
        writer.WriteByte(state.ShieldHit.AgeTicks);
        writer.WriteByte(state.ShieldChangeTicks);
        writer.WriteByte((byte)state.Jump);
        writer.WriteSingle(state.JumpTimer);
        writer.WriteSingle(state.JumpCalculation);
        writer.WriteSingle(state.JumpTunnelSeconds);
        writer.WriteDouble(state.JumpTunnelElapsed);
    }

    /// <summary>Reads a motion state. False for flags, thrust bits or a jump stage that no state has; numbers are judged at restore.</summary>
    private static bool TryReadState(ref NetReader reader, out HullState state)
    {
        state = default;
        state.Position = ReadDouble3(ref reader);
        state.Velocity = ReadVector3(ref reader);
        state.Orientation = new Quaternion(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        state.AngularVelocity = ReadVector3(ref reader);
        state.Heat = reader.ReadSingle();
        var flags = reader.ReadByte();
        state.BoostLocked = (flags & 1) != 0;
        state.Boosting = (flags & 2) != 0;
        state.ShieldOffline = (flags & 4) != 0;
        state.Energy = reader.ReadSingle();
        state.Thrust = new ThrustState { X = (sbyte)reader.ReadByte(), Y = (sbyte)reader.ReadByte(), Z = (sbyte)reader.ReadByte(), Flags = reader.ReadByte() };
        state.Shield = reader.ReadSingle();
        state.Hull = reader.ReadSingle();
        state.ShieldCooldown = reader.ReadSingle();
        state.ShieldHit.Serial = reader.ReadByte();
        state.ShieldHit.Strength = reader.ReadByte();
        state.ShieldHit.X = (sbyte)reader.ReadByte();
        state.ShieldHit.Y = (sbyte)reader.ReadByte();
        state.ShieldHit.Z = (sbyte)reader.ReadByte();
        state.ShieldHit.AgeTicks = reader.ReadByte();
        state.ShieldChangeTicks = reader.ReadByte();
        var jump = reader.ReadByte();
        state.Jump = (JumpPhase)jump;
        state.JumpTimer = reader.ReadSingle();
        state.JumpCalculation = reader.ReadSingle();
        state.JumpTunnelSeconds = reader.ReadSingle();
        state.JumpTunnelElapsed = reader.ReadDouble();
        return flags <= 7 && jump <= (byte)JumpPhase.Arrive && state.Thrust.IsValid;
    }

    private static void Write(ref NetWriter writer, in DentProfile dent)
    {
        writer.WriteInt32(dent.Block);
        writer.WriteByte(dent.Face);
        writer.WriteByte(dent.Depth);
        writer.WriteUInt16(dent.U);
        writer.WriteUInt16(dent.V);
    }

    private static DentProfile ReadDent(ref NetReader reader) =>
        new()
        {
            Block = reader.ReadInt32(),
            Face = reader.ReadByte(),
            Depth = reader.ReadByte(),
            U = reader.ReadUInt16(),
            V = reader.ReadUInt16(),
        };

    private static void Write(ref NetWriter writer, SectorCoord sector)
    {
        writer.WriteInt32(sector.X);
        writer.WriteInt32(sector.Y);
        writer.WriteInt32(sector.Z);
    }

    private static SectorCoord ReadSector(ref NetReader reader) => new(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());

    private static void Write(ref NetWriter writer, Double3 value)
    {
        writer.WriteDouble(value.X);
        writer.WriteDouble(value.Y);
        writer.WriteDouble(value.Z);
    }

    private static Double3 ReadDouble3(ref NetReader reader) => new(reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble());

    private static void Write(ref NetWriter writer, Vector3 value)
    {
        writer.WriteSingle(value.X);
        writer.WriteSingle(value.Y);
        writer.WriteSingle(value.Z);
    }

    private static Vector3 ReadVector3(ref NetReader reader) => new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
}
