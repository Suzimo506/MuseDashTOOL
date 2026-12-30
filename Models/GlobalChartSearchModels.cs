using MdModManager.Services;
using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MdModManager.Models;

public enum GlobalChartSource
{
    Mdmc = 0,
    Zone = 1,
    Lobby = 2
}

public enum GlobalChartSourceStatus
{
    Idle,
    Searching,
    Ready,
    Warning,
    Error
}

public sealed partial class GlobalChartSearchSourceState : ObservableObject
{
    public GlobalChartSource Source { get; }
    public string DisplayName { get; }

    [ObservableProperty]
    private GlobalChartSourceStatus _status = GlobalChartSourceStatus.Idle;

    [ObservableProperty]
    private string _message = I18nService.Instance["Search_Wait"];

    [ObservableProperty]
    private int _resultCount;

    public bool HasNotice => Status is GlobalChartSourceStatus.Warning or GlobalChartSourceStatus.Error;

    public GlobalChartSearchSourceState(GlobalChartSource source, string displayName)
    {
        Source = source;
        DisplayName = displayName;
    }

    partial void OnStatusChanged(GlobalChartSourceStatus value)
    {
        OnPropertyChanged(nameof(HasNotice));
    }
}

public sealed partial class GlobalChartSearchResult : ObservableObject
{
    public required GlobalChartSource Source { get; init; }
    public required string SourceName { get; init; }
    public MdmcChart? MdmcChart { get; init; }

    public string Title => MdmcChart?.Title ?? string.Empty;
    public ChartFeatures Features => MdmcChart?.DisplayFeatures ?? default;
    public string Artist => MdmcChart?.Artist ?? string.Empty;
    public string Charter => MdmcChart?.Charter ?? string.Empty;
    public string TitleRomanized => MdmcChart?.TitleRomanized ?? string.Empty;
    public string Bpm => MdmcChart?.Bpm ?? string.Empty;
    public int LikesCount => MdmcChart?.LikesCount ?? 0;
    public bool Ranked => MdmcChart?.Ranked ?? false;
    public TimingZoneChart? ZoneChart => MdmcChart as TimingZoneChart;
    public bool CanOpenDetails => ZoneChart != null;
    public bool ShowZoneStats => ZoneChart?.ShowZoneStats == true;
    public bool IsMdmcLikeResult => MdmcChart != null;
    public bool CanDownload => MdmcChart is not TimingZoneChart { TransfersEnabled: false };
    public bool CanPreview => MdmcChart switch
    {
        TimingZoneChart zone => zone.HasPreview && zone.TransfersEnabled,
        { } chart => !string.IsNullOrWhiteSpace(chart.Id) ||
                     !string.IsNullOrWhiteSpace(chart.CustomDemoUrl) ||
                     !string.IsNullOrWhiteSpace(chart.CustomDemoMp3Url),
        null => false
    };
    public bool IsPlaying => MdmcChart?.IsPlaying ?? false;
    public bool HasMdenCandidateLabel => !string.IsNullOrWhiteSpace(MdenCandidateLabel);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMdenCandidateLabel))]
    private string _mdenCandidateLabel = string.Empty;

    public string? DisplayCoverSource => MdmcChart?.DisplayCoverSource;
    public bool HasDisplayCoverSource => !string.IsNullOrWhiteSpace(DisplayCoverSource);
    public bool HasStaticDisplayCoverSource => MdmcChart?.HasStaticDisplayCoverSource ?? HasDisplayCoverSource;
    public bool HasAnimatedDisplayCoverSource => MdmcChart?.HasAnimatedDisplayCoverSource ?? false;
    public string? StaticDisplayCoverSource => MdmcChart?.StaticDisplayCoverSource ?? MdmcChart?.DisplayCoverSource ?? DisplayCoverSource;
    public string? AnimatedDisplayCoverSource => MdmcChart?.AnimatedDisplayCoverSource;
    public bool ShouldShowAnimatedCover => MdmcChart?.ShouldShowAnimatedCover ?? false;
    public bool ShouldShowStaticCover => MdmcChart?.ShouldShowStaticCover ?? HasStaticDisplayCoverSource;

    public string DisplayArtist
    {
        get
        {
            var clean = FirstLine(Artist);
            return string.IsNullOrWhiteSpace(clean) ? string.Empty : string.Format(I18nService.Instance["Search_Artist"], clean);
        }
    }

    public string DisplayCharter
    {
        get
        {
            var clean = FirstLine(Charter);
            return string.IsNullOrWhiteSpace(clean) ? string.Empty : string.Format(I18nService.Instance["Search_Charter"], clean);
        }
    }

    public IReadOnlyList<string> DifficultyLabels
    {
        get
        {
            if (MdmcChart != null)
                return MdmcChart.DifficultyLabels;

            return Array.Empty<string>();
        }
    }

    public void RefreshPlaybackState()
    {
        OnPropertyChanged(nameof(IsPlaying));
    }

    public void RefreshCoverState()
    {
        OnPropertyChanged(nameof(DisplayCoverSource));
        OnPropertyChanged(nameof(HasDisplayCoverSource));
        OnPropertyChanged(nameof(HasStaticDisplayCoverSource));
        OnPropertyChanged(nameof(HasAnimatedDisplayCoverSource));
        OnPropertyChanged(nameof(StaticDisplayCoverSource));
        OnPropertyChanged(nameof(AnimatedDisplayCoverSource));
        OnPropertyChanged(nameof(ShouldShowAnimatedCover));
        OnPropertyChanged(nameof(ShouldShowStaticCover));
    }

    private static string FirstLine(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var idx = value.IndexOf('\n');
        return (idx >= 0 ? value[..idx] : value).Trim();
    }
}

public sealed record GlobalChartSearchServiceResult(
    GlobalChartSource Source,
    string SourceName,
    IReadOnlyList<GlobalChartSearchResult> Results,
    GlobalChartSourceStatus Status,
    string Message);

public sealed record MdenGlobalSearchRequest(
    string Query,
    string? ChartKey,
    int Difficulty,
    string? Artist,
    string? Charter);
