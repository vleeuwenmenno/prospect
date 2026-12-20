using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

public sealed class BlockShapeTests
{
    private static readonly GameContent Content = GameContent.Load();
    [Fact]
    public void CollisionUsesFilledHalfForEveryOrientationScaleAndRotation()
    {
        for (var code = 1; code <= 12; code++)
        {
            var shape = (BlockShape)code;
            var h = new Vector3(2, 3, 4);
            BlockShapes.Decode(shape, out _, out var u, out var v, out var su, out var sv);
            var empty = Vector3.Zero; empty[u] = su * h[u] * 0.7f; empty[v] = sv * h[v] * 0.7f;
            foreach (var rotation in new[] { Quaternion.Identity, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.67f) })
            {
                Assert.False(BoxCollision.Contact(-Vector3.Transform(empty, rotation), h, rotation, new Vector3(0.1f), shape, BlockShape.Box, out _, out _));
                Assert.True(BoxCollision.Contact(Vector3.Transform(empty, rotation), h, rotation, new Vector3(0.1f), shape, BlockShape.Box, out var normal, out var depth));
                Assert.False(BoxCollision.Contact(Vector3.Transform(empty, rotation) + normal * (depth + 0.001f), h, rotation, new Vector3(0.1f), shape, BlockShape.Box, out _, out _));
                var rock = new Asteroid { Radius = 0.2f, Rotation = Quaternion.Identity, Shape = 0 };
                Assert.False(BoxCollision.Rock(-Vector3.Transform(empty, rotation), h, rotation, rock, out _, out _, out _, shape));
                Assert.True(BoxCollision.Rock(Vector3.Transform(empty, rotation), h, rotation, rock, out _, out _, out _, shape));
            }
        }
    }

    [Fact]
    public void WarmWedgeCollisionAllocatesNothing()
    {
        static void Run()
        {
            BoxCollision.Contact(new Vector3(0.3f), new Vector3(2, 3, 4), Quaternion.Identity, new Vector3(1), BlockShape.WedgeZPlusPlus, BlockShape.WedgeXMinusPlus, out _, out _);
            var rock = new Asteroid { Radius = 2, Rotation = Quaternion.Identity };
            BoxCollision.Rock(Vector3.One, new Vector3(2, 3, 4), Quaternion.Identity, rock, out _, out _, out _, BlockShape.WedgeYMinusMinus);
        }
        for (var i = 0; i < 100; i++) Run();
        var allocation = new AllocationProbe();
        for (var i = 0; i < 100; i++)
            while (allocation.Measuring()) Run();
        Assert.Equal(0, allocation.Bytes);
    }

}
