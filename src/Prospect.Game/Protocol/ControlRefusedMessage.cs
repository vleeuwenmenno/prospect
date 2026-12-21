using Prospect.Engine.Net;

namespace Prospect.Game.Protocol;

/// <summary>Why the server did not do what a pilot asked with <see cref="MessageId.Control"/>.</summary>
public enum ControlRefusal : byte
{
    /// <summary>Nothing was refused.</summary>
    None = 0,

    /// <summary>The hull has yet to make its next escape drone ready (<c>escapeDroneWaitSeconds</c>).</summary>
    DroneNotReady = 1,

    /// <summary>The world holds as many hulls as it can: no drone is launched.</summary>
    WorldFull = 2,
}

/// <summary>The newest refusal of a control request, as the interface reads it.</summary>
public struct ControlRefusalView
{
    /// <summary>Rises with each refusal, so the same one twice is seen as two.</summary>
    public uint Serial;

    /// <summary>Why.</summary>
    public ControlRefusal Reason;

    /// <summary>Seconds to wait before asking again; zero where waiting is not what helps.</summary>
    public float Seconds;
}

/// <summary>Server to one client, reliable: a control request was refused, why, and how long to wait.</summary>
public static class ControlRefusedMessage
{
    /// <summary>Id, reason and the wait in simulation ticks.</summary>
    public const int WireSize = 1 + 1 + 2;

    /// <summary>Writes one refusal.</summary>
    public static void Write(ref NetWriter writer, ControlRefusal reason, long ticks)
    {
        writer.WriteByte((byte)MessageId.ControlRefused);
        writer.WriteByte((byte)reason);
        writer.WriteUInt16((ushort)Math.Clamp(ticks, 0, ushort.MaxValue));
    }

    /// <summary>Reads one after its id; false for a reason there is not, a message cut short or one with bytes to spare.</summary>
    public static bool TryRead(ref NetReader reader, out ControlRefusal reason, out int ticks)
    {
        reason = (ControlRefusal)reader.ReadByte();
        ticks = reader.ReadUInt16();
        return reader.IsValid && reader.Remaining == 0 && reason is (ControlRefusal.DroneNotReady or ControlRefusal.WorldFull);
    }
}
