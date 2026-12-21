using System.Runtime.InteropServices;
using Prospect.Game;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// A wreck of a ship of parts is built once the wreckage pass knows it survives (<see cref="BlockStateStore.SetBranch"/>),
/// from the parent's parts as they were when it split. It must come out as the wreck made the old way did, by
/// copying the parent's state and losing every part outside the branch in part order: the same parts, hit points,
/// fuel, loss log, revision, hit total, lost cores, sums and collision counts, to the bit. Saves and clients read all
/// of them.
/// </summary>
public sealed class PartBranchStateTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABranchBuiltFromTheSplitIsTheBranchCopiedAndCutToTheBit(bool dense)
    {
        var content = GameContent.Load();
        HullDesign design;
        if (dense)
        {
            var bytes = HostileParts.Design(content.Parts, PartAdmissionTests.Dense(content.Parts, 30));
            design = DesignBytes.Decode(bytes, System.Security.Cryptography.SHA256.HashData(bytes), content);
        }
        else
            design = content.WithPartShip().Designs[^1];
        Assert.NotNull(design.Parts);

        using var states = new BlockStateStore();
        var branches = new PartBranches();
        var parts = new SplitPart[design.BlockCount];
        var compared = 0;
        for (var seed = 0; seed < 200; seed++)
        {
            var random = new Random(seed);
            var parent = states.Create(design, hitPoints: true);
            var fuel = new double[design.Tanks.Length];
            for (var t = 0; t < fuel.Length; t++) fuel[t] = random.NextDouble() * 500;
            Assert.True(states.SetTanks(parent, fuel));

            // Hits that wear parts down and hits that take them, in an order of their own.
            var hits = random.Next(1, Math.Max(2, design.BlockCount / 3));
            for (var h = 0; h < hits; h++)
            {
                var part = random.Next(design.BlockCount);
                var intact = design.IntactHitPoints[part];
                if (BlockSet.Has(states.Alive(parent), part)) states.RamShares(parent)[part] = (uint)random.Next();
                states.Hit(parent, part, random.Next(3) == 0 ? intact * 2 : intact * (float)random.NextDouble() * 0.9f);
            }

            var wreck = random.Next(4) == 0;
            branches.Find(design.Parts!, states.Alive(parent), wreck);
            var losses = states.Losses(parent);
            var health = states.HitPoints(parent);
            var tanks = states.Tanks(parent);
            for (var part = 0; part < design.BlockCount; part++)
                parts[part] = new SplitPart(branches.Pieces[part], part < losses.Length ? losses[part] : 0,
                    health[part], design.TankOf(part) is >= 0 and var tank ? tanks[tank] : 0, states.RamShares(parent)[part]);

            for (var piece = 0; piece < branches.Count; piece++)
            {
                if (piece == branches.Kept) continue;
                var copied = states.Create(design, hitPoints: true);
                states.CopyFrom(copied, states, parent);
                for (var part = 0; part < design.BlockCount; part++)
                    if (branches.Pieces[part] != piece) states.Lose(copied, part);

                var built = states.Create(design, hitPoints: true);
                states.SetBranch(built, parts, piece, losses.Length, states.HitTotal(parent));
                Same(states, copied, built, $"seed {seed}, piece {piece}");
                states.Release(copied);
                states.Release(built);
                compared++;
            }

            states.Release(parent);
        }

        Assert.True(compared > 100, $"only {compared} branches were compared");
    }

    private static void Same(BlockStateStore states, BlockStateHandle expected, BlockStateHandle actual, string what)
    {
        Assert.True(states.Alive(expected).SequenceEqual(states.Alive(actual)), $"{what}: parts");
        Assert.True(states.Losses(expected).SequenceEqual(states.Losses(actual)), $"{what}: losses");
        Assert.Equal(states.Revision(expected), states.Revision(actual));
        Assert.Equal(states.CoresLost(expected), states.CoresLost(actual));
        Assert.Equal(BitConverter.DoubleToInt64Bits(states.HitTotal(expected)), BitConverter.DoubleToInt64Bits(states.HitTotal(actual)));
        Assert.True(MemoryMarshal.AsBytes(states.HitPoints(expected)).SequenceEqual(MemoryMarshal.AsBytes(states.HitPoints(actual))), $"{what}: hit points");
        Assert.True(MemoryMarshal.AsBytes(states.Tanks(expected)).SequenceEqual(MemoryMarshal.AsBytes(states.Tanks(actual))), $"{what}: fuel");
        Assert.True(states.RamShares(expected).SequenceEqual(states.RamShares(actual)), $"{what}: what rams took");
        Assert.True(states.CollisionCounts(expected).SequenceEqual(states.CollisionCounts(actual)), $"{what}: collision counts");
    }
}
