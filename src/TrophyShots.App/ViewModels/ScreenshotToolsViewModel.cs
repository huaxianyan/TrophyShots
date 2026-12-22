using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrophyShots.App.Services;
using TrophyShots.Core;

namespace TrophyShots.App.ViewModels;

public partial class ScreenshotToolsViewModel : ObservableObject
{
    private static readonly string[] SlotLabels = ["槽 1", "槽 2", "槽 3", "槽 4", "槽 5"];

    private readonly MainWindowViewModel _owner;
    private bool _suppressRuleSave;

    public ObservableCollection<NameRuleRowViewModel> Rules { get; } = [];

    public IReadOnlyList<string> SlotOptions => SlotLabels;

    [ObservableProperty]
    private int _slotIndex;

    [ObservableProperty]
    private string _slotName = "";

    [ObservableProperty]
    private string _preview = "";

    [ObservableProperty]
    private string _renameStatus = "";

    [ObservableProperty]
    private string _exportStatus = "";

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _customWidthText = "";

    [ObservableProperty]
    private string _customHeightText = "";

    public ScreenshotToolsViewModel(MainWindowViewModel owner)
    {
        _owner = owner;
        SlotIndex = FirstUsedSlot(owner.PresetSlots);
        SlotName = owner.PresetSlots[SlotIndex].Name;

        _suppressRuleSave = true;
        try
        {
            foreach (NameRule rule in owner.CurrentNameRules.Rules)
            {
                Rules.Add(NameRuleRowViewModel.Create(rule, OnRulesEdited, RemoveRule));
            }
        }
        finally
        {
            _suppressRuleSave = false;
        }

        RefreshPreview();
    }

    partial void OnSlotIndexChanged(int value)
    {
        if (value >= 0 && value < _owner.PresetSlots.Count)
        {
            SlotName = _owner.PresetSlots[value].Name;
        }
    }

    private static int FirstUsedSlot(IReadOnlyList<NamePresetSlot> slots)
    {
        for (int i = 0; i < slots.Count; i++)
        {
            if (slots[i].Name.Length > 0 || slots[i].Rules.Rules.Count > 0)
            {
                return i;
            }
        }

        return 0;
    }

    [RelayCommand]
    private void AddRule()
    {
        Rules.Add(new NameRuleRowViewModel(OnRulesEdited, RemoveRule));
    }

    private void RemoveRule(NameRuleRowViewModel row)
    {
        if (Rules.Remove(row))
        {
            OnRulesEdited();
        }
    }

    private void OnRulesEdited()
    {
        if (_suppressRuleSave)
        {
            return;
        }

        _owner.SaveNameRules(BuildRules());
        RefreshPreview();
    }

    [RelayCommand]
    private void SavePreset()
    {
        string name = SlotName.Trim();
        SlotName = name;
        _owner.SavePresetSlot(SlotIndex, name, BuildRules());
        RenameStatus = string.IsNullOrEmpty(name)
            ? $"已保存到槽 {SlotIndex + 1}"
            : $"已保存到槽 {SlotIndex + 1}：{name}";
    }

    [RelayCommand]
    private void LoadPreset()
    {
        NamePresetSlot slot = _owner.PresetSlots[SlotIndex];
        if (slot.Name.Length == 0 && slot.Rules.Rules.Count == 0)
        {
            RenameStatus = $"槽 {SlotIndex + 1} 还是空的";
            return;
        }

        SlotName = slot.Name;
        _suppressRuleSave = true;
        try
        {
            Rules.Clear();
            foreach (NameRule rule in slot.Rules.Rules)
            {
                Rules.Add(NameRuleRowViewModel.Create(rule, OnRulesEdited, RemoveRule));
            }
        }
        finally
        {
            _suppressRuleSave = false;
        }

        _owner.SaveNameRules(BuildRules());
        RefreshPreview();
        RenameStatus = $"已载入槽 {SlotIndex + 1}";
    }

    [RelayCommand]
    private void ApplyRename()
    {
        if (IsBusy)
        {
            return;
        }

        RenameStatus = _owner.ApplyNameRulesToExistingScreenshots();
        RefreshPreview();
    }

    [RelayCommand]
    private Task ExportPsvAsync() => ExportAsync(960, 544);

    [RelayCommand]
    private Task ExportPs3Async() => ExportAsync(1920, 1080);

    [RelayCommand]
    private Task ExportCustomAsync()
    {
        if (!int.TryParse(CustomWidthText.Trim(), out int width)
            || !int.TryParse(CustomHeightText.Trim(), out int height)
            || width is <= 0 or > 16384
            || height is <= 0 or > 16384)
        {
            ExportStatus = "宽高需要 1 到 16384 的整数";
            return Task.CompletedTask;
        }

        return ExportAsync(width, height);
    }

    private async Task ExportAsync(int width, int height)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var progress = new Progress<string>(text => Dispatcher.UIThread.Post(() => ExportStatus = text));
            ExportOutcome? outcome = await _owner.ExportResolutionAsync(width, height, progress, CancellationToken.None);
            if (outcome is null)
            {
                ExportStatus = "先选择录像目录";
            }
            else if (outcome.Converted == 0 && outcome.Failed == 0)
            {
                ExportStatus = "还没有截图";
            }
            else
            {
                string suffix = outcome.Failed > 0 ? $"（失败 {outcome.Failed} 张）" : "";
                ExportStatus = $"已导出 {outcome.Converted} 张 → screenshots\\{width}x{height}{suffix}";
            }
        }
        catch (Exception ex)
        {
            ExportStatus = $"导出失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private ScreenshotNameRules BuildRules() => new()
    {
        Rules = Rules
            .Select(row => row.ToRule())
            .Where(rule => rule is not null)
            .Select(rule => rule!)
            .ToList(),
    };

    private void RefreshPreview()
    {
        string? sample = _owner.SampleVideoBaseName;
        if (sample is null)
        {
            Preview = "先选择录像目录";
            return;
        }

        string renamed = BuildRules().Apply(sample);
        Preview = $"{sample}.png → {(renamed.Length == 0 ? "（空）" : renamed + ".png")}";
    }
}
