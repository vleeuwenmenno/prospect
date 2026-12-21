using System.Numerics;
using System.Runtime.CompilerServices;
using Prospect.Engine.Net;

namespace Prospect.Game.World;

/// <summary>
/// One dent: which part was struck, where, which way the blow went and how hard it was, in eight bytes. A dent is a
/// mark on the ship and not on the part alone: whatever live part comes near enough (<see cref="Reaches"/>) is drawn
/// pushed in by it, so two parts that meet at a joint bend as one. It is look only: nothing that flies, collides or
/// takes damage reads one.
/// </summary>
/// <param name="Word">
/// From the lowest bit: the part (10 bits), the point in the part's own box along the hull's X, Y and Z (10 bits
/// each, from one side to the other), the way of the blow in the hull's frame (two bytes, an octahedral map from
/// -127 to 127, stored from 0 to 254), and the strength of the blow (8 bits, never zero).
/// </param>
public readonly record struct Dent(ulong Word)
{
    /// <summary>The bytes of one dent, on the wire and in a save.</summary>
    public const int WireBytes = 8;

    /// <summary>How far a dent reaches along the blow, in its radii across it. <c>mesh.vert</c> bends by the same shape.</summary>
    public const float Length = 1.5f;

    private const int Steps = 1023;

    /// <summary>The part that was struck, by its place in the design's tree.</summary>
    public int Part => (int)(Word & Steps);

    /// <summary>How hard the blow was, from 1 to 255: 255 and up is as deep as a dent gets.</summary>
    public byte Strength => (byte)(Word >> 56);

    /// <summary>The struck place in the hull's frame, metres from its pivot.</summary>
    public Vector3 Point(HullDesign design) => design.BlockOffsets[Part] + design.BlockHalfExtents[Part]
        * (new Vector3(Word >> 10 & Steps, Word >> 20 & Steps, Word >> 30 & Steps) * (2f / Steps) - Vector3.One);

    /// <summary>The way the blow went, into the ship, in the hull's frame. A unit vector.</summary>
    public Vector3 Direction
    {
        get
        {
            var x = ((int)(Word >> 40 & 255) - 127) / 127f;
            var y = ((int)(Word >> 48 & 255) - 127) / 127f;
            var z = 1f - Math.Abs(x) - Math.Abs(y);
            return Vector3.Normalize(z >= 0f ? new Vector3(x, y, z)
                : new Vector3((1f - Math.Abs(y)) * (x < 0f ? -1f : 1f), (1f - Math.Abs(x)) * (y < 0f ? -1f : 1f), z));
        }
    }

    /// <summary>How deep it is pushed in at its middle, in metres: a share of the struck part's class width.</summary>
    public float Depth(HullDesign design) => Strength / 255f * design.CollisionRules.DentMaxDepth * design.PartWidths[Part];

    /// <summary>How far it reaches across the blow, in metres: a light blow leaves a dent half as wide as the hardest.</summary>
    public float Radius(HullDesign design) => (0.5f + Strength / 510f) * design.CollisionRules.DentReach * design.PartWidths[Part];

    /// <summary>Whether it bends anything in a part's box, with <paramref name="slack"/> metres to spare.</summary>
    public bool Reaches(HullDesign design, int part, float slack = 0f)
    {
        var away = Vector3.Max(Vector3.Abs(Point(design) - design.BlockOffsets[part]) - design.BlockHalfExtents[part], Vector3.Zero);
        var reach = Radius(design) * Length + slack;
        return away.LengthSquared() < reach * reach;
    }

    /// <summary>Whether it bends any part a hull still has.</summary>
    internal bool ReachesAny(HullDesign design, ReadOnlySpan<ulong> alive, float slack = 0f)
    {
        if (BlockSet.Has(alive, Part)) return true;
        foreach (var part in BlockSet.Each(alive))
            if (Reaches(design, part, slack)) return true;
        return false;
    }

    /// <summary>Whether this is a dent <see cref="At"/> can make on the design.</summary>
    internal bool Valid(HullDesign design) =>
        Part < design.BlockCount && Strength != 0 && (Word >> 40 & 255) != 255 && (Word >> 48 & 255) != 255;

    /// <summary>
    /// The dent of a blow at <paramref name="point"/> (hull frame) that went <paramref name="direction"/>. A blow that
    /// only grazed the part is turned a little toward its middle, so no dent pulls metal out of a ship.
    /// </summary>
    internal static Dent At(HullDesign design, int part, Vector3 point, Vector3 direction, byte strength)
    {
        var half = design.BlockHalfExtents[part];
        var local = Vector3.Clamp(point - design.BlockOffsets[part], -half, half);
        var way = direction.LengthSquared() > 1e-12f ? Vector3.Normalize(direction) : Vector3.UnitY;
        var inward = local.LengthSquared() > 1e-12f ? Vector3.Normalize(-local) : way;
        var graze = 0.3f - Vector3.Dot(way, inward);
        if (graze > 0f) way = Vector3.Normalize(way + inward * (graze + 0.05f));

        var word = (ulong)(uint)part | (ulong)strength << 56;
        word |= Step(local.X, half.X) << 10 | Step(local.Y, half.Y) << 20 | Step(local.Z, half.Z) << 30;
        var flat = way / (Math.Abs(way.X) + Math.Abs(way.Y) + Math.Abs(way.Z));
        if (flat.Z < 0f)
            flat = new Vector3((1f - Math.Abs(flat.Y)) * (flat.X < 0f ? -1f : 1f), (1f - Math.Abs(flat.X)) * (flat.Y < 0f ? -1f : 1f), flat.Z);
        return new Dent(word | Byte(flat.X) << 40 | Byte(flat.Y) << 48);

        static ulong Step(float at, float half) => half > 0f ? (ulong)Math.Clamp(MathF.Round((at / half + 1f) * (Steps / 2f)), 0f, Steps) : 0;
        static ulong Byte(float at) => (ulong)Math.Clamp(MathF.Round(at * 127f) + 127f, 0f, 254f);
    }
}

