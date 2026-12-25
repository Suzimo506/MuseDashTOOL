using System.Text.Json;
using MdModManager.Models;

namespace MdModManager.Services;

public interface INewsService
{
    Task<NewsInfo?> GetLatestNewsAsync();
}

// 从远端或本地加载新闻
public class NewsService : INewsService
{
    public Task<NewsInfo?> GetLatestNewsAsync() =>
        HomeFeedReader.ReadAsync("news", "news.json", json =>
        {
            var data = JsonSerializer.Deserialize(json, AppJsonContext.Default.NewsInfo);
            return data?.Items != null || !string.IsNullOrWhiteSpace(data?.Title) ? data : null;
        });
}
