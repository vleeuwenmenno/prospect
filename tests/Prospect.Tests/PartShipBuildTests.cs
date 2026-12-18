using System.Numerics;
using System.Security.Cryptography;
using Prospect.Engine.Net;
using Prospect.Game.Client;
using Prospect.Game.Protocol;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// A ship of parts built by a player (docs/roadmap/ships-rework.md, stage P3): asked for from the escape drone, built
/// on in an edit, applied, flown, edited again, seen by another player, saved and loaded. A real server and real
/// clients, ticked by hand. What a hostile client may send in place of a design is in <see cref="PartShipUploadTests"/>.
/// </summary>
public sealed class PartShipBuildTests(ITestOutputHelper output)
{
    [Fact]
    public void AShipOfPartsIsBuiltFromTheDroneAppliedAndFlownWithNoCorrection()
    {
        using var yard = new PartYard();
        var rig = yard.Rig;
        var hulls = rig.Hulls.Count;
        var drone = yard.ToDrone(0);

        // The server makes a hull of the one command part and opens an edit on it; the drone is still flown.
        var created = yard.NewShip(0, "Kestrel");
        Assert.Equal(hulls + 2, rig.Hulls.Count);
        Assert.Equal(drone, yard.Own(0));
        var lone = yard.DesignOf(created);
        Assert.NotNull(lone.Parts);
        Assert.Equal(1, lone.Parts!.Parts.Length);
        Assert.Equal("cockpit", lone.Parts.Parts[0].Type);
        Assert.Equal("Kestrel", lone.Name);
        Assert.Equal((EditorPhase.Open, created), (yard.Editor(0).Phase, yard.Editor(0).Hull));
        Assert.False(rig.Hulls.Info(PartYard.Index(created)).Piloted);
        var place = rig.Hulls.State(PartYard.Index(created)).Position;
        var heading = rig.Hulls.State(PartYard.Index(created)).Orientation;

        // The player's tree goes up as bytes and comes back as a hull where the lone part stood.
        var built = yard.Apply(0, yard.Skiff, lone);
        Assert.NotEqual(created, built);
        Assert.Equal(created, yard.Editor(0).ReplacedHull);
        Assert.Equal(drone, yard.Own(0));
        Assert.False(rig.Hulls.IsAlive(PartYard.Handle(created)));
        var design = yard.DesignOf(built);
        Assert.Equal(yard.Skiff.Parts.Length, design.Parts!.Parts.Length);
        Assert.Equal("Kestrel", design.Name);
        Assert.Equal(place, rig.Hulls.State(PartYard.Index(built)).Position);
        Assert.Equal(heading, rig.Hulls.State(PartYard.Index(built)).Orientation);
        Assert.Equal(default, rig.Hulls.State(PartYard.Index(built)).Fuel);

        // Closing the edit of a ship just built hands it to its builder, as the client asks for it.
        rig.Clients[0].Input.RequestControl(built);
        Assert.True(yard.Until(() => yard.Own(0) == built), "the builder flies the ship");
        Assert.False(rig.Snap().OwnIsDrone);
        Assert.False(rig.Hulls.IsAlive(PartYard.Handle(drone)));

        // Nothing refuels a ship: an unfuelled one turns on its wheels and its thrusters are dry.
        rig.Step(60);
        rig.Reset();
        rig.Fly(new PlayerControls { Roll = 1, Forward = 1 }, 240);
        rig.Fly(default, 240);
        rig.AssertNeverCorrected("dry, on the wheels");
        Assert.True(rig.Hulls.State(PartYard.Index(built)).Velocity.Length() < 0.01f, "a dry ship does not thrust");

        // Fuelled, it flies a long manoeuvre and the client is never corrected.
        yard.Fill(built);
        rig.Step(60);
        rig.Reset();
        rig.Fly(new PlayerControls { Forward = 1, Boost = true }, 300);
        rig.Fly(new PlayerControls { Forward = 1, Strafe = 1, Roll = 1 }, 300);
        rig.Fly(new PlayerControls { Align = true, Aim = Vector3.Transform(new Vector3(0.6f, 0.3f, -0.7f), rig.Hulls.State(PartYard.Index(built)).Orientation), Vertical = 1 }, 300);
        rig.Fly(new PlayerControls { Forward = -1, Strafe = -1, Roll = -1 }, 300);
        rig.Fly(default, 600);
        rig.AssertNeverCorrected("a ship a player built");
        Assert.True((rig.Hulls.State(PartYard.Index(built)).Position - place).Length > 500, "the ship went somewhere");
        output.WriteLine($"built and flown: {rig.Figures}");
    }
}

/// <summary>
/// A server that hands out part ships with quick editor rules and the debug fill allowed, and its clients. Every step
/// each client says it has installed the designs it knows, as its renderer does, unless the test holds one back.
/// </summary>
internal sealed class PartYard : IDisposable
{
    private readonly ContentCopy _files = new();
    internal readonly PartShipRig Rig;
    internal readonly GameContent Content;

    /// <summary>Clients that do not say a design is installed until the test lets them.</summary>
    internal readonly bool[] Held;

    internal PartYard(int clients = 1, int quiet = 1, int commit = 0, int peerWait = 0, int ready = 5, int partBytes = 4373,
        Func<ManualTime, int, ServerConfig>? configure = null, Action<ContentCopy>? edit = null)
    {
        _files.Write("net/editor.json", $$"""{ "quietSeconds": {{quiet}}, "uploads": 2, "uploadSeconds": 5, "readySeconds": {{ready}}, "peerWaitSeconds": {{peerWait}}, "commitSeconds": {{commit}}, "partDesignBytes": {{partBytes}} }""");
        edit?.Invoke(_files);
        Content = _files.Load();
        Held = new bool[clients];
        Rig = new PartShipRig(clients, configure ?? ((clock, players) => new ServerConfig { MaxPlayers = players, Clock = clock, PartShips = true, AllowDebugFill = true }), Content);
    }

