using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace MdModManager.Models;

/// <summary>表示配置文件中的一条配置项（键值对 + 注释）</summary>
public partial class CfgEntry : ObservableObject
{
    /// <summary>该配置项上方的原始注释（可能多行，以 # 开头）</summary>
    public string RawComment { get; set; } = string.Empty;

    /// <summary>翻译后的注释，仅在开启自动翻译后填充</summary>
    [ObservableProperty]
    private string _displayComment = string.Empty;

    /// <summary>配置项的键名，例如 "Layout"</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>配置项的当前值（可编辑）</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SwitchValue))]
    private string _value = string.Empty;

    /// <summary>该配置项所属的 Section 名称（如果没有则为空），例如 "Bnfour_SongInfo"</summary>
    public string SectionName { get; set; } = string.Empty;

    /// <summary>是否是一个仅用于在 UI 上显示 Section 标题的纯静态条目</summary>
    public bool IsSectionHeader { get; set; } = false;

    /// <summary>
    /// 从注释中解析出的可选值列表（如果注释里出现了 2+ 个带引号的字符串）。
    /// 若为空，则说明该项需要用户自定义输入（TextBox）。
    /// 若有内容，则渲染为下拉框（ComboBox）。
    /// </summary>
    public List<string> AvailableOptions { get; set; } = new();

    /// <summary>该配置项是否有预定义的可选值</summary>
    public bool HasOptions => AvailableOptions.Count > 0;
    public bool IsSwitch { get; init; }
    public bool SwitchValue
    {
        get => string.Equals(Value.Trim('"'), "true", StringComparison.OrdinalIgnoreCase);
        set
        {
            if (!IsSwitch || value == SwitchValue) return;
            var current = Value.Trim('"');
            var next = value ? "true" : "false";
            if (current.All(char.IsUpper)) next = next.ToUpperInvariant();
            else if (char.IsUpper(current[0])) next = value ? "True" : "False";
            Value = Value.StartsWith('"') ? $"\"{next}\"" : next;
        }
    }

    /// <summary>标记该配置项是否已被用户修改（用于高亮显示）</summary>
    [ObservableProperty]
    private bool _isModified;

    private string _saved = string.Empty;
    public string SavedValue => _saved;
    public string RestoreHint => string.Format(Services.I18nService.Instance["Config_RestoreHint"], SavedValue);

    [RelayCommand]
    private void Restore() => Value = SavedValue;

    internal void MarkSaved(string value)
    {
        _saved = value;
        OnPropertyChanged(nameof(RestoreHint));
        IsModified = Value != _saved;
    }

    partial void OnValueChanged(string value) => IsModified = value != _saved;
}
