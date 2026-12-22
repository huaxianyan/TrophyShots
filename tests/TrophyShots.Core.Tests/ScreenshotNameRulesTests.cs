using System.IO;
using Xunit;
using TrophyShots.Core;

namespace TrophyShots.Core.Tests;

public class ScreenshotNameRulesTests
{
    [Fact]
    public void RaNamerExampleProducesMo6ScreenshotName()
    {
        var rules = new ScreenshotNameRules
        {
            Rules =
            [
                new NameRule { Kind = NameRuleKind.RemoveTail, Position = 27 },
                new NameRule { Kind = NameRuleKind.RemoveChars, Value = " " },
                new NameRule { Kind = NameRuleKind.RemoveChars, Value = "-" },
                new NameRule { Kind = NameRuleKind.Replace, Value = "Replay", Replacement = "メモリーズオフ6 Complete_" },
            ],
        };

        string result = rules.Apply("Replay 2026-12-21 13-27-45");

        Assert.Equal("メモリーズオフ6 Complete_20261221132745", result);
    }

    [Fact]
    public void RemoveTailKeepsCharactersBeforePosition()
    {
        var rules = new ScreenshotNameRules
        {
            Rules = [new NameRule { Kind = NameRuleKind.RemoveTail, Position = 5 }],
        };

        Assert.Equal("abcd", rules.Apply("abcdef"));
        Assert.Equal("abcd", rules.Apply("abcd"));
    }

    [Fact]
    public void RemoveCharsDropsEveryListedCharacter()
    {
        var rules = new ScreenshotNameRules
        {
            Rules = [new NameRule { Kind = NameRuleKind.RemoveChars, Value = " -_" }],
        };

        Assert.Equal("AB12", rules.Apply("A B-1_2"));
    }

    [Fact]
    public void ReplaceSwapsAllOccurrences()
    {
        var rules = new ScreenshotNameRules
        {
            Rules = [new NameRule { Kind = NameRuleKind.Replace, Value = "Replay", Replacement = "MO6_" }],
        };

        Assert.Equal("MO6_ 2026 MO6_", rules.Apply("Replay 2026 Replay"));
    }

    [Fact]
    public void EmptyRulesLeaveNameUnchanged()
    {
        Assert.Equal("Replay 2026", new ScreenshotNameRules().Apply("Replay 2026"));
    }

    [Fact]
    public void StoreKeepsPerDirectoryRulesAndFivePresetSlots()
    {
        string data = Path.Combine(Path.GetTempPath(), "TrophyShots-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new NameRuleStore(data);
            Assert.Equal(NameRuleStore.PresetSlotCount, store.Presets.Count);
            Assert.All(store.Presets, slot => Assert.Equal("", slot.Name));

            var rules = new ScreenshotNameRules
            {
                Rules = [new NameRule { Kind = NameRuleKind.Replace, Value = "Replay", Replacement = "MO7_" }],
            };
            store.SaveForDirectory(@"E:\Video\MO7 PSV", rules);
            store.SavePreset(2, "メモリーズオフ6", rules);

            var reloaded = new NameRuleStore(data);
            Assert.Equal("MO7_ 2026", reloaded.ForDirectory(@"e:\video\mo7 psv\").Apply("Replay 2026"));
            Assert.Equal("Replay 2026", reloaded.ForDirectory(@"E:\Video\Other").Apply("Replay 2026"));
            Assert.Equal("メモリーズオフ6", reloaded.Presets[2].Name);
            Assert.Equal("MO7_ 2026", reloaded.Presets[2].Rules.Apply("Replay 2026"));
            Assert.Equal("", reloaded.Presets[0].Name);
        }
        finally
        {
            if (Directory.Exists(data))
            {
                Directory.Delete(data, recursive: true);
            }
        }
    }
}
