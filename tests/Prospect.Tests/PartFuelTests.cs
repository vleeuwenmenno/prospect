using System.Numerics;
using System.Text.Json.Nodes;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// Fuel kept through an edit of a ship of parts (<see cref="PartFuel"/>): the same part keeps its own, the rest is
/// pumped into the room left in the tree's order, and only what finds no room is dumped.
/// </summary>
public sealed class PartFuelTests
{
    private static readonly GameContent Content = GameContent.Load();

    private static PartInstance Part(string type, string size, int parent = -1, string? on = null, string? with = null, int steps = 0, int u = 0, int v = 0) =>
        new(type, size, steps, parent, parent < 0 ? default : new PartAttachment(on, with, default, u, v));

    private static HullDesign Ship(GameContent content, params PartInstance[] parts)
    {
        Assert.True(PartRules.TryCreate(content.Parts, parts, preorder: false, out var tree, out _, out var error), error);
        return HullDesign.OfParts("Tanker", HullClass.Ship, new Vector3(0.3f, 0.4f, 0.5f), tree!, content.Rules, content.Blocks.Limits);
    }

    /// <summary>Cockpit, a body, then tanks in a row behind it, each of the steps given, and an engine.</summary>
    private static HullDesign Row(params int[] tanks)
    {
        var parts = new List<PartInstance> { Part("cockpit", "S"), Part("fuselage", "S", 0, "tail", "nose", steps: 2) };
        foreach (var steps in tanks) parts.Add(Part("tank", "S", parts.Count - 1, "tail", "nose", steps: steps));
        parts.Add(Part("engine", "S", parts.Count - 1, "tail", "nose"));
        return Ship(Content, [.. parts]);
    }

    private static double[] Carry(HullDesign from, double[] held, HullDesign to, out FuelTanks dumped)
    {
        var levels = new double[to.Tanks.Length];
        Array.Fill(levels, double.NaN);
        dumped = PartFuel.Transfer(from, held, to, levels);
        return levels;
    }

    [Fact]
    public void TheSameTreeKeepsEveryTankToTheBit()
    {
        var ship = Row(2, 4, 3);
        Assert.Equal(3, ship.Tanks.Length);
        double[] held = [1234.5678901234, 0, 7800];
        Assert.Equal(held, Carry(ship, held, Row(2, 4, 3), out var dumped));
        Assert.Equal(default, dumped);
    }

    [Fact]
    public void ATankKeepsItsFuelWhereTheTreeChangedAroundIt()
    {
        // A medium truss ends in two small nodes side by side. One tank on the starboard node; then a second on the
        // port node, which comes before it in the tree's order, and a battery on the cockpit's pad. The first tank
        // is now the second in the list and has another part number, and it is still the same part.
        PartInstance[] trunk = [Part("cockpit", "S"), Part("adapter", "S", 0, "tail", "nose"), Part("truss", "M", 1, "tail", "nose", steps: 1)];
        var from = Ship(Content, [.. trunk, Part("tank", "S", 2, "tailStarboard", "nose", steps: 2)]);
        var to = Ship(Content, [.. trunk, Part("tank", "S", 2, "tailStarboard", "nose", steps: 2), Part("tank", "S", 2, "tailPort", "nose", steps: 4), Part("battery", "S", 0, "top", "base")]);
        Assert.Equal("tailPort", to.Parts!.Parts[to.Tanks[0].Block].Join.On);
        Assert.NotEqual(from.Tanks[0].Block, to.Tanks[1].Block);
        Assert.Equal([0d, 4000d], Carry(from, [4000], to, out var dumped));
        Assert.Equal(default, dumped);

        // And back: the port tank goes, and its fuel is pumped into the room the starboard one has.
        Assert.Equal([4000d + 1200d], Carry(to, [7000, 4000], from, out dumped));
        Assert.Equal(5800f, dumped.Bipropellant);
    }

    [Fact]
    public void ALargerTankInTheSamePlaceKeepsItAllAndASmallerOnePumpsTheRestOn()
    {
        // A two-step tank holds 5,200 kg, a four-step one 10,400 kg. The part in the first tank's place is "the
        // same part" whatever its length.
        var from = Row(4, 2);
        Assert.Equal([10400f, 5200f], [from.Tanks[0].Capacity, from.Tanks[1].Capacity]);
        Assert.Equal([10000d, 1000d], Carry(from, [10000, 1000], Row(6, 2), out var dumped));
        Assert.Equal(default, dumped);

        // Shorter: it keeps what it holds, and the rest goes to the room behind it.
        Assert.Equal([5200d, 1000d + 4800d], Carry(from, [10000, 1000], Row(2, 3), out dumped));
        Assert.Equal(default, dumped);

        // With no room behind it either, only the shortage is dumped.
        var levels = Carry(from, [10000, 5000], Row(2, 2), out dumped);
        Assert.Equal([5200d, 5200d], levels);
        Assert.Equal(4600f, dumped.Bipropellant);
    }

    [Fact]
    public void ATankTakenAwayOrMovedIsPumpedIntoTheRoomLeftInTheTreesOrder()
    {
        // The second tank is gone: its fuel goes to the first, which has room for some of it.
        var from = Row(2, 4);
        var levels = Carry(from, [1000, 9000], Row(2), out var dumped);
        Assert.Equal([5200d], levels);
        Assert.Equal(4800f, dumped.Bipropellant);

        // The first tank is gone, so the one that was behind it now sits where the first sat: it is the part in
        // the first one's place, keeps the first one's fuel and takes the rest of what there was.
        levels = Carry(from, [1000, 9000], Row(4), out dumped);
        Assert.Equal([10000d], levels);
        Assert.Equal(default, dumped);

        // A tank slid along a pad is another part: here both trees have one tank on a truss's side, a step apart,
        // and the fuel is pumped, which with one tank comes to the same kilograms.
        var plan = PartFuel.Plan(from, [1000, 9000], Row(2, 2, 2), new double[3]);
        Assert.Equal(10000f, plan.Before.Bipropellant);
        Assert.Equal(10000f, plan.After.Bipropellant);
        Assert.Equal(3800f, plan.Moved.Bipropellant);
        Assert.Equal(default, plan.Dumped);
    }

