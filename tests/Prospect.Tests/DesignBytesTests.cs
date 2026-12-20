using System.Buffers.Binary;
using System.Security.Cryptography;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

public sealed class DesignBytesTests
{
    private static readonly GameContent Content = GameContent.Load();

    [Fact]
    public void CanonicalBytesPreserveFileOrderAndFigures()
    {
        foreach (var source in Content.Designs)
        {
            var bytes = DesignBytes.Encode(source);
            var copy = DesignBytes.Decode(bytes, SHA256.HashData(bytes), Content);
            Assert.Equal(bytes, DesignBytes.Encode(copy));
            Assert.Equal(source.Flight, copy.Flight);
            Assert.Equal(source.Stats, copy.Stats);
        }
    }

    [Fact]
    public void RejectsBadHashTruncationOversizeAndTrailingData()
    {
        var bytes = DesignBytes.Encode(Content.Starter);
        Assert.Throws<InvalidDataException>(() => DesignBytes.Decode(bytes, new byte[32], Content));
        for (var length = 0; length < bytes.Length; length++)
        {
            var truncated = bytes[..length];
            Assert.Throws<InvalidDataException>(() => DesignBytes.Decode(truncated, SHA256.HashData(truncated), Content));
        }
        var extra = new byte[bytes.Length + 1];
        bytes.CopyTo(extra, 0);
        Assert.Throws<InvalidDataException>(() => DesignBytes.Decode(extra, SHA256.HashData(extra), Content));
        var oversized = new byte[Content.BlockTransfers.MaxBytes + 1];
        Assert.Throws<InvalidDataException>(() => DesignBytes.Decode(oversized, SHA256.HashData(oversized), Content));
    }

    [Fact]
    public void RejectsMalformedDataEvenWithItsCorrectHash()
    {
        var original = DesignBytes.Encode(Content.Starter);
        // The encoding, the name, then the class, the colour, the records' length and the records.
        var metadata = 5 + original[4];
        foreach (var (offset, value) in new[]
        {
            (0, 99),
            (metadata, 200),
            (metadata + 1, BitConverter.SingleToInt32Bits(float.NaN)),
            (metadata + 5, BitConverter.SingleToInt32Bits(float.PositiveInfinity)),
            (metadata + 13, int.MaxValue),
            (metadata + 17, int.MaxValue),
        })
        {
            var bytes = (byte[])original.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), value);
            Assert.Throws<InvalidDataException>(() => DesignBytes.Decode(bytes, SHA256.HashData(bytes), Content));
        }
    }

}
