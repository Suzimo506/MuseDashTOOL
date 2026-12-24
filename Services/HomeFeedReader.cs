using MdModManager.Helpers;

namespace MdModManager.Services;

internal static class HomeFeedReader
{
    private static readonly HttpClient Client = HttpHelper.CreateOptimizedClient(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(4));

    public static async Task<string> FetchAsync(string feed, CancellationToken ct) =>
        await Client.GetStringAsync($"{TimingZoneService.Website}api/charts?home={feed}", ct).ConfigureAwait(false);

    public static async Task<T?> ReadAsync<T>(string feed, string resource, Func<string, T?> parse) where T : class
    {
        try
        {
            if (parse(await FetchAsync(feed, CancellationToken.None).ConfigureAwait(false)) is { } data) return data;
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("HomeFeed", $"远端 {resource} 读取失败：{ex.GetType().Name}");
        }

        using var stream = typeof(HomeFeedReader).Assembly.GetManifestResourceStream(resource);
        if (stream == null) return null;
        using var reader = new StreamReader(stream);
        return parse(await reader.ReadToEndAsync().ConfigureAwait(false));
    }
}