    [Fact]
    public void TheMatchIsThePathOfAttachmentsFromTheCommandPart()
    {
        var from = Row(2, 4);
        var to = Row(2, 4, 2);
        var same = new int[to.Parts!.Parts.Length];
        PartFuel.Match(from.Parts!, to.Parts, same);

        // Cockpit, body and both tanks are where they were; the third tank stands where the engine stood, and the
        // engine behind it is new to the tree.
        Assert.Equal([0, 1, 2, 3, 4, -1], same);

        // The place is the path and nothing else. A truss put in before the body moves everything one step down
        // the row: the truss stands in the body's place, the body in the first tank's and the one tank left in the
        // second tank's, whose fuel it therefore keeps.
        var moved = Ship(Content,
            Part("cockpit", "S"),
            Part("truss", "S", 0, "tail", "nose", steps: 1),
            Part("fuselage", "S", 1, "tail", "nose", steps: 2),
            Part("tank", "S", 2, "tail", "nose", steps: 2));
        same = new int[4];
        PartFuel.Match(from.Parts!, moved.Parts!, same);
        Assert.Equal([0, 1, 2, 3], same);
        Assert.Equal("fuselage", from.Parts!.Parts[same[1]].Type);

        // What stands in a tank's place but is no tank takes nothing: the first tank's fuel is pumped, here into
        // no room at all, and dumped with what the smaller tank could not keep.
        Assert.Equal([5200d], Carry(from, [1000, 9000], moved, out var dumped));
        Assert.Equal(4800f, dumped.Bipropellant);

        // A part on another node of the same parent is another part.
        PartInstance[] trunk = [Part("cockpit", "S"), Part("adapter", "S", 0, "tail", "nose"), Part("truss", "M", 1, "tail", "nose", steps: 1)];
        var port = Ship(Content, [.. trunk, Part("tank", "S", 2, "tailPort", "nose", steps: 2)]);
        var starboard = Ship(Content, [.. trunk, Part("tank", "S", 2, "tailStarboard", "nose", steps: 2)]);
        same = new int[4];
        PartFuel.Match(port.Parts!, starboard.Parts!, same);
        Assert.Equal([0, 1, 2, -1], same);
    }

    [Fact]
    public void FuelsNeverMixAndAHeldFigureThatIsNoAmountCountsAsOne()
    {
        // The shipped parts burn one fuel. With the medium tank made a hydrazine tank, a ship holds two.
        using var files = new ContentCopy();
        var catalogue = JsonNode.Parse(files.Read("parts/industrial.json"))!;
        foreach (var part in catalogue["parts"]!.AsArray())
            if (part!["id"]!.GetValue<string>() == "tank" && part["size"]!.GetValue<string>() == "M") part["fuel"] = "hydrazine";
        files.Write("parts/industrial.json", catalogue.ToJsonString());
        var content = files.Load();

        PartInstance[] Two(int small, int medium) =>
        [
            Part("cockpit", "S"),
            Part("tank", "S", 0, "tail", "nose", steps: small),
            Part("adapter", "S", 1, "tail", "nose"),
            Part("tank", "M", 2, "tail", "nose", steps: medium),
        ];
        var from = Ship(content, Two(4, 2));
        Assert.Equal([FuelKind.Bipropellant, FuelKind.Hydrazine], [from.Tanks[0].Kind, from.Tanks[1].Kind]);

        // The small tank shrinks and the medium one has room: the bipropellant that does not fit is dumped, never
        // pumped into the hydrazine tank.
        var to = Ship(content, Two(2, 4));
        var levels = new double[2];
        var plan = PartFuel.Plan(from, [9000, 3000], to, levels);
        Assert.Equal([5200d, 3000d], levels);
        Assert.Equal(3800f, plan.Dumped.Bipropellant);
        Assert.Equal(0f, plan.Dumped.Hydrazine);
        Assert.Equal(0f, plan.Moved.Bipropellant);

        // What a tank cannot hold is not an amount: below nothing and not a number are nothing, above the tank is
        // a full tank. Nothing a caller hands in makes fuel.
        levels = [double.NaN, double.NaN];
        PartFuel.Transfer(from, [double.NaN, -5], to, levels);
        Assert.Equal([0d, 0d], levels);
        PartFuel.Transfer(from, [double.PositiveInfinity, 1e12], to, levels);
        Assert.Equal([5200d, (double)from.Tanks[1].Capacity], levels);
        PartFuel.Transfer(from, [], to, levels);
        Assert.Equal([0d, 0d], levels);
    }

    [Fact]
    public void CarryingFuelTakesNoMemory()
    {
        var from = Row(2, 4, 3, 2);
        var to = Row(3, 2, 4);
        double[] held = [5000, 9000, 100, 5200];
        var levels = new double[to.Tanks.Length];
        PartFuel.Transfer(from, held, to, levels);
        var probe = new AllocationProbe();
        for (var n = 0; n < 200; n++)
            while (probe.Measuring()) PartFuel.Transfer(from, held, to, levels);
        Assert.Equal(0, probe.Bytes);
        Assert.Equal(19300d, levels.Sum(), 6);
    }
}
