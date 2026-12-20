using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Prospect.Game.World;

/// <summary>Versioned canonical design data: a ship's name, class, colour and tree of parts.</summary>
internal static class DesignBytes
{
    /// <summary>
    /// What every design's bytes start with: the encoding's number. After it come the name, the class and the colour,
    /// then the length of the tree's records and the records themselves (<see cref="PartBytes.Encode"/>), which name
    /// each part by its place in the shared part catalogue. -1 was the first encoding of a ship of parts, when ships
    /// of blocks had positive numbers; -2 is the first with no other kind beside it. The next encoding is -3.
    /// </summary>
    internal const int Version = -2;

    /// <summary>
    /// What a saved world writes down of how its designs are encoded (<c>SaveCompatibility.DesignEncoding</c>): this
    /// encoding's number and the version of the tree's records (<see cref="PartBytes.Version"/>), each in a byte of
    /// its own. A change to either makes an older world one of another version, refused before a design of it is read.
    /// </summary>
    internal const int SaveEncoding = -Version | (PartBytes.Version << 8);

    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>A ship's bytes from what its design is made of. Its stand-in blocks are worked out from its tree and never travel.</summary>
    internal static byte[] Encode(string name, HullClass kind, System.Numerics.Vector3 color, PartTree tree)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Utf8, leaveOpen: true);
        var records = PartBytes.Encode(tree, out _);
        writer.Write(Version);
        Text(writer, name);
        writer.Write((byte)kind);
        writer.Write(color.X); writer.Write(color.Y); writer.Write(color.Z);
        writer.Write(records.Length);
        writer.Write(records);
        return stream.ToArray();
    }

    /// <summary>A design's bytes.</summary>
    internal static byte[] Encode(HullDesign design) => Encode(design.Name, design.Class, design.Color, design.Parts);

    /// <summary>
    /// The one way bytes become a design: checked against their hash and the limits, read, built, and refused
    /// unless encoding the result gives the very bytes back. Throws <see cref="InvalidDataException"/> for anything
    /// else; run it on a worker. The tree goes through the part rules' own decoder, which checks the catalogue's
    /// limits, every join and the canonical order of the records. The design is then built as any ship is, which is
    /// where the tree is admitted as a hull (PartAdmission: parts, tanks, nozzles, no part inside another). The work
    /// is bounded before any of it starts: the bytes by the transfer limit, the parts and their boxes by the
    /// catalogue's limits in the tree's decoder, and the overlap test by the boxes.
    /// </summary>
    internal static HullDesign Decode(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> hash, GameContent content)
    {
        if (bytes.Length > content.BlockTransfers.MaxBytes || hash.Length != SHA256.HashSizeInBytes)
            throw new InvalidDataException("Design exceeds transfer bounds.");
        Span<byte> actual = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(bytes, actual);
        if (!actual.SequenceEqual(hash)) throw new InvalidDataException("Design hash mismatch.");
        var reader = new Reader(bytes);
        if (reader.Int() != Version) throw new InvalidDataException("Unknown design encoding.");
        var name = reader.Text();
        var kind = (HullClass)reader.Byte();
        if (!Enum.IsDefined(kind)) throw new InvalidDataException("Unknown hull class.");
        var color = new System.Numerics.Vector3(reader.Float(), reader.Float(), reader.Float());
        var length = reader.Int();
        if (length < 0 || length != reader.Left) throw new InvalidDataException("A design's records do not fill its bytes.");
        var records = reader.Rest();
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(records, digest);
        if (!PartBytes.TryDecode(content.Parts, records, digest, out var tree, out var error))
            throw new InvalidDataException($"Part design: {error}");
        var design = HullDesign.OfParts(name, kind, color, tree!, content.Rules, content.ShipRules.Limits, "received design");
        if (!Encode(design).AsSpan().SequenceEqual(bytes)) throw new InvalidDataException("Noncanonical design bytes.");
        // What a hull can do is not a condition: one without thrust, torque or power is built, and lies still,
        // does not turn or has nothing to run on. Only figures that are no numbers are refused.
        ValidateFigures(design.Flight);
        ValidateFigures(design.Stats);
        foreach (var points in design.IntactHitPoints)
            if (!float.IsFinite(points)) throw new InvalidDataException("Nonfinite hit points.");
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
