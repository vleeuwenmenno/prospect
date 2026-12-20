using System.Numerics;
using Prospect.Engine.IO;
using Prospect.Game.Protocol;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// What "the same part" is across an edit of a ship of parts (<see cref="PartFuel.Match"/>): the same path of
/// attachments from the command part under the same kinds of part. The fault these tests reproduce: by the path
/// alone, a segment put into a chain left every part behind it at the path of the part before it, so each bin's ore,
/// each tank's fuel and each rack's containers moved one part along.
/// </summary>
public sealed class PartEditMatchTests(ITestOutputHelper output)
{
    private static readonly GameContent Content = GameContent.Load();

    private static PartTree Tree(params PartInstance[] parts)
    {
        Assert.True(PartRules.TryCreate(Content.Parts, parts, preorder: false, out var tree, out _, out var error), error);
        return tree!;
    }

    private static HullDesign Ship(params PartInstance[] parts) =>
        HullDesign.OfParts("Chain", HullClass.Ship, new Vector3(0.3f, 0.4f, 0.5f), Tree(parts), Content.Rules, Content.ShipRules.Limits);

    private static PartInstance Behind(string type, int parent, int steps = 0, string size = "S") => new(type, size, steps, parent, new("tail", "nose"));

    private static int[] Match(PartTree from, PartTree to)
    {
        var same = new int[to.Parts.Length];
        Array.Fill(same, int.MinValue);
        PartFuel.Match(from, to, same);
        return same;
    }

    /// <summary>
    /// A tree's parts with a segment put in between a part and what it hangs on: the segment takes the part's joint
    /// and the part goes on the segment's tail, as a player who lengthens a chain leaves it.
    /// </summary>
    internal static PartInstance[] Insert(ReadOnlySpan<PartInstance> parts, int before, string type, string size, int steps)
    {
        var longer = new List<PartInstance>(parts.Length + 1);
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (i == before)
            {
                longer.Add(new(type, size, steps, part.Parent, part.Join with { Angles = default }));
                longer.Add(part with { Parent = before, Join = part.Join with { On = "tail", U = 0, V = 0 } });
                continue;
            }

            longer.Add(part with { Parent = part.Parent >= before ? part.Parent + 1 : part.Parent });
        }

