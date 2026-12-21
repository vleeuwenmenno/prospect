using System.Numerics;
using Prospect.Engine.Net;
using Prospect.Game.World;

namespace Prospect.Game.Persistence;

/// <summary>The rams a saved hull is in: seventeen bytes for a hull in none, and what each took of every part for one that is.</summary>
public static partial class WorldSnapshotCodec
{
    private static int OpenRams(in RamTable rams)
    {
        var open = 0;
        for (var i = 0; i < RamTable.Places; i++)
            if (rams[i].Ticks > 0) open |= 1 << i;
        return open;
    }

    /// <summary>What a hull's rams take past the bytes every hull has for them.</summary>
    private static long RamsSize(in SavedHull hull)
    {
        var open = OpenRams(hull.Rams);
        return open == 0 ? 0 : BitOperations.PopCount((uint)open) * RamBytes + (long)hull.Blocks * sizeof(uint);
    }

    private static void WriteRams(ref NetWriter writer, WorldSnapshot snapshot, in SavedHull hull)
    {
        writer.WriteUInt64(hull.Family);
        writer.WriteUInt64(hull.BrokenBy);
        var open = OpenRams(hull.Rams);
        writer.WriteByte((byte)open);
        if (open == 0) return;
        for (var i = 0; i < RamTable.Places; i++)
        {
            if ((open & 1 << i) == 0) continue;
            writer.WriteUInt64(hull.Rams[i].Partner);
            writer.WriteSingle(hull.Rams[i].Damage);
            writer.WriteSingle(hull.Rams[i].Shock);
            writer.WriteUInt16(hull.Rams[i].Ticks);
            writer.WriteByte(hull.Rams[i].Breaks);
        }

        foreach (var share in snapshot.RamShares.AsSpan(hull.BlockStart, hull.Blocks))
            writer.WriteUInt32(share);
    }

    /// <summary>Structure only: what a ram of this content may have left is the server's to judge at restore.</summary>
    private static bool TryReadRams(ref NetReader reader, WorldSnapshot result, ref SavedHull hull)
    {
        hull.Family = reader.ReadUInt64();
        hull.BrokenBy = reader.ReadUInt64();
        var open = reader.ReadByte();
        if (open >= 1 << RamTable.Places) return false;
        if (open == 0) return true;
        for (var i = 0; i < RamTable.Places; i++)
        {
            if ((open & 1 << i) == 0) continue;
            ref var ram = ref hull.Rams[i];
            ram.Partner = reader.ReadUInt64();
            ram.Damage = reader.ReadSingle();
            ram.Shock = reader.ReadSingle();
            ram.Ticks = reader.ReadUInt16();
            ram.Breaks = reader.ReadByte();
            if (ram.Ticks == 0) return false;
        }

        foreach (ref var share in result.RamShares.AsSpan(hull.BlockStart, hull.Blocks))
            share = reader.ReadUInt32();
        return true;
    }
}
