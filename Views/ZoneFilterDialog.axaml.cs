using Avalonia.Controls;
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
    public FilterOption[] Scenes { get; }
    public ChartTagPicker Picker { get; }
    public bool ShowTags { get; }

    public ZoneFilterDialog() : this(ZoneFilter.Empty) { }

    public ZoneFilterDialog(ZoneFilter filter, bool local = false)
    {
        ShowTags = !local;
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
        LevelPicker.Levels = filter.Levels;
        if (ShowTags) Opened += (_, _) => _ = Picker.LoadAsync(_life.Token, all: true);
        Closed += (_, _) =>
        {
            _life.Cancel();
            _life.Dispose();
            foreach (var scene in Scenes) scene.Image?.Dispose();
        };
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close();

    private void Reset(object? sender, RoutedEventArgs e)
    {
        LevelPicker.Levels = [];
        VideoOption.IsChecked = TimingOption.IsChecked = TalkOption.IsChecked = false;
        foreach (var item in Scenes) item.Selected = false;
        Picker.ClearCommand.Execute(null);
        Picker.Input = "";
    }

    private void Apply(object? sender, RoutedEventArgs e) => Close(new ZoneFilter(
        LevelPicker.Levels,
        Scenes.Where(x => x.Selected).Select(x => x.Id).ToArray(),
        Picker.Collect().GetValueOrDefault(0) ?? [],
        new ChartFeatures(HasTiming: TimingOption.IsChecked == true, HasVideo: VideoOption.IsChecked == true,
            HasTalk: TalkOption.IsChecked == true)));
}
