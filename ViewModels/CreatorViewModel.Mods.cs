using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Services;

namespace MdModManager.ViewModels;

public sealed record ModRevision(string State, string Version);

public sealed record ModAsset(string? Id, string Name, string Version, string Status, string? Description, ModRevision? Revision)
{
    public string Title => Path.GetFileNameWithoutExtension(Name);
    public string DisplayVersion => "v" + Version.TrimStart('v', 'V');
    public string StateLabel => I18nService.Instance["Mod_" + Status];
    public bool Published => Status == "approved";
    public bool Pending => Status == "pending" || Updating;
    public bool Updating => Revision?.State == "pending";
    public bool CanUpdate => Published && !Updating && Id is { Length: 64 } && Id.All(char.IsAsciiHexDigit);
    public string RevisionLabel => Revision == null ? "" :
        string.Format(I18nService.Instance[Updating ? "Mod_UpdatePending" : "Mod_UpdateRejected"], Revision.Version);
}

public sealed partial class CreatorViewModel
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(NoMods), nameof(VisibleMods), nameof(NoModMatches), nameof(PublishedMods), nameof(PendingMods))] private ModAsset[] _sharedMods = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(VisibleMods), nameof(NoModMatches))]
    private string _modQuery = "";
    [RelayCommand] private void FilterMods() => OnPropertyChanged(nameof(VisibleMods));
    public ModAsset[] VisibleMods
    {
        get
        {
            var query = ModQuery.Trim();
            if (!Managing || query.Length == 0) return SharedMods;
            return SharedMods.Where(m => Helpers.SearchHelper.IsMatch($"{m.Name} {m.Version} {m.Description}", query, true)).ToArray();
        }
    }
    public bool NoModMatches => SharedMods.Length > 0 && VisibleMods.Length == 0;
    public int PublishedMods => SharedMods.Count(m => m.Published);
    public int PendingMods => SharedMods.Count(m => m.Pending);
    public bool NoMods => SharedMods.Length == 0 && !Busy && string.IsNullOrEmpty(Status);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowProfile))]
    private UploadPaneViewModel? _modEditor;
    private int _modSession;

    private async Task ReadModsAsync()
    {
        var session = TimingUploadPage.SessionVersion;
        var data = await TimingZoneService.ModWorksAsync(_profile ?? _anchor?.Id, _life.Token);
        if (!ModsSelected || _disposed || !Public && session != TimingUploadPage.SessionVersion) return;
        _modSession = session;
        SharedMods = data.GetProperty("works").Deserialize<ModAsset[]>(JsonSerializerOptions.Web) ?? [];
    }

    [RelayCommand]
    private Task DownloadProfileModAsync(ModAsset item) => RunAsync(async () =>
    {
        if (!Public || Managing || !ModsSelected || !item.Published || !SharedMods.Contains(item)) return;
        Status = string.Format(I18nService.Instance["Mod_Downloading"], item.Title);
        await Ioc.Default.GetRequiredService<ModManagerViewModel>().DownloadProfileModAsync(item, _life.Token);
        Status = "";
    });

    [RelayCommand]
    private void EditMod(ModAsset item)
    {
        if (_disposed || Busy || !Managing || Public || !Login.Ready || !ModsSelected || ModEditor != null ||
            _modSession != TimingUploadPage.SessionVersion || !item.CanUpdate || !SharedMods.Contains(item)) return;
        Status = "";
        ModEditor = new UploadPaneViewModel
        {
            IsMod = true, UpdateTarget = item, ModDescription = item.Description ?? "",
            EndUpdate = EndModUpdateAsync
        };
    }

    private void CloseModEditor()
    {
        ModEditor?.Dispose();
        ModEditor = null;
    }

    private async Task EndModUpdateAsync(bool submitted)
    {
        CloseModEditor();
        if (!submitted || _disposed || !Managing || !ModsSelected || _modSession != TimingUploadPage.SessionVersion) return;
        await RunAsync(async () =>
        {
            await ReadModsAsync();
            if (!_disposed && ModsSelected) Status = I18nService.Instance["Mod_UpdateSubmitted"];
        });
    }
}
