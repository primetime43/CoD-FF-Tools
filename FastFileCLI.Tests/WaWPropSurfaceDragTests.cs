using System.Numerics;
using FastFileLib;
using Xunit;

namespace FastFileCLI.Tests;

public class WaWPropSurfaceDragTests
{
    private static readonly WaWPropPose Start = new(new(-1, 0, 2), new(0, 90, 0), 2);
    private static readonly Vector3 Grip = new(0, 0, 3);
    private static WaWMapRay Down(float x) => new(new(x, 0, 10), -Vector3.UnitZ, 1);

    private static WaWMapScene Scene() => new(
        [new(-20, -20, 0), new(20, -20, 0), new(0, 20, 0),
         new(-1, -1, 3), new(1, -1, 3), new(0, 1, 3), new(0, 0, 1),
         new(-6, -1, 4), new(-4, -1, 4), new(-5, 1, 4)],
        [0, 1, 2], [0, 1, 2, 3, 4, 5, 3, 6, 4, 7, 8, 9], new Vector2[10], new WaWModelTexture?[4],
        [], [], [], [new("box", Start.Position, 0, 2), new("other", new(-5, 0, 4), 2, 1)], new Dictionary<WaWModelTexture, string>(), 1);

    [Fact]
    public void DragExcludesSelfAndPreservesOffCenterGripAndPose()
    {
        var scene = Scene();
        Assert.Equal(scene.Props[0], scene.PickProp(Down(0), out var grip));
        Assert.Equal(Grip, grip);
        var drag = new WaWPropSurfaceDrag(scene, scene.Props[0], grip);
        Assert.Equal(Start with { Position = new(-1, 0, 1) }, drag.Move(Down(0), Start, false, 0));
        scene.Positions[6] = new(3, 0, 7); // Preview vertices change in place during a drag.
        Assert.Equal(Start with { Position = new(4, 0, 1) }, drag.Move(Down(5), Start, false, 0));
        Assert.Equal(Start with { Position = new(-6, 0, 5) }, drag.Move(Down(-5), Start, false, 0));
        Assert.Null(drag.Move(Down(50), Start, false, 0));
        Assert.Null(drag.Move(Down(0) with { Near = 9 }, Start, false, 0));
    }

    [Fact]
    public void DragFollowsSlopeAndMaintainsContactAfterGridSnap()
    {
        var scene = Scene();
        scene.Positions[0].Z = -20;
        scene.Positions[1].Z = 20;
        var drag = new WaWPropSurfaceDrag(scene, scene.Props[0], Grip);
        var moved = drag.Move(Down(5), Start, false, 0);
        Assert.Equal(new Vector3(4, 0, 6), moved!.Value.Position);
        var snapped = drag.Move(Down(5), Start, true, 4);
        Assert.True(Vector3.Distance(new(3, 0, 5), snapped!.Value.Position) < 1e-4f, $"Snapped position was {snapped.Value.Position}");
    }

    [Fact]
    public void GrazingAngleKeepsPropNearContactAndClearOfGround()
    {
        var scene = Scene();
        var drag = new WaWPropSurfaceDrag(scene, scene.Props[0], Grip);
        var ray = new WaWMapRay(new(-95, 0, 1), new(1, 0, -0.01f), 1);
        var pose = drag.Move(ray, Start, false, 0)!.Value;
        Assert.InRange(pose.Position.X, 1.99f, 4);
        Assert.Equal(1, pose.Position.Z, 4);
    }

    [Fact]
    public void OrthographicDragUsesCameraFacingSideOfWallEvenBehindRayOrigin()
    {
        var scene = Scene();
        scene.Positions[0] = new(-10, -20, -20);
        scene.Positions[1] = new(-10, 0, 20);
        scene.Positions[2] = new(-10, 20, -20);
        var drag = new WaWPropSurfaceDrag(scene, scene.Props[0], Grip);
        var ray = new WaWMapRay(new(-15, 0, 3), -Vector3.UnitX, float.NegativeInfinity);
        Assert.Equal(new Vector3(-10, 0, 2), drag.Move(ray, Start, false, 0)!.Value.Position);
    }
}
