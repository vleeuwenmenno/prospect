using System.Numerics;
using System.Runtime.InteropServices;

namespace Prospect.Game.World;

/// <summary>A parent's piece labels, health, fuel and what open rams took by part, alongside the original loss log in revision order.</summary>
internal readonly record struct SplitPart(int Piece, int Loss, float Health, double Fuel, uint RamShare);

/// <summary>Names one hull's block state in a <see cref="BlockStateStore"/>. The generation makes a released handle detectably stale.</summary>
public readonly record struct BlockStateHandle(int Index, int Generation)
{
    /// <summary>False for the default handle, which names nothing.</summary>
    public bool IsValid => Generation != 0;
}

/// <summary>
/// What a hull adds to its design: which parts ("blocks") it still has, how many it has lost, the collision
/// tree's live counts, the kilograms of fuel in each of its tanks and, where the hull is decided, the hit
/// points each part has left and their total. Unmanaged memory addressed by handle, sized to the hull's design.
/// <para>
/// A block state lasts as long as its hull is known, and one party owns it. On the server that is the
/// <see cref="HullStore"/> the hull lives in: it takes the state when the hull is created and gives it back when
/// the hull is destroyed. On a client it is the client's world, which keeps the state of every hull it has heard
/// of across snapshots; the store of hulls it predicts with holds isolated copies restored at every snapshot.
/// A <see cref="HullInfo"/> carries the handle and one flag saying whether its
/// store gives the state back. The network replica has a separate store so incomplete recovery cannot mutate
/// a published or predicted hull; validated losses are copied to this state only with a matching pose.
/// </para>
/// <para>
/// A state is only read from outside. A block goes by <see cref="Lose"/>, or by <see cref="Hit"/> where there
/// are hit points, and that one call takes the block from the set, counts the loss, empties the tank it was and
/// brings the collision counts and the hit total up to date, so they can never disagree. The one thing written from outside
/// is what the tanks hold (<see cref="TankLevels"/>): the flight step burns from it.
/// </para>
/// <para>
/// Memory is taken when a state is created and kept for the next one when it is released; losing a block takes
/// none. A state
/// never moves while it is in use, so spans over it stay good when other states come and go: the memory is cut
/// from chunks that are never reallocated, in sizes of powers of two with a free list each, and a state too big
/// for a chunk gets a block of its own that is kept for the next big one. The table of handles is separate and
/// may grow when a state is created. Used from one thread.
/// </para>
/// </summary>
public sealed unsafe partial class BlockStateStore : IDisposable
{
    /// <summary>The smallest piece handed out is 256 bytes: the header, one word of blocks and a little more.</summary>
    private const int SmallestShift = 8;

    /// <summary>A chunk is 64 KiB, and is also the largest piece cut from one.</summary>
    private const int ChunkShift = 16;
    private const int ChunkBytes = 1 << ChunkShift;
    private const int Classes = ChunkShift - SmallestShift + 1;

    /// <summary>
    /// What sits in front of a state's memory; fifty-six bytes, so what follows stays aligned. After it come the
    /// alive words, then the hit points if the state has them.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Size = 56)]
    private struct Header
    {
        public int Blocks;
        public uint Revision;
        public int CoresLost;

        /// <summary>The hit points of every block left, added up; kept right from the blocks that are touched.</summary>
        public double HitTotal;
        public int HasHitPoints;

        /// <summary>How many tanks the design has: their kilograms precede the cargo records.</summary>
        public int Tanks;
        public int CargoCount;
        public int CargoCapacity;
        public uint CargoRevision;

        /// <summary>How many ore bins the design has: what they hold follows the cargo records.</summary>
        public int Bins;
        public uint OreRevision;

        /// <summary>
        /// How many nodes the design's collision tree has, each with a count here: twice its solids less one. A block
        /// ship has a solid a block; a part may have several, so this is not worked out from <see cref="Blocks"/>.
        /// </summary>
        public int CollisionNodes;
    }

