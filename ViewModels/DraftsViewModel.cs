using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Services;

namespace MdModManager.ViewModels;

public sealed partial class DraftCard(DraftProject project) : ViewModelBase
{
    public string CharterLabel => string.IsNullOrWhiteSpace(Project.Charter) ? "—" : Project.Charter;
    public string[] DifficultyLabels => Project.Difficulties.Select(d => d.Level).ToArray();
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CharterLabel), nameof(DifficultyLabels), nameof(HasAudio))]
    private DraftProject _project = project;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private Bitmap? _cover;
    [ObservableProperty] private bool _isPlaying;
    public string Folder => Path.GetDirectoryName(Project.Manifest)!;
    public bool HasAudio => Project.AudioPath != null;
}

public sealed record DraftScene(string Id, string Name, int Number)
{
    public override string ToString() => Name;
    internal static List<DraftScene> Choices()
    {
        string[] names = I18nService.Instance.CurrentLanguage == "zh-CN"
            ? ["太空", "都市", "城堡", "雨天", "糖果", "和风", "游乐园", "东方", "DJMAX", "初音未来", "愚人节", "国风"]
            : ["Space", "City", "Castle", "Rain", "Candy", "Oriental", "Carnival", "Touhou", "DJMAX", "Hatsune Miku", "April Fools", "Chinese"];
        return names.Select((name, i) => new DraftScene($"scene_{i + 1:00}", name, i + 1)).ToList();
    }
}

public sealed partial class DraftsViewModel : ViewModelBase, IDisposable
{
    private readonly DraftPreviewPlayer _player = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<int, Bitmap> _scenes = [];
    private DraftCard? _playing;
    private DraftCard[] _all = [];
    private static I18nService L => I18nService.Instance;

