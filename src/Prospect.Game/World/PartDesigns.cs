using System.Buffers.Binary;
using System.Numerics;

namespace Prospect.Game.World;

/// <summary>
/// A ship of parts as the bytes a server is sent: what the Part workshop makes of its tree when the player applies
/// it. The server takes nothing of these on trust; they pass <see cref="DesignBytes.Decode"/> there, which builds
/// the design and refuses bytes that do not encode it exactly.
/// </summary>
public static class PartDesigns
{
    /// <summary>The bytes before a part design's records with no name: the encoding, the name's length, class, colour and the records' length.</summary>
    private const int Unnamed = 4 + 1 + 1 + 12 + 4;

    /// <summary>The longest name a design has, in UTF-8 bytes.</summary>
    private const int LongestName = 255;

    /// <summary>
    /// The most bytes a part design the catalogue admits can be: the longest name and as many records as the
    /// catalogue's part limit (<c>maxParts</c>) and record bytes (<c>maxBytes</c>) both allow. 3,869 for the shipped
    /// catalogue: 277 bytes of header and 128 records of 28 bytes after an 8-byte count. A server's editor rules may
    /// allow less (<see cref="EditorRules.PartDesignBytes"/>), never more.
    /// </summary>
    public static int MaxBytes(PartCatalog catalog) => MaxBytes(catalog, LongestName);

    /// <summary>
    /// The most bytes a part design the catalogue admits can be with a name of this many UTF-8 bytes: what an upload
    /// is held to once its name's length is known, so it carries no record the catalogue would refuse.
    /// </summary>
    public static int MaxBytes(PartCatalog catalog, int nameBytes) =>
        Unnamed + nameBytes + Math.Min(catalog.Limits.MaxBytes, PartBytes.Length(catalog.Limits.MaxParts));

    /// <summary>Where a part design's bytes say how long its name is: the byte after the encoding.</summary>
    public const int NameLengthAt = 4;

    /// <summary>The bytes a part design with this name and this many parts is, without encoding it.</summary>
    public static int Length(string name, int parts) => Unnamed + System.Text.Encoding.UTF8.GetByteCount(name) + PartBytes.Length(parts);

    /// <summary>
    /// The canonical bytes of a part design with this name, class, colour and tree, without building the design.
    /// Throws <see cref="InvalidDataException"/> for a name that is empty or longer than 255 UTF-8 bytes.
    /// </summary>
    public static byte[] Encode(string name, HullClass kind, Vector3 color, PartTree tree) => DesignBytes.EncodeParts(name, kind, color, tree);

    /// <summary>Whether design bytes say they are a ship of parts: the first thing they hold, read without decoding anything.</summary>
    public static bool Claims(ReadOnlySpan<byte> bytes) => bytes.Length >= sizeof(int) && BinaryPrimitives.ReadInt32LittleEndian(bytes) == DesignBytes.PartsVersion;

    /// <summary>
    /// The tree a new ship of parts starts as: one command part and nothing else. False with the reason when the
    /// catalogue has no such part or size, or the part cannot be a ship's root.
    /// </summary>
    public static bool TryLone(PartCatalog catalog, string type, string size, out PartTree? tree, out string error) =>
        PartRules.TryCreate(catalog, [new PartInstance(type, size)], out tree, out error);
}