    private struct Slot
    {
        public byte* Memory;

        /// <summary>The design the state was taken for.</summary>
        public HullDesign? Design;
        public int Generation;

        /// <summary>The size class the memory came from, or -1 - the index of its own block in the big ones.</summary>
        public int Source;
        public bool Used;
    }

    /// <summary>A block of memory taken for one state too big for a chunk.</summary>
    private struct Big
    {
        public byte* Memory;
        public nuint Bytes;
        public bool Used;
    }

    private readonly nint[] _free = new nint[Classes];
    private nint[] _chunks = new nint[256];
    private int _chunkCount;
    private Big[] _big = new Big[4];
    private int _bigCount;
    private Slot[] _slots;
    private int _highWater;
    private int _count;

    /// <summary>A store with room for <paramref name="capacity"/> handles before its table grows.</summary>
    public BlockStateStore(int capacity = 64)
    {
        _slots = new Slot[Math.Max(capacity, 1)];
    }

    /// <summary>Block states in use.</summary>
    public int Count => _count;

    /// <summary>The bytes the state of one hull of a design takes, before the store rounds it up to a piece it hands out.</summary>
    public static long BytesFor(HullDesign design, bool hitPoints) =>
        sizeof(Header) + (long)BlockSet.WordCount(design.BlockCount) * sizeof(ulong) + (hitPoints ? (long)design.BlockCount * sizeof(float) : 0) + (long)design.BlockCount * sizeof(int) + (long)design.Collision.IntactCounts.Length * sizeof(int)
        + TankPadding(design.BlockCount, design.Collision.NodeCount, hitPoints) + (long)design.Tanks.Length * sizeof(double)
        + (long)CargoCapacityFor(design) * sizeof(HoldContainer) + (long)design.Bins.Length * sizeof(OreBin)
        + 2L * BlockSet.WordCount(design.BlockCount) * sizeof(ulong) + (long)design.BlockCount * sizeof(uint);

    // Before the tanks come four bytes for each block's hit points, if kept, four for each loss and four for each
    // of the collision counts; everything before those is a multiple of eight.
    private static int TankPadding(int blocks, int nodes, bool hitPoints) => ((hitPoints ? 0 : blocks) + nodes & 1) * sizeof(int);

    /// <summary>
    /// Takes the block state of an intact hull of a design: every block alive, none lost, every tank full, every
    /// ore bin empty. With <paramref name="hitPoints"/> it also holds each block's hit points,
    /// full; a prediction baseline also needs these to reproduce block losses.
    /// </summary>
    public BlockStateHandle Create(HullDesign design, bool hitPoints)
    {
        var blocks = design.BlockCount;
        var words = BlockSet.WordCount(blocks);
        var bytes = (nuint)BytesFor(design, hitPoints);

        var index = -1;
        for (var i = 0; i < _highWater; i++)
        {
            if (_slots[i].Used)
                continue;
            index = i;
            break;
        }

        if (index < 0)
        {
            if (_highWater == _slots.Length)
                Array.Resize(ref _slots, _slots.Length * 2);
            index = _highWater++;
        }

        ref var slot = ref _slots[index];
        slot.Memory = Take(bytes, out slot.Source);
        slot.Design = design;
        slot.Generation = slot.Generation == int.MaxValue ? 1 : slot.Generation + 1;
        slot.Used = true;
        _count++;

        var header = (Header*)slot.Memory;
        var tanks = design.Tanks;
        *header = new Header { Blocks = blocks, CollisionNodes = design.Collision.NodeCount, HasHitPoints = hitPoints ? 1 : 0, Tanks = tanks.Length, CargoCapacity = CargoCapacityFor(design), Bins = design.Bins.Length };
        BlockSet.Fill(new Span<ulong>(header + 1, words), blocks);
        design.Collision.IntactCounts.CopyTo(CollisionCountsOf(header));
        if (hitPoints)
        {
            design.IntactHitPoints.CopyTo(HitPointsOf(header));
            header->HitTotal = design.IntactHitTotal;
        }

        var levels = TanksOf(header);
        for (var i = 0; i < tanks.Length; i++)
            levels[i] = tanks[i].Capacity;
        BinsOf(header).Fill(OreBin.Empty);
        TornOf(header).Clear();
        CrackedOf(header).Clear();
        RamSharesOf(header).Clear();
        return new BlockStateHandle(index, slot.Generation);
    }