    [NotifyPropertyChangedFor(nameof(ProjectCountLabel))]
    [ObservableProperty] private IReadOnlyList<DraftCard> _projects = [];
    public string ProjectCountLabel => string.Format(L["List_Drafts"], Projects.Count);
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _search = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowingDetails))] private DraftCard? _selected;
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _artist = "";
    [ObservableProperty] private string _charter = "";
    [ObservableProperty] private string _bpm = "";
    [ObservableProperty] private DraftStage? _stage;
    [ObservableProperty] private string _keywords = "";
    [ObservableProperty] private DraftChoice[] _battleOptions = [];
    [ObservableProperty] private DraftChoice? _battle;
    [ObservableProperty] private DraftChoice[] _modeOptions = [];
    [ObservableProperty] private DraftChoice? _mode;
    [ObservableProperty] private string _hiddenMessage = "";
    [ObservableProperty] private DraftLevelEditor[] _levels = [];
    [ObservableProperty] private DraftLevelEditor? _currentLevel;
    [ObservableProperty] private bool _showLevels;
    [RelayCommand] private void ShowBasic() => ShowLevels = false;
    [RelayCommand] private void ShowDifficulties() => ShowLevels = true;
    [ObservableProperty] private Bitmap? _scenePreview;
    [ObservableProperty] private bool _editing;
    [ObservableProperty] private bool _saving;
    [ObservableProperty] private bool _deleting;
    [ObservableProperty] private bool _batch;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSelection))] private int _selectionCount;
    public bool HasSelection => SelectionCount > 0;
    [ObservableProperty] private string _feedback = "";
    public bool ShowingDetails => Selected != null;

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (ShowingDetails || Deleting || Batch || _lifetime.IsCancellationRequested) return;
        var token = _lifetime.Token;
        Stop();
        Message = L["Draft_Loading"];
        var result = await Task.Run(() => ReadProjects(token));
        if (token.IsCancellationRequested) return;
        Stop();
        foreach (var old in _all) old.Cover?.Dispose();
        _all = result.Items;
        Filter();
        Message = result.Error ? L["Nav_DraftError"] : _all.Length == 0 ? L["Nav_NoDrafts"] : "";
        foreach (var card in _all)
        {
            if (token.IsCancellationRequested) return;
            if (card.Project.CoverPath is not { } path) continue;
            var image = await Task.Run(() =>
            {
                try
                {
                    using var stream = File.OpenRead(path);
                    return Bitmap.DecodeToWidth(stream, 200);
                }
                catch (Exception) { return null; } // A broken cover must not hide an editable project.
            });
            if (token.IsCancellationRequested) { image?.Dispose(); return; }
            if (!_all.Contains(card)) { image?.Dispose(); continue; }
            card.Cover = image;
        }
    }

    private static string ReadProjectsRoot(HashSet<string>? recentFiles = null)
    {
        var storage = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MDT Chart Editor");
        var state = Path.Combine(storage, "state.json");
        var fallback = Path.Combine(storage, "Projects");
        if (!File.Exists(state)) return fallback;

        using var json = JsonDocument.Parse(File.ReadAllBytes(state));
        var data = json.RootElement;
        // 最近打开的工程可以显示，但它们的父目录不能据此获得删除权限。
        if (recentFiles != null && data.TryGetProperty("recentProjects", out var recent) &&
            recent.ValueKind == JsonValueKind.Array)
            foreach (var entry in recent.EnumerateArray())
                if (entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("projectFilePath", out var file) &&
                    file.ValueKind == JsonValueKind.String && file.GetString() is { } name && File.Exists(name))
                    recentFiles.Add(Path.GetFullPath(name));

        return ResolveProjectsRoot(data, fallback);
    }

    private static string ResolveProjectsRoot(JsonElement data, string fallback)
    {
        if (!data.TryGetProperty("settings", out var settings)) return fallback;
        // 新版制谱器将工程目录移到了 settings.editor，旧版保存在 settings 下。
        string? configured = null;
        if (settings.TryGetProperty("editor", out var editor) && editor.ValueKind == JsonValueKind.Object &&
            editor.TryGetProperty("projectsRootPath", out var current))
            configured = current.GetString();
        if (string.IsNullOrWhiteSpace(configured) && settings.TryGetProperty("projectsRootPath", out var legacy))
            configured = legacy.GetString();
        if (string.IsNullOrWhiteSpace(configured)) return fallback;
        if (!Path.IsPathFullyQualified(configured)) throw new InvalidDataException();
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(configured));
    }

    private static (DraftCard[] Items, bool Error) ReadProjects(CancellationToken token)
    {
        const string manifest = "project.creater.json";
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool error = false;
        try
        {
            var root = ReadProjectsRoot(files);
            if (Directory.Exists(root))
                foreach (var file in Directory.EnumerateFiles(root, manifest, new EnumerationOptions
                    { RecurseSubdirectories = true, MaxRecursionDepth = 4, AttributesToSkip = FileAttributes.ReparsePoint }))
                {
                    if (token.IsCancellationRequested) break;
                    files.Add(Path.GetFullPath(file));
                }
        }
        catch (Exception) { error = true; }

        var drafts = new List<DraftCard>();
        foreach (var file in files)
        {
            if (token.IsCancellationRequested) break;
            try { drafts.Add(new DraftCard(DraftProjectStore.Read(file))); }
            catch (Exception ex)
            {
                RuntimeLog.Write("Drafts", ex.Message);
                error = true;
            }
        }
        return (drafts.OrderByDescending(x => x.Project.Modified).ToArray(), error);
    }

    [RelayCommand]
    private void ToggleBatch()
    {
        Stop();
        ClearSelection();
        Batch = !Batch;
    }

    private void ClearSelection()
    {
        foreach (var card in Projects) card.IsSelected = false;
        SelectionCount = 0;
    }

    [RelayCommand]
    private void SelectVisible()
    {
        bool select = SelectionCount != Projects.Count;
        foreach (var card in Projects) card.IsSelected = select;
        SelectionCount = select ? Projects.Count : 0;
    }

    public async Task DeleteAsync(IReadOnlyList<DraftCard> targets)
    {
        if (Deleting || ShowingDetails || _lifetime.IsCancellationRequested || targets.Count == 0 ||
            targets.Any(c => !Projects.Contains(c) || (Batch && !c.IsSelected))) return;
        if (_playing != null && targets.Contains(_playing)) Stop();
        Deleting = true;
        try
        {
            var removed = new HashSet<DraftCard>();
            string? failure = null;
            await Task.Run(() =>
            {
                string root;
                try { root = ReadProjectsRoot(); }
                catch (Exception ex)
                {
                    RuntimeLog.Write("DraftDelete", ex.GetType().Name);
                    failure = "Nav_DraftError";
                    return;
                }
                foreach (var card in targets)
                {
                    if (_lifetime.IsCancellationRequested) break;
                    try
                    {
                        DraftProjectStore.Recycle(card.Project, root);
                        removed.Add(card);
                    }
                    catch (OperationCanceledException) { failure ??= "Draft_DeleteCanceled"; break; }
                    catch (Exception ex)
                    {
                        RuntimeLog.Write("DraftDelete", ex.GetType().Name);
                        failure ??= ex switch
                        {
                            DraftRecycleException reason => reason.MessageKey,
                            IOException when (ex.HResult & 0xffff) is 32 or 33 => "Draft_DeleteBusy",
                            UnauthorizedAccessException => "Draft_DeleteDenied",
                            _ => "Draft_DeleteFailed"
                        };
                    }
                }
            });
            if (_lifetime.IsCancellationRequested) return;
            _all = _all.Where(x => !removed.Contains(x)).ToArray();
            Filter();
            foreach (var card in removed) card.Cover?.Dispose();
            SelectionCount = Projects.Count(c => c.IsSelected);
            if (removed.Count != targets.Count) Message = $"{removed.Count}/{targets.Count} · {L[failure ?? "Draft_DeleteFailed"]}";
            else Batch = false;
            if (_all.Length == 0) Message = L["Nav_NoDrafts"];
        }
        finally { Deleting = false; }
    }

    partial void OnSearchChanged(string value)
    {
        if (Batch) ClearSelection();
        Filter();
    }
    public string[] SortOptions { get; } = [L["Chart_SortModified"], L["Chart_SortCreated"], L["Chart_SortTitle"], L["Chart_SortArtist"]];
    [ObservableProperty] private int _sortIndex;
    partial void OnSortIndexChanged(int value) => Filter();

    [RelayCommand]
    private void Filter()
    {
        string query = Search.Trim();
        bool Match(string value) => value.Contains(query, StringComparison.OrdinalIgnoreCase);
        var matches = query.Length == 0 ? _all : _all.Where(x => Match(x.Project.Title) ||
            Match(x.Project.Artist) || Match(x.Project.Charter) || x.Project.SearchTags.Any(Match) ||
            x.Project.Difficulties.Any(d => Match(d.Charter)));
        Projects = (SortIndex switch
        {
            1 => matches.OrderByDescending(x => x.Project.Created),
            2 => matches.OrderBy(x => x.Project.Title, StringComparer.CurrentCultureIgnoreCase),
            3 => matches.OrderBy(x => x.Project.Artist, StringComparer.CurrentCultureIgnoreCase),
            _ => matches.OrderByDescending(x => x.Project.Modified)
        }).ToArray();
        if (_playing != null && !Projects.Contains(_playing)) Stop();
        if (_all.Length > 0) Message = Projects.Count == 0 ? L["Draft_NoResults"] : "";
    }

    [RelayCommand]
    private void Details(DraftCard card)
    {
        if (Batch)
        {
            card.IsSelected = !card.IsSelected;
            SelectionCount += card.IsSelected ? 1 : -1;
            return;
        }
        if (_playing != card) Stop();
        Selected = card;
        ResetEditor();
    }

    [RelayCommand]
    private void ResetEditor()
    {
        if (Selected == null) return;
        Editing = false;
        Feedback = "";
        var p = Selected.Project;
        Title = p.Title;
        Artist = p.Artist;
        Charter = p.Charter;
        Bpm = p.Bpm.ToString(CultureInfo.InvariantCulture);
        ShowLevels = false;
        Keywords = DraftKeywords.Format(p.SearchTags);
        Stage = new(p.Scene, p.SceneEgg);
        Stage.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DraftStage.Scene)) UpdateScenePreview(Stage.Scene);
        };
        UpdateScenePreview(Stage.Scene);
        BattleOptions = DraftChoice.WithCurrent([new("default", L["Draft_Default"]), new("arknights", L["Draft_Arknights"])], p.BattleUi);
        Battle = BattleOptions.First(b => b.Id.Equals(p.BattleUi, StringComparison.OrdinalIgnoreCase));
        ModeOptions = DraftChoice.WithCurrent([new("CLICK", L["Draft_Click"]), new("PRESS", L["Draft_Press"]),
            new("TOGGLE", L["Draft_Toggle"])], p.HiddenMode);
        Mode = ModeOptions.First(m => m.Id.Equals(p.HiddenMode, StringComparison.OrdinalIgnoreCase));
        HiddenMessage = p.HiddenMessage;
        Levels = p.Difficulties.Select(d => new DraftLevelEditor(d, p)).ToArray();
        CurrentLevel = Levels.FirstOrDefault();
    }

    private void UpdateScenePreview(DraftScene? value)
    {
        ScenePreview = null;
        if (value is not { Number: > 0 }) return;
        if (!_scenes.TryGetValue(value.Number, out var image))
        {
            var uri = new Uri($"avares://MuseDashTOOL/Assets/Scenes/{value.Number}.png");
            if (!AssetLoader.Exists(uri)) return;
            using var stream = AssetLoader.Open(uri);
            _scenes[value.Number] = image = Bitmap.DecodeToWidth(stream, 400);
        }
        ScenePreview = image;
    }

    [RelayCommand]
    private void Edit()
    {
        Editing = true;
        Feedback = "";
    }

    [RelayCommand]
    private void Close()
    {
        if (Editing || Saving) return;
        Stop();
        Selected = null;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (Selected is not { } card || Stage?.Scene == null || Stage.Egg == null ||
            Mode == null || Battle == null || Saving) return;
        if (!decimal.TryParse(Bpm, NumberStyles.Number & ~NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var bpm))
        {
            Feedback = L["Draft_BadBpm"];
            return;
        }
        var invalid = Levels.FirstOrDefault(d => string.IsNullOrWhiteSpace(d.Level) ||
            (!d.InheritStage && (d.Stage.Scene == null || d.Stage.Egg == null)));
        if (invalid != null)
        {
            CurrentLevel = invalid;
            ShowLevels = true;
            Feedback = L["Draft_BadDifficulty"];
            return;
        }
        var original = card.Project;
        var edited = original with
        {
            Title = Title.Trim(), Artist = Artist.Trim(), Charter = Charter.Trim(), Bpm = bpm,
            Scene = Stage.Scene.Id, SceneEgg = Stage.Egg.Id, BattleUi = Battle.Id,
            HiddenMode = Mode.Id, HiddenMessage = HiddenMessage,
            SearchTags = Keywords == DraftKeywords.Format(original.SearchTags) ? original.SearchTags : DraftKeywords.Parse(Keywords),
            Difficulties = Levels.Select(d => d.Build(Charter.Trim(), Stage)).ToArray()
        };
        Saving = true;
        try
        {
            var result = await Task.Run(() => DraftProjectStore.Save(original, edited));
            if (_lifetime.IsCancellationRequested) return;
            card.Project = result;
            _all = _all.OrderByDescending(x => x.Project.Modified).ToArray();
            Filter();
            ResetEditor();
            Feedback = L["Draft_Saved"];
        }
        catch (Exception ex) { Feedback = ex.Message; }
        finally { Saving = false; }
    }

    public void Report(string text)
    {
        if (ShowingDetails) Feedback = text; else Message = text;
    }

    [RelayCommand]
    private void OpenFolder(DraftCard card)
    {
        try
        {
            if (!Directory.Exists(card.Folder)) throw new DirectoryNotFoundException();
            Process.Start(new ProcessStartInfo(card.Folder) { UseShellExecute = true });
        }
        catch (Exception) { Report(L["Nav_DraftError"]); }
    }

    [RelayCommand]
    private void Preview(DraftCard card)
    {
        if (Batch || Deleting || _lifetime.IsCancellationRequested) return;
        if (Feedback == L["Draft_PlayFail"]) Feedback = "";
        if (Message == L["Draft_PlayFail"]) Message = "";
        var same = _playing == card;
        Stop();
        if (same || card.Project.AudioPath == null) return;
        try
        {
            _player.Play(card.Project.AudioPath, Stop);
            _playing = card;
            card.IsPlaying = true;
        }
        catch (Exception) { Report(L["Draft_PlayFail"]); }
    }

    private void Stop()
    {
        _player.Dispose();
        if (_playing != null) _playing.IsPlaying = false;
        _playing = null;
    }

    public void Dispose()
    {
        if (_lifetime.IsCancellationRequested) return;
        _lifetime.Cancel();
        _lifetime.Dispose();
        Stop();
        foreach (var item in _all) item.Cover?.Dispose();
        foreach (var bitmap in _scenes.Values) bitmap.Dispose();
    }
}
