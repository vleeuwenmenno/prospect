using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Prospect.Game.World;

/// <summary>Versioned canonical design data. Only catalogue names and box geometry cross this boundary.</summary>
internal static class DesignBytes
{
    /// <summary>
    /// Version 3 added each block's facing, one byte after its shape. Version 4 adds the parts mounted on block
    /// faces after the blocks: a count, then for each its type, parent block, face and place on the face, in the
    /// order of <see cref="FaceMounts.Compare"/>. Version 5 adds each mount's action group, one byte after its place.
    /// Version 6 adds each mount's size (<see cref="DesignMount.Size"/>), one byte after its group.
    /// Version 7 gives each block's place in quarter cells (<see cref="GridPoint"/>): three integers as before, four
    /// times what they were for a block on a whole cell. A block's size stays whole cells.
    /// </summary>
    internal const int Version = 7;

    /// <summary>
    /// What a part ship's design starts with, where a block design has <see cref="Version"/>: a number no block
    /// encoding has had or will have. After it come the name, the class and the colour as a block design has them,
    /// then the length of the tree's records and the records themselves (<see cref="PartBytes.Encode"/>), which name
    /// each part by its place in the shared part catalogue. The next part encoding is -2.
    /// </summary>
    internal const int PartsVersion = -1;

    /// <summary>
    /// What a saved world writes down of how its designs are encoded (<c>SaveCompatibility.DesignEncoding</c>): the
    /// block encoding's <see cref="Version"/>, the part encoding's number and the version of the tree's records
    /// (<see cref="PartBytes.Version"/>), each in a byte or more of its own. A saved catalogue holds designs of both
    /// kinds, so a change to any of the three makes an older world one of another version, refused before a design
    /// of it is read.
    /// </summary>
    internal const int SaveEncoding = Version | (-PartsVersion << 8) | (PartBytes.Version << 16);

    /// <summary>The fewest bytes a mount takes: a one-byte name with its length, the parent, the face, two positions, the group and the size.</summary>
    private const int MinMountBytes = 2 + 4 + 1 + 2 + 2 + 1 + 1;

