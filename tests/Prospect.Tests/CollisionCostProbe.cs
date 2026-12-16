using System.Diagnostics;
using System.Numerics;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// What a block ship's contacts cost, for comparing two builds: set <c>PROSPECT_COLLISION_COST</c> to a file and run
/// this class in Release; it appends a line a case, the least microseconds a step took over its batches. Without the
/// variable it does nothing. It uses only what the code had before solids (commit d9c7313), so the same file builds
/// there.
/// </summary>
/// <remarks>
/// Run the builds in turn, several processes each, on one core. The loose-body cases take a few microseconds a
/// step and come out a third apart from one process to the next of the same build: compare their medians over a
/// dozen processes, not one run with another. Set <c>DOTNET_TieredCompilation=0</c> as well: without it the first
/// cases of a run are measured on code the runtime has not optimised yet, several times slower than it becomes.
/// </remarks>
public sealed class CollisionCostProbe
{
    private static readonly GameContent Content = GameContent.Load();

    private static HullDesign Plate(int blocks)
    {
        var boxes = Enumerable.Range(0, blocks).Select(i => new DesignBox(new(0, i % 16 * 2, i / 16 * 2),
            new(2, 2, 2), new BlockType { Id = "test", Name = "Hull", Core = i == 0, Mass = 10, Hull = 1e6f })).ToArray();
        return HullDesign.Of(new BoxDesign("Plate", 1, boxes, Content.Blocks.Limits, "test"), Content.Rules);
    }

    /// <summary>A lump of unit blocks with a wedge in every fourth place: the shapes a built ship has.</summary>
    private static HullDesign Lump(int blocks)
    {
        var side = (int)MathF.Ceiling(MathF.Cbrt(blocks));
        var boxes = Enumerable.Range(0, blocks).Select(i => new DesignBox(new(i % side, i / side % side, i / (side * side)),
            new(1, 1, 1), new BlockType { Id = "test", Name = "Hull", Core = i == 0, Mass = 10, Hull = 1e6f },
            i % 4 == 3 ? (BlockShape)(1 + i % 12) : BlockShape.Box)).ToArray();
        return HullDesign.Of(new BoxDesign("Lump", 1, boxes, Content.Blocks.Limits, "test"), Content.Rules);
    }

    private static double Best(Action step, int steps, int batches, int warm = 0)
    {
        // Three warm-ups with a pause after each: the runtime compiles a method again in the background once it has
        // been called often and nothing new has turned up for a while, twice over. A case of a few microseconds a
        // step is otherwise over before the code it measures is the code that will run. The count is fixed, so
        // what the steps leave behind (worn blocks) is the same for every build.
        for (var round = 0; round < 3; round++)
        {
            for (var i = 0; i < Math.Max(steps, warm); i++) step();
            Thread.Sleep(300);
        }

        var best = double.MaxValue;
        for (var batch = 0; batch < batches; batch++)
        {
            var start = Stopwatch.GetTimestamp();
            for (var i = 0; i < steps; i++) step();
            best = Math.Min(best, Stopwatch.GetElapsedTime(start).TotalMicroseconds / steps);
        }

        return best;
    }

    /// <summary>Whether a case is asked for: all are, unless <c>PROSPECT_COLLISION_COST_ONLY</c> names a part of some.</summary>
    private static bool Asked(string name) =>
        Environment.GetEnvironmentVariable("PROSPECT_COLLISION_COST_ONLY") is not { Length: > 0 } only || only.Split(',').Any(name.Contains);

    private static void Hull(string name, HullDesign design, bool rock, Double3 at, Quaternion turn, List<string> lines)
    {
        if (!Asked(name)) return;
        var rocks = new RockField(Content.Galaxy.WithSeed(11));
        using var hulls = new HullStore(2);
        var field = new HullField(hulls, [design], authoritative: false);
        hulls.Create(1, 0, design, default);
        if (!rock) hulls.Create(2, 0, design, default);
        var position = at;
        if (rock)
        {
            var sector = rocks.Sector(default);
            var stone = sector.Asteroids.Take(sector.AsteroidCount).First(a => a.Radius >= 80);
            var radius = stone.Radius * AsteroidShape.RadiusAlong(stone.Shape, HullRotation.Unrotate(Vector3.UnitX, stone.Rotation));
            position = rocks.Galaxy.CenterOf(default) + stone.LocalPosition + Vector3.UnitX * (radius + 0.6f);
        }

        var start = HullState.Spawn(position, design.Flight);
        start.Orientation = turn;
        start.Velocity = new(-20, 0, 0);
        start.Shield = 0;
        start.ShieldOffline = true;
        var other = HullState.Spawn(default, design.Flight);
        var hit = 0;
        void Step()
        {
            hulls.State(0) = start;
            if (!rock) hulls.State(1) = other;
            field.BeginRound();
            field.Step(0, default, rock ? rocks : null);
            if (hulls.State(0).Velocity != start.Velocity) hit++;
        }

        var best = Best(Step, 200, 30);
        lines.Add($"{name}\t{best:F2}\t{(hit > 0 ? "hit" : "miss")}");
    }

