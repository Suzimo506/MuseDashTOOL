using MdModManager.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MdModManager.Models;

public partial class ChartUploadQueueItem : ObservableObject
{
    public required PreparedChartUpload Package { get; init; }

    public string FilePath => Package.SourceFilePath;
    public string FileName => Package.SourceFileName;
    public string Title => Package.OriginalId;
    public string Artist => string.IsNullOrWhiteSpace(Package.Artist) ? I18nService.Instance["Upload_Artist"] : Package.Artist;
    public string Charter => string.IsNullOrWhiteSpace(Package.Charter) ? I18nService.Instance["Upload_Charter"] : Package.Charter;
    public string DifficultyText => Package.DifficultyText;

    [ObservableProperty]
    private string _statusText = I18nService.Instance["Upload_Waiting"];

    [ObservableProperty]
    private bool _isUploaded;
}
