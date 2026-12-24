namespace MdModManager.Models;

public sealed record ZoneFilter(int[] Levels, string[] Scenes, string[] Tags, ChartFeatures Features = default)
{
    public static readonly ZoneFilter Empty = new([], [], []);
    public bool Active => Levels.Length + Scenes.Length + Tags.Length > 0 || Features != default;

    internal string Query => string.Concat(Levels.Select(n => "&level=" + n)
        .Concat(Scenes.Select(s => "&scene=" + Uri.EscapeDataString(s)))
        .Concat(Tags.Select(t => "&tag=" + Uri.EscapeDataString(t))))
        + (Features.HasVideo ? "&feature=mv" : "")
        + (Features.HasTiming ? "&feature=timing" : "")
        + (Features.HasTalk ? "&feature=talk" : "");
}
