using FastFileLib;
using System.Numerics;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWWalkWorldTests
{
    private static readonly Vector3 Start = new(0, 0, WaWWalkWorld.EyeHeight);

    private static WaWWalkWorld Flat()
    {
        var world = new WaWWalkWorld();
        world.AddBrush(new(true, new(-600, -600, -20), new(600, 600, 0)), []);
        return world;
    }

    [Fact]
    public void ReportsTheActiveClipUsingOriginalZoneIndexAndPendingBounds()
    {
        var world = Flat();
        var source = new WaWWalkSource(WaWWalkKind.PlayerClip, 9269, 0x1350, "clip_player");
        var original = new WaWClipState(true, new(128, -100, -1), new(148, 100, 90));
        var pending = original with { Minimum = new(140, -100, -1) };
        world.AddBrush(original, [], () => pending, source);
        world.AddBrush(new(true, new(170, -100, -1), new(172, 100, 100)), []);
        var step = new Vector3(340, 0, 0);
        world.Move(Start, step, out var hit);
        Assert.Equal(source, hit?.Source);
        Assert.Equal(pending, hit?.Bounds);
        pending = pending with { BlocksPlayers = false };
        world.Move(Start, step, out hit);
        Assert.Equal(WaWWalkKind.Brush, hit?.Source?.Kind);
        Assert.Equal(170, hit?.Bounds?.Minimum.X);
    }

    [Theory]
    [InlineData(WaWWalkKind.XModel)]
    [InlineData(WaWWalkKind.Terrain)]
    public void SlidingPreservesTheTriangleThatDeflectedMovement(WaWWalkKind kind)
    {
        var world = Flat();
        var source = new WaWWalkSource(kind, 180, 0x314, "wood");
        var t = new WaWCollisionTriangle(new(50, -300, -1), new(50, 300, -1), new(50, 0, 160), 1);
        world.AddTriangle(t with { Contents = 0x2000 }, source with { Index = 1 });
        world.AddTriangle(t, source);
        var end = world.Move(Start, new(160, 80, 0), out var hit);
        Assert.Equal(WaWWalkStop.Obstacle, hit?.Reason);
        Assert.Equal(source, hit?.Source);
        Assert.Equal(t, hit?.Triangle);
        world.Move(end, new(-20, 0, 0), out hit);
        Assert.Null(hit);
    }

    [Fact]
    public void DropDoesNotBlameTheFloorOrAnOverheadObject()
    {
        var world = Flat();
        world.AddBrush(new(true, new(610, -100, 120), new(700, 100, 150)), []);
        world.Move(Start with { X = 580 }, new(80, 0, 0), out var hit);
        Assert.Equal(WaWWalkStop.Drop, hit?.Reason);
        Assert.Null(hit?.Source);
    }

    [Fact]
    public void ReportsSteepTriangleAndDoesNotChangeWalkingResult()
    {
        var world = Flat();
        var t = new WaWCollisionTriangle(new(50, -100, 0), new(50, 100, 0), new(55, 0, 15), 1);
        world.AddTriangle(t);
        var step = new Vector3(80, 0, 0);
        var next = world.Move(Start, step, out var hit);
        Assert.Equal(32, next.X);
        Assert.Equal(WaWWalkStop.SteepSlope, hit?.Reason);
        Assert.Equal(t, hit?.Triangle);
    }

    [Fact]
    public void FastMovementStopsAtThinClipAndTracksPendingChanges()
    {
        var world = Flat();
        var clip = new WaWClipState(true, new(128, -200, -1), new(128.125f, 200, 100));
        world.AddBrush(clip, [], () => clip);
        var delta = new Vector3(460, 0, 0);
        Assert.InRange(world.Move(Start, delta).X, 109, 113);
        clip = clip with { BlocksPlayers = false };
        Assert.Equal(Start + delta, world.Move(Start, delta));
        clip = clip with { BlocksPlayers = true, Minimum = new(128, 30, -1) };
        Assert.Equal(Start + delta, world.Move(Start, delta));
        Assert.InRange(world.Move(Start with { Y = 80 }, delta).X, 109, 113);
    }

    [Fact]
    public void RequiresHeadroomAndGround()
    {
        var world = Flat();
        Assert.True(world.TryLand(Start * 3, out var landed));
        Assert.Equal(Start, landed);
        world.AddBrush(new(true, new(-25, -25, 69), new(25, 25, 100)), []);
        Assert.False(world.TryLand(Start, out _));
        Assert.False(world.TryLand(Start with { X = 700 }, out _));
        Assert.InRange(world.Move(Start with { X = 580 }, new(80, 0, 0)).X, 610, 615);
    }

    [Theory]
    [InlineData(18, true)]
    [InlineData(19, false)]
    public void StepHeightLimitsClimbing(int height, bool pass)
    {
        var world = Flat();
        world.AddBrush(new(true, new(50, -50, 0), new(140, 50, height)), []);
        var next = world.Move(Start, new(80, 0, 100));
        Assert.Equal(pass ? 80 : 32, next.X);
        Assert.Equal(Start.Z + (pass ? height : 0), next.Z);
        if (pass) Assert.Equal(Start, world.Move(next, new(-80, 0, 0)));
    }

    [Theory]
    [InlineData(1u, true)]
    [InlineData(0x10000u, true)]
    [InlineData(0x2000u, false)]
    public void VerticalModelTriangleRespectsContentsAndAllowsSliding(uint mask, bool stops)
    {
        var world = Flat();
        world.AddTriangle(new(new(50, -300, -1), new(50, 300, -1), new(50, 0, 160), mask));
        var next = world.Move(Start, new(160, 80, 0));
        Assert.InRange(next.X, stops ? 31 : 159, stops ? 35 : 161);
        Assert.InRange(next.Y, 79, 81);
    }

    [Fact]
    public void FollowsSlopedMeshOnBothSidesOfCellBoundary()
    {
        var world = new WaWWalkWorld();
        world.AddTriangle(new(new(-200, -200, -50), new(600, -200, 150), new(-200, 600, -50), 1));
        Assert.True(world.TryLand(Start, out var eye));
        var end = world.Move(eye, new(160, 0, 0));
        Assert.Equal(160, end.X);
        Assert.InRange(end.Z - eye.Z, 39.99f, 40.01f);
    }

    [Fact]
    public void BrushSidePlaneCutsAwayEmptyHalfOfBox()
    {
        var world = Flat();
        var normal = Vector3.Normalize(new Vector3(1, 1, 0));
        world.AddBrush(new(true, new(50, -200, 0), new(100, 200, 100)), [new(normal, 0, 3, 0)]);
        Assert.Equal(160, world.Move(Start, new(160, 0, 0)).X);
        Assert.Equal(32, world.Move(Start with { Y = -130 }, new(160, 0, 0)).X);
    }
}
