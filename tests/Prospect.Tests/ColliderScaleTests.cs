using System.Diagnostics;
using System.Numerics;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// Part ships of a thousand solids against each other: what a contact search costs when two long hulls are near each
/// other all along and touch, if at all, at their far ends. The figures are printed (<c>COST</c> lines, shown with
/// <c>-showLiveOutput</c>); what is held is that the contact is found, that a near miss is one, and that neither
/// takes memory. For figures to compare, run with <c>DOTNET_TieredCompilation=0</c>: the run is too short for the
/// runtime to have optimised the code otherwise.
/// </summary>
public sealed class ColliderScaleTests(ITestOutputHelper output)
{
    private static readonly GameContent Content = GameContent.Load();

    /// <summary>A sheet of blocks to carry a part ship's mass and hit points: one block a solid.</summary>
    private static HullDesign Carrier(int owners)
    {
        var boxes = Enumerable.Range(0, owners).Select(i => new DesignBox(new(0, i % 16 * 2, i / 16 * 2),
            new(2, 2, 2), new BlockType { Id = "test", Name = "Hull", Core = i == 0, Mass = 10, Hull = 1e6f })).ToArray();
        return HullDesign.Of(new BoxDesign("Carrier", 1, boxes, Content.Blocks.Limits, "test"), Content.Rules);
    }

    /// <summary>
    /// A hull 500 m long and two metres across: 250 rings of four solids along z, each ring twisted seven degrees on
    /// the one before, so every solid is turned. With <paramref name="aerial"/> the first solid, at the far end from
    /// where these tests touch, is a rod a tenth of a metre thick.
    /// </summary>
    private static HullDesign Long(bool aerial)
    {
        const int count = 1000;
        var solids = new HullCollider[count];
        for (var i = 0; i < count; i++)
        {
            var ring = i / 4;
            var twist = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, ring * 7 % 360 * (MathF.PI / 180));
            twist = Quaternion.Normalize(twist);
            var corner = new Vector3((i & 1) - 0.5f, (i >> 1 & 1) - 0.5f, 0);
            var centre = Vector3.Transform(corner, twist) + new Vector3(0, 0, (ring - 124.5f) * 2);
            solids[i] = new HullCollider(i, 0, centre, aerial && i == 0 ? new(0.05f, 0.05f, 1) : new(0.5f, 0.5f, 1), twist, BlockShape.Box);
        }

        return Carrier(count).WithColliders(solids);
    }

    /// <summary>
    /// Two hulls of a thousand solids each. In a near miss the second lies beside the first, half a degree off its
    /// line, and flies along it: their bounds overlap from end to end and nothing touches. At the tips the second
    /// lies across the first's far end and flies into it, so the two solids that touch are the last the first has
    /// and the first the second has, a ship's length from either middle.
    /// </summary>
    [Theory]
    [InlineData("near miss", false)]
    [InlineData("tips touch", false)]
    [InlineData("tips touch", true)]
    public void TwoShipsOfAThousandSolidsMeetAtTheirTipsOrNotAtAll(string kind, bool aerial)
    {
        var design = Long(aerial);
        Assert.Equal(1000, design.Colliders.Length);
        using var hulls = new HullStore(2);
        var field = new HullField(hulls, [design], authoritative: false);
        hulls.Create(1, 0, design, default);
        hulls.Create(2, 0, design, default);
        var origin = Content.Galaxy.CenterOf(new(0, 100, 0));
        var first = HullState.Spawn(origin, design.Flight);
        var touch = kind == "tips touch";
        // Across the far end, a fifth of a metre short of it; or alongside, six metres off and half a degree out of line.
        var second = HullState.Spawn(origin + (touch ? new Vector3(249, 0, 251.2f) : new Vector3(6, 0, 0)), design.Flight);
        second.Orientation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, (touch ? 90 : 0.5f) * (MathF.PI / 180)));
        second.Velocity = touch ? new(0, 0, -30) : new(0, 0, 40);
        (first.Shield, first.ShieldOffline, second.Shield, second.ShieldOffline) = (0, true, 0, true);
        void Step()
        {
            hulls.State(0) = first;
            hulls.State(1) = second;
            field.BeginRound();
            field.Step(1, default);
        }

        for (var i = 0; i < 40; i++) Step();
        var probe = new AllocationProbe();
        // The best of several batches: the machine is rarely idle, and the least time is the nearest to the cost.
        var best = double.MaxValue;
        for (var batch = 0; batch < 8; batch++)
        {
            var time = Stopwatch.StartNew();
            for (var i = 0; i < 25; i++)
                while (probe.Measuring()) Step();
            best = Math.Min(best, time.Elapsed.TotalMicroseconds / 25);
        }

        output.WriteLine($"COST hull, two of 1,000 solids, {kind}{(aerial ? ", an aerial at the far end" : "")}: {best:F1} us a step");
        Assert.Equal(0, probe.Bytes);
        if (!touch)
        {
            Assert.True((hulls.State(1).Velocity - second.Velocity).LengthSquared() < 1e-4f, "A near miss was a hit.");
            Assert.Equal(first.Velocity, hulls.State(0).Velocity);
            return;
        }

        // It was checked by the far end of the other, lightly, for a push that far out mostly turns a hull; and only
        // solids at the two tips were named.
        Assert.True(hulls.State(1).Velocity.Z > second.Velocity.Z + 0.1f, "The tips touched and nothing was found.");
        var scratch = field.Body(1).Scratch!;
        Assert.True(scratch.ContactCount > 0);
        for (var i = 0; i < scratch.ContactCount; i++)
        {
            Assert.True(scratch.OwnContacts[i].Block < 8, $"The stepping hull was touched at solid {scratch.OwnContacts[i].Block}.");
            Assert.True(scratch.OtherContacts[i].Block >= 992, $"The other hull was touched at solid {scratch.OtherContacts[i].Block}.");
        }
    }
}
