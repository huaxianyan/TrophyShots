using System.Text;

namespace TrophyShots.Core;

public enum NameRuleKind
{
    RemoveTail,
    RemoveChars,
    Replace,
}

public sealed record NameRule
{
    public NameRuleKind Kind { get; init; }

    /// <summary>删除到末尾的起始位置，1 起算。</summary>
    public int Position { get; init; } = 1;

    /// <summary>清除字符时的字符集合，或替换时的查找文本。</summary>
    public string Value { get; init; } = "";

    public string Replacement { get; init; } = "";
}

/// <summary>
/// 命名规则作用于录像文件名（不含扩展名），从左到右依次变换。
/// 规则来自用户 2026-12-22 的 RaNamer 用法：删除到末尾、清除字符、替换文本。
/// </summary>
public sealed class ScreenshotNameRules
{
    public List<NameRule> Rules { get; init; } = [];

    public string Apply(string name)
    {
        string current = name;
        foreach (NameRule rule in Rules)
        {
            current = rule.Kind switch
            {
                NameRuleKind.RemoveTail => RemoveTail(current, rule.Position),
                NameRuleKind.RemoveChars => RemoveChars(current, rule.Value),
                NameRuleKind.Replace => rule.Value.Length == 0
                    ? current
                    : current.Replace(rule.Value, rule.Replacement, StringComparison.Ordinal),
                _ => current,
            };
        }

        return current;
    }

    private static string RemoveTail(string name, int position)
    {
        if (position <= 0)
        {
            return name;
        }

        int keep = position - 1;
        return keep >= name.Length ? name : name[..keep];
    }

    private static string RemoveChars(string name, string characters)
    {
        if (characters.Length == 0)
        {
            return name;
        }

        var builder = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            if (!characters.Contains(c))
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }
}
