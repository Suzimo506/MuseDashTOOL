using System.Text.Json;

namespace MdModManager.ViewModels;

// 按账号暂存未确认的消息编号，关闭面板不影响后续同步
internal sealed class InboxReads
{
    private readonly string? _path;
    private readonly HashSet<string> _pending = [];

    internal InboxReads(string? path)
    {
        _path = path;
        if (path == null || !File.Exists(path)) return;
        try { _pending = JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllBytes(path)) ?? []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
    }

    internal bool Pending => _pending.Count > 0;
    internal string[] Batch() => _pending.Take(100).ToArray();

    internal void Mark(SocialNotice notice)
    {
        notice.MarkRead();
        if (_pending.Add(notice.ReadKey)) Save();
    }

    internal int Apply(SocialResult result, string[] sent, bool readAll = false)
    {
        if (!Pending) return result.Unread;
        int before = _pending.Count;
        if (readAll) _pending.Clear();
        else if (result.SeenApplied) _pending.ExceptWith(sent);

        // 旧版服务端仍会返回未读，保留本机记录直到同步成功
        foreach (var notice in result.Messages ?? [])
        {
            if (!notice.Unread) _pending.Remove(notice.ReadKey);
            else if (_pending.Contains(notice.ReadKey)) notice.MarkRead();
        }
        if (before != _pending.Count) Save();
        int visible = result.Messages?.Count(m => m.Unread) ?? 0;
        return Math.Max(visible, result.Unread - _pending.Count);
    }

    private void Save()
    {
        if (_path == null) return;
        try
        {
            if (!Pending) File.Delete(_path);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.WriteAllBytes(_path, JsonSerializer.SerializeToUtf8Bytes(_pending));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