    /// <summary>The example ship's tree under the server's catalogue: a tree known to be a ship.</summary>
    internal PartTree Skiff => Content.PartShip!.Tree;

    internal static int Index(uint hull) => (int)(hull & 0xFFFF);

    internal static HullHandle Handle(uint hull) => new((int)(hull & 0xFFFF), (int)(hull >> 16));

    internal uint Own(int client)
    {
        var snapshot = Rig.Snap(client);
        return snapshot.Hulls[snapshot.OwnHull].Id;
    }

    internal EditorView Editor(int client) => Rig.Snap(client).Editor;

    /// <summary>The design the server has for a hull.</summary>
    internal HullDesign DesignOf(uint hull) => Rig.Field.Designs[Rig.Hulls.Info(Index(hull)).Design];

    internal void Step(int count = 1)
    {
        for (var n = 0; n < count; n++)
        {
            Rig.Step();
            for (var i = 0; i < Rig.Clients.Length; i++)
                if (!Held[i]) Rig.Clients[i].Input.ReportInstalledDesigns(Rig.Snap(i).Content.Designs.Length);
        }
    }

    /// <summary>Steps until a condition holds, waiting each step for the checks and decodes that are running.</summary>
    internal bool Until(Func<bool> condition, int steps = 2400)
    {
        for (var n = 0; n < steps && !condition(); n++)
        {
            Settle();
            Step();
        }

        return condition();
    }

    internal void Settle()
    {
        TestWorkers.Settle(Rig.Server);
        for (var i = 0; i < Rig.Clients.Length; i++)
            TestWorkers.Settle(Rig.Clients[i], "client " + i);
    }

    /// <summary>Steps out of the hull into the escape drone and returns the drone.</summary>
    internal uint ToDrone(int client)
    {
        var ship = Own(client);
        Rig.Clients[client].Input.RequestControl(0);
        Assert.True(Until(() => Own(client) != ship && Rig.Snap(client).OwnIsDrone), "the player should be in the drone");
        return Own(client);
    }

    /// <summary>Asks for a new ship of parts from the drone and returns the hull the server made and opened an edit on.</summary>
    internal uint NewShip(int client, string name)
    {
        var serial = Rig.Snap(client).NewShip.Serial;
        Assert.True(Rig.Clients[client].Input.RequestNewShip(name, parts: true));
        Assert.True(Until(() => Rig.Snap(client).NewShip.Serial != serial && Rig.Snap(client).NewShip.Status is NewShipStatus.Created or NewShipStatus.Refused), "the server should answer a new ship");
        var answer = Rig.Snap(client).NewShip;
        Assert.True(answer.Status == NewShipStatus.Created, $"new ship refused: {answer.Reason}");
        Assert.True(Until(() => Rig.Seen(answer.Hull, client) is not null), "the builder should see the new hull");
        return answer.Hull;
    }

    /// <summary>The bytes a workshop sends for a tree, as a design of the hull's name, class and colour.</summary>
    internal static byte[] Bytes(PartTree tree, HullDesign like) => PartDesigns.Encode(like.Name, like.Class, like.Color, tree);

    /// <summary>Commits a tree for the open edit and returns the hull that replaced the edited one.</summary>
    internal uint Apply(int client, PartTree tree, HullDesign like)
    {
        var view = Commit(client, Bytes(tree, like));
        Assert.True(view.Phase == EditorPhase.Applied, $"the edit should be applied: {view.Phase}, {view.Reason}");
        Assert.True(Until(() => Rig.Seen(view.Hull, client) is not null), "the builder should see the rebuilt hull");
        return view.Hull;
    }

    /// <summary>Commits bytes for the open edit and returns where the edit stands once the server has decided.</summary>
    internal EditorView Commit(int client, byte[] bytes)
    {
        var token = Editor(client).Token;
        Assert.True(Rig.Clients[client].Input.CommitEdit(token, bytes));
        var serial = Editor(client).Serial;
        Assert.True(Until(() => Editor(client).Serial != serial && (Editor(client).Reason != EditorReason.None || Editor(client).Phase is EditorPhase.Applied or EditorPhase.Closed)), "the server should decide a commit");
        return Editor(client);
    }

    /// <summary>Asks to edit the hull the client flies and returns the answer.</summary>
    internal EditorView Open(int client)
    {
        var serial = Editor(client).Serial;
        Rig.Clients[client].Input.RequestEdit(Own(client));
        Assert.True(Until(() => Editor(client).Serial != serial), "the server should answer a request to edit");
        return Editor(client);
    }

    /// <summary>Fills every tank a hull still has, as the server's own debug fill does.</summary>
    internal void Fill(uint hull)
    {
        var slot = Index(hull);
        var design = DesignOf(hull);
        var levels = Rig.Hulls.BlockStates.TankLevels(Rig.Hulls.Info(slot).BlockState);
        for (var i = 0; i < levels.Length; i++)
            if (BlockSet.Has(Rig.Hulls.Blocks(slot), design.Tanks[i].Block)) levels[i] = design.Tanks[i].Capacity;
        Rig.Hulls.State(slot).Fuel = TankFuel.Total(levels, design.Tanks);
    }

    /// <summary>A tree from part records, under the server's catalogue.</summary>
    internal PartTree Tree(params PartInstance[] parts)
    {
        Assert.True(PartRules.TryCreate(Content.Parts, parts, out var tree, out var error), error);
        return tree!;
    }

    public void Dispose()
    {
        Rig.Dispose();
        _files.Dispose();
    }
}
