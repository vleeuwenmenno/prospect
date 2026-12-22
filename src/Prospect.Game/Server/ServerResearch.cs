using Prospect.Engine.Net;
using Prospect.Game.Protocol;
using Prospect.Game.World;

namespace Prospect.Game.Server;

public sealed partial class ServerHost
{
    private readonly ResearchState _initialResearch;

    private void SendResearch(Connection connection)
    {
        var writer = new NetWriter(_sendBuffer);
        writer.WriteByte((byte)MessageId.Research);
        writer.WriteInt32(connection.Research.Points);
        writer.WriteUInt64(connection.Research.Held);
        connection.ResearchPending = !connection.Transport.Send(connection.Peer, NetChannel.Reliable, writer.Written);
    }

    private void UnlockResearch(Connection connection, byte node)
    {
        var reply = ResearchReply.TooSoon;
        if (_tick >= connection.NextResearch)
        {
            connection.NextResearch = _tick + _content.Research.RequestTicks;
            reply = _content.Research.Unlock(ref connection.Research, node);
            if (reply == ResearchReply.Granted)
            {
                if (connection.OwnerSlot >= 0)
                {
                    _owners[connection.OwnerSlot].Research = connection.Research;
                    _touched = true;
                }
                SendResearch(connection);
            }
        }

        var writer = new NetWriter(_sendBuffer);
        writer.WriteByte((byte)MessageId.ResearchReply);
        writer.WriteByte(node);
        writer.WriteByte((byte)reply);
        connection.Transport.Send(connection.Peer, NetChannel.Reliable, writer.Written);
    }
}
