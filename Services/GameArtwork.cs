using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MDEN.Protocol.Rules;

namespace MdModManager.Services;

public static class GameArtwork
{
    // BetterMD 计分板图集前五列为角色，后三列为精灵，首个精灵格留空。
    private const int Cell = 40;
    private static readonly Lazy<Bitmap> Sheet = new(() => Load("sprites.1080.png"));
    private static readonly Lazy<IImage[]> Characters = new(() => Enumerable.Range(0, 37)
        .Select(i => i == 36 ? Load("character-36.png") : Tile(i % 5, i / 5)).ToArray());
    private static readonly Lazy<IImage[]> Elfins = new(() => Enumerable.Range(1, 12)
        .Select(i => Tile(5 + i % 3, i / 3)).ToArray());

    private static Bitmap Load(string name)
    {
        using var stream = AssetLoader.Open(new Uri($"avares://MuseDashTOOL/Assets/ScoreboardCharacters/{name}"));
        return new Bitmap(stream);
    }

    private static IImage Tile(int x, int y) => new CroppedBitmap
    {
        Source = Sheet.Value,
        SourceRect = new PixelRect(x * Cell, y * Cell, Cell, Cell)
    };

    public static IImage? Character(int index) => index is >= 0 and <= 36 ? Characters.Value[index] : null;
    public static IImage? Elfin(int index) => index is >= 0 and < 12 ? Elfins.Value[index] : null;

    public static Task WarmUpAsync() => MuseDashAccountService.EnsureSongCacheAsync();

    public static string? Cover(string? uid, string? title)
    {
        var songs = MuseDashAccountService.SongInfo;
        if (songs == null) return null;
        if (!string.IsNullOrWhiteSpace(uid))
        {
            // 自制谱可能与官谱同名，不按曲名猜测。
            if (!ChartSelectionRules.IsRecommendableOfficialUid(uid)) return null;
            if (songs.TryGetValue(uid, out var entry)) return entry.CoverUrl;
            var variant = uid.IndexOf('_');
            return variant > 0 && songs.TryGetValue(uid[..variant], out var original) ? original.CoverUrl : null;
        }

        if (string.IsNullOrWhiteSpace(title)) return null;
        string? cover = null;
        foreach (var song in songs.Values)
        {
            if (!string.Equals(song.Name, title, StringComparison.OrdinalIgnoreCase)) continue;
            if (cover != null && song.CoverUrl != cover) return null;
            cover = song.CoverUrl;
        }
        return cover;
    }
}
