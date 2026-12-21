using System.Runtime.CompilerServices;
using Prospect.Engine.Net;
using Prospect.Game.World;

namespace Prospect.Game.Protocol;

/// <summary>
/// The rams the receiver's own hull is in, as the end of a <see cref="SnapshotHeader"/> carries them. The receiver
/// predicts what further contacts of a ram do to its hull with the server's own rule (<see cref="RamTable"/>), so it
/// needs what each may still do, which of the hulls it knows each is with, and what each took of the parts. One byte
/// for a hull that is in none. No other hull's rams are sent.
/// </summary>
public struct RamWire
{
    /// <summary>The most hulls named as the other side of a ram: a rammer that came apart has several. The rest are left out.</summary>
    public const int MaxLinks = 8;

    /// <summary>
    /// The most parts told of. A ram touches a few; those past this, or past the room the header has left, are left out
    /// and predicted as unhurt by it.
    /// </summary>
    public const int MaxParts = 64;

    private const int RecordSize = sizeof(ushort) + 2 * sizeof(float) + 1, LinkSize = sizeof(uint) + 1, PartSize = sizeof(ushort) + sizeof(uint);

    /// <summary>The bytes of a hull in every ram there is room for, with every link and part.</summary>
    public const int MaxWireSize = 1 + RamTable.Places * RecordSize + 1 + MaxLinks * LinkSize + 1 + MaxParts * PartSize;

    /// <summary>
    /// The bytes the largest header keeps for them: every ram and link, and one part. A snapshot must hold a header and a
    /// record of 255 hulls, so a ship with all the tanks and lasers there may be is told of fewer hurt parts
    /// (<see cref="Tell"/>) rather than another ship being left out.
    /// </summary>
    public const int Room = 1 + RamTable.Places * RecordSize + 1 + MaxLinks * LinkSize + 1 + PartSize;

    /// <summary>
    /// The most a ram of any content can say it has left. A budget is a cap of the content times the world's collision
    /// damage, which is a small number: a thousand is far past it.
    /// </summary>
    internal const float MaxBudget = FlightRules.MaxCrashCap * 1000f;
    internal const int MaxTicks = (int)(FlightRules.MaxRamSeconds * Prospect.Engine.Time.TickLoop.SimulationHz);

    /// <summary>What is left of each ram. <see cref="RamRecord.Partner"/> does not travel: <see cref="Links"/> name the hulls.</summary>
    public RamTable Rams;

    /// <summary>The hulls named, and the place in <see cref="Rams"/> a contact with each counts to.</summary>
    public byte LinkCount;
    public HullLinks Links;

    /// <summary>The parts told of, rising, and what each ram took of each (<see cref="BlockStateStore.RamShares"/>).</summary>
    public byte PartCount;
    public PartShares Parts;

    /// <summary>A hull on the other side of a ram.</summary>
    public record struct HullLink(uint Hull, byte Place);

    /// <summary>What the rams took of one part.</summary>
    public record struct PartShare(ushort Part, uint Taken);

    /// <summary>Room for the hulls named.</summary>
    [InlineArray(MaxLinks)]
    public struct HullLinks { private HullLink _element0; }

    /// <summary>Room for the parts told of.</summary>
    [InlineArray(MaxParts)]
    public struct PartShares { private PartShare _element0; }

    /// <summary>Takes what the rams took of the hull's parts, as many as fit in so many bytes more. After the rams and the links.</summary>
    internal void Tell(ReadOnlySpan<uint> shares, int room)
    {
        for (var part = 0; part < shares.Length && PartCount < MaxParts && room >= PartSize; part++)
        {
            if (shares[part] == 0) continue;
            Parts[PartCount++] = new PartShare((ushort)part, shares[part]);
            room -= PartSize;
        }
    }

    /// <summary>Names a hull as the other side of the ram in a place. Dropped when there is no room for more.</summary>
    internal void Link(uint hull, int place)
    {
        if (LinkCount < MaxLinks) Links[LinkCount++] = new HullLink(hull, (byte)place);
    }

    private readonly int Open()
    {
        var open = 0;
        for (var i = 0; i < RamTable.Places; i++)
            if (Rams[i].Ticks > 0) open |= 1 << i;
        return open;
    }