/// <summary>Latest authoritative contact; sequence changes once per tick, strongest contact wins within a tick.</summary>
public struct CollisionSpark
{
    /// <summary>Monotone sequence scoped to this hull identity.</summary>
    public uint Sequence;
    /// <summary>Authoritative world tick of the contact.</summary>
    public long Tick;
    /// <summary>Where the contact was, which way it pushed and how hard.</summary>
    public Dent Contact;
    internal readonly void Write(ref NetWriter w) { w.WriteUInt32(Sequence); w.WriteInt64(Tick); w.WriteUInt64(Contact.Word); }
    internal static CollisionSpark Read(ref NetReader r) => new() { Sequence = r.ReadUInt32(), Tick = r.ReadInt64(), Contact = new Dent(r.ReadUInt64()) };
}

/// <summary>
/// A hull's dents and its newest contact spark, held by value. The server alone makes them (<see cref="Hit"/>); a
/// client is told the whole set by its version. At most <see cref="Capacity"/> a hull and <see cref="PartCapacity"/> a
/// part: past either a harder blow takes the place of the lightest, a lighter one leaves nothing.
/// </summary>
public struct VisualDamageState
{
    /// <summary>The most dents a hull keeps.</summary>
    public const int Capacity = 16;

    /// <summary>The most dents one part is struck with; dents beside it may reach it as well.</summary>
    public const int PartCapacity = 4;

    /// <summary>Independent monotone revision of the dents; zero means none was ever made.</summary>
    public uint Version;

    /// <summary>Number of dents.</summary>
    public byte Count;

    /// <summary>Inline value storage, copied with snapshots.</summary>
    [InlineArray(Capacity)]
    public struct DentSet { private Dent _element0; }

    /// <summary>The dents; read only the counted prefix.</summary>
    public DentSet Dents;

    /// <summary>Independent event metadata, not part of full-state recovery.</summary>
    public CollisionSpark Spark;

