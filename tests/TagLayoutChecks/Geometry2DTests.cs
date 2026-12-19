using BotPlus.RT.Tags.Core.Geometry;
using Xunit;

namespace BotPlus.RT.Tags.Tests;

public sealed class Geometry2DTests
{
    [Fact]
    public void ViewCoordinateFrame_ProjectsAndUnprojects_In3DAxonometricView()
    {
        var right = new Vec3(1, 1, 0).Normalize();
        var viewDir = new Vec3(-1, 1, 1).Normalize();
        var up = new Vec3(
            viewDir.Y * right.Z - viewDir.Z * right.Y,
            viewDir.Z * right.X - viewDir.X * right.Z,
            viewDir.X * right.Y - viewDir.Y * right.X).Normalize();

        var frame = new ViewCoordinateFrame(new Vec3(10, 20, 30), right, up, viewDir, viewScale: 50);
        var modelPoint = new Vec3(14.5, 23.0, 38.0);

        var screen = frame.ProjectToScreen(modelPoint);
        var depth = frame.ProjectDepth(modelPoint);
        var roundTrip = frame.UnprojectFromScreen(screen, depth);

        Assert.InRange(roundTrip.DistanceTo(modelPoint), 0.0, 1e-6);
    }

    [Fact]
    public void TryClipSegmentToRect_ClipsLinePassingThroughCropBox()
    {
        var crop = new Rect2D(0, 0, 10, 10);
        var ok = ViewCoordinateFrame.TryClipSegmentToRect(new Vec2(-5, 5), new Vec2(15, 5), crop, out var s, out var e);

        Assert.True(ok);
        Assert.Equal(0.0, s.X, 6);
        Assert.Equal(5.0, s.Y, 6);
        Assert.Equal(10.0, e.X, 6);
        Assert.Equal(5.0, e.Y, 6);
    }

    [Fact]
    public void TryClipSegmentToRect_ReturnsFalse_WhenCompletelyOutside()
    {
        var crop = new Rect2D(0, 0, 10, 10);
        var ok = ViewCoordinateFrame.TryClipSegmentToRect(new Vec2(12, 0), new Vec2(20, 10), crop, out _, out _);

        Assert.False(ok);
    }
}
