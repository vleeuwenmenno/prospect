using System.Security.Cryptography;
using Prospect.Game.Protocol;
using Prospect.Game.World;

using Prospect.Game.World.RockEditing;

namespace Prospect.Game.Persistence;

/// <summary>
/// How much of a world one save holds. These bound the whole save and not one record of it: a capture buffer of
/// exactly this size is taken once, before the server starts, and never grows; a world that is saved refuses to
/// grow past them before it grows, so a save is never found too big when it is made; and a save that is read
/// names its counts first and is refused before any memory is taken for more. They are engineering defaults for
/// the first saved worlds, not tuning a player or a host sets.
/// </summary>
public sealed record SaveLimits
{
    /// <summary>The limits every saved world has unless a test builds a smaller one.</summary>
    public static SaveLimits Default { get; } = new();

    /// <summary>Durable owners of hulls. Independent of how many players a server lets in at once.</summary>
    public int MaxOwners { get; internal init; } = 64;

    /// <summary>Live hulls, every owner's together.</summary>
    public int MaxHulls { get; internal init; } = 4096;

    /// <summary>The blocks of every live hull's design added up, lost blocks included.</summary>
    public int MaxBlocks { get; internal init; } = 1 << 20;

    /// <summary>Asteroids that have been pushed from where the seed put them.</summary>
    public int MaxRocks { get; internal init; } = 16384;

    /// <summary>
    /// Sectors with a pushed asteroid. Bounded apart from the asteroids: a restored <see cref="RockField"/> keeps
    /// a preallocated sector list into the global bounded motion history, with no per-sector asteroid array.
    /// </summary>
    public int MaxMovedSectors { get; internal init; } = 256;

    /// <summary>Asteroids that hold a scrape.</summary>
    public int MaxEditedRocks { get; internal init; } = 512;

    /// <summary>Scrapes, every asteroid's together.</summary>
    public int MaxRockEdits { get; internal init; } = 65536;

    /// <summary>Designs in a catalogue: a design's number is one byte, and 255 names the manifest.</summary>
    public const int MaxDesigns = byte.MaxValue;

    /// <summary>
    /// The fastest a saved hull may go or a saved asteroid drift (metres a second) and a hull spin (radians a second).
    /// No flight comes near: with the flight computer off and a turn key held for four hours a small ship spins at some
    /// 260. Far past it the squares a contact works with stop being numbers.
    /// </summary>
    public const float MaxMotion = 1e9f;

    /// <summary>The canonical bytes of every design in a catalogue together, as <see cref="BlockTransferRules"/> caps them.</summary>
    public const int MaxCatalogueBytes = 1 << 20;

    /// <summary>The bytes of a world's name in a save.</summary>
    public const int MaxNameBytes = 255;

    /// <summary>Bounded retained module results across all durable owners.</summary>
    public long MaxModuleObservations => (long)MaxOwners * ModuleScanRules.KnowledgePerOwner;

    /// <summary>Kept drone scan results across all durable owners.</summary>
    public long MaxDroneScans => (long)MaxOwners * DroneScanRecordRules.KnowledgePerOwner;

    /// <summary>All owners at the hard per-owner chart limit.</summary>
    public long MaxCharts => (long)MaxOwners * ExplorationRules.MaxChartsPerOwner;