    /// <summary>The bytes these rams take.</summary>
    public readonly int WireSize
    {
        get
        {
            var open = Open();
            return open == 0 ? 1 : 1 + System.Numerics.BitOperations.PopCount((uint)open) * RecordSize + 1 + LinkCount * LinkSize + 1 + PartCount * PartSize;
        }
    }

    internal readonly void Write(ref NetWriter writer)
    {
        var open = Open();
        writer.WriteByte((byte)open);
        if (open == 0) return;
        for (var i = 0; i < RamTable.Places; i++)
        {
            if ((open & 1 << i) == 0) continue;
            writer.WriteUInt16(Rams[i].Ticks);
            writer.WriteSingle(Rams[i].Damage);
            writer.WriteSingle(Rams[i].Shock);
            writer.WriteByte(Rams[i].Breaks);
        }

        writer.WriteByte(LinkCount);
        for (var i = 0; i < LinkCount; i++)
        {
            writer.WriteUInt32(Links[i].Hull);
            writer.WriteByte(Links[i].Place);
        }

        writer.WriteByte(PartCount);
        for (var i = 0; i < PartCount; i++)
        {
            writer.WriteUInt16(Parts[i].Part);
            writer.WriteUInt32(Parts[i].Taken);
        }
    }

    /// <summary>
    /// Whether a ram under these rules can have this much left. The reader holds it to what any content allows; whoever
    /// knows the world's rules asks this before it believes them.
    /// </summary>
    internal readonly bool Fits(FlightRules rules)
    {
        for (var i = 0; i < RamTable.Places; i++)
            if (Rams[i].Ticks > 0 && (Rams[i].Ticks > RamTable.Lasts(rules) || Rams[i].Breaks > rules.JointBreaks
                || Rams[i].Damage > rules.CollisionDamageCap || Rams[i].Shock > rules.CollisionShockCap * rules.CollisionShockScale)) return false;
        return true;
    }

    /// <summary>
    /// False for rams no hull can be in: longer or stronger than any content makes one, a hull on the other side of two,
    /// a link or a share of a ram that is not there. What fits the hull's own design is for whoever knows it.
    /// </summary>
    internal static bool TryRead(ref NetReader reader, out RamWire wire)
    {
        wire = default;
        var open = reader.ReadByte();
        if (open == 0) return reader.IsValid;
        if (open >= 1 << RamTable.Places) return false;
        var ok = true;
        var taken = 0u;
        for (var i = 0; i < RamTable.Places; i++)
        {
            if ((open & 1 << i) == 0) continue;
            taken |= 0xFFu << i * 8;
            ref var ram = ref wire.Rams[i];
            ram.Ticks = reader.ReadUInt16();
            ram.Damage = reader.ReadSingle();
            ram.Shock = reader.ReadSingle();
            ram.Breaks = reader.ReadByte();

            // Written so that a value that is no number fails it.
            ok &= ram.Ticks is > 0 and <= MaxTicks && ram.Breaks <= FlightRules.MaxJointBreaks
                && ram.Damage >= 0 && ram.Damage <= MaxBudget && ram.Shock >= 0 && ram.Shock <= MaxBudget;
        }

        wire.LinkCount = reader.ReadByte();
        if (wire.LinkCount > MaxLinks) return false;
        for (var i = 0; i < wire.LinkCount; i++)
        {
            wire.Links[i] = new HullLink(reader.ReadUInt32(), reader.ReadByte());
            ok &= wire.Links[i].Hull != 0 && wire.Links[i].Place < RamTable.Places && (open & 1 << wire.Links[i].Place) != 0;
            for (var j = 0; j < i; j++) ok &= wire.Links[j].Hull != wire.Links[i].Hull;
        }

        wire.PartCount = reader.ReadByte();
        if (wire.PartCount > MaxParts) return false;
        for (var i = 0; i < wire.PartCount; i++)
        {
            wire.Parts[i] = new PartShare(reader.ReadUInt16(), reader.ReadUInt32());
            ok &= (wire.Parts[i].Taken & ~taken) == 0 && wire.Parts[i].Taken != 0 && (i == 0 || wire.Parts[i].Part > wire.Parts[i - 1].Part);
        }

        return ok && reader.IsValid;
    }
}