    /// <summary>The fewest bytes a block takes: a one-byte name with its length, six integers, a shape and a facing.</summary>
    private const int MinBlockBytes = 2 + 24 + 1 + 1;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>A part ship's bytes from what its design is made of. Its stand-in blocks are worked out from its tree and never travel.</summary>
    internal static byte[] EncodeParts(string name, HullClass kind, System.Numerics.Vector3 color, PartTree tree)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Utf8, leaveOpen: true);
        var records = PartBytes.Encode(tree, out _);
        writer.Write(PartsVersion);
        Text(writer, name);
        writer.Write((byte)kind);
        writer.Write(color.X); writer.Write(color.Y); writer.Write(color.Z);
        writer.Write(records.Length);
        writer.Write(records);
        return stream.ToArray();
    }

    internal static byte[] Encode(HullDesign design)
    {
        if (design.Parts is { } tree) return EncodeParts(design.Name, design.Class, design.Color, tree);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Utf8, leaveOpen: true);
        writer.Write(Version);
        Text(writer, design.Name);
        writer.Write((byte)design.Class);
        writer.Write(design.BlockSize);
        writer.Write(design.Color.X); writer.Write(design.Color.Y); writer.Write(design.Color.Z);
        writer.Write(design.BlockCount);
        foreach (ref readonly var box in design.Boxes)
        {
            Text(writer, box.Type.Id);
            writer.Write(box.At.X4); writer.Write(box.At.Y4); writer.Write(box.At.Z4);
            writer.Write(box.Size.X); writer.Write(box.Size.Y); writer.Write(box.Size.Z); writer.Write((byte)box.Shape); writer.Write((byte)box.Facing);
        }
        writer.Write(design.Mounts.Length);
        foreach (ref readonly var mount in design.Mounts)
        {
            Text(writer, mount.Type.Id);
            writer.Write(mount.Parent); writer.Write((byte)mount.Face); writer.Write(checked((ushort)mount.U)); writer.Write(checked((ushort)mount.V)); writer.Write(mount.Group); writer.Write(mount.Size);
        }
        return stream.ToArray();
    }

    /// <summary>
    /// The one way bytes become a design: checked against their hash and the limits, read, built, and refused
    /// unless encoding the result gives the very bytes back. Throws <see cref="InvalidDataException"/> for anything
    /// else; run it on a worker. A part ship's design is taken only when <paramref name="parts"/> says so: from a
    /// server's own catalogue, as a client is sent it or a saved world kept it, and from a player's upload only for
    /// a hull that is itself a ship of parts. All of them pass the same checks here.
    /// </summary>
    internal static HullDesign Decode(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> hash, GameContent content, bool parts = false)
    {
        if (bytes.Length > content.BlockTransfers.MaxBytes || hash.Length != SHA256.HashSizeInBytes)
            throw new InvalidDataException("Design exceeds transfer bounds.");
        Span<byte> actual = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(bytes, actual);
        if (!actual.SequenceEqual(hash)) throw new InvalidDataException("Design hash mismatch.");
        var reader = new Reader(bytes);
        var version = reader.Int();
        if (version == PartsVersion && parts) return DecodeParts(ref reader, bytes, content);
        if (version != Version) throw new InvalidDataException("Unknown design encoding.");
        var name = reader.Text();
        var kind = (HullClass)reader.Byte();
        if (!Enum.IsDefined(kind)) throw new InvalidDataException("Unknown hull class.");
        var size = reader.Float();
        var color = new System.Numerics.Vector3(reader.Float(), reader.Float(), reader.Float());
        var count = reader.Int();
        // Keep live geometry admission separate from the wire's representation.
        if (count < 1 || count > content.Blocks.Limits.MaxBlocks || count > reader.Left / MinBlockBytes)
            throw new InvalidDataException("Design block count exceeds live admission bounds.");
        GeometryAdmission.Count(count, content.Blocks.Limits);
        var boxes = new DesignBox[count];
        for (var i = 0; i < count; i++)
        {
            var type = content.Blocks.Get(reader.Text());
            var at = GridPoint.Quarters(reader.Int(), reader.Int(), reader.Int());
            var extent = new GridSize(reader.Int(), reader.Int(), reader.Int());
            var shape = (BlockShape)reader.Byte();
            var facing = (BlockFacing)reader.Byte();
            if (!Facings.IsValid(facing)) throw new InvalidDataException("Unknown block facing.");
            boxes[i] = new DesignBox(at, extent, type, shape, facing);
        }
        var mountCount = reader.Int();
        if (mountCount < 0 || mountCount > content.Blocks.Limits.MaxMounts || mountCount > reader.Left / MinMountBytes)
            throw new InvalidDataException("Design mount count exceeds live admission bounds.");
        var mounts = new DesignMount[mountCount];
        for (var i = 0; i < mountCount; i++)
        {
            var type = content.Blocks.Get(reader.Text());
            var parent = reader.Int();
            var face = (BlockFacing)reader.Byte();
            if (!Facings.IsValid(face)) throw new InvalidDataException("Unknown mount face.");
            var u = reader.UShort();
            var v = reader.UShort();
            var group = reader.Byte();
            if (!ActionGroups.Allowed(type, group)) throw new InvalidDataException("A mount's action group is not one its part may have.");
            var units = reader.Byte();
            if (!FaceMounts.SizeAllowed(type, units)) throw new InvalidDataException("A mount's size is not one its part is made in.");
            mounts[i] = new DesignMount(parent, face, u, v, type, group, units);
        }
        if (reader.Left != 0) throw new InvalidDataException("Trailing design bytes.");
        // Checked before the design is evaluated or its shield built: it costs one pass over the boxes.
        BoxDesign.RequireOneDriveKind(boxes, "received design");
        BoxDesign.RequireOneLocatorKind(mounts, "received design");
        // The design puts its mounts in order; bytes that list them in another are refused below as noncanonical.
        var design = HullDesign.Of(new BoxDesign(name, size, boxes, content.Blocks.Limits, "received design", kind, color, mounts), content.Rules);
        GeometryAdmission.Validate(design, content.Blocks.Limits);
        // Re-encoding prevents alternate encodings from naming the same accepted data differently.
        if (!Encode(design).AsSpan().SequenceEqual(bytes)) throw new InvalidDataException("Noncanonical design bytes.");
        // What a hull can do is not a condition: one without thrust, torque or power is built, and lies still,
        // does not turn or has nothing to run on. Only figures that are no numbers are refused.
        ValidateFigures(design.Flight);
        ValidateFigures(design.Stats);
        foreach (var points in design.IntactHitPoints)
            if (!float.IsFinite(points)) throw new InvalidDataException("Nonfinite block hit points.");
        return design;
    }

    // A part ship: its tree goes through the part rules' own decoder, which checks the catalogue's limits, every
    // join and the canonical order of the records. The design is then built as any part ship is, which is where
    // the tree is admitted as a hull (PartAdmission: parts, tanks, nozzles, no part inside another). The work is
    // bounded before any of it starts: the bytes by the transfer limit above, the parts and their boxes by the
    // catalogue's limits in the tree's decoder, and the overlap test by the boxes.
    private static HullDesign DecodeParts(ref Reader reader, ReadOnlySpan<byte> bytes, GameContent content)
    {
        var name = reader.Text();
        var kind = (HullClass)reader.Byte();
        if (!Enum.IsDefined(kind)) throw new InvalidDataException("Unknown hull class.");
        var color = new System.Numerics.Vector3(reader.Float(), reader.Float(), reader.Float());
        var length = reader.Int();
        if (length < 0 || length != reader.Left) throw new InvalidDataException("A part design's records do not fill its bytes.");
        var records = reader.Rest();
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(records, digest);
        if (!PartBytes.TryDecode(content.Parts, records, digest, out var tree, out var error))
            throw new InvalidDataException($"Part design: {error}");
        var design = HullDesign.OfParts(name, kind, color, tree!, content.Rules, content.Blocks.Limits, "received design");
        if (!Encode(design).AsSpan().SequenceEqual(bytes)) throw new InvalidDataException("Noncanonical design bytes.");
        ValidateFigures(design.Flight);
        ValidateFigures(design.Stats);
        foreach (var points in design.IntactHitPoints)
            if (!float.IsFinite(points)) throw new InvalidDataException("Nonfinite block hit points.");
        return design;
    }

    private static void ValidateFigures<T>(T value) where T : struct
    {
        // This runs only on the decode worker, never on the simulation or render thread.
        foreach (var field in typeof(T).GetFields())
        {
            var item = field.GetValue(value);
            if (item is float f && !float.IsFinite(f) || item is double d && !double.IsFinite(d)
                || item is System.Numerics.Vector3 v && (!float.IsFinite(v.X) || !float.IsFinite(v.Y) || !float.IsFinite(v.Z))
                || item is ThrustTable table && !table.IsFinite || item is FuelTanks tanks && !tanks.IsFinite
                || item is DirectionFigures figures && !figures.IsFinite)
                throw new InvalidDataException("Nonfinite design figures.");
        }
    }

    private static void Text(BinaryWriter writer, string text)
    {
        var bytes = Utf8.GetBytes(text);
        if (bytes.Length is 0 or > 255) throw new InvalidDataException("Design text must contain 1..255 UTF-8 bytes.");
        writer.Write((byte)bytes.Length); writer.Write(bytes);
    }

    private ref struct Reader(ReadOnlySpan<byte> bytes)
    {
        private ReadOnlySpan<byte> _bytes = bytes;
        internal int Left => _bytes.Length;
        private ReadOnlySpan<byte> Take(int count)
        {
            if (count > _bytes.Length) throw new InvalidDataException("Truncated design.");
            var result = _bytes[..count]; _bytes = _bytes[count..]; return result;
        }
        internal byte Byte() => Take(1)[0];
        internal ReadOnlySpan<byte> Rest() => Take(_bytes.Length);
        internal int Int() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        internal ushort UShort() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
        internal float Float()
        {
            var value = BitConverter.Int32BitsToSingle(Int());
            if (!float.IsFinite(value)) throw new InvalidDataException("Nonfinite design number.");
            return value;
        }
        internal string Text()
        {
            var count = Byte();
            if (count == 0) throw new InvalidDataException("Empty design text.");
            try { return Utf8.GetString(Take(count)); }
            catch (DecoderFallbackException error) { throw new InvalidDataException("Invalid design UTF-8.", error); }
        }
    }
}
