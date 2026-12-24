using System.Text.Json;
using MdModManager.Models;

namespace MdModManager.Services;

public interface IAnnouncementService
{
    Task<System.Collections.Generic.List<NoticeInfo>?> GetLatestAnnouncementsAsync();
}

public class AnnouncementService : IAnnouncementService
{
    public Task<List<NoticeInfo>?> GetLatestAnnouncementsAsync() =>
        HomeFeedReader.ReadAsync("notices", "announcement.json",
            json => JsonSerializer.Deserialize(json, AppJsonContext.Default.ListNoticeInfo));
}
