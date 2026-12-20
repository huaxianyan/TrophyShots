using Xunit;

using TrophyShots.Player;

namespace TrophyShots.Player.Tests;

public sealed class TrophyTextTests
{
    [Theory]
    [InlineData("光之階梯 獲得獎盃！")]
    [InlineData("光之階梯 獲得奬盂！")]
    [InlineData("夢的終結獲得奬否！")]
    [InlineData("！温 柔 地 愛 昭 獵 得 盃 ！")]
    [InlineData("這就是獎盃 獲得奬盃！")]
    [InlineData("赢得奖杯！")]
    [InlineData("獲得獎盃")]
    [InlineData("トロフィーを獲得しました。")]
    [InlineData("Trophy earned")]
    public void TrophyBannerTextIsRecognized(string text)
    {
        Assert.True(TrophyDetector.IsTrophyText(text));
    }

    [Theory]
    [InlineData("光之階梯")]
    [InlineData("獲得道具")]
    [InlineData("得分王")]
    [InlineData("獲得獎勵")]
    [InlineData("這裡沒有獎品")]
    [InlineData("")]
    public void OrdinaryTextIsNotATrophy(string text)
    {
        Assert.False(TrophyDetector.IsTrophyText(text));
    }
}
