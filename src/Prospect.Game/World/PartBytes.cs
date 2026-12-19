using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace Prospect.Game.World;

/// <summary>Standalone design files and canonical little-endian tree records under a shared part catalogue.</summary>
public static class PartBytes
{
    /// <summary>
    /// The version of a design file and of the tree's canonical records. A saved world names it
    /// (<see cref="DesignBytes.SaveEncoding"/>). Version 2 adds each part's choices for its options
    /// (<see cref="PartOption"/>): four bytes at the end of a record, <c>options</c> in a file.
    /// Version 3 reserves parent indices after the authored nodes for box faces.
    /// </summary>
    internal const int Version = 3;

    /// <summary>
    /// The design file version before parts had options. Such a file is still read, every part with its options'
    /// first choices; records of that version are not, on the wire or in a saved world.
    /// </summary>
    internal const int FileWithoutOptions = 1;
    private const ushort None = ushort.MaxValue;
    private const int Header = 8;
    private const int Record = 28;

    private sealed record Design(int Version, PartInstance[] Parts);

    internal static int Length(int count) => Header + Record * count;

    /// <summary>Writes readable type, class and interface identifiers.</summary>
    public static byte[] ToJson(PartTree tree) =>
        JsonSerializer.SerializeToUtf8Bytes(new Design(Version, tree.Parts.ToArray()), PartCatalog.Json);

    /// <summary>Reads a bounded UTF-8 design file and applies the same rules as a draft.</summary>
    public static bool TryJson(PartCatalog catalog, ReadOnlySpan<byte> json, out PartTree? tree, out string error)
    {
        tree = null;
        error = "Design file too large.";
        if (json.Length > catalog.Limits.MaxJsonBytes) return false;
        try
        {
            var design = JsonSerializer.Deserialize<Design>(json, PartCatalog.Json);
            error = "Missing design or unknown part file version.";
            if (design is not { Version: Version or 2 or FileWithoutOptions } || design.Parts is null) return false;
            error = "A part file of version 1 has no options.";
            if (design.Version == FileWithoutOptions && Array.Exists(design.Parts, part => part.Options.Count != 0)) return false;
            error = "A box face needs design file version 3.";
            if (design.Version < Version && Array.Exists(design.Parts, part =>
                part.Join.On?.StartsWith("face:", StringComparison.Ordinal) == true)) return false;
            return PartRules.TryCreate(catalog, design.Parts, out tree, out error);
        }
        catch (JsonException e)
        {
            error = e.Message;
            return false;
        }
    }

    /// <summary>Encodes choices only. Size is implicit in the definition ordinal and kind in the parent node.</summary>
    public static byte[] Encode(PartTree tree, out byte[] hash)
    {
        using var stream = new MemoryStream(Length(tree.Parts.Length));
        using var writer = new BinaryWriter(stream);
        writer.Write((ushort)Version);
        writer.Write((ushort)tree.Parts.Length);
        writer.Write(tree.BoxCount);
        int index = 0;
        foreach (var p in tree.Parts)
        {
            var type = tree.Catalog.Index(p.Type, p.Size);
            writer.Write((ushort)type);
            writer.Write(p.Parent < 0 ? None : (ushort)p.Parent);
            writer.Write(p.Join.On == null ? None : (ushort)tree.Resolved[p.Parent].Definition.TargetIndex(p.Join.On));
            writer.Write(p.Join.Using == null ? None : (ushort)tree.Catalog.Parts[type].Index(p.Join.Using));
            writer.Write((ushort)p.Steps);
            writer.Write((ushort)p.Join.Angles.X);
            writer.Write((ushort)p.Join.Angles.Y);
            writer.Write((ushort)p.Join.Angles.Z);
            writer.Write(p.Join.U);
            writer.Write(p.Join.V);
            writer.Write(tree.Resolved[index++].Options);
        }
        var bytes = stream.ToArray();
        hash = SHA256.HashData(bytes);
        return bytes;
    }

    /// <summary>Checks the digest, admission bounds, expanded count and exact canonical encoding.</summary>
    public static bool TryDecode(PartCatalog catalog, ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> hash,
        out PartTree? tree, out string error)
    {
        tree = null;
        error = "Invalid part design header.";
        if (bytes.Length < Header || bytes.Length > catalog.Limits.MaxBytes || Word(bytes) != Version) return false;
        int count = Word(bytes[2..]);
        int boxes = BinaryPrimitives.ReadInt32LittleEndian(bytes[4..]);
        if (count == 0 || count > catalog.Limits.MaxParts || bytes.Length != Length(count) ||
            boxes < count || boxes > catalog.Limits.MaxBoxes) return false;
        error = "Design hash mismatch.";
        if (!hash.SequenceEqual(SHA256.HashData(bytes))) return false;

        var input = new PartInstance[count];
        for (int i = 0; i < count; i++)
        {
            var r = bytes.Slice(Header + i * Record, Record);
            int type = Word(r), parent = Word(r[2..]), on = Word(r[4..]), face = Word(r[6..]);
            error = $"Part {i}: invalid catalogue or parent index.";
            if (type >= catalog.Parts.Length || (i == 0 ? parent != None || on != None : parent >= i)) return false;
            var def = catalog.Parts[type];
            string? node = null;
            if (on != None)
            {
                var host = catalog.Parts[Word(bytes[(Header + Record * parent)..])];
                if (on >= host.TargetCount) return false;
                node = host.TargetId(on);
            }
            if (face != None && face >= def.Nodes.Length) return false;
            var angles = new PartAngles(Word(r[10..]), Word(r[12..]), Word(r[14..]));
            var join = new PartAttachment(node, face == None ? null : def.Nodes[face].Id, angles,
                BinaryPrimitives.ReadInt32LittleEndian(r[16..]), BinaryPrimitives.ReadInt32LittleEndian(r[20..]));
            error = $"Part {i}: a choice its options do not offer.";
            if (!def.TryChoices(BinaryPrimitives.ReadUInt32LittleEndian(r[24..]), out var choices)) return false;
            input[i] = new(def.Id, def.Size, Word(r[8..]), parent == None ? -1 : parent, join, choices);
        }
        if (!PartRules.TryCreate(catalog, input, out var result, out error)) return false;
        error = "Noncanonical part order or incorrect collider count.";
        if (result!.BoxCount != boxes || !bytes.SequenceEqual(Encode(result, out _))) return false;
        tree = result;
        error = "";
        return true;
    }

    private static ushort Word(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt16LittleEndian(data);
}
