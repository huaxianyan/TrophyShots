using Xunit;
using TrophyShots.Player;

namespace TrophyShots.Player.Tests;

public class TrophySegmentationTests
{
    private static TrophySegment LastSegment(List<(double Time, string Text)> hits)
    {
        List<TrophySegment> result = TrophyDetector.KeepLastTrophy(TrophyDetector.SplitByText(hits));
        return Assert.Single(result);
    }

    [Fact]
    public void ConsecutiveBannersKeepLastTrophyStart()
    {
        var hits = new List<(double, string)>
        {
            (290.0, "3Y\"NextReIation\" すっと一緒にも トロフィーを獲得しました！"),
            (290.5, "Y\"NextReIation\" すっと一緒にも トロフィーを獲得しました！"),
            (291.5, "1Y\"NextRelation\" すっと一緒にも トロフィーを獲得しました！"),
            (293.0, "イY\"NextRelation\" Next Relation トロフィーを獲得しました！"),
            (294.0, "イY\"NextRelation\" Next Relation トロフィーを獲得しました！"),
            (295.0, "イY\"NextRelation\" Next Relation トロフィーを獲得しました！"),
        };

        TrophySegment last = LastSegment(hits);

        Assert.Equal(293.0, last.StartSeconds, 3);
        Assert.Equal(295.0, last.EndSeconds, 3);
        Assert.Equal(292.0, last.JumpSeconds, 3);
    }

    [Fact]
    public void SparseKeyframeHitFarBeforeLastTrophyDoesNotDragStart()
    {
        var hits = new List<(double, string)>
        {
            (272.27, "Y\"NextReIation\" Extra Story トロフィーを獲得しました！"),
            (295.5, "コY\"NextRelation\" すっと一緒にも トロフィーを獲得しました！"),
            (296.5, "Y\"NextReIation\" すっと一緒にも トロフィーを獲得しました！"),
            (297.5, "1Y\"NextRelation\" すっと一緒にも トロフィーを獲得しました！"),
            (298.5, "イY\"NextReIation\" Next Relation トロフィーを獲得しました！"),
        };

        TrophySegment last = LastSegment(hits);

        Assert.Equal(298.5, last.StartSeconds, 3);
        Assert.Equal(298.5, last.EndSeconds, 3);
        Assert.Equal(297.5, last.JumpSeconds, 3);
    }

    [Fact]
    public void DifferentJapaneseTitlesSplitEvenWhenGapIsShort()
    {
        var hits = new List<(double, string)>
        {
            (294.0, "Y\"NextRelation\" 私の隣には志雄 トロフィーを獲得しました！"),
            (294.5, "狎Y\"NextRelation\" 私の隣には志雄 トロフィーを獲得しました！"),
            (295.5, "狎Y\"NextRelation\" 私の隣には志雄 トロフィーを獲得しました！"),
            (297.0, "第ニNextRelation\" 私の居場所 トロフィーを獲得しました！"),
            (297.5, "戸 : ミY\"NextRelation\" 私の居場所 トロフィーを獲得しました！"),
            (298.5, "戸 : ミY\"NextRelation\" 私の居場所 トロフィーを獲得しました！"),
        };

        TrophySegment last = LastSegment(hits);

        Assert.Equal(297.0, last.StartSeconds, 3);
        Assert.Equal(298.5, last.EndSeconds, 3);
    }

    [Fact]
    public void ShortFragmentCloseToBannerStillMergesIntoIt()
    {
        var hits = new List<(double, string)>
        {
            (100.0, "コY\"NextRelation\" トロフィーを獲得しました！"),
            (100.4, "YNextRelation ずっと一緒にも トロフィーを獲得しました！"),
            (100.8, "YNextRelation ずっと一緒にも トロフィーを獲得しました！"),
            (101.2, "YNextRelation ずっと一緒にも トロフィーを獲得しました！"),
        };

        TrophySegment last = LastSegment(hits);

        Assert.Equal(100.0, last.StartSeconds, 3);
        Assert.Equal(101.2, last.EndSeconds, 3);
    }

    [Fact]
    public void ShortForeignHitSeparatedByGapIsNotMerged()
    {
        var hits = new List<(double, string)>
        {
            (100.0, "X トロフィーを獲得しました！"),
            (100.8, "YNextRelation ずっと一緒にも トロフィーを獲得しました！"),
            (101.2, "YNextRelation ずっと一緒にも トロフィーを獲得しました！"),
            (101.6, "YNextRelation ずっと一緒にも トロフィーを獲得しました！"),
        };

        TrophySegment last = LastSegment(hits);

        Assert.Equal(100.8, last.StartSeconds, 3);
    }

    [Fact]
    public void EnglishTrophyTitlesAreNotTreatedAsEmpty()
    {
        Assert.True(TrophyDetector.EditSimilarity("YNextRelationNextRelation", "イYNextRelationNextRelation") >= 0.72);
        Assert.True(TrophyDetector.EditSimilarity("YNextRelationすっと一緒にも", "イYNextRelationNextRelation") < 0.72);
    }
}