    private static void Loose(string name, HullDesign design, bool ore, List<string> lines)
    {
        if (!Asked(name)) return;
        using var hulls = new HullStore(1);
        var field = new HullField(hulls, [design]);
        var origin = Content.Galaxy.CenterOf(new(0, 100, 0));
        hulls.Create(1, 0, design, origin);
        var rocks = new RockField(Content.Galaxy);
        var cargo = new FreeContainers();
        var chunks = new OreChunks();
        var turn = Quaternion.Normalize(new Quaternion(0.2f, -0.3f, 0.1f, 0.9f));
        for (var i = 0; i < 12; i++)
        {
            var block = i * (design.BlockCount / 12);
            var position = origin + design.BlockOffsets[block] + Vector3.UnitX * (design.BlockHalfExtents[block].X * 0.9f);
            if (ore) Assert.True(chunks.Add(Content, new OreChunk { Mass = 400, Grade = 0.8f, Position = position, Velocity = Vector3.UnitX * -8, Orientation = turn }, out _));
            else Assert.True(cargo.Add(Content, new FreeContainer { Resource = -1, Hull = 50, Position = position, Velocity = Vector3.UnitX * -8, Orientation = turn }, out _));
        }

        var containers = cargo.Items.ToArray();
        var lumps = chunks.Items.ToArray();
        var start = HullState.Spawn(origin, design.Flight);
        start.Shield = 0;
        start.ShieldOffline = true;
        var simulation = new ContainerSimulation(Content.Galaxy);
        var oreSimulation = new OreChunkSimulation(Content.Galaxy);
        var hit = 0;
        void Step()
        {
            hulls.State(0) = start;
            for (var i = 0; i < containers.Length; i++) cargo.At(i) = containers[i];
            for (var i = 0; i < lumps.Length; i++) chunks.At(i) = lumps[i];
            if (ore) oreSimulation.Step(chunks, Content, field, rocks, 1);
            else simulation.Step(cargo, Content, field, rocks, 1);
            if (hulls.State(0).Velocity != default) hit++;
        }

        // A step here is a few microseconds: the warm-ups are long, or the runtime is still compiling when they end.
        var best = Best(Step, 1000, 40, 30000);
        lines.Add($"{name}\t{best:F2}\t{(hit > 0 ? "hit" : "miss")}");
    }

    private static void Picking(string name, HullDesign design, List<string> lines)
    {
        if (!Asked(name)) return;
        var hulls = new PickHull[256];
        for (var i = 0; i < hulls.Length; i++)
            hulls[i] = new PickHull((uint)(i + 1), new Double3(0.5, 0.5, -60 - 40.0 * i), Quaternion.Identity, design.BlockOffsets, design.BlockSize,
                design.FullSet.ToArray(), design.Flight.Radius, HalfExtents: design.BlockHalfExtents, Shapes: design.Shapes);
        var hits = new PickHit[256];
        var found = 0;
        void Step() => found = TargetPicking.Pick(-Vector3.UnitZ, default, -Vector3.UnitZ, 1000, hulls, [], hits);
        var best = Best(Step, 50, 30);
        lines.Add($"{name}\t{best:F2}\t{found} picked");
    }

    [Fact]
    public void WhatABlockShipsContactsCost()
    {
        if (Environment.GetEnvironmentVariable("PROSPECT_COLLISION_COST") is not { Length: > 0 } file) return;
        var lines = new List<string>();
        var tilt = Quaternion.Normalize(new Quaternion(0.1f, 0.2f, -0.15f, 0.95f));
        Hull("hull 32 plate", Plate(32), false, new(1.8, 0, 0), Quaternion.Identity, lines);
        Hull("hull 256 plate", Plate(256), false, new(1.8, 0, 0), Quaternion.Identity, lines);
        Hull("hull 256 plate tilted", Plate(256), false, new(1.8, 3, 2), tilt, lines);
        Hull("hull 32 lump", Lump(32), false, new(2.6, 0.4, 0.3), tilt, lines);
        Hull("hull 256 lump", Lump(256), false, new(5.5, 0.4, 0.3), tilt, lines);
        Hull("hull 256 lump apart", Lump(256), false, new(9.5, 0.4, 0.3), tilt, lines);
        Hull("rock 32 plate", Plate(32), true, default, Quaternion.Identity, lines);
        Hull("rock 256 plate", Plate(256), true, default, Quaternion.Identity, lines);
        Hull("rock 32 lump", Lump(32), true, default, tilt, lines);
        Hull("rock 256 lump", Lump(256), true, default, tilt, lines);
        Loose("12 containers, 256 plate", Plate(256), false, lines);
        Loose("12 ore chunks, 256 plate", Plate(256), true, lines);
        Loose("12 containers, 256 lump", Lump(256), false, lines);
        Loose("12 ore chunks, 256 lump", Lump(256), true, lines);
        Picking("picking 256 hulls of 32", Lump(32), lines);
        File.AppendAllLines(file, lines);
    }
}