    /// <summary>Restores an isolated prediction state from a complete authoritative state of the same design.</summary>
    public void CopyFrom(BlockStateHandle target, BlockStateStore source, BlockStateHandle from)
    {
        var destination = Find(target);
        var origin = source.Find(from);
        if (!ReferenceEquals(Design(target), source.Design(from)) || destination->HasHitPoints != origin->HasHitPoints)
            throw new InvalidOperationException("Block state copies require the same design and health layout.");
        var bytes = checked((int)BytesFor(Design(target), destination->HasHitPoints != 0));
        new ReadOnlySpan<byte>(origin, bytes).CopyTo(new Span<byte>(destination, bytes));
    }

    /// <summary>
    /// How far a saved hit total may stand from its blocks' hit points added up afresh, as a share of the intact
    /// design's total. The live total is kept by subtraction in double precision and never re-added, so it
    /// drifts from a fresh sum by at most half a unit in the last place of the intact total for every hit the
    /// hull ever took: about 1.1e-16 of it each. One millionth leaves room for billions of hits and still tells a
    /// total that belongs to these hit points from one that does not.
    /// </summary>
    public const double HitTotalTolerance = 1e-6;

    /// <summary>
    /// Brings a state that was just created, intact and with hit points, to what a save holds: the blocks lost,
    /// in the order they went, each remaining block's hit points and the hit total as it was kept. The losses are
    /// replayed through <see cref="Lose"/>, so the block set, the revision, the lost cores, the collision counts
    /// come out as that order of losses makes them. Nothing is trusted: a loss out of range or named twice, hit points that are no number,
    /// not above zero for a block that is left, not zero for one that is gone, or above the block's intact hit
    /// points, and a total further from the hit points than <see cref="HitTotalTolerance"/> allows are refused.
    /// Returns false with the reason; the state is then half restored and only fit to be released.
    /// </summary>
    public bool TryRestore(BlockStateHandle handle, ReadOnlySpan<int> losses, ReadOnlySpan<float> hitPoints, double hitTotal, out string error)
    {
        var header = Find(handle);
        var blocks = header->Blocks;
        if (header->HasHitPoints == 0 || header->Revision != 0)
            throw new InvalidOperationException("Only an intact block state with hit points can be restored.");
        if (hitPoints.Length != blocks || losses.Length > blocks)
        {
            error = "the saved blocks do not match the design";
            return false;
        }

        foreach (var block in losses)
        {
            if ((uint)block >= (uint)blocks || !Lose(handle, block))
            {
                error = "a lost block is out of range or named twice";
                return false;
            }
        }

        var design = _slots[handle.Index].Design!;
        var intact = design.IntactHitPoints;
        var alive = AliveOf(header);
        var kept = HitPointsOf(header);
        var sum = 0.0;
        for (var block = 0; block < blocks; block++)
        {
            var points = hitPoints[block];
            if (!BlockSet.Has(alive, block))
            {
                if (points != 0f)
                {
                    error = "a lost block has hit points";
                    return false;
                }

                continue;
            }

            // Written so that a value that is no number fails it.
            if (!(points > 0f) || points > intact[block])
            {
                error = "a block's hit points are outside what the design allows";
                return false;
            }

            kept[block] = points;
            Crack(header, design, block);
            sum += points;
        }

        // Nothing is exactly nothing, as Lose keeps it; otherwise the total must belong to these hit points.
        var allowed = losses.Length == blocks ? 0.0 : design.IntactHitTotal * HitTotalTolerance;
        if (!double.IsFinite(hitTotal) || hitTotal < 0.0 || Math.Abs(hitTotal - sum) > allowed)
        {
            error = "the hit total does not belong to the blocks' hit points";
            return false;
        }

        header->HitTotal = hitTotal;
        error = "";
        return true;
    }

