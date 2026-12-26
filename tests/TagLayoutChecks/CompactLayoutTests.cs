using BotPlus.RT.Tags.Core.Geometry;
using BotPlus.RT.Tags.Core.Services;
using Xunit;

namespace BotPlus.RT.Tags.Tests;

public class CompactLayoutTests
{
    private static CompactTag Tag(long id, Vec2 tip, Vec2 knee, int side)
    {
        var head = knee + new Vec2(side * 3, 0);
        return new CompactTag(id, id + 10, tip, knee, head, Rect2D.FromCenterAndSize(head, 4, 4));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CustomPaperRangeRespectsBothEnds(bool resolve)
    {
        var tag = Tag(1, Vec2.Zero, new Vec2(12,16), 1);
        var layout = new CompactTagLayout(1, null, [], [], [], resolveCrossings: resolve, minMm: 9.5, maxMm: 9.5);
        Assert.Equal(9.5, layout.Find(tag, [])!.Leg.Length, 6);
        Assert.Null(layout.Find(Tag(2, Vec2.Zero, new Vec2(3,4), 1), []));
    }

    [Fact]
    public void ShortenOnlyPreservesRayAndDoesNotRerouteAroundBlocker()
    {
        var tag = Tag(1, Vec2.Zero, new Vec2(9,12), 1);
        var layout = new CompactTagLayout(1, null, [], [], [], resolveCrossings: false);
        var result = layout.Find(tag, [tag])!;
        Assert.Equal(8, result.Leg.Length, 6);
        Assert.Equal(4.8, result.Knee.X, 6);
        Assert.Equal(6.4, result.Knee.Y, 6);
        Assert.Equal(3, result.Head.X - result.Knee.X, 6);
        var obstacle = new ObstacleRect(8, ObstacleKind.TextNote, new Rect2D(1,1,3,4), "");
        var blocked = new CompactTagLayout(1, null, [obstacle], [], [], resolveCrossings: false);
        Assert.Null(blocked.Find(tag, [tag]));
        var other = Tag(2, new Vec2(9,0), new Vec2(0,12), -1);
        Assert.Null(layout.FindPair(tag, other, [tag,other]));
    }

    [Fact]
    public void ResolveOnlySkipsClearLeadersAndPreservesLengthForPairs()
    {
        var a = Tag(1, Vec2.Zero, new Vec2(12,12), 1);
        var b = Tag(2, new Vec2(12,0), new Vec2(0,12), -1);
        var layout = new CompactTagLayout(1, null, [], [], [], shorten: false);
        Assert.Null(layout.Find(a, [a]));
        var pair = layout.FindPair(a,b,[a,b]);
        Assert.True(pair.HasValue);
        Assert.False(pair.Value.A.Overlaps(pair.Value.B, 0.8));
        Assert.Equal(a.Leg.Length, pair.Value.A.Leg.Length, 6);
        Assert.Equal(b.Leg.Length, pair.Value.B.Leg.Length, 6);
        var single = layout.Find(a,[a,b])!;
        Assert.True(single.Leg.Length >= a.Leg.Length - 1e-6);
        Assert.False(single.Overlaps(b, 0.8));
    }

    [Fact]
    public void CrossingPairCanBeShortenedWithoutMovingTips()
    {
        var a = Tag(1, new Vec2(0, 0), new Vec2(15, 15), 1);
        var b = Tag(2, new Vec2(15, 0), new Vec2(0, 15), -1);
        var layout = new CompactTagLayout(1, null, [], [], []);
        Assert.True(a.Overlaps(b, 0));
        var first = layout.Find(a, [a,b])!;
        var second = layout.Find(b, [first,b])!;
        Assert.Equal(a.Tip, first.Tip);
        Assert.Equal(b.Tip, second.Tip);
        Assert.False(first.Overlaps(second, 0.8));
        Assert.Equal(8, first.Leg.Length, 6);
        Assert.Equal(8, second.Leg.Length, 6);
        Assert.Equal(first.Head.Y, first.Knee.Y);
        Assert.Equal(1, first.Box.MinX - first.Knee.X, 6);
        Assert.Null(layout.Find(first, [first,second]));
    }

    [Fact]
    public void PairProposalChecksBothNewPositionsAndKeepsTips()
    {
        var a = Tag(1, new Vec2(0, 0), new Vec2(15, 15), 1);
        var b = Tag(2, new Vec2(15, 0), new Vec2(0, 15), -1);
        var layout = new CompactTagLayout(1, null, [], [], []);
        var pair = layout.FindPair(a,b,[a,b]);
        Assert.True(pair.HasValue);
        var (first,second) = pair.Value;
        Assert.False(first.Overlaps(second, 0.8));
        Assert.Equal(a.Tip, first.Tip);
        Assert.Equal(b.Tip, second.Tip);
        Assert.Equal(16, first.Leg.Length + second.Leg.Length, 6);
        Assert.Null(layout.FindPair(first,second,[first,second]));
    }

    [Fact]
    public void BundleAllowsOnlyAnAlreadyCrossedPipeWhenThereIsNoClearExit()
    {
        var tag = Tag(1, Vec2.Zero, new Vec2(12, 12), 1);
        var pipe = new ModelCurveObstacle(9, new Segment2D(new Vec2(1, -30), new Vec2(1, 30)), 0.2, "");
        var crop = new Rect2D(0, -20, 20, 20);
        var layout = new CompactTagLayout(1, crop, [], [pipe], []);
        var next = layout.Find(tag, [])!;
        Assert.True(next.Leg.Length < tag.Leg.Length);
        Assert.True(next.Leg.ConflictsWith(pipe.Segment));
        Assert.False(pipe.Segment.IntersectsRect(next.Box));
        var opposite = Tag(2, Vec2.Zero, new Vec2(-12, 12), -1);
        Assert.Null(layout.Find(opposite, []));
    }

    [Fact]
    public void AvoidsFixedTextPipesAndOtherLeaders()
    {
        var tag = Tag(1, Vec2.Zero, new Vec2(20, 20), 1);
        var fixedText = new ObstacleRect(8, ObstacleKind.TextNote, new Rect2D(3, 1, 12, 8), "");
        var pipe = new ModelCurveObstacle(9, new Segment2D(new Vec2(-2, -10), new Vec2(-2, 10)), 0.5, "");
        var fixedLeader = new Segment2D(new Vec2(4, -10), new Vec2(4, -3));
        var layout = new CompactTagLayout(1, null, [fixedText], [pipe], [fixedLeader]);
        var next = layout.Find(tag, [tag]);
        Assert.NotNull(next);
        Assert.False(next!.Box.Intersects(fixedText.ScreenRect));
        Assert.False(next.Leg.ConflictsWith(pipe.Segment));
        Assert.False(next.Hits(fixedLeader));
        Assert.False(layout.Blocked(next, []));
    }

    [Fact]
    public void NoRoomWithinCropDoesNotMoveTag()
    {
        var tag = Tag(1, Vec2.Zero, new Vec2(15, 12), 1);
        var layout = new CompactTagLayout(1, new Rect2D(-3, -3, 3, 3), [], [], []);
        Assert.Null(layout.Find(tag, [tag]));
    }

    [Theory]
    [InlineData(0.125)]
    [InlineData(2)]
    public void KeepsOffsetInsertionAndPaperGap(double mm)
    {
        var knee = new Vec2(12, 12) * mm;
        var head = knee + new Vec2(2 * mm, 0);
        var tag = new CompactTag(4, 5, Vec2.Zero, knee, head, new Rect2D(head.X, head.Y, head.X + 20*mm, head.Y + 4*mm));
        var next = new CompactTagLayout(mm, null, [], [], []).Find(tag, [tag])!;
        Assert.Equal(8, next.Leg.Length / mm, 6);
        Assert.Equal(next.Head.X, next.Box.MinX, 6);
        Assert.Equal(2, (next.Head.X - next.Knee.X) / mm, 6);
    }
}
