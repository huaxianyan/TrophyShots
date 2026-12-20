using Xunit;

using TrophyShots.Player;

namespace TrophyShots.Player.Tests;

public sealed class TrophyVisualSegmentsTests
{
    [Fact]
    public void EmptyHitsProduceNoSegments()
    {
        Assert.Empty(TrophyDetector.BuildVisualSegments([-1, -1]));
    }

    [Fact]
    public void SingleHitIsASegment()
    {
        var segments = TrophyDetector.BuildVisualSegments([12.4]);

        Assert.Single(segments);
        Assert.Equal(12.4, segments[0].StartSeconds);
        Assert.Equal(12.4, segments[0].EndSeconds);
    }

    [Fact]
    public void ConsecutiveHitsWithinGapAreMerged()
    {
        var segments = TrophyDetector.BuildVisualSegments([10.0, 10.2, 10.4, 11.2, 11.4]);

        Assert.Single(segments);
        Assert.Equal(10.0, segments[0].StartSeconds);
        Assert.Equal(11.4, segments[0].EndSeconds);
    }

    [Fact]
    public void GapSplitsSegments()
    {
        var segments = TrophyDetector.BuildVisualSegments([10.0, 10.2, 20.0]);

        Assert.Equal(2, segments.Count);
        Assert.Equal(10.0, segments[0].StartSeconds);
        Assert.Equal(10.2, segments[0].EndSeconds);
        Assert.Equal(20.0, segments[1].StartSeconds);
        Assert.Equal(20.0, segments[1].EndSeconds);
    }

    [Fact]
    public void TimesAreOrdered()
    {
        var segments = TrophyDetector.BuildVisualSegments([20.0, 10.2, 10.0]);

        Assert.Equal(2, segments.Count);
        Assert.Equal(10.0, segments[0].StartSeconds);
        Assert.Equal(20.0, segments[1].StartSeconds);
    }
}
