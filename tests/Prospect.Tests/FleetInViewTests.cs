using System.Numerics;
using Prospect.Engine.Net;
using Prospect.Game.Client;
using Prospect.Game.Protocol;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>What a client's tick does when a whole fleet comes into view between two snapshots.</summary>
public sealed class FleetInViewTests
{
    /// <summary>
    /// A ship of as many parts as the game can carry, and the content it is in: a copy whose part catalogue allows
    /// more than that, as the shipped one stops at 128.
    /// </summary>
    private static readonly (GameContent Content, int Design) Large = Longest();

    private static (GameContent, int) Longest()
    {
        using var files = new ContentCopy();
        files.Replace("parts/industrial.json", "\"maxParts\": 128", "\"maxParts\": 2000")
            .Replace("parts/industrial.json", "\"maxDepth\": 32", "\"maxDepth\": 2000")
            .Replace("parts/industrial.json", "\"maxBoxes\": 256", "\"maxBoxes\": 4000")
            .Replace("parts/industrial.json", "\"maxBytes\": 4096", "\"maxBytes\": 32000")
            .Replace("parts/industrial.json", "\"maxJsonBytes\": 65536", "\"maxJsonBytes\": 4000000")
            .Replace("parts/industrial.json", "\"maxExtentMm\": 100000", "\"maxExtentMm\": 100000000");
        var content = files.Load();
        var design = TestShips.Chain(content, [.. Enumerable.Repeat("truss", PartAdmission.MaxParts - 1)]);
        Assert.Equal(PartAdmission.MaxParts, design.BlockCount);
        return (content.WithDesign(design), content.Designs.Length);
    }

    [Theory]
    [InlineData(33)]
    [InlineData(ClientWorld.MaxViews)]
    public void AFleetOfTheLargestShipsComesIntoViewWithoutTakingMemory(int fleet)
    {
        // Once to warm the code up, then in a world that has never seen more than its own hull.
        Fly(fleet, new AllocationProbe());
        var probe = new AllocationProbe();
        while (probe.Run())
            Fly(fleet, probe);
        Assert.Equal(0, probe.Bytes);
    }

    private static void Fly(int fleet, AllocationProbe probe)
    {
        using var world = new ClientWorld(Large.Content);
        world.SetPlayer(1);
        world.SetOwnHull(1 << 16);
        var snapshot = new SessionSnapshot(Large.Content);
        var alone = Message(1, 100);
        var together = Message(fleet, 103);
        Take(world, alone, 100);
        Assert.Equal(1, Publish(world, snapshot, 100));

        probe.Start();
        Take(world, together, 103);
        var count = Publish(world, snapshot, 103);
        probe.Stop();

        // Every view has the whole of its three sets, and no two views share a word.
        Assert.Equal(fleet, count);
        var parts = Large.Content.Designs[Large.Design].BlockCount;
        var words = 0;
        for (var i = 0; i < count; i++)
        {
            ref readonly var view = ref snapshot.Hulls[i];
            Assert.Equal(parts, BlockSet.Count(view.Blocks.Span));
            Assert.Equal(0, BlockSet.Count(view.Cracked.Span));
            Assert.Equal(0, BlockSet.Count(view.Leaking.Span));
            words += view.Blocks.Length + view.Cracked.Length + view.Leaking.Length;
        }

        Assert.Equal(fleet * 3 * BlockSet.WordCount(parts), words);
    }

    [Fact]
    public void APublicationHasRoomForTheMostPartsAnyCatalogueMayAllow()
    {
        var words = ClientWorld.MaxViews * 3 * BlockSet.WordCount(PartAdmission.MaxParts);
        Assert.Equal(ClientWorld.ViewWords, words);
        Assert.Equal(words, new SessionSnapshot(Large.Content).BlockWords.Length);
    }

    private static int Publish(ClientWorld world, SessionSnapshot into, long tick) =>
        world.BuildViews(into.Hulls, into.BlockWords, into.OwnTanks, tick, tick, out _);

    private static void Take(ClientWorld world, byte[] message, long tick)
    {
        var reader = new NetReader(message.AsSpan(1));
        world.OnSnapshot(ref reader, tick);
    }

    /// <summary>A snapshot of <paramref name="hulls"/> intact ships in a line, the player's first.</summary>
    private static byte[] Message(int hulls, long tick)
    {
        var writer = new NetWriter(new byte[SnapshotHeader.MaxSnapshotBytes]);
        new SnapshotHeader { ServerTick = tick, OwnHull = 1 << 16, HullCount = (byte)hulls }.Write(ref writer);
        for (var i = 0; i < hulls; i++)
            new HullRecord
            {
                Id = (uint)(1 << 16 | i),
                Owner = (uint)(1 + i),
                Design = (byte)Large.Design,
                HasHealth = true,
                State = HullState.Spawn(new Double3(i * 3000, 0, 0), Large.Content.Designs[Large.Design].Flight),
            }.Write(ref writer);
        return writer.Written.ToArray();
    }
}
