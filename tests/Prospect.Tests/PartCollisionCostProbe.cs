using System.Diagnostics;
using System.Numerics;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// What a part ship's contacts cost, for comparing two builds: <see cref="CollisionCostProbe"/>'s cases with the
/// hulls carrying their blocks as solids, plain and turned on the hull, and two long ships of a thousand solids.
/// Set <c>PROSPECT_COLLISION_COST</c> to a file and run this class in Release, as for the block ships; without the
/// variable it does nothing. It is a class of its own because the other builds on the commit before solids.
/// </summary>
public sealed class PartCollisionCostProbe
{
    private static readonly GameContent Content = GameContent.Load();

    private static HullDesign Plate(int blocks)
    {
        var boxes = Enumerable.Range(0, blocks).Select(i => new DesignBox(new(0, i % 16 * 2, i / 16 * 2),
            new(2, 2, 2), new BlockType { Id = "test", Name = "Hull", Core = i == 0, Mass = 10, Hull = 1e6f })).ToArray();
        return HullDesign.Of(new BoxDesign("Plate", 1, boxes, Content.Blocks.Limits, "test"), Content.Rules);
    }

    /// <summary>A lump of unit blocks, with a wedge in every fourth place when asked: a part has boxes only.</summary>
    private static HullDesign Lump(int blocks, bool wedges)
    {
        var side = (int)MathF.Ceiling(MathF.Cbrt(blocks));
        var boxes = Enumerable.Range(0, blocks).Select(i => new DesignBox(new(i % side, i / side % side, i / (side * side)),
            new(1, 1, 1), new BlockType { Id = "test", Name = "Hull", Core = i == 0, Mass = 10, Hull = 1e6f },
            wedges && i % 4 == 3 ? (BlockShape)(1 + i % 12) : BlockShape.Box)).ToArray();
        return HullDesign.Of(new BoxDesign("Lump", 1, boxes, Content.Blocks.Limits, "test"), Content.Rules);
    }

    /// <summary>
    /// The design with its blocks as solids, turned about the pivot by <paramref name="turn"/>: a hull of it turned
    /// the other way lies where the block ship does, and every solid of it is a turned one.
    /// </summary>
    private static HullDesign Parts(HullDesign blocks, Quaternion turn)
    {
        var solids = blocks.Colliders.ToArray();
        if (turn != Quaternion.Identity)
            for (var i = 0; i < solids.Length; i++)
                solids[i] = solids[i] with { Center = HullRotation.Rotate(solids[i].Center, turn), Orientation = HullCollider.Compose(turn, solids[i].Orientation) };
        return blocks.WithColliders(solids);
    }

    /// <summary>A hull 500 m long and two metres across, of a thousand solids each turned on it: see <see cref="ColliderScaleTests"/>.</summary>
    private static HullDesign Long()
    {
        const int count = 1000;
        var solids = new HullCollider[count];
        for (var i = 0; i < count; i++)
        {
            var ring = i / 4;
            var twist = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, ring * 7 % 360 * (MathF.PI / 180)));
            var corner = new Vector3((i & 1) - 0.5f, (i >> 1 & 1) - 0.5f, 0);
            solids[i] = new HullCollider(i, 0, Vector3.Transform(corner, twist) + new Vector3(0, 0, (ring - 124.5f) * 2), new(0.5f, 0.5f, 1), twist, BlockShape.Box);
        }

        return Plate(count).WithColliders(solids);
    }

    private static double Best(Action step, int steps, int batches)
    {
        for (var round = 0; round < 3; round++)
        {
            for (var i = 0; i < steps; i++) step();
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

    private static bool Asked(string name) =>
        Environment.GetEnvironmentVariable("PROSPECT_COLLISION_COST_ONLY") is not { Length: > 0 } only || only.Split(',').Any(name.Contains);

    private static void Hull(string name, HullDesign design, bool rock, Double3 at, Quaternion turn, Quaternion otherTurn, Vector3 velocity, List<string> lines)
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
        start.Velocity = velocity;
        start.Shield = 0;
        start.ShieldOffline = true;
        var other = HullState.Spawn(default, design.Flight);
        other.Orientation = otherTurn;
        other.Shield = 0;
        other.ShieldOffline = true;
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

    [Fact]
    public void WhatAPartShipsContactsCost()
    {
        if (Environment.GetEnvironmentVariable("PROSPECT_COLLISION_COST") is not { Length: > 0 } file) return;
        var lines = new List<string>();
        var tilt = Quaternion.Normalize(new Quaternion(0.1f, 0.2f, -0.15f, 0.95f));
        var turn = Quaternion.Normalize(new Quaternion(-0.3f, 0.25f, 0.4f, 0.8f));
        var back = Quaternion.Conjugate(turn);
        var closing = new Vector3(-20, 0, 0);
        foreach (var turned in (ReadOnlySpan<bool>)[false, true])
        {
            var solids = turned ? turn : Quaternion.Identity;
            var hull = turned ? back : Quaternion.Identity;
            var word = turned ? "turned parts" : "parts";
            Hull($"hull 32 plate, {word}", Parts(Plate(32), solids), false, new(1.8, 0, 0), hull, hull, closing, lines);
            Hull($"hull 256 plate, {word}", Parts(Plate(256), solids), false, new(1.8, 0, 0), hull, hull, closing, lines);
            Hull($"hull 256 plate tilted, {word}", Parts(Plate(256), solids), false, new(1.8, 3, 2), HullCollider.Compose(tilt, hull), hull, closing, lines);
            Hull($"hull 32 lump, {word}", Parts(Lump(32, false), solids), false, new(2.6, 0.4, 0.3), HullCollider.Compose(tilt, hull), hull, closing, lines);
            Hull($"hull 256 lump, {word}", Parts(Lump(256, false), solids), false, new(5.5, 0.4, 0.3), HullCollider.Compose(tilt, hull), hull, closing, lines);
            Hull($"hull 256 lump with wedges, {word}", Parts(Lump(256, true), solids), false, new(5.5, 0.4, 0.3), HullCollider.Compose(tilt, hull), hull, closing, lines);
            Hull($"hull 256 lump apart, {word}", Parts(Lump(256, false), solids), false, new(9.5, 0.4, 0.3), HullCollider.Compose(tilt, hull), hull, closing, lines);
            Hull($"rock 256 plate, {word}", Parts(Plate(256), solids), true, default, hull, hull, closing, lines);
            Hull($"rock 256 lump, {word}", Parts(Lump(256, false), solids), true, default, HullCollider.Compose(tilt, hull), hull, closing, lines);
        }

        var across = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2));
        var beside = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f * (MathF.PI / 180)));
        Hull("hull 1000 long, tips touch", Long(), false, new(249, 0, 251.2), across, Quaternion.Identity, new(0, 0, -30), lines);
        Hull("hull 1000 long, near miss", Long(), false, new(6, 0, 0), beside, Quaternion.Identity, new(0, 0, 40), lines);
        File.AppendAllLines(file, lines);
    }
}