    /// <summary>
    /// The most bytes an encoded save can be: every count at its limit, every hull with every dent, every block
    /// with its hit points, what rams took of it, its place among the losses and, were it a tank, its fuel.
    /// </summary>
    public long MaxEncodedBytes =>
        WorldSnapshotCodec.HeaderBound
        + FreeContainers.Capacity * WorldSnapshotCodec.FreeContainerBytes
        + WorldSnapshotCodec.MiningHeaderBytes + OreChunks.Capacity * WorldSnapshotCodec.OreChunkBytes
        + (long)MaxHulls * Protocol.ActionGroupsMessage.MaxParts * WorldSnapshotCodec.ActionGroupBytes
        + MaxModuleObservations * WorldSnapshotCodec.ModuleObservationBytes
        + MaxDroneScans * Protocol.DroneScanCodec.MaxBytes
        + MaxCharts * WorldSnapshotCodec.ChartBytes
        + MaxCatalogueBytes
        + (long)MaxDesigns * (4 + SHA256.HashSizeInBytes)
        + (long)MaxOwners * WorldSnapshotCodec.OwnerBytes
        + (long)MaxHulls * (WorldSnapshotCodec.HullFixedBytes + VisualDamageState.Capacity * WorldSnapshotCodec.DentBytes)
        + (long)MaxHulls * RamTable.Places * WorldSnapshotCodec.RamBytes
        + (long)MaxBlocks * (sizeof(float) + sizeof(int) + sizeof(double) + sizeof(uint))
        // A block is a tank or an ore bin, never both, and a hull has only so many bins: each adds what its record is
        // longer than a tank's.
        + Math.Min((long)MaxBlocks, (long)MaxHulls * OreBins.MaxBins) * (WorldSnapshotCodec.OreBinBytes - sizeof(double))
        + (long)MaxRocks * WorldSnapshotCodec.RockBytes
        + (long)MaxEditedRocks * WorldSnapshotCodec.EditedRockBytes + (long)MaxRockEdits * RockEditCodec.ScrapeBytes
        + (long)MaxHulls * BlockStateStore.MaxContainers * WorldSnapshotCodec.CargoRecordBytes;

    /// <summary>
    /// The most memory a decoded save takes as a <see cref="WorldSnapshot"/>, in bytes, to within the size of the
    /// arrays' own headers. What restoring it into a running world takes on top is bounded by the same counts:
    /// the hull and block stores, and the bounded rock motion dictionaries and lists.
    /// </summary>
    public long MaxDecodedBytes =>
        FreeContainers.Capacity * System.Runtime.CompilerServices.Unsafe.SizeOf<FreeContainer>()
        + OreChunks.Capacity * System.Runtime.CompilerServices.Unsafe.SizeOf<OreChunk>()
        + (long)MaxHulls * Protocol.ActionGroupsMessage.MaxParts * System.Runtime.CompilerServices.Unsafe.SizeOf<SavedActionGroup>()
        + MaxModuleObservations * (System.Runtime.CompilerServices.Unsafe.SizeOf<ModuleObservation>() + 128)
        + MaxDroneScans * System.Runtime.CompilerServices.Unsafe.SizeOf<DroneScanRecord>()
        + MaxCharts * (System.Runtime.CompilerServices.Unsafe.SizeOf<SectorChart>() + 128)
        + MaxCatalogueBytes
        + (long)MaxDesigns * (SHA256.HashSizeInBytes + 64)
        + (long)MaxOwners * System.Runtime.CompilerServices.Unsafe.SizeOf<SavedOwner>()
        + (long)MaxHulls * System.Runtime.CompilerServices.Unsafe.SizeOf<SavedHull>()
        + Math.Min((long)MaxBlocks, (long)MaxHulls * OreBins.MaxBins) * System.Runtime.CompilerServices.Unsafe.SizeOf<OreBin>()
        + (long)MaxBlocks * (sizeof(float) + sizeof(int) + sizeof(double) + sizeof(uint))
        + (long)MaxRocks * System.Runtime.CompilerServices.Unsafe.SizeOf<RockDelta>()
        + (long)MaxEditedRocks * (System.Runtime.CompilerServices.Unsafe.SizeOf<RockRef>() + sizeof(int))
        + (long)MaxRockEdits * System.Runtime.CompilerServices.Unsafe.SizeOf<RockScrape>()
        + (long)MaxHulls * BlockStateStore.MaxContainers * System.Runtime.CompilerServices.Unsafe.SizeOf<HoldContainer>();
}