        return [.. longer];
    }

    /// <summary>The rule as it was: the path of attachments alone. Kept to say what the new rule adds to it.</summary>
    private static int[] ByPath(PartTree from, PartTree to)
    {
        var old = from.Parts;
        var parts = to.Parts;
        var same = new int[parts.Length];
        for (var i = 1; i < parts.Length; i++)
        {
            var parent = same[parts[i].Parent];
            same[i] = -1;
            if (parent < 0) continue;
            for (var k = parent + 1; k < old.Length; k++)
            {
                if (old[k].Parent != parent || old[k].Join.U != parts[i].Join.U || old[k].Join.V != parts[i].Join.V || old[k].Join.On != parts[i].Join.On) continue;
                same[i] = k;
                break;
            }
        }

        return same;
    }

    // ---------------------------------------------------------------- the rule

    [Fact]
    public void ASegmentPutIntoAChainMatchesNothingBehindIt()
    {
        PartInstance[] ship = [new("cockpit", "S"), Behind("fuselage", 0, 3), Behind("oreHopper", 1), Behind("oreBin", 2, 2), Behind("oreBin", 3, 2), Behind("oreBin", 4, 2), Behind("tank", 5, 2), Behind("tank", 6, 2)];
        var from = Tree(ship);
        var to = Tree(Insert(ship, 2, "fuselage", "S", 2));

        // By the path alone the hopper is taken for the first bin, each bin for the next and a tank for a tank.
        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7, -1], ByPath(from, to));

        // The cockpit and the fuselage are themselves; the new segment stands where the hopper stood and is none
        // of the old parts, so nothing behind it is either.
        Assert.Equal([0, 1, -1, -1, -1, -1, -1, -1, -1], Match(from, to));

        // And taken out again, the other way round.
        Assert.Equal([0, 1, -1, -1, -1, -1, -1, -1], Match(to, from));
    }

    [Fact]
    public void TheSameTreeALongerPartAndAnotherChoiceAreTheSamePart()
    {
        PartInstance[] ship = [new("cockpit", "S"), Behind("fuselage", 0, 3), Behind("tank", 1, 2), Behind("serviceBay", 2), Behind("oreBin", 3, 2), new("thruster", "S", 0, 1, new("portAft", "base", default, 40, -30))];
        var from = Tree(ship);
        int[] each = [0, 1, 2, 3, 4, 5];
        Assert.Equal(each, Match(from, Tree(ship)));

        // Longer and shorter parts along the chain, a part turned on its pad and a bay closed: every part is the
        // part it was. A procedural part's far node keeps its name, so nothing behind it has another path.
        var changed = (PartInstance[])ship.Clone();
        changed[1] = changed[1] with { Steps = 6 };
        changed[2] = changed[2] with { Steps = 5 };
        changed[4] = changed[4] with { Steps = 3 };
        changed[3] = changed[3] with { Options = default(PartChoices).With(PartOption.Cover, PartOption.Closed) };
        changed[5] = changed[5] with { Join = changed[5].Join with { Angles = new PartAngles(0, 0, 90) } };
        Assert.Equal(each, Match(from, Tree(changed)));
        Assert.Equal(each, Match(Tree(changed), from));

        // Slid along its pad, a part is another part, as it was by the path alone.
        var slid = (PartInstance[])ship.Clone();
        slid[5] = slid[5] with { Join = slid[5].Join with { U = 41 } };
        Assert.Equal([0, 1, 2, 3, 4, -1], Match(from, Tree(slid)));
        slid[5] = ship[5] with { Join = ship[5].Join with { V = -31 } };
        Assert.Equal([0, 1, 2, 3, 4, -1], Match(from, Tree(slid)));
    }

    [Fact]
    public void AnotherKindOfPartInTheSamePlaceIsAnotherPartAndSoIsWhatHangsOnIt()
    {
        PartInstance[] ship = [new("cockpit", "S"), Behind("fuselage", 0, 2), Behind("tank", 1, 2), Behind("tank", 2, 2), Behind("engine", 3)];
        var from = Tree(ship);

        // A bin where the first tank stood: the bin is no tank, and the tank behind it hangs on another part.
        var swapped = (PartInstance[])ship.Clone();
        swapped[2] = Behind("oreBin", 1, 2);
        Assert.Equal([0, 1, -1, -1, -1], Match(from, Tree(swapped)));

        // The same type in another size class is another part: the type and the size together name a definition.
        // A node takes one class, so only behind another command part can the same joints hold the same types a class
        // up: an M tank is not the S tank that stood there.
        PartInstance[] small = [new("cockpit", "S"), Behind("fuselage", 0, 2), Behind("tank", 1, 2)];
        PartInstance[] large = [new("cockpit", "M"), Behind("fuselage", 0, 2, "M"), Behind("tank", 1, 2, "M")];
        Assert.Equal([0, -1, -1], Match(Tree(small), Tree(large)));
        Assert.Equal([0, -1, -1], Match(Tree(large), Tree(small)));
        Assert.False(PartFuel.Kind(small[1], large[1]));
        Assert.False(PartFuel.Kind(ship[1], ship[2]));
        Assert.True(PartFuel.Kind(ship[2], ship[3] with { Steps = 9, Options = default(PartChoices).With("x", "y") }));

        // The command parts are each other's whatever they are, and what hangs on them is matched as ever: nothing
        // can be put in before the root, so another cockpit moves no chain. A middle cockpit joins middle parts, so
        // the catalogue's own parts cannot show a child kept here; the rule is asked of the root alone.
        var other = Tree(new PartInstance("cockpit", "M"));
        Assert.Equal(0, Match(from, other)[0]);
        Assert.Equal(0, Match(other, from)[0]);
        Assert.Equal([0, -1, -1, -1, -1], Match(other, from));
    }

    [Fact]
    public void TheRuleIsThePathWithTheSameKindAtEveryStepOverRandomEdits()
    {
        // The three example ships, changed at random: lengths, a segment put in, a branch taken off, a part swapped
        // for another kind with the same nodes. For every pair of trees the rule is what the path alone gave,
        // wherever every part along the way is the same kind, and nothing anywhere else.
        var random = new Random(20261219);
        string[] files = ["skiff", "freighter", "miner"];
        string[] chained = ["fuselage", "truss", "tank", "cargoRack", "oreBin"];
        var pairs = 0;
        var kept = 0;
        var parted = 0;
        foreach (var file in files)
        {
            Assert.True(PartBytes.TryJson(Content.Parts, File.ReadAllBytes(AppPaths.Content("parts", file + ".json")), out var loaded, out var error), error);
            var from = loaded!;
            for (var round = 0; round < 400; round++)
            {
                var parts = from.Parts.ToArray();
                for (var edits = random.Next(1, 4); edits > 0; edits--)
                {
                    var at = random.Next(1, parts.Length);
                    switch (random.Next(4))
                    {
                        case 0:
                            parts[at] = parts[at] with { Steps = parts[at].Steps + random.Next(-1, 2) };
                            break;
                        case 1:
                            if (parts[at].Join.On == "tail" && parts[at].Size == "S") parts = Insert(parts, at, chained[random.Next(chained.Length)], "S", 2);
                            break;
                        case 2:
                            if (Array.TrueForAll(parts, p => p.Parent != at)) parts = [.. parts.Where((_, i) => i != at).Select(p => p with { Parent = p.Parent > at ? p.Parent - 1 : p.Parent })];
                            break;
                        default:
                            if (Array.IndexOf(chained, parts[at].Type) >= 0) parts[at] = parts[at] with { Type = chained[random.Next(chained.Length)], Steps = 2 };
                            break;
                    }
                }

                if (!PartRules.TryCreate(Content.Parts, parts, preorder: false, out var to, out _, out _)) continue;
                foreach (var (a, b) in new[] { (from, to!), (to!, from) })
                {
                    pairs++;
                    var path = ByPath(a, b);
                    var same = Match(a, b);
                    Assert.Equal(0, same[0]);
                    for (var i = 1; i < same.Length; i++)
                    {
                        var kind = path[i] >= 0;
                        for (int n = i, o = path[i]; kind && n > 0; n = b.Parts[n].Parent, o = a.Parts[o].Parent)
                            kind = a.Parts[o].Type == b.Parts[n].Type && a.Parts[o].Size == b.Parts[n].Size;
                        Assert.Equal(kind ? path[i] : -1, same[i]);
                        if (kind) kept++;
                        else if (path[i] >= 0) parted++;
                    }
                }

                // Often the next round starts from the changed ship, so edits add up.
                if (random.Next(3) == 0) from = to!;
                else if (random.Next(8) == 0) from = loaded!;
            }
        }

        output.WriteLine($"MATCH {pairs} pairs of trees: {kept} parts kept by path and kind, {parted} the path alone would have taken for another kind's");
        Assert.True(pairs > 600 && kept > 10000 && parted > 1000, $"{pairs} pairs, {kept} kept, {parted} parted");
    }

    [Fact]
    public void NoTreeHasTwoPartsOnOneSpotSoTheMatchNamesAtMostOnePart()
    {
        // The tree's own rules refuse a second part on a spot that is taken, so parent, node, U and V name at most
        // one part of a tree and the kind only says whether that one is the part asked for.
        PartAttachment pad = new("portFore", "base");
        PartInstance[] crowded = [new("cockpit", "S"), Behind("fuselage", 0, 2), new("thruster", "S", 0, 1, pad), new("miningLaser", "S", 0, 1, pad)];
        Assert.False(PartRules.TryCreate(Content.Parts, crowded, preorder: false, out _, out _, out _));

        // Two lasers on one pad at different places along it are two spots: each is itself, and one slid to the
        // other's place is the other.
        PartInstance[] pair = [new("cockpit", "S"), Behind("fuselage", 0, 2), new("miningLaser", "S", 0, 1, pad with { U = -400 }), new("miningLaser", "S", 0, 1, pad with { U = 400 })];
        var from = Tree(pair);
        Assert.Equal([0, 1, 2, 3], Match(from, from));
        var low = Enumerable.Range(2, 2).Single(i => from.Parts[i].Join.U == -400);
        PartInstance[] one = [pair[0], pair[1], new("miningLaser", "S", 0, 1, pad with { U = -400 })];
        Assert.Equal([0, 1, low], Match(from, Tree(one)));
        PartInstance[] slid = [pair[0], pair[1], new("miningLaser", "S", 0, 1, pad with { U = 0 })];
        Assert.Equal([0, 1, -1], Match(from, Tree(slid)));
    }

    [Fact]
    public void MatchingTakesNoMemory()
    {
        Assert.True(PartBytes.TryJson(Content.Parts, File.ReadAllBytes(AppPaths.Content("parts", "miner.json")), out var miner, out var error), error);
        var to = Tree(Insert(miner!.Parts, 6, "fuselage", "S", 2));
        var same = new int[to.Parts.Length];
        PartFuel.Match(miner, to, same);
        var probe = new AllocationProbe();
        for (var n = 0; n < 64; n++)
            while (probe.Measuring()) PartFuel.Match(miner, to, same);
        Assert.Equal(0, probe.Bytes);
    }

    // ---------------------------------------------------------------- what the parts hold, rule by rule

    [Fact]
    public void FuelBehindANewSegmentIsPumpedByTheTreesOrderAndNotMovedOneTankAlong()
    {
        PartInstance[] ship = [new("cockpit", "S"), Behind("fuselage", 0, 2), Behind("tank", 1, 2), Behind("tank", 2, 2), Behind("tank", 3, 2)];
        var from = Ship(ship);
        var to = Ship(Insert(ship, 2, "fuselage", "S", 2));
        var levels = new double[3];

        // By the path alone the middle tank was taken for the last one and kept its 3,000 kg; the first tank's
        // 1,000 kg, which no part stood for, was pumped into the first room. No tank is the same part now, so both
        // are pumped in the tree's order, into the first tank.
        var plan = PartFuel.Plan(from, [1000, 0, 3000], to, levels);
        Assert.Equal([4000d, 0d, 0d], levels);
        Assert.Equal(4000f, plan.Moved.Bipropellant);
        Assert.Equal(0f, plan.Dumped.Bipropellant);
        Assert.Equal(plan.Before.Bipropellant, plan.After.Bipropellant);

        // A segment behind the tanks changes no tank's place: each keeps its own, to the bit.
        var behind = Ship([.. ship, Behind("fuselage", 4, 2)]);
        plan = PartFuel.Plan(from, [1000.25, 0, 3000.5], behind, levels);
        Assert.Equal([1000.25, 0d, 3000.5], levels);
        Assert.Equal(0f, plan.Moved.Bipropellant);
    }

    [Fact]
    public void OreBehindANewSegmentStaysInItsOwnBin()
    {
        PartInstance[] ship = [new("cockpit", "S"), Behind("fuselage", 0, 3), Behind("oreHopper", 1), Behind("oreBin", 2, 2), Behind("oreBin", 3, 2), Behind("oreBin", 4, 2)];
        var from = Ship(ship);
        var to = Ship(Insert(ship, 2, "fuselage", "S", 2));
        OreBin[] held = [new() { Kg = 5000, Resource = 0, Grade = 0.8f }, new() { Kg = 7000, Resource = 1, Grade = 0.6f }, new() { Kg = 9000, Resource = 2, Grade = 0.9f }];
        var after = new OreBin[3];

        // No bin is the same part, so each bin's ore looks for a bin of its ore and then an empty one, in bin
        // order: the bin it was in. By the path alone the first bin took the second's ore, the second the third's.
        Assert.Equal(0.0, PartOre.Transfer(from, held, to, after));
        Assert.Equal(held, after);

        // Two bins of one ore are poured together, as the spill rule does it: nothing is lost.
        held[1] = new() { Kg = 7000, Resource = 0, Grade = 0.6f };
        Assert.Equal(0.0, PartOre.Transfer(from, held, to, after));
        Assert.Equal(12000.0, after[0].Kg);
        Assert.Equal((0.8f * 5000 + 0.6f * 7000) / 12000, after[0].Grade, 5);
        Assert.Equal(OreBin.Empty, after[2]);
        Assert.Equal(held[2], after[1]);
    }

    // ---------------------------------------------------------------- through a real server edit

    [Fact]
    public void AMinerWithASegmentPutInBeforeItsHopperKeepsEachBinsOreAndItsFuel()
    {
        using var yard = new PartYard(edit: files => files.Replace("ships/fleet.json", "\"file\": \"skiff\"", "\"file\": \"miner\""));
        var rig = yard.Rig;
        var states = rig.Hulls.BlockStates;
        OreBin[] held = [new() { Kg = 5000, Resource = 0, Grade = 0.8f }, new() { Kg = 7000, Resource = 1, Grade = 0.6f }, new() { Kg = 9000, Resource = 2, Grade = 0.9f }];
        Assert.True(states.TrySetOre(rig.Info.BlockState, held, yard.Content.Galaxy.Resources.Length));
        rig.Field.Refit(rig.Slot);
        yard.Step(90);
        Assert.Equal((EditorPhase.Open, EditorReason.None), (yard.Open(0).Phase, yard.Editor(0).Reason));
        var design = yard.DesignOf(yard.Own(0));
        var fuel = yard.Levels(yard.Own(0));
        var hopper = PartShipSaveTests.PartOf(design, "oreHopper");
        var longer = yard.Tree(Insert(design.Parts!.Parts, hopper, "fuselage", "S", 2));
        Assert.Equal(design.BlockCount + 1, longer.Parts.Length);

        var changed = yard.Apply(0, longer, design);
        var slot = PartYard.Index(changed);
        var rebuilt = yard.DesignOf(changed);
        Assert.Equal(hopper + 1, PartShipSaveTests.PartOf(rebuilt, "oreHopper"));
        Assert.Equal(held, PartMiningTests.Bins(rig, slot));

        // The Miner's one tank is behind the bins: it is no longer the same part, and its fuel is pumped back into
        // it, the only room there is. The owner is told the same bins.
        var tank = Assert.Single(fuel);
        Assert.InRange(Assert.Single(yard.Levels(changed)), tank - 200, tank);
        Assert.True(yard.Until(() => yard.Own(0) == changed && rig.View().Ore.Length == 3));
        Assert.Equal(held, rig.View().Ore.ToArray());
    }

    [Fact]
    public void AShipWithASegmentPutInBeforeItsTanksHasItsFuelPumpedAndNotMovedOneTankAlong()
    {
        // No engine and no thruster: nothing burns, so the kilograms are exact.
        using var yard = new PartYard();
        var rig = yard.Rig;
        yard.Step(90);
        Assert.Equal(EditorPhase.Open, yard.Open(0).Phase);
        PartInstance[] ship = [new("cockpit", "S"), Behind("fuselage", 0, 2), Behind("tank", 1, 2), Behind("tank", 2, 2), Behind("tank", 3, 2)];
        var built = yard.Apply(0, yard.Tree(ship), yard.DesignOf(yard.Own(0)));
        Assert.True(yard.Until(() => yard.Own(0) == built));
        yard.SetLevels(built, 1000, 0, 3000);
        yard.Step(90);

        // A fuselage behind the tanks: every tank is the part it was and keeps its own, to the bit.
        Assert.Equal(EditorPhase.Open, yard.Open(0).Phase);
        var same = yard.Apply(0, yard.Tree([.. ship, Behind("fuselage", 4, 2)]), yard.DesignOf(built));
        Assert.True(yard.Until(() => yard.Own(0) == same));
        Assert.Equal([1000d, 0d, 3000d], yard.Levels(same));
        yard.Step(90);

        // A fuselage before them: no tank is the part it was. By the path alone the middle tank was taken for the
        // last and held its 3,000 kg; now every tank's fuel is pumped in the tree's order.
        Assert.Equal(EditorPhase.Open, yard.Open(0).Phase);
        var pumped = yard.Apply(0, yard.Tree([.. Insert(ship, 2, "fuselage", "S", 2), Behind("fuselage", 5, 2)]), yard.DesignOf(same));
        Assert.Equal([4000d, 0d, 0d], yard.Levels(pumped));
        Assert.True(yard.Until(() => yard.Own(0) == pumped && rig.View().Tanks.Length == 3 && rig.View().Tanks.Span[0] == 4000f));
    }

    [Fact]
    public void AFreighterWithASegmentPutInBeforeItsRacksIsRefusedAndNoContainerChangesRack()
    {
        using var yard = new PartYard(edit: files => files.Replace("ships/fleet.json", "\"file\": \"skiff\"", "\"file\": \"freighter\""));
        var rig = yard.Rig;
        var content = rig.Server.Content;
        yard.Step(90);

        // A second rack behind the Freighter's own, and the load in that second rack only.
        Assert.Equal(EditorPhase.Open, yard.Open(0).Phase);
        var freighter = yard.DesignOf(yard.Own(0));
        var first = PartShipSaveTests.PartOf(freighter, "cargoRack");
        var two = Insert(freighter.Parts!.Parts, first + 1, "cargoRack", "S", 3);
        var built = yard.Apply(0, yard.Tree(two), freighter);
        Assert.True(yard.Until(() => yard.Own(0) == built));
        var design = yard.DesignOf(built);
        var second = PartShipSaveTests.PartOf(design, "cargoRack", 1);
        Assert.Equal(first + 1, second);
        var state = rig.Hulls.Info(PartYard.Index(built)).BlockState;
        var scratch = new byte[1024];
        for (var i = 0; i < 4; i++)
            Assert.True(rig.Hulls.BlockStates.TryAddCargo(state, content, new HoldContainer(second, i % 2, 0, 100 + i, content.Cargo.Sizes[i % 2].Hull, default), scratch));
        rig.Field.Refit(PartYard.Index(built));
        var hold = rig.Hulls.BlockStates.Cargo(state).ToArray();
        yard.Step(90);
        Assert.Equal(EditorPhase.Open, yard.Open(0).Phase);

        // A fuselage before the first rack. By the path alone the first rack was taken for the second and given
        // its containers. Now neither rack is the rack it was: the client says so before it sends anything, and
        // the server refuses the same tree and leaves the edit open and the hold as it was.
        var before = yard.Tree(Insert(two, first, "fuselage", "S", 2));
        Assert.False(CargoTransfer.Fits(content, design, before, hold));
        var refused = yard.Commit(0, PartYard.Bytes(before, design));
        Assert.Equal((EditorReason.CargoFull, EditorPhase.Open), (refused.Reason, refused.Phase));
        Assert.Equal(built, yard.Own(0));
        Assert.Equal(hold, rig.Hulls.BlockStates.Cargo(state).ToArray());

        // A fuselage behind both racks changes neither rack's place, and the first rack made longer is the same
        // rack: client and server agree, and every container is in the rack it was in.
        var behind = Insert(two, second + 1, "fuselage", "S", 2);
        behind[first] = behind[first] with { Steps = 5 };
        Assert.True(CargoTransfer.Fits(content, design, yard.Tree(behind), hold));
        var changed = yard.Apply(0, yard.Tree(behind), design);
        var kept = rig.Hulls.BlockStates.Cargo(rig.Hulls.Info(PartYard.Index(changed)).BlockState).ToArray();
        Assert.Equal(hold.Length, kept.Length);
        Assert.All(kept, container => Assert.Equal(second, container.Rack));
        Assert.Equal(hold.Select(c => (c.Size, c.Amount)).Order(), kept.Select(c => (c.Size, c.Amount)).Order());
    }
}