    /// <summary>Gives a block state back; its memory serves the next one of its size. A stale handle does nothing.</summary>
    public void Release(BlockStateHandle handle)
    {
        if (!IsLive(handle))
            return;

        ref var slot = ref _slots[handle.Index];
        if (slot.Source >= 0)
        {
            *(nint*)slot.Memory = _free[slot.Source];
            _free[slot.Source] = (nint)slot.Memory;
        }
        else
        {
            _big[-1 - slot.Source].Used = false;
        }

        slot.Memory = null;
        slot.Design = null;
        slot.Used = false;
        _count--;
    }

    /// <summary>True while the handle names a block state that has not been released.</summary>
    public bool IsLive(BlockStateHandle handle) =>
        (uint)handle.Index < (uint)_highWater && _slots[handle.Index].Used && _slots[handle.Index].Generation == handle.Generation;

    /// <summary>The blocks of the design the state was taken for.</summary>
    public int Blocks(BlockStateHandle handle) => Find(handle)->Blocks;

    /// <summary>The design the state was taken for.</summary>
    public HullDesign Design(BlockStateHandle handle)
    {
        Find(handle);
        return _slots[handle.Index].Design!;
    }

    /// <summary>The blocks the hull still has, as a <see cref="BlockSet"/>. The span stays good until the state is released.</summary>
    public ReadOnlySpan<ulong> Alive(BlockStateHandle handle) => AliveOf(Find(handle));

    /// <summary>
    /// Hull points left per block, or nothing for a state that was taken without them. A block that is gone has
    /// none. The span stays good until the state is released.
    /// </summary>
    public ReadOnlySpan<float> HitPoints(BlockStateHandle handle)
    {
        var header = Find(handle);
        return header->HasHitPoints != 0 ? HitPointsOf(header) : default;
    }

    /// <summary>
    /// The hit points of every block the hull has left, added up; zero for a state taken without hit points. It
    /// is kept right from the blocks that are touched, never found by adding every block up, and is exactly zero
    /// once the last block is gone.
    /// </summary>
    public double HitTotal(BlockStateHandle handle) => Find(handle)->HitTotal;

    /// <summary>
    /// How many blocks the hull has lost: a count that only grows, and so names every state the hull has been in.
    /// It is what says a loss happened; nothing compares block sets to find one.
    /// </summary>
    public uint Revision(BlockStateHandle handle) => Find(handle)->Revision;

    /// <summary>How many of the blocks whose loss destroys the hull are gone.</summary>
    public int CoresLost(BlockStateHandle handle) => Find(handle)->CoresLost;

