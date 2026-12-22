using Prospect.Game.Protocol;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

public sealed class ResearchTests
{
    [Fact]
    public void GrantCoversTheWholeTreeOnce()
    {
        var content = GameContent.Load();
        var rules = content.Research;
        var state = rules.Start;
        Assert.True(rules.Allows(state, content.StarterFile.Tree));
        Assert.False(rules.Valid(state with { Points = -1 }));
        Assert.False(rules.Valid(state with { Held = ulong.MaxValue }));
        Assert.False(rules.Valid(new(state.Points - rules.Nodes[2].Cost, state.Held | 4)));
        Assert.Equal(ResearchReply.MissingPrerequisite, rules.Unlock(ref state, 2));
        Assert.Equal(rules.Start, state);
        for (var i = 0; i < rules.Nodes.Length; i++)
        {
            if (!state.Has(i)) Assert.Equal(ResearchReply.Granted, rules.Unlock(ref state, i));
            Assert.Equal(ResearchReply.AlreadyHeld, rules.Unlock(ref state, i));
            Assert.True(rules.Valid(state));
        }
        Assert.Equal(rules.Complete, state);
    }

    [Fact]
    public void LockedUploadsStayOutOfTheCatalogueAndOnlyTheBuyerGetsTheUnlock()
    {
        using var yard = new PartYard(clients: 2, firstShip: FirstShipChoice.Starter);
        var rig = yard.Rig;
        yard.ToDrone(0);
        var hull = yard.NewShip(0, "Test");
        var before = yard.Designs;
        var bytes = PartYard.Bytes(yard.Skiff, yard.DesignOf(hull));
        Assert.Equal(EditorReason.ResearchRequired, yard.Commit(0, bytes).Reason);
        Assert.Equal(before, yard.Designs);
        rig.Clients[0].Input.UnlockResearch(2);
        Assert.True(yard.Until(() => rig.Snap().ResearchAnswer == ResearchReply.MissingPrerequisite));
        rig.Clients[0].Input.UnlockResearch(1);
        Assert.True(yard.Until(() => rig.Snap().ResearchAnswer == ResearchReply.TooSoon));
        Assert.Equal(yard.Content.Research.Start, rig.Snap().Research);
        yard.Step(yard.Content.Research.RequestTicks);
        rig.Clients[0].Input.UnlockResearch(1);
        Assert.True(yard.Until(() => rig.Snap().ResearchAnswer == ResearchReply.Granted));
        Assert.True(rig.Snap().Research.Has(1));
        Assert.Equal(yard.Content.Research.Start, rig.Snap(1).Research);

        // Both pilots may name a ship Test. The second announcement now hits the catalogue shortcut.
        for (var i = 2; i < yard.Content.Research.Nodes.Length; i++)
        {
            yard.Step(yard.Content.Research.RequestTicks);
            rig.Clients[0].Input.UnlockResearch(i);
            Assert.True(yard.Until(() => rig.Snap().Research.Has(i)));
        }
        Assert.Equal(EditorPhase.Applied, yard.Commit(0, bytes).Phase);
        yard.ToDrone(1);
        yard.NewShip(1, "Test");
        Assert.Equal(EditorReason.ResearchRequired, yard.Commit(1, bytes).Reason);
        Assert.Equal(yard.Content.Research.Start, rig.Snap(1).Research);
    }

    [Theory]
    [InlineData("cockpit XS", "unknown XS")]
    [InlineData("cockpit XS", "escapeDrone S")]
    [InlineData("cockpit XS", "workDrone S")]
    [InlineData("cockpit XS", "thruster XS")]
    [InlineData("\"cost\": 0", "\"cost\": 1")]
    [InlineData("10000", "1")]
    [InlineData("[\"Starter\"]", "[\"Mounts\"]")]
    [InlineData("[\"Starter\"]", "[\"Missing\"]")]
    public void BrokenTreeRefused(string from, string to)
    {
        using var files = new ContentCopy();
        files.Replace("rules/research.json", from, to);
        Assert.Throws<InvalidDataException>(() => files.Load());
    }
}
