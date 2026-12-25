using System.IO;
using System.Security.Cryptography;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Services;

namespace MdModManager.ViewModels;

public sealed partial class ReviewTrack(string id, int number, string title, string info, long size, long existingUid = 0) : ObservableObject
{
    public string Id { get; } = id;
    public int Number { get; } = number;
    public string Title { get; } = title;
    public string Info { get; } = info;
    public long Size { get; } = size;
    public long ExistingUid { get; } = existingUid;
    public string FileSize => Size > 0 ? $"{Size / 1048576d:0.##} MiB" : "—";
    public bool Available => Size > 0 && Size <= (ExistingUid > 0 ? 300 : 50) * 1048576 &&
        Id is { Length: 64 } && Id.All(char.IsAsciiHexDigit);
    [ObservableProperty] private string _label = I18nService.Instance["HubX_Get"];

    internal string FileName
    {
        get
        {
            var safe = string.Join("_", Title.Split(Path.GetInvalidFileNameChars()));
            if (safe.Length > 80) safe = safe[..(char.IsHighSurrogate(safe[79]) ? 79 : 80)];
            return $"{Number:00} - {safe.Trim()} [{Id[..8]}].mdm";
        }
    }
}

public sealed partial class ManagementViewModel
{
    [RelayCommand(IncludeCancelCommand = true)]
    private Task DownloadReviewAsync(ReviewTrack? single, CancellationToken cancel) => RunAsync(async life =>
    {
        if (!PackReviews || !CanAudit || Items.Length != 1 || Window is not { } window ||
            Items[0].Row is not { State: "pending", ReviewTracks: { Length: > 0 } tracks } row ||
            (single != null && !tracks.Contains(single))) return;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(life, cancel);
        var ct = linked.Token;
        var folders = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = L("reviewFolder"), AllowMultiple = false
        });
        if (folders.Count == 0) return;
        using var folder = folders[0];
        if (folder.TryGetLocalPath() is not { } path) throw new InvalidDataException();
        var queue = single == null ? tracks : [single];
        int saved = 0, skipped = 0, failed = 0;
        long nextRequest = 0;
        var text = I18nService.Instance;
        for (int i = 0; i < queue.Length; i++)
        {
            var entry = queue[i];
            try
            {
                ct.ThrowIfCancellationRequested();
                CheckSession();
                if (!entry.Available) throw new InvalidDataException();
                var destination = Path.Combine(path, entry.FileName);
                if (File.Exists(destination))
                {
                    await using var existing = File.OpenRead(destination);
                    if (existing.Length != entry.Size ||
                        Convert.ToHexStringLower(await SHA256.HashDataAsync(existing, ct)) != entry.Id)
                        throw new IOException("Name conflict");
                    skipped++;
                }
                else
                {
                    // Leave room for the signed management API's per-minute request limit.
                    var wait = nextRequest - Environment.TickCount64;
                    if (wait > 0) await Task.Delay((int)wait, ct);
                    CheckSession();
                    nextRequest = Environment.TickCount64 + 1300;
                    void Progress(int percent)
                    {
                        entry.Label = $"{percent}%";
                        Status = $"{i+1}/{queue.Length}  ·  {percent}%  ·  {entry.Title}";
                    }
                    Progress(0);
                    var temp = Path.Combine(path, $".review-{Guid.NewGuid():N}.part");
                    var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
                    try
                    {
                        await using (output)
                            await TimingZoneService.ReadReviewTrackAsync(row.Id, entry.Id, entry.Size, output, Progress, ct);
                        ct.ThrowIfCancellationRequested();
                        CheckSession();
                        File.Move(temp, destination);
                        saved++;
                    }
                    finally { File.Delete(temp); }
                }
                entry.Label = text["Download_ButtonDone"];
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                entry.Label = text["HubX_Get"];
                Status = text["Download_Canceled"];
                return;
            }
            catch (InvalidOperationException)
            {
                entry.Label = text["Download_ButtonRetry"];
                throw; // Stop on revoked access, expired review or exhausted quota.
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidDataException or OperationCanceledException)
            {
                entry.Label = text["Download_ButtonRetry"];
                failed++;
                Status = string.Format(L("reviewFailed"), entry.Number);
                if (single != null) return;
            }
        }
        Status = string.Format(L("reviewSaved"), saved, skipped, failed);
    });
}