    /// <summary>
    /// A blow that did <paramref name="damage"/> to a part, at a point of the hull's frame. Two dents nearer each other
    /// than half their reach are one, and the deeper stands: a ram that touches on many ticks leaves one dent and not a
    /// field of them. <paramref name="retain"/> is false for a part the blow destroyed: it sparks and leaves no dent.
    /// </summary>
    internal void Hit(HullDesign design, int part, float damage, Vector3 point, Vector3 direction, long tick, bool retain = true)
    {
        var ratio = damage / design.BlockHitPoints(part);
        if (!float.IsFinite(ratio) || ratio < design.CollisionRules.DentThreshold || !float.IsFinite(point.LengthSquared()) || !float.IsFinite(direction.LengthSquared())) return;
        var strength = (byte)Math.Clamp((int)(Math.Min(1f, ratio / design.CollisionRules.DentFullDamage) * 255), 1, 255);
        var dent = Dent.At(design, part, point, direction, strength);
        if (Spark.Sequence == 0 || Spark.Tick != tick) Spark = new CollisionSpark { Sequence = Spark.Sequence == uint.MaxValue ? uint.MaxValue : Spark.Sequence + 1, Tick = tick, Contact = dent };
        else if (strength > Spark.Contact.Strength) Spark.Contact = dent;
        if (!retain || Version == uint.MaxValue) return;

        // Whether the dent is taken is settled before anything is moved, so a blow that is refused changes nothing.
        var at = dent.Point(design);
        var reach = dent.Radius(design);
        var stays = 0;
        var onPart = 0;
        var lightest = -1;
        var lightestOnPart = -1;
        for (var i = 0; i < Count; i++)
        {
            var other = Dents[i];
            if (Near(design, other, at, reach))
            {
                if (other.Strength >= strength) return;
                continue;
            }

            stays++;
            if (lightest < 0 || other.Strength < Dents[lightest].Strength) lightest = i;
            if (other.Part != part) continue;
            onPart++;
            if (lightestOnPart < 0 || other.Strength < Dents[lightestOnPart].Strength) lightestOnPart = i;
        }

        var full = onPart == PartCapacity ? lightestOnPart : stays == Capacity ? lightest : -1;
        if (full >= 0 && Dents[full].Strength >= strength) return;

        // It is deeper than every dent it lies on, so those are gone; their room is its own. Past a full set it takes
        // the place of the lightest.
        if (full >= 0) Dents[full] = dent;
        var kept = 0;
        for (var i = 0; i < Count; i++)
            if (i == full || !Near(design, Dents[i], at, reach)) Dents[kept++] = Dents[i];
        if (full < 0) Dents[kept++] = dent;

        Trim(kept);
        Version++;
    }

    private static bool Near(HullDesign design, Dent dent, Vector3 at, float reach)
    {
        var near = Math.Max(dent.Radius(design), reach) * 0.5f;
        return Vector3.DistanceSquared(dent.Point(design), at) < near * near;
    }

    /// <summary>Lets go of every dent that bends no part the hull still has: after a loss, and for a piece that broke off.</summary>
    internal void Prune(HullDesign design, ReadOnlySpan<ulong> alive)
    {
        if (Version == uint.MaxValue) return;
        var kept = 0;
        for (var i = 0; i < Count; i++)
            if (Dents[i].ReachesAny(design, alive)) Dents[kept++] = Dents[i];
        if (kept == Count) return;
        Trim(kept);
        Version++;
    }

    /// <summary>What a piece that breaks off a hull starts with: the hull's dents, and none of its sparks.</summary>
    internal readonly VisualDamageState Torn() => this with { Spark = default };

    // Places past the count are zero, so two states with the same dents are equal and are sent as the same bytes.
    private void Trim(int kept)
    {
        for (var i = kept; i < Count; i++) Dents[i] = default;
        Count = (byte)kept;
    }

    /// <summary>
    /// Whether the counted dents are a set a server can hold: each one valid, none twice, no part with more than its
    /// share. Whether two lie too near each other is not asked: that hangs on the last bit of a root, and a client
    /// that refused a true set would ask for it for ever.
    /// </summary>
    internal readonly bool Valid(HullDesign design)
    {
        if (Count > Capacity) return false;
        for (var i = 0; i < Count; i++)
        {
            if (!Dents[i].Valid(design)) return false;
            var onPart = 1;
            for (var j = 0; j < i; j++)
            {
                if (Dents[j] == Dents[i]) return false;
                if (Dents[j].Part == Dents[i].Part) onPart++;
            }

            if (onPart > PartCapacity) return false;
        }

        return true;
    }

    /// <summary>The set as the <see cref="Capacity"/> words it is sent in: a dent a word, the rest zero.</summary>
    internal readonly void Write(Span<ulong> words)
    {
        for (var i = 0; i < Capacity; i++) words[i] = i < Count ? Dents[i].Word : 0;
    }

    /// <summary>Reads what <see cref="Write"/> wrote; false for anything a server does not send.</summary>
    internal static bool Read(ReadOnlySpan<ulong> words, HullDesign design, uint version, out VisualDamageState state)
    {
        state = new VisualDamageState { Version = version };
        if (words.Length != Capacity) return false;
        while (state.Count < Capacity && words[state.Count] != 0)
        {
            state.Dents[state.Count] = new Dent(words[state.Count]);
            state.Count++;
        }

        foreach (var word in words[state.Count..])
            if (word != 0) return false;
        return state.Valid(design);
    }
}

internal struct VisualContact
{
    internal int Block, Box;
    internal Vector3 Point, Normal;
}
