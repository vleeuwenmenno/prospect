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
