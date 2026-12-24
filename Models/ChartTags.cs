using MdModManager.Services;

namespace MdModManager.Models;

public sealed record ChartTag(string Id)
{
    public string Label => Id.StartsWith('~') ? Id[1..] : I18nService.Instance["Tag_" + Id];
}

internal static class ChartTags
{
    internal const int Limit = 4;
    internal static readonly string[] Presets =
    [
        "Electronic", "Artcore", "Hardcore", "JCore", "Speedcore", "DnB", "FutureBass", "Trance", "House", "Rock", "Metal", "Pop", "Jazz", "Classical", "Folk", "Instrumental",
        "Touhou", "Vocaloid", "Anime", "Game", "RhythmGame", "Original", "Doujin", "Remix", "Cover", "VTuber", "Meme",
        "Alternating", "Jacks", "Chords", "Stairs", "Holds", "Mash", "Dense", "Burst", "Sustain", "Syncopation", "Offbeat", "Triplets", "SpeedChange", "Tail",
        "Flow", "Technical", "Stamina", "Reading", "Surprise", "Memory", "Trick", "Story", "Visual", "Creative", "Boss",
        "Beginner", "Practice", "Scoring", "Challenge", "Showcase", "Casual",
    ];

    internal static ChartTag[] For(TimingZoneChart chart)
    {
        // Existing per-difficulty tags stay visible when switching leaderboards.
        if (chart.ChartTags == null) return [];
        return chart.ChartTags.OrderBy(p => p.Key).SelectMany(p => p.Value ?? [])
            .Where(id => id is { Length: > 0 } && (id.StartsWith('~') || Presets.Contains(id)))
            .Select(id => new ChartTag(id)).DistinctBy(t => t.Label, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
