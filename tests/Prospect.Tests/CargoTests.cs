using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Prospect.Client.Render;
using Prospect.Engine.Jobs;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

public sealed class CargoTests
{
    private static readonly GameContent Content = GameContent.Load();
    private static readonly CargoCatalog Cargo = Content.Cargo;

    [Fact]
    public void ExactFitsCapacityAndFixedOrientation()
    {
        Assert.Equal(8, CargoPacking.Capacity(Cargo, new(1, 1, 1), 1));
        Assert.Equal(64, CargoPacking.Capacity(Cargo, new(2, 2, 2), 1));
        Assert.Equal(0, CargoPacking.Capacity(Cargo, new(1, 1, 1), .25f));
        Assert.Equal(1, CargoPacking.Capacity(Cargo, new(2, 2, 2), .25f));
        Assert.Equal(6, CargoPacking.Largest(Cargo, new(2, 2, 2), 1));
        Assert.Equal(7, CargoPacking.Largest(Cargo, new(4, 2, 2), 1));
        Assert.Equal(6, CargoPacking.Largest(Cargo, new(2, 4, 2), 1));
        Assert.Equal(-1, CargoPacking.Largest(Cargo, new(1, 1, 1), .25f));
        Span<byte> occupied = stackalloc byte[64];
        Span<CargoPlacement> slots = stackalloc CargoPlacement[8];
        Assert.True(CargoPacking.TryPack(Cargo, new(2, 2, 2), 1, [6], occupied, slots));
        Assert.Equal(new CargoPlacement(6, default), slots[0]);
        Assert.False(CargoPacking.TryPack(Cargo, new(2, 2, 2), 1, [6, 0], occupied, slots));
        Assert.False(CargoPacking.TryPack(Cargo, new(2, 2, 2), 1, [7], occupied, slots));
        Assert.False(CargoPacking.TryPack(Cargo, new(1, 1, 1), 1, [-1], occupied, slots));
        Assert.True(CargoPacking.TryPack(Cargo, new(2, 2, 2), 1, [3, 3, 3, 3, 3, 3, 3, 3], occupied, slots));
        Assert.Equal(8, Content.Blocks.Get("cargo").Cargo);
        Assert.Equal(64, BoxDesign.Scale(Content.Blocks.Get("cargo"), "cargo", 8, 8));
    }

    [Fact]
    public void CanonicalLargestFirstNonOverlappingAndAllocationFree()
    {
        var occupied = new byte[64];
        var a = new CargoPlacement[5];
        var b = new CargoPlacement[5];
        int[] forward = [0, 1, 2, 3, 4], reverse = [4, 3, 2, 1, 0];
        Assert.True(CargoPacking.TryPack(Cargo, new(2, 2, 2), 1, forward, occupied, a));
        Assert.Equal(31, occupied.Sum(x => x));
        Assert.True(CargoPacking.TryPack(Cargo, new(2, 2, 2), 1, reverse, occupied, b));
        Assert.Equal(a, b);
        Assert.Equal(4, a[0].Size);
        Assert.Equal(default, a[0].At);
        var allocation = new AllocationProbe();
        while (allocation.Measuring())
            CargoPacking.TryPack(Cargo, new(2, 2, 2), 1, forward, occupied, a);
        Assert.Equal(0, allocation.Bytes);
    }

    [Theory]
    [InlineData("units", "3")]
    [InlineData("shape", "[1,1,1]")]
    [InlineData("hull", "-1")]
    [InlineData("name", "\"XXS\"")]
    public void InvalidSizesAreRefused(string field, string value)
    {
        using var copy = new ContentCopy();
        var json = JsonNode.Parse(copy.Read("blocks/cargo.json"))!;
        json["sizes"]![1]![field] = JsonNode.Parse(value);
        Assert.Throws<InvalidDataException>(() => CargoCatalog.Parse(Encoding.UTF8.GetBytes(json.ToJsonString())));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(2)]
    public void InvalidUnitEdgesAreRefused(float unit)
    {
        using var copy = new ContentCopy();
        var json = JsonNode.Parse(copy.Read("blocks/cargo.json"))!;
        json["unitSize"] = unit;
        Assert.Throws<InvalidDataException>(() => CargoCatalog.Parse(Encoding.UTF8.GetBytes(json.ToJsonString())));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3601)]
    public void InvalidPickupDelayIsRefused(float delay)
    {
        using var copy = new ContentCopy();
        var json = JsonNode.Parse(copy.Read("blocks/cargo.json"))!;
        json["pickupDelaySeconds"] = delay;
        Assert.Throws<InvalidDataException>(() => CargoCatalog.Parse(Encoding.UTF8.GetBytes(json.ToJsonString())));
    }

    [Fact]
    public void RetuningTheUnitAndCapacityTogetherKeepsTheGridAndFiguresConsistent()
    {
        using var copy = new ContentCopy();
        copy.Replace("blocks/cargo.json", "\"unitSize\": 0.5", "\"unitSize\": 0.25");
        copy.Replace("blocks/blocks.json", "\"cargo\": 8", "\"cargo\": 64");
        var tuned = copy.Load();
        Assert.NotEqual(Content.Identity, tuned.Identity);
        Assert.Equal(tuned.Blocks.Get("cargo").Cargo, CargoPacking.Capacity(tuned.Cargo, new(1, 1, 1), 1));
    }

}
