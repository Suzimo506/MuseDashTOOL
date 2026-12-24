using CommunityToolkit.Mvvm.ComponentModel;
using MdModManager.Services;

namespace MdModManager.ViewModels;

public sealed record DraftChoice(string Id, string Name)
{
    public override string ToString() => Name;
    internal static DraftChoice[] WithCurrent(IEnumerable<DraftChoice> choices, string current)
    {
        var options = choices.ToList();
        if (!options.Any(x => x.Id.Equals(current, StringComparison.OrdinalIgnoreCase)))
            options.Add(new(current, current));
        return options.ToArray();
    }
}

public sealed partial class DraftStage : ViewModelBase
{
    // MDT SceneEggCatalog: IDs and available scenes must match the editor.
    private static readonly (string Id, string Zh, string En, int[] Scenes)[] Catalog =
    [
        ("cytus", "Cytus", "Cytus", [1,2,4,5,6]),
        ("wacca", "WACCA", "WACCA", [1,3,5]),
        ("queen", "Leaf", "Leaf", [3,12]),
        ("touhou", "东方", "Touhou", [1,2,3,4,5,6,8]),
        ("arknights", "明日方舟", "Arknights", [1,2,4,12]),
        ("Arknights2", "明日方舟二期", "Arknights II", [2]),
        ("10", "FNF 联动", "FNF", [1,2,3]),
        ("RinLen", "镜音铃/连", "Rin / Len", [10]),
        ("blueArchive", "碧蓝档案", "Blue Archive", [5]),
        ("christmas", "圣诞场景", "Christmas", [5]),
        ("badApple", "Bad Apple", "Bad Apple", [8])
    ];
    public List<DraftScene> Scenes { get; } = DraftScene.Choices();
    [ObservableProperty] private DraftScene? _scene;
    [ObservableProperty] private DraftChoice[] _eggs = [];
    // Changing difficulty replaces the ComboBox items before its selection binding.
    // The transient null must not clear the previous difficulty's choice.
    private DraftChoice? _egg;
    public DraftChoice? Egg
    {
        get => _egg;
        set { if (value != null) SetProperty(ref _egg, value); }
    }
    private readonly string _originalScene, _originalEgg;
    public DraftStage(string scene, string egg)
    {
        _originalScene = scene;
        _originalEgg = egg;
        if (Scenes.All(s => s.Id != scene)) Scenes.Add(new(scene, scene, 0));
        Scene = Scenes.First(s => s.Id == scene);
    }

    partial void OnSceneChanged(DraftScene? value)
    {
        if (value == null) return;
        var current = value.Id == _originalScene ? _originalEgg : Egg?.Id ?? "none";
        var zh = I18nService.Instance.CurrentLanguage == "zh-CN";
        var options = Catalog.Where(c => c.Scenes.Contains(value.Number))
            .Select(c => new DraftChoice(c.Id, zh ? c.Zh : c.En))
            .Prepend(new("none", zh ? "无彩蛋" : "None"));
        Eggs = value.Id == _originalScene ? DraftChoice.WithCurrent(options, current) : options.ToArray();
        _egg = Eggs.FirstOrDefault(e => e.Id.Equals(current, StringComparison.OrdinalIgnoreCase)) ?? Eggs[0];
        OnPropertyChanged(nameof(Egg));
    }
}

public sealed partial class DraftLevelEditor : ViewModelBase
{
    public string Name { get; }
    public DraftStage Stage { get; }
    [ObservableProperty] private string _level;
    [ObservableProperty] private string _charter;
    [ObservableProperty] private bool _inheritStage;
    public override string ToString() => Name;

    public DraftLevelEditor(DraftDifficulty row, DraftProject project)
    {
        Name = row.Name;
        _level = row.Level;
        _charter = row.Charter == project.Charter ? "" : row.Charter;
        _inheritStage = row.Scene == project.Scene && row.SceneEgg == project.SceneEgg;
        Stage = new(row.Scene, row.SceneEgg);
    }

    public DraftDifficulty Build(string charter, DraftStage stage)
    {
        var chosen = InheritStage ? stage : Stage;
        return new(Name, Level.Trim(), string.IsNullOrWhiteSpace(Charter) ? charter : Charter.Trim(),
            chosen.Scene!.Id, chosen.Egg!.Id);
    }
}