    /// <summary>
    /// Takes a block from the hull: out of the set, counted as a loss, its hit points gone from the total and the
    /// collision counts brought up to date, all here. Returns false, and changes nothing, if the block was gone already.
    /// </summary>
    public bool Lose(BlockStateHandle handle, int block)
    {
        var header = Find(handle);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)block, (uint)header->Blocks);
        var alive = AliveOf(header);
        if (!BlockSet.Has(alive, block))
            return false;

        var design = _slots[handle.Index].Design!;
        BlockSet.Remove(alive, block);
        LossesOf(header)[(int)header->Revision++] = block;
        if (BlockSet.Has(design.CoreSet, block))
            header->CoresLost++;

        if (header->HasHitPoints != 0)
        {
            // What is left is never negative, and nothing is exactly nothing: no rounding survives the last block.
            ref var points = ref HitPointsOf(header)[block];
            header->HitTotal = header->Revision == (uint)header->Blocks ? 0.0 : Math.Max(0.0, header->HitTotal - points);
            points = 0f;
        }

        // Nothing is left of it for a ram to take, and what is gone is not cracked.
        RamSharesOf(header)[block] = 0;
        BlockSet.Remove(CrackedOf(header), block);

        // A tank that is lost loses what it held.
        if (header->Tanks != 0 && design.TankOf(block) is >= 0 and var tank)
            TanksOf(header)[tank] = 0.0;

        RemoveCargoOf(header, block);
        RemoveOreOf(header, design, block);
        design.Collision.Lose(CollisionCountsOf(header), block);
        return true;
    }

    /// <summary>Removes detached branches in part order.</summary>
    internal void ShedParts(BlockStateHandle handle, ReadOnlySpan<int> pieces)
    {
        for (var i = 0; i < pieces.Length; i++)
            if (pieces[i] > 0) Lose(handle, i);
    }

    /// <summary>
    /// Fits a fresh state to one branch. The loss log starts with the parent's losses and the total follows the
    /// same subtraction order as individual losses. Only surviving parts contribute to the collision tree. The
    /// branch keeps the containers of its racks and the ore of its bins.
    /// </summary>
    internal void SetBranch(BlockStateHandle handle, ReadOnlySpan<SplitPart> parts, int piece, int revision, double total,
        ReadOnlySpan<HoldContainer> hold = default, ReadOnlySpan<OreBin> ore = default)
    {
        var header = Find(handle);
        var design = Design(handle);
        var alive = AliveOf(header);
        var log = LossesOf(header);
        var health = HitPointsOf(header);
        var levels = TanksOf(header);
        var counts = CollisionCountsOf(header);
        var rams = RamSharesOf(header);
        counts.Clear();
        health.Clear();
        levels.Clear();
        for (var i = 0; i < revision; i++) log[i] = parts[i].Loss;
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Piece == piece)
            {
                health[i] = parts[i].Health;
                Crack(header, design, i);
                rams[i] = parts[i].RamShare;
                if (design.TankOf(i) is >= 0 and var tank) levels[tank] = parts[i].Fuel;
                design.Collision.Add(counts, i);
                continue;
            }

            BlockSet.Remove(alive, i);
            if (BlockSet.Has(design.CoreSet, i)) header->CoresLost++;
            if (parts[i].Piece < 0) continue;
            log[revision++] = i;
            total = Math.Max(0, total - parts[i].Health);
        }
        foreach (ref readonly var container in hold)
            if (parts[container.Rack].Piece == piece) CargoOf(header)[header->CargoCount++] = container;
        if (header->CargoCount > 0) header->CargoRevision++;

        // A bin that leaves with the branch takes what it held; ore is the parent's bins, one record a design bin.
        var bins = BinsOf(header);
        var shape = design.Bins;
        var kept = false;
        for (var b = 0; b < bins.Length && b < ore.Length; b++)
        {
            if (parts[shape[b].Block].Piece != piece || ore[b].IsEmpty) continue;
            bins[b] = ore[b];
            kept = true;
        }

        if (kept) header->OreRevision++;
        header->Revision = (uint)revision;
        header->HitTotal = total;
    }

    /// <summary>
    /// The kilograms of fuel in each tank of the state's design, in the order of <see cref="HullDesign.Tanks"/>. A
    /// tank that is lost holds nothing. The span stays good until the state is released.
    /// </summary>
    public ReadOnlySpan<double> Tanks(BlockStateHandle handle) => TanksOf(Find(handle));

    /// <summary>
    /// <see cref="Tanks"/> to write to, for the flight step that burns from them. Whoever writes keeps what a tank
    /// may hold: a number from nothing to the tank's capacity, and nothing in a tank that is lost.
    /// </summary>
    internal Span<double> TankLevels(BlockStateHandle handle) => TanksOf(Find(handle));

    /// <summary>Empties every tank: a ship built new starts with none of the fuel a first spawn is given.</summary>
    public void EmptyTanks(BlockStateHandle handle) => TanksOf(Find(handle)).Clear();

    /// <summary>
    /// Gives each tank what a save says it held. Nothing is trusted: the figures must be one for each tank of the
    /// design, each a number from nothing to the tank's capacity, and nothing for a tank that is lost. Returns
    /// false for anything else; the tanks are then half written and the state only fit to be released.
    /// </summary>
    public bool TryRestoreTanks(BlockStateHandle handle, ReadOnlySpan<double> kilograms)
    {
        var header = Find(handle);
        var levels = TanksOf(header);
        if (kilograms.Length != levels.Length)
            return false;

        var tanks = _slots[handle.Index].Design!.Tanks;
        var alive = AliveOf(header);
        for (var i = 0; i < levels.Length; i++)
        {
            // Written so that a value that is no number fails it.
            if (!(kilograms[i] >= 0.0 && kilograms[i] <= (BlockSet.Has(alive, tanks[i].Block) ? tanks[i].Capacity : 0f)))
                return false;
            levels[i] = kilograms[i];
        }

        return true;
    }

    /// <summary>
    /// Sets what each tank holds from the figures a server sends of a hull a client predicts. A ship's mass moves with
    /// its fuel, so a client is told each tank to the last bit and gets the tick the server got. Each is brought into
    /// what its tank may hold (<see cref="PartHull.Level"/>), and a tank that is lost holds nothing whatever is said.
    /// A count that is not the design's changes nothing and returns false.
    /// </summary>
    public bool SetTanks(BlockStateHandle handle, ReadOnlySpan<double> kilograms)
    {
        var header = Find(handle);
        var levels = TanksOf(header);
        if (kilograms.Length != levels.Length)
            return false;

        var tanks = _slots[handle.Index].Design!.Tanks;
        var alive = AliveOf(header);
        for (var i = 0; i < levels.Length; i++)
            levels[i] = BlockSet.Has(alive, tanks[i].Block) ? PartHull.Level(kilograms[i], tanks[i].Capacity) : 0.0;
        return true;
    }

    /// <summary>
    /// The flight figures and data sheet of the hull this state is of, whichever kind of ship
    /// <paramref name="design"/> is: from the parts it still has and what its tanks hold, with what its racks and
    /// bins hold when <paramref name="loads"/> is set (<see cref="HullDesign.PartFigures"/>). The one way to ask a
    /// hull's figures. Takes no memory.
    /// </summary>
    public void Figures(HullDesign design, BlockStateHandle handle, out FlightParams flight, out HullStats stats, bool loads = true)
    {
        var header = Find(handle);
        design.PartFigures(AliveOf(header), TanksOf(header), out flight, out stats, loads ? Cargo(handle) : default, loads ? Bins(handle) : default, CrackedOf(header));
    }

    /// <summary>
    /// Takes hit points from a block, and the block from the hull if it has none left. The total falls by what
    /// the block lost. Returns true if the block was lost by this. Only for a state that has hit points.
    /// </summary>
    public bool Hit(BlockStateHandle handle, int block, float amount)
    {
        var header = Find(handle);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)block, (uint)header->Blocks);
        if (header->HasHitPoints == 0)
            throw new InvalidOperationException("The block state was taken without hit points.");

        ref var points = ref HitPointsOf(header)[block];
        var before = points;
        points = Math.Max(0f, before - amount);
        header->HitTotal = Math.Max(0.0, header->HitTotal - ((double)before - points));
        if (before > 0 && points <= 0) CargoEjection?.Invoke(handle, block);
        Crack(header, _slots[handle.Index].Design!, block);
        return points <= 0 && Lose(handle, block);
    }

    /// <summary>
    /// Sets what a block the hull still has has left, and moves the total by the difference. Only for a state
    /// that has hit points; a block that is gone has none to set.
    /// </summary>
    public void SetHitPoints(BlockStateHandle handle, int block, float points)
    {
        var header = Find(handle);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)block, (uint)header->Blocks);
        ArgumentOutOfRangeException.ThrowIfNegative(points);
        if (header->HasHitPoints == 0 || !BlockSet.Has(AliveOf(header), block))
            throw new InvalidOperationException("The block is gone, or the block state was taken without hit points.");

        ref var kept = ref HitPointsOf(header)[block];
        header->HitTotal = Math.Max(0.0, header->HitTotal + ((double)points - kept));
        kept = points;
        Crack(header, _slots[handle.Index].Design!, block);
    }

    // Whether a part is cracked follows from its hit points: asked again wherever those are written, so the set is
    // always what the rule says of them and nothing has to look at every part to know it.
    private static void Crack(Header* header, HullDesign design, int block)
    {
        if (design.IsCracked(block, HitPointsOf(header)[block])) BlockSet.Add(CrackedOf(header), block);
        else BlockSet.Remove(CrackedOf(header), block);
    }

    /// <summary>
    /// The cracked parts of the hull (<see cref="HullDesign.IsCracked"/>), as a <see cref="BlockSet"/>: worked out from
    /// the hit points and kept beside them, never sent or saved. None for a state without hit points. The span stays
    /// good until the state is released.
    /// </summary>
    public ReadOnlySpan<ulong> Cracked(BlockStateHandle handle) => CrackedOf(Find(handle));

    /// <summary>Block ids in the order they were lost, indexed by the revision before each loss.</summary>
    public ReadOnlySpan<int> Losses(BlockStateHandle handle)
    {
        var header = Find(handle);
        return LossesOf(header)[..(int)header->Revision];
    }

    private static Span<int> LossesOf(Header* header) => new(
        (byte*)(header + 1) + BlockSet.WordCount(header->Blocks) * sizeof(ulong)
        + (header->HasHitPoints != 0 ? (nint)header->Blocks * sizeof(float) : 0), header->Blocks);

    internal ReadOnlySpan<int> CollisionCounts(BlockStateHandle handle) => CollisionCountsOf(Find(handle));

    private static Span<int> CollisionCountsOf(Header* header) => new(
        (byte*)(header + 1) + BlockSet.WordCount(header->Blocks) * sizeof(ulong)
        + (header->HasHitPoints != 0 ? (nint)header->Blocks * sizeof(float) : 0) + (nint)header->Blocks * sizeof(int), header->CollisionNodes);

    private static Span<double> TanksOf(Header* header) => new(
        (byte*)(header + 1) + BlockSet.WordCount(header->Blocks) * sizeof(ulong)
        + (header->HasHitPoints != 0 ? (nint)header->Blocks * sizeof(float) : 0) + (nint)header->Blocks * sizeof(int) + (nint)(header->CollisionNodes) * sizeof(int)
        + TankPadding(header->Blocks, header->CollisionNodes, header->HasHitPoints != 0), header->Tanks);

    private static Span<ulong> AliveOf(Header* header) => new(header + 1, BlockSet.WordCount(header->Blocks));

    private static Span<float> HitPointsOf(Header* header) =>
        new((byte*)(header + 1) + BlockSet.WordCount(header->Blocks) * sizeof(ulong), header->Blocks);

    // The torn joints, the cracked parts and the rams' shares end the memory: words first, as what comes before is a
    // multiple of eight.
    private static Span<ulong> TornOf(Header* header)
    {
        var bins = BinsOf(header);
        return new Span<ulong>((byte*)System.Runtime.CompilerServices.Unsafe.AsPointer(ref MemoryMarshal.GetReference(bins)) + (nint)header->Bins * sizeof(OreBin),
            BlockSet.WordCount(header->Blocks));
    }

    private static Span<ulong> CrackedOf(Header* header)
    {
        var torn = TornOf(header);
        return new Span<ulong>((ulong*)System.Runtime.CompilerServices.Unsafe.AsPointer(ref MemoryMarshal.GetReference(torn)) + torn.Length, torn.Length);
    }

    private static Span<uint> RamSharesOf(Header* header)
    {
        var cracked = CrackedOf(header);
        return new Span<uint>((ulong*)System.Runtime.CompilerServices.Unsafe.AsPointer(ref MemoryMarshal.GetReference(cracked)) + cracked.Length, header->Blocks);
    }

    /// <summary>
    /// The joints of the hull that broke in this round, under the parts that hung on them. Kept with the hull, so
    /// every hull there can be has room for its own from the moment it is made. <see cref="HullField"/> clears it.
    /// </summary>
    internal Span<ulong> Torn(BlockStateHandle handle) => TornOf(Find(handle));

    /// <summary>
    /// What each ram the hull is in has taken of each part: a byte for each place of its <see cref="RamTable"/>, in
    /// <see cref="RamTable.WholeShare"/> steps of the most one ram may take of the part. Zero for a part that is lost.
    /// </summary>
    internal Span<uint> RamShares(BlockStateHandle handle) => RamSharesOf(Find(handle));

    /// <summary>Frees every chunk. Spans and handles from the store are dead after this.</summary>
    public void Dispose()
    {
        for (var i = 0; i < _chunkCount; i++)
            NativeMemory.Free((void*)_chunks[i]);
        for (var i = 0; i < _bigCount; i++)
            NativeMemory.Free(_big[i].Memory);
        _chunkCount = 0;
        _bigCount = 0;
        _highWater = 0;
        _count = 0;
        Array.Clear(_free);
        Array.Clear(_slots);
    }

    private Header* Find(BlockStateHandle handle)
    {
        if (!IsLive(handle))
            throw new InvalidOperationException("The block state was released, or never taken.");
        return (Header*)_slots[handle.Index].Memory;
    }

    /// <summary>Memory for one state: a free piece of its size, a piece of a new chunk, or a block of its own.</summary>
    private byte* Take(nuint bytes, out int source)
    {
        if (bytes > ChunkBytes)
            return TakeBig(bytes, out source);

        var shift = Math.Max(SmallestShift, BitOperations.Log2((uint)bytes - 1) + 1);
        source = shift - SmallestShift;
        if (_free[source] == 0)
        {
            // A new chunk, cut whole into pieces of this size. Each free piece holds the address of the next.
            var chunk = (byte*)NativeMemory.Alloc(ChunkBytes);
            if (_chunkCount == _chunks.Length)
                Array.Resize(ref _chunks, _chunks.Length * 2);
            _chunks[_chunkCount++] = (nint)chunk;
            for (var at = ChunkBytes - (1 << shift); at >= 0; at -= 1 << shift)
            {
                *(nint*)(chunk + at) = _free[source];
                _free[source] = (nint)(chunk + at);
            }
        }

        var piece = (byte*)_free[source];
        _free[source] = *(nint*)piece;
        return piece;
    }

    private byte* TakeBig(nuint bytes, out int source)
    {
        // The smallest block left over from an earlier big state that still fits, so a station's memory serves
        // the next station and not a hull a tenth of its size.
        var best = -1;
        for (var i = 0; i < _bigCount; i++)
        {
            if (!_big[i].Used && _big[i].Bytes >= bytes && (best < 0 || _big[i].Bytes < _big[best].Bytes))
                best = i;
        }

        if (best < 0)
        {
            if (_bigCount == _big.Length)
                Array.Resize(ref _big, _big.Length * 2);
            best = _bigCount++;
            var rounded = (bytes + ChunkBytes - 1) & ~(nuint)(ChunkBytes - 1);
            _big[best] = new Big { Memory = (byte*)NativeMemory.Alloc(rounded), Bytes = rounded };
        }

        _big[best].Used = true;
        source = -1 - best;
        return _big[best].Memory;
    }
}
