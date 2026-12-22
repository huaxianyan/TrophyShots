using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrophyShots.Core;

namespace TrophyShots.App.ViewModels;

public partial class NameRuleRowViewModel : ObservableObject
{
    private static readonly string[] KindLabels = ["删除到末尾", "清除字符", "替换文本"];
    private readonly Action _onChanged;
    private readonly Action<NameRuleRowViewModel> _onRemove;
    private bool _initializing = true;

    public IReadOnlyList<string> Kinds => KindLabels;

    [ObservableProperty]
    private int _kindIndex;

    [ObservableProperty]
    private string _valueText = "";

    [ObservableProperty]
    private string _replacementText = "";

    public string ValueHint => KindIndex switch
    {
        0 => "起始位置",
        1 => "字符",
        _ => "查找",
    };

    public bool IsReplacement => KindIndex == 2;

    public NameRuleRowViewModel(Action onChanged, Action<NameRuleRowViewModel> onRemove)
    {
        _onChanged = onChanged;
        _onRemove = onRemove;
    }

    public static NameRuleRowViewModel Create(
        NameRule rule,
        Action onChanged,
        Action<NameRuleRowViewModel> onRemove)
    {
        var row = new NameRuleRowViewModel(onChanged, onRemove)
        {
            KindIndex = rule.Kind switch
            {
                NameRuleKind.RemoveTail => 0,
                NameRuleKind.RemoveChars => 1,
                _ => 2,
            },
            ValueText = rule.Kind == NameRuleKind.RemoveTail ? rule.Position.ToString() : rule.Value,
            ReplacementText = rule.Replacement,
        };
        row._initializing = false;
        return row;
    }

    public NameRule? ToRule() => KindIndex switch
    {
        0 => int.TryParse(ValueText.Trim(), out int position) && position >= 1
            ? new NameRule { Kind = NameRuleKind.RemoveTail, Position = position }
            : null,
        1 => ValueText.Length > 0
            ? new NameRule { Kind = NameRuleKind.RemoveChars, Value = ValueText }
            : null,
        _ => ValueText.Length > 0
            ? new NameRule { Kind = NameRuleKind.Replace, Value = ValueText, Replacement = ReplacementText }
            : null,
    };

    [RelayCommand]
    private void Remove() => _onRemove(this);

    partial void OnKindIndexChanged(int value)
    {
        OnPropertyChanged(nameof(ValueHint));
        OnPropertyChanged(nameof(IsReplacement));
        NotifyChanged();
    }

    partial void OnValueTextChanged(string value) => NotifyChanged();

    partial void OnReplacementTextChanged(string value) => NotifyChanged();

    private void NotifyChanged()
    {
        if (!_initializing)
        {
            _onChanged();
        }
    }
}
