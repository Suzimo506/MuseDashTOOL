using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using MdModManager.Models;
using MdModManager.Services;
using MdModManager.ViewModels;

namespace MdModManager.Views;

public sealed partial class FilterOption(string id, string label, bool selected, Bitmap? image = null) : ObservableObject
{
    public string Id => id;
    public string Label => label;
    public Bitmap? Image => image;
    [ObservableProperty] private bool _selected = selected;
}

public partial class ZoneFilterDialog : Window
{
    private readonly CancellationTokenSource _life = new();
    private const int MaxLevel = 12;
    private int _low = 1, _high = MaxLevel;
    private IPointer? _drag;
    private int _anchor;
    private int _pressedLevel;
    private bool _moved;
    public FilterOption[] Scenes { get; }
    public ChartTagPicker Picker { get; }
    public bool ShowTags { get; }

    public ZoneFilterDialog() : this(ZoneFilter.Empty) { }

    public ZoneFilterDialog(ZoneFilter filter, bool local = false)
    {
        ShowTags = !local;
        if (filter.Levels is [> 0, ..])
        {
            _low = filter.Levels.Min();
            _high = filter.Levels.Max();
        }
        Scenes = DraftScene.Choices().Select(scene =>
        {
            var uri = new Uri($"avares://MuseDashTOOL/Assets/Scenes/{scene.Number}.png");
            using var stream = AssetLoader.Open(uri);
            return new FilterOption(scene.Id, scene.Name, filter.Scenes.Contains(scene.Id), Bitmap.DecodeToWidth(stream, 200));
        }).ToArray();
        Picker = new ChartTagPicker(local ? [] : filter.Tags);
        InitializeComponent();
        if (local) Height = 392;
        DataContext = this;
        VideoOption.IsChecked = filter.Features.HasVideo;
        TimingOption.IsChecked = filter.Features.HasTiming;
        TalkOption.IsChecked = filter.Features.HasTalk;
        SpecialOnly.IsChecked = filter.Levels.Contains(0);
        for (var level = 1; level <= MaxLevel; level++)
        {
            var button = new Button { Content = LevelLabel(level), Tag = level, Classes = { "level" } };
            button.Click += (_, _) => ChooseLevel((int)button.Tag!);
            LevelLabels.Children.Add(button);
        }
        RangeBar.AddHandler(PointerPressedEvent, BeginRange, RoutingStrategies.Tunnel);
        SpecialOnly.IsCheckedChanged += (_, _) => DrawRange();
        DrawRange();
        if (ShowTags) Opened += (_, _) => _ = Picker.LoadAsync(_life.Token, all: true);
        Closed += (_, _) =>
        {
            _life.Cancel();
            _life.Dispose();
            foreach (var scene in Scenes) scene.Image?.Dispose();
        };
    }

    private static string LevelLabel(int level) => level == MaxLevel ? "12+" : level.ToString();
    private bool FullRange => _low == 1 && _high == MaxLevel;

    private void DrawRange()
    {
        var text = I18nService.Instance;
        RangeText.Text = SpecialOnly.IsChecked == true ? "" : FullRange ? text["Zone_LevelAny"]
            : _low == _high ? LevelLabel(_low) : $"{_low} – {LevelLabel(_high)}";
        for (int level = 1; level <= MaxLevel; level++)
        {
            var button = (Button)LevelLabels.Children[level - 1];
            var selected = !FullRange && SpecialOnly.IsChecked != true && level >= _low && level <= _high;
            button.Classes.Set("inside", selected);
            button.Classes.Set("endpoint", selected && (level == _low || level == _high));
            button.CornerRadius = !selected || _low == _high ? new CornerRadius(6)
                : new CornerRadius(level == _low ? 6 : 0, level == _high ? 6 : 0,
                                   level == _high ? 6 : 0, level == _low ? 6 : 0);
            AutomationProperties.SetName(button, $"{text["Zone_Level"]} {LevelLabel(level)}");
            AutomationProperties.SetHelpText(button, RangeText.Text);
        }
    }

    private void SetRange(int start, int end)
    {
        _low = Math.Min(start, end);
        _high = Math.Max(start, end);
        DrawRange();
    }

    private void ChooseLevel(int level)
    {
        if (_low == _high && _low == level)
            SetRange(1, MaxLevel);
        else
        {
            _anchor = _low == _high ? _low : level;
            SetRange(_anchor, level);
        }
    }

    private int LevelAt(PointerEventArgs e) =>
        Math.Clamp(1 + (int)(e.GetPosition(LevelLabels).X * MaxLevel / LevelLabels.Bounds.Width), 1, MaxLevel);

    private void BeginRange(object? sender, PointerPressedEventArgs e)
    {
        if (_drag != null || !e.GetCurrentPoint(RangeBar).Properties.IsLeftButtonPressed) return;
        _drag = e.Pointer;
        _pressedLevel = LevelAt(e);
        _moved = false;
        LevelLabels.Children[_pressedLevel - 1].Focus();
        _drag.Capture(RangeBar);
        e.Handled = true;
    }

    private void MoveRange(object? sender, PointerEventArgs e)
    {
        if (_drag != e.Pointer) return;
        var level = LevelAt(e);
        if (!_moved && level == _pressedLevel) return;
        _moved = true;
        _anchor = _pressedLevel;
        SetRange(_anchor, level);
    }

    private void EndRange(object? sender, PointerReleasedEventArgs e)
    {
        if (_drag != e.Pointer) return;
        MoveRange(sender, e);
        if (!_moved) ChooseLevel(_pressedLevel);
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void StopRange(object? sender, PointerCaptureLostEventArgs e) => _drag = null;

    private void AdjustRange(object? sender, KeyEventArgs e)
    {
        if (e.Source is not Button { Tag: int current }) return;
        var level = e.Key switch
        {
            Key.Left or Key.Down => Math.Max(1, current - 1),
            Key.Right or Key.Up => Math.Min(MaxLevel, current + 1),
            Key.Home => 1,
            Key.End => MaxLevel,
            _ => 0
        };
        if (level == 0) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            if (_anchor == 0 || FullRange) _anchor = current;
            SetRange(_anchor, level);
        }
        else _anchor = level;
        LevelLabels.Children[level - 1].Focus(NavigationMethod.Directional);
        e.Handled = true;
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close();

    private void Reset(object? sender, RoutedEventArgs e)
    {
        _low = 1;
        _high = MaxLevel;
        VideoOption.IsChecked = TimingOption.IsChecked = TalkOption.IsChecked = SpecialOnly.IsChecked = false;
        DrawRange();
        foreach (var item in Scenes) item.Selected = false;
        Picker.ClearCommand.Execute(null);
        Picker.Input = "";
    }

    private void Apply(object? sender, RoutedEventArgs e) => Close(new ZoneFilter(
        SpecialOnly.IsChecked == true ? [0] : FullRange ? [] : Enumerable.Range(_low, _high - _low + 1).ToArray(),
        Scenes.Where(x => x.Selected).Select(x => x.Id).ToArray(),
        Picker.Collect().GetValueOrDefault(0) ?? [],
        new ChartFeatures(HasTiming: TimingOption.IsChecked == true, HasVideo: VideoOption.IsChecked == true,
            HasTalk: TalkOption.IsChecked == true)));
}
