using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using MdModManager.Helpers;
using MdModManager.Models;

namespace MdModManager.Services;

public class DownloadManagerService : IDownloadManagerService, IDisposable
{
    private readonly IConfigService _configService;
    private readonly INotificationService _notificationService;
    private readonly IChartIndexService _chartIndexService;
    private readonly IChartService _chartService;
    // 默认客户端用于界面小文件（如封面），超时较短以保证响应速度
    private readonly HttpClient _http = HttpHelper.CreateOptimizedClient(TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(4));
    // 下载专用客户端，超时放宽到 15 秒以应对慢速网络
    private readonly HttpClient _downloadHttp = HttpHelper.CreateOptimizedClient(TimeSpan.FromSeconds(600), TimeSpan.FromSeconds(15));
    // 并发控制器：最多同时下载 10 个谱面
    private readonly SemaphoreSlim _concurrencySemaphore = new(10, 10);
    private readonly SemaphoreSlim _zoneSemaphore = new(2, 2);
    private readonly SemaphoreSlim _installGate = new(1, 1);
    private long _libraryVersion;
    private readonly ConcurrentDictionary<DownloadTaskItem, DownloadCompletionRequest> _completionRequests = new();

    public ObservableCollection<DownloadTaskItem> Tasks { get; } = new();
    public HashSet<string> SessionDownloadedFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

    public DownloadManagerService(
        IConfigService configService,
        INotificationService notificationService,
        IChartIndexService chartIndexService,
        IChartService chartService)
    {
        _configService = configService;
        _notificationService = notificationService;
        _chartIndexService = chartIndexService;
        _chartService = chartService;
    }

    private readonly SemaphoreSlim _promptGate = new(1, 1);

    public async Task<bool> EnqueueDownloadAsync(MdmcChart chart, DownloadBatch? batch = null, CancellationToken ct = default)
    {
        if (batch != null) return await QueueCheckedAsync(chart, batch, null, ct);

        var feedback = chart.DownloadFeedback;
        if (feedback.Busy)
        {
            _notificationService.ShowInfo(I18nService.Instance[feedback.Status == DownloadStatus.Paused
                ? "Download_Paused" : "Download_Queued"]);
            return false;
        }

        // Give immediate feedback while checking the local library and transfer permission.
        var previous = feedback.Status;
        feedback.Status = DownloadStatus.Waiting;
        var added = false;
        try
        {
            added = await QueueCheckedAsync(chart, null, null, ct);
            return added;
        }
        finally
        {
            if (!added && feedback.Status == DownloadStatus.Waiting && !HasActiveTask(chart.Id))
                feedback.Status = previous == DownloadStatus.Error ? DownloadStatus.Error : null;
        }
    }

    private async Task<bool> QueueCheckedAsync(MdmcChart chart, DownloadBatch? batch,
        DownloadCompletionRequest? completion, CancellationToken ct)
    {
        var check = batch == null ? _configService.Config.EnableDownloadDuplicateCheck
                                  : _configService.Config.EnableBatchDownloadDuplicateCheck;
        List<LocalChartCopy> copies = [];
        if (check)
        {
            await _promptGate.WaitAsync(ct);
            try
            {
                var root = ChartDownloadPathHelper.GetDefaultDownloadDirectory(_configService.Config);
                if (root.Length == 0) throw new IOException(I18nService.Instance["Replay_NoGame"]);
                copies = await ChartDuplicateService.FindBeforeDownloadAsync(root, chart, _chartIndexService, ct);
                ct.ThrowIfCancellationRequested();
                if (copies.Count > 0)
                {
                    if (batch?.ReplaceCopies is bool replace)
                    {
                        if (!replace) return false;
                    }
                    else
                    {
                        if (Avalonia.Application.Current?.ApplicationLifetime is not
                            Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime
                            { MainWindow: { } owner }) return false;
                        var paths = string.Join(Environment.NewLine, copies.Select(c => Path.GetRelativePath(root, c.Path)));
                        var dialog = new Views.DuplicateChartDialog(chart, paths, batch != null);
                        var confirmed = await dialog.ShowDialog<bool>(owner);
                        ct.ThrowIfCancellationRequested();
                        if (batch != null && dialog.ApplyToBatch) batch.ReplaceCopies = confirmed;
                        if (!confirmed) return false;
                    }
                    if (HasLockedCategory(copies.Select(c => c.Path), root))
                    {
                        _notificationService.ShowInfo(I18nService.Instance["Duplicate_Locked"], 4000);
                        return false;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (batch != null && completion != null) throw;
                _notificationService.ShowFailure(I18nService.Instance["Duplicate_Failed"], ex.Message);
                return false;
            }
            finally { _promptGate.Release(); }
        }

        if (chart is TimingZoneChart) await TimingZoneService.VerifyAsync();
        ct.ThrowIfCancellationRequested();
        return await Dispatcher.UIThread.InvokeAsync(() => EnqueueDownloadInternal(chart, completion, batch, copies), DispatcherPriority.Normal, ct);
    }

    private static bool HasLockedCategory(IEnumerable<string> paths, string root)
    {
        if (!paths.Any(p => !string.Equals(Path.GetDirectoryName(p), root, StringComparison.OrdinalIgnoreCase)))
            return false;
        var processes = System.Diagnostics.Process.GetProcessesByName("MuseDash");
        try { return processes.Any(p => !p.HasExited && p.Id != Environment.ProcessId); }
        finally { foreach (var p in processes) p.Dispose(); }
    }

    public async Task<DownloadCompletionResult> EnqueueDownloadAndWaitAsync(
        MdmcChart chart,
        Func<string, CancellationToken, Task<string?>>? completedFileValidator = null)
    {
        var request = new DownloadCompletionRequest(completedFileValidator);
        if (!await QueueCheckedAsync(chart, null, request, CancellationToken.None) && !request.Task.IsCompleted)
            return new DownloadCompletionResult(false, null, I18nService.Instance["Download_Canceled"]);
        return await request.Task;
    }

    private bool HasActiveTask(string id) => Tasks.Any(t => t.Chart.Id == id &&
        t.Status is DownloadStatus.Waiting or DownloadStatus.Downloading or DownloadStatus.Paused);

    private bool EnqueueDownloadInternal(MdmcChart chart, DownloadCompletionRequest? completion, DownloadBatch? batch, IReadOnlyList<LocalChartCopy> copies)
    {
        if (HasActiveTask(chart.Id))
        {
            completion?.SetResult(new DownloadCompletionResult(false, null, I18nService.Instance["Download_Queued"]));
            return false;
        }

        var item = new DownloadTaskItem(chart) { Batch = batch, ConfirmedCopies = copies };
        item.DestinationPath = GetUniqueDestinationPath(chart);
        item.PartialDownloadPath = GetPartialDownloadPath(item.DestinationPath);
        if (completion != null) _completionRequests[item] = completion;

        chart.DownloadFeedback.Status = item.Status;
        item.StatusChanged += UpdateChartFeedback;
        Tasks.Add(item);
        if (batch == null && completion == null)
            _notificationService.ShowInfo(string.Format(I18nService.Instance["Search_Queued"], chart.Title));

        if (chart.CoverImage == null && !string.IsNullOrEmpty(chart.CoverUrl))
            _ = LoadCoverAsync(item);

        _ = ProcessDownloadAsync(item);
        return true;
    }

    private void UpdateChartFeedback(object? sender, EventArgs args)
    {
        if (sender is not DownloadTaskItem item) return;
        // Removing an earlier failed attempt must not clear the current retry.
        if (item.Status == DownloadStatus.Canceled && HasActiveTask(item.Chart.Id)) return;
        item.Chart.DownloadFeedback.Status = item.Status == DownloadStatus.Canceled ? null : item.Status;
    }

    private string GetUniqueDestinationPath(MdmcChart chart)
    {
        var targetDir = ChartDownloadPathHelper.GetDefaultDownloadDirectory(_configService.Config);
        if (string.IsNullOrEmpty(targetDir)) return string.Empty;

        static string Safe(string s) => string.Join("_", (s ?? "Unknown").Split(Path.GetInvalidFileNameChars()));
        var baseName = $"{Safe(chart.Title)} - {Safe(chart.Artist)}";
        var finalPath = Path.Combine(targetDir, $"{baseName}.mdm");

        int count = 1;
        // 避让队列冲突或会话已下载路径
        while (Tasks.Any(t => string.Equals(t.DestinationPath, finalPath, StringComparison.OrdinalIgnoreCase)) ||
               SessionDownloadedFiles.Contains(Path.GetFullPath(finalPath)) || File.Exists(finalPath))
        {
            finalPath = Path.Combine(targetDir, $"{baseName} ({count++}).mdm");
        }
        return finalPath;
    }

    private async Task LoadCoverAsync(DownloadTaskItem item)
    {
        try
        {
            var resolved = await ChartCoverSourceResolver.EnsureResolvedAsync(item.Chart);
            if (item.Chart.HasAnimatedDisplayCoverSource)
            {
                var localSource = await ChartCoverSourceResolver.PrepareAnimatedSourceAsync(resolved);
                if (!string.IsNullOrWhiteSpace(localSource))
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        item.Chart.IsAnimatedCoverPlaybackEnabled = true;
                        item.Chart.ResolvedCoverSource = localSource;
                    });
                }
            }
        }
        catch
        {
        }
    }

    public void PauseDownload(DownloadTaskItem item)
    {
        if (item.Status == DownloadStatus.Downloading || item.Status == DownloadStatus.Waiting)
        {
            item.Cts?.Cancel();
            item.Status = DownloadStatus.Paused;
            UpdateDownloadInfo(item);
        }
    }

    public void ResumeDownload(DownloadTaskItem item)
    {
        if (item.Status == DownloadStatus.Error && HasActiveTask(item.Chart.Id)) return;
        if (item.Status == DownloadStatus.Paused || item.Status == DownloadStatus.Error)
        {
            item.Cts = new CancellationTokenSource();
            item.Status = DownloadStatus.Waiting;
            _ = ProcessDownloadAsync(item);
        }
    }

    public void CancelDownload(DownloadTaskItem item)
    {
        item.Cts?.Cancel();
        item.Status = DownloadStatus.Canceled;
        CompleteDownloadRequest(item, false, null, I18nService.Instance["Download_Canceled"]);

        CleanupCanceledDownload(item);
        Dispatcher.UIThread.Post(() => Tasks.Remove(item));
    }

    public void TogglePauseResumeAll()
    {
        var snapshot = Tasks.ToList();
        var hasActiveTasks = snapshot.Any(t => t.Status == DownloadStatus.Waiting || t.Status == DownloadStatus.Downloading);

        foreach (var item in snapshot)
        {
            if (hasActiveTasks)
            {
                if (item.Status == DownloadStatus.Waiting || item.Status == DownloadStatus.Downloading)
                    PauseDownload(item);
            }
            else if (item.Status == DownloadStatus.Paused || item.Status == DownloadStatus.Error)
            {
                ResumeDownload(item);
            }
        }
    }

    public void CancelAllDownloads()
    {
        var snapshot = Tasks.Where(t => t.Status != DownloadStatus.Completed && t.Status != DownloadStatus.Canceled).ToList();
        foreach (var item in snapshot)
        {
            CancelDownload(item);
        }
    }

    public void ClearCompletedAndCanceled()
    {
        var toRemove = Tasks.Where(t => t.Status == DownloadStatus.Completed || t.Status == DownloadStatus.Canceled).ToList();
        foreach (var item in toRemove)
        {
            Tasks.Remove(item);
        }
    }

    private async Task ProcessDownloadAsync(DownloadTaskItem item)
    {
        if (item.Status == DownloadStatus.Paused || item.Status == DownloadStatus.Canceled)
            return;

        item.Status = DownloadStatus.Waiting;
        UpdateDownloadInfo(item);

        bool acquired = false;
        var gate = item.Chart is TimingZoneChart ? _zoneSemaphore : _concurrencySemaphore;
        CancellationTokenSource? currentCts = null;
        try
        {
            if (item.Cts == null || item.Cts.IsCancellationRequested)
                item.Cts = new CancellationTokenSource();

            currentCts = item.Cts;
            var ct = currentCts.Token;

            await gate.WaitAsync(ct);
            acquired = true;

            item.Status = DownloadStatus.Downloading;
            UpdateDownloadInfo(item);

            int retryCount = 0;
            var maxRetryCount = item.Chart is TimingZoneChart ? 0 : 3;

            while (retryCount <= maxRetryCount)
            {
                try
                {
                    if (ct.IsCancellationRequested)
                        return;

                    if (string.IsNullOrEmpty(item.DestinationPath))
                        item.DestinationPath = GetUniqueDestinationPath(item.Chart);

                    if (string.IsNullOrEmpty(item.DestinationPath))
                    {
                        bool isEn = MdModManager.Services.I18nService.Instance.CurrentLanguage == "en-US";
                        throw new Exception(isEn ? "Cannot determine download path, please check game directory settings" : "无法确定下载路径，请检查游戏目录设置");
                    }

                    if (string.IsNullOrEmpty(item.PartialDownloadPath))
                        item.PartialDownloadPath = GetPartialDownloadPath(item.DestinationPath);

                    RuntimeLog.Write("DownloadManager", $"Download start/resume: title='{item.Chart.Title}', url='{item.Chart.DownloadUrl}', downloaded={item.DownloadedBytes}, retry={retryCount}");

                    var ticket = await DownloadToFileAsync(item, ct);

                    var validationError = item.Chart is TimingZoneChart &&
                        !await TimingZoneService.CheckHashAsync(item.PartialDownloadPath, item.Chart.Id, ct)
                        ? I18nService.Instance["Download_BadHash"]
                        : await ValidateMdmIntegrityAsync(item.PartialDownloadPath, ct);
                    if (validationError != null)
                    {
                        retryCount++;
                        RuntimeLog.Write("DownloadManager", $"Downloaded mdm failed integrity check: title='{item.Chart.Title}', retry={retryCount}, error='{validationError}'");

                        ResetPartialDownload(item);
                        UpdateDownloadInfo(item);

                        if (retryCount <= maxRetryCount)
                        {
                            _notificationService.ShowInfo(I18nService.Instance["Download_Retrying"], 3000);
                            await DelayBeforeRetryAsync(ct);
                            continue;
                        }

                        HandleFinalFailure(item, string.Format(I18nService.Instance["Download_Integrity"], validationError));
                        return;
                    }

                    var completionValidationError = await ValidateCompletionRequestAsync(item, ct);
                    if (completionValidationError != null)
                    {
                        ResetPartialDownload(item);
                        item.Status = DownloadStatus.Error;
                        item.ErrorMessage = completionValidationError;
                        UpdateDownloadInfo(item);
                        _notificationService.ShowFailure(I18nService.Instance["Download_Invalid"], completionValidationError);
                        CompleteDownloadRequest(item, false, null, completionValidationError);
                        return;
                    }

                    if (!await InstallDownloadedAsync(item, ct)) return;
                    if (!string.IsNullOrEmpty(ticket))
                        _ = TimingZoneService.ConfirmDownloadAsync(item.Chart.Id, ticket);
                    item.Status = DownloadStatus.Completed;
                    item.Progress = 100;
                    if (item.Chart is TimingZoneChart && item.Batch == null) ExploreRanking.NotifyChanged();
                    _notificationService.ShowSuccess(string.Format(I18nService.Instance["Download_Done"], item.Chart.Title));

                    // 将下载的谱面添加到内存索引以实现即时查重
                    try
                    {
                        var chartInfo = _chartService.LoadSingleChart(item.DestinationPath);
                        if (chartInfo != null)
                        {
                            _chartIndexService.AddToIndex(chartInfo);
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[DownloadManager] Failed to add downloaded chart to index: {ex.Message}");
                    }

                    SessionDownloadedFiles.Add(Path.GetFullPath(item.DestinationPath));
                    CompleteDownloadRequest(item, true, item.DestinationPath, null);
                    Dispatcher.UIThread.Post(() => Tasks.Remove(item));
                    return;
                }
                catch (OperationCanceledException)
                {
                    if (item.Status == DownloadStatus.Canceled)
                        return;

                    if (ct.IsCancellationRequested && ReferenceEquals(item.Cts, currentCts))
                    {
                        item.Status = DownloadStatus.Paused;
                        UpdateDownloadInfo(item);
                        CompleteDownloadRequest(item, false, null, I18nService.Instance["Download_Paused"]);
                        return;
                    }

                    retryCount++;
                    RuntimeLog.Write("DownloadManager", $"Download internal timeout (watchdog): title='{item.Chart.Title}', retry={retryCount}");

                    if (retryCount <= maxRetryCount)
                    {
                        await DelayBeforeRetryAsync(CancellationToken.None);
                        continue;
                    }

                    HandleFinalFailure(item, I18nService.Instance["Download_Timeout"]);
                    return;
                }
                catch (TimingZoneService.DownloadLimitException ex)
                {
                    HandleFinalFailure(item, ex.Message, limitReached: true);
                    return;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    retryCount++;
                    RuntimeLog.Write("DownloadManager", $"Download attempt {retryCount} failed: title='{item.Chart.Title}', url='{item.Chart.DownloadUrl}', error='{ex.Message}'");

                    if (retryCount <= maxRetryCount)
                    {
                        await DelayBeforeRetryAsync(CancellationToken.None);
                        continue;
                    }

                    HandleFinalFailure(item, ex.Message);
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (item.Status == DownloadStatus.Canceled)
                return;

            if (currentCts != null && currentCts.IsCancellationRequested && ReferenceEquals(item.Cts, currentCts))
            {
                item.Status = DownloadStatus.Paused;
                UpdateDownloadInfo(item);
                CompleteDownloadRequest(item, false, null, I18nService.Instance["Download_Paused"]);
            }
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("DownloadManager", $"Uncaught download error: {ex.Message}");
            HandleFinalFailure(item, ex.Message);
        }
        finally
        {
            if (acquired)
                gate.Release();

            if (item.Status == DownloadStatus.Canceled)
                CleanupCanceledDownload(item);

            if (ReferenceEquals(item.Cts, currentCts))
                item.Cts = null;

            currentCts?.Dispose();
        }
    }

    private async Task<string?> DownloadToFileAsync(DownloadTaskItem item, CancellationToken ct)
    {
        if (item.DownloadedBytes > 0)
        {
            var partialFile = new FileInfo(item.PartialDownloadPath);
            if (!partialFile.Exists || partialFile.Length != item.DownloadedBytes)
            {
                item.DownloadedBytes = 0;
                item.TotalBytes = 0;
                item.ResumeEntityTag = null;
                item.ResumeLastModified = null;
            }
        }

        var fileMode = item.DownloadedBytes > 0 ? FileMode.Append : FileMode.Create;
        using var dst = new FileStream(item.PartialDownloadPath, fileMode, FileAccess.Write, FileShare.None, 81920, true);
        using var request = new HttpRequestMessage(HttpMethod.Get, item.Chart.DownloadUrl);

        if (item.DownloadedBytes > 0)
        {
            request.Headers.Range = new RangeHeaderValue(item.DownloadedBytes, null);
            var ifRange = CreateIfRangeHeader(item);
            if (ifRange != null)
                request.Headers.IfRange = ifRange;
        }

        string? ticket = null;
        HttpResponseMessage result;
        if (item.Chart is TimingZoneChart zone)
        {
            if (!zone.IsLobby && item.Batch == null && !_completionRequests.ContainsKey(item))
                request.Headers.Add("X-Zone-Intent", "single");
            (result, ticket) = await TimingZoneService.SendAsync(request, item.Chart.Id, ct);
        }
        else
            result = await _downloadHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        using var response = result;
        RuntimeLog.Write("DownloadManager", $"Download response: title='{item.Chart.Title}', status={(int)response.StatusCode} {response.StatusCode}, url='{item.Chart.DownloadUrl}'");

        if (item.DownloadedBytes > 0 && response.StatusCode == HttpStatusCode.OK)
        {
            RuntimeLog.Write("DownloadManager", $"Server returned 200 OK instead of 206, resetting download progress for '{item.Chart.Title}'");
            item.DownloadedBytes = 0;
            item.TotalBytes = 0;
            dst.SetLength(0);
            dst.Seek(0, SeekOrigin.Begin);
        }

        response.EnsureSuccessStatusCode();
        CaptureResumeValidators(item, response);

        if (item.TotalBytes == 0)
        {
            item.TotalBytes = response.Content.Headers.ContentLength ?? 0;
            if (item.DownloadedBytes > 0 && response.StatusCode == HttpStatusCode.PartialContent)
                item.TotalBytes += item.DownloadedBytes;
        }

        UpdateDownloadInfo(item);

        using var src = await response.Content.ReadAsStreamAsync(ct);
        var buf = new byte[81920];
        var lastTime = DateTime.UtcNow;
        var lastBytes = item.DownloadedBytes;

        int n;
        while ((n = await src.ReadAsync(buf, ct).AsTask().WaitAsync(TimeSpan.FromSeconds(15), ct)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, n), ct);
            item.DownloadedBytes += n;

            if (item.TotalBytes > 0)
                item.Progress = (double)item.DownloadedBytes / item.TotalBytes * 100;

            var now = DateTime.UtcNow;
            var elapsed = (now - lastTime).TotalSeconds;
            if (elapsed >= 1.0)
            {
                var speed = (item.DownloadedBytes - lastBytes) / elapsed;
                UpdateDownloadInfo(item, speed);
                lastTime = now;
                lastBytes = item.DownloadedBytes;
            }
        }

        await dst.FlushAsync(ct);
        return ticket;
    }

    private static RangeConditionHeaderValue? CreateIfRangeHeader(DownloadTaskItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.ResumeEntityTag) &&
            EntityTagHeaderValue.TryParse(item.ResumeEntityTag, out var entityTag) &&
            !entityTag.IsWeak)
        {
            return new RangeConditionHeaderValue(entityTag);
        }

        if (item.ResumeLastModified.HasValue)
            return new RangeConditionHeaderValue(item.ResumeLastModified.Value);

        return null;
    }

    private static void CaptureResumeValidators(DownloadTaskItem item, HttpResponseMessage response)
    {
        if (response.Headers.ETag is { IsWeak: false } etag)
            item.ResumeEntityTag = etag.ToString();
        else if (response.StatusCode == HttpStatusCode.OK)
            item.ResumeEntityTag = null;

        if (response.Content.Headers.LastModified.HasValue)
            item.ResumeLastModified = response.Content.Headers.LastModified.Value;
        else if (response.Headers.TryGetValues("Last-Modified", out var values) &&
                 DateTimeOffset.TryParse(values.FirstOrDefault(), out var lastModified))
            item.ResumeLastModified = lastModified;
        else if (response.StatusCode == HttpStatusCode.OK)
            item.ResumeLastModified = null;
    }

    private static async Task<string?> ValidateMdmIntegrityAsync(string filePath, CancellationToken ct)
    {
        try
        {
            if (!File.Exists(filePath))
                return I18nService.Instance["Download_Missing"];

            var fileInfo = new FileInfo(filePath);
            if (fileInfo.Length <= 0)
                return I18nService.Instance["Download_Zero"];

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);

            if (zip.Entries.Count == 0)
                return I18nService.Instance["Download_Empty"];

            var buffer = new byte[81920];
            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();

                if (string.IsNullOrEmpty(entry.Name) && entry.FullName.EndsWith("/", StringComparison.Ordinal))
                    continue;

                using var entryStream = entry.Open();
                while (await entryStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct) > 0)
                {
                }
            }

            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidDataException ex)
        {
            return ex.Message;
        }
        catch (IOException ex)
        {
            return ex.Message;
        }
        catch (UnauthorizedAccessException ex)
        {
            return ex.Message;
        }
    }

    private static void ResetPartialDownload(DownloadTaskItem item)
    {
        item.DownloadedBytes = 0;
        item.TotalBytes = 0;
        item.Progress = 0;
        item.ErrorMessage = string.Empty;
        item.ResumeEntityTag = null;
        item.ResumeLastModified = null;
        TryDeleteFile(item.PartialDownloadPath);
    }

    private static string GetPartialDownloadPath(string destinationPath)
    {
        if (string.IsNullOrWhiteSpace(destinationPath))
            return string.Empty;

        return destinationPath + ".download";
    }

    private async Task<bool> InstallDownloadedAsync(DownloadTaskItem item, CancellationToken ct)
    {
        // Serialize only the final decision and rename, so simultaneous results cannot miss one another.
        await _installGate.WaitAsync(ct);
        try
        {
            var batch = item.Batch;
            var check = batch == null ? _configService.Config.EnableDownloadDuplicateCheck
                                      : _configService.Config.EnableBatchDownloadDuplicateCheck;
            var replacements = await ChartDuplicateService.GetReplacementsAsync(item, ct);
            var root = Path.GetDirectoryName(item.DestinationPath)!;
            if (replacements.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                if (HasLockedCategory(replacements, root))
                {
                    item.Status = DownloadStatus.Error;
                    item.ErrorMessage = I18nService.Instance["Duplicate_Locked"];
                    CompleteDownloadRequest(item, false, null, item.ErrorMessage);
                    _notificationService.ShowFailure(I18nService.Instance["Duplicate_Replace"], item.ErrorMessage);
                    return false;
                }

                // Commit one complete file in its original category before removing any other copies.
                ct.ThrowIfCancellationRequested();
                File.Replace(item.PartialDownloadPath, replacements[0], null);
                item.DestinationPath = replacements[0];
                _libraryVersion++;
                _chartIndexService.RemoveFromIndex(item.DestinationPath);
                foreach (var path in replacements.Skip(1))
                {
                    try
                    {
                        File.Delete(path);
                        _chartIndexService.RemoveFromIndex(path);
                        SessionDownloadedFiles.Remove(path);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _notificationService.ShowFailure(I18nService.Instance["Duplicate_Cleanup"], ex.Message);
                    }
                }
                return true;
            }

            if (check)
            {
                // A simultaneous download or an unrecognizable filename may only match by content.
                if (batch != null && batch.IndexVersion != _libraryVersion)
                {
                    batch.FilesBySize = null;
                    batch.IndexVersion = _libraryVersion;
                }
                var copy = await ChartDuplicateService.FindDownloadedCopyAsync(item, ct);
                ct.ThrowIfCancellationRequested();
                if (copy != null)
                {
                    TryDeleteFile(item.PartialDownloadPath);
                    item.Progress = 100;
                    item.Status = DownloadStatus.Completed;
                    CompleteDownloadRequest(item, true, Path.Combine(root, copy), null);
                    _notificationService.ShowInfo(I18nService.Instance["Duplicate_Existing"], 3000);
                    Dispatcher.UIThread.Post(() => Tasks.Remove(item));
                    return false;
                }
            }
            ct.ThrowIfCancellationRequested();
            var length = new FileInfo(item.PartialDownloadPath).Length;
            File.Move(item.PartialDownloadPath, item.DestinationPath);
            _libraryVersion++;
            if (batch != null && batch.IndexVersion == _libraryVersion - 1)
            {
                ChartDuplicateService.Track(batch, item.DestinationPath, length);
                batch.IndexVersion = _libraryVersion;
            }
            return true;
        }
        finally { _installGate.Release(); }
    }

    private async Task<string?> ValidateCompletionRequestAsync(DownloadTaskItem item, CancellationToken ct)
    {
        if (!_completionRequests.TryGetValue(item, out var completion) ||
            completion.CompletedFileValidator == null)
        {
            return null;
        }

        try
        {
            return await completion.CompletedFileValidator(item.PartialDownloadPath, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private void CompleteDownloadRequest(DownloadTaskItem item, bool success, string? filePath, string? errorMessage)
    {
        if (_completionRequests.TryRemove(item, out var completion))
        {
            completion.SetResult(new DownloadCompletionResult(success, filePath, errorMessage));
        }
    }

    private static void CleanupCanceledDownload(DownloadTaskItem item)
    {
        TryDeleteFile(item.PartialDownloadPath);

        item.DownloadedBytes = 0;
        item.TotalBytes = 0;
        item.Progress = 0;
        item.ErrorMessage = string.Empty;
        item.ResumeEntityTag = null;
        item.ResumeLastModified = null;
    }

    private static Task DelayBeforeRetryAsync(CancellationToken ct) =>
        Task.Delay(TimeSpan.FromSeconds(3), ct);

    private bool _showingDownloadLimit;
    private void ShowDownloadLimit(string message)
    {
        Dispatcher.UIThread.Post(async () =>
        {
            if (_showingDownloadLimit) return;
            if (Avalonia.Application.Current?.ApplicationLifetime is not
                Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime
                { MainWindow: Views.MainWindow window })
            {
                _notificationService.ShowFailure(I18nService.Instance["Download_Failed"], message);
                return;
            }
            _showingDownloadLimit = true;
            try { await window.ShowMessageBoxAsync(message); }
            finally { _showingDownloadLimit = false; }
        });
    }

    private void HandleFinalFailure(DownloadTaskItem item, string reason, bool limitReached = false)
    {
        var translatedReason = TranslateDownloadErrorMessage(reason);
        item.Status = DownloadStatus.Error;
        item.ErrorMessage = translatedReason;
        UpdateDownloadInfo(item);
        if (limitReached)
            ShowDownloadLimit(translatedReason);
        else
            _notificationService.ShowFailure(I18nService.Instance["Download_Failed"], item.ErrorMessage);
        CompleteDownloadRequest(item, false, null, item.ErrorMessage);
    }

    private static string TranslateDownloadErrorMessage(string? reason)
    {
        bool isEn = MdModManager.Services.I18nService.Instance.CurrentLanguage == "en-US";
        if (string.IsNullOrWhiteSpace(reason))
            return I18nService.Instance["Download_Failed"];

        var message = reason.Trim();
        if (message.Contains("Response status code does not indicate success", StringComparison.OrdinalIgnoreCase))
        {
            var statusCode = TryExtractHttpStatusCode(message);
            return statusCode switch
            {
                400 => isEn ? "Download failed: Bad Request (400)" : "下载失败：请求无效（400）",
                401 => isEn ? "Download failed: Unauthorized (401)" : "下载失败：未通过身份验证（401）",
                403 => isEn ? "Download failed: Forbidden (403)" : "下载失败：服务器拒绝访问（403）",
                404 => isEn ? "Download failed: Not Found (404)" : "下载失败：资源不存在（404）",
                408 => isEn ? "Download failed: Timeout (408)" : "下载失败：请求超时（408）",
                416 => isEn ? "Download failed: Range Not Satisfiable (416)" : "下载失败：断点续传范围无效（416）",
                429 => isEn ? "Download failed: Too Many Requests (429)" : "下载失败：请求过于频繁（429）",
                >= 500 and <= 599 => isEn ? $"Download failed: Server Unavailable (HTTP {statusCode})" : $"下载失败：服务器暂时不可用（HTTP {statusCode}）",
                int code when code > 0 => isEn ? $"Download failed (HTTP {code})" : $"下载失败（HTTP {code}）",
                _ => isEn ? "Download failed: Server returned an error" : "下载失败：服务器返回了错误响应"
            };
        }

        if (message.Contains("The operation was canceled", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("A task was canceled", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("timed out", StringComparison.OrdinalIgnoreCase))
        {
            return isEn ? "Download Timeout" : I18nService.Instance["Download_Timeout"];
        }

        if (message.Contains("No such host is known", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Name or service not known", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Temporary failure in name resolution", StringComparison.OrdinalIgnoreCase))
        {
            return isEn ? "Download failed: Host not found" : "下载失败：无法解析服务器地址";
        }

        if (message.Contains("actively refused", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Connection refused", StringComparison.OrdinalIgnoreCase))
        {
            return isEn ? "Download failed: Connection refused" : "下载失败：服务器拒绝连接";
        }

        if (message.Contains("forcibly closed", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Connection reset", StringComparison.OrdinalIgnoreCase))
        {
            return isEn ? "Download failed: Connection reset by peer" : "下载失败：连接被服务器中断";
        }

        if (message.Contains("SSL", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("TLS", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("secure connection", StringComparison.OrdinalIgnoreCase))
        {
            return isEn ? "Download failed: SSL/TLS error" : "下载失败：安全连接建立失败";
        }

        return message.Contains("://", StringComparison.Ordinal) ? I18nService.Instance["Download_Failed"] : message;
    }

    private static int TryExtractHttpStatusCode(string message)
    {
        var parts = message.Split([' ', ':', '(', ')', '.', ',', ';'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            if (part.Length == 3 && int.TryParse(part, out var code))
                return code;
        }

        return 0;
    }

    private static void TryDeleteFile(string? path)
    {
        try
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
                File.Delete(path);
        }
        catch
        {
        }
    }

    private void UpdateDownloadInfo(DownloadTaskItem item, double speedBps = -1)
    {
        if (item.Status == DownloadStatus.Downloading)
        {
            double speed = speedBps < 0 ? 0 : speedBps;
            if (speed < 1024)
                item.DownloadInfo = $"{speed:F0} B/s";
            else if (speed < 1024 * 1024)
                item.DownloadInfo = $"{speed / 1024:F1} KB/s";
            else
                item.DownloadInfo = $"{speed / 1024 / 1024:F2} MB/s";
        }
        else
        {
            double downloadedMb = item.DownloadedBytes / 1024.0 / 1024.0;
            if (item.TotalBytes > 0)
            {
                double totalMb = item.TotalBytes / 1024.0 / 1024.0;
                item.DownloadInfo = $"{downloadedMb:F2} MB / {totalMb:F2} MB";
            }
            else
            {
                bool isEn = MdModManager.Services.I18nService.Instance.CurrentLanguage == "en-US";
                item.DownloadInfo = $"{downloadedMb:F2} MB / " + (isEn ? "Unknown Size" : "未知大小");
            }
        }
    }

    public void Dispose()
    {
        foreach (var task in Tasks)
        {
            task.Cts?.Cancel();
        }

        _http.Dispose();
        _downloadHttp.Dispose();
    }

    private sealed class DownloadCompletionRequest
    {
        private readonly TaskCompletionSource<DownloadCompletionResult> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public DownloadCompletionRequest(Func<string, CancellationToken, Task<string?>>? completedFileValidator)
        {
            CompletedFileValidator = completedFileValidator;
        }

        public Func<string, CancellationToken, Task<string?>>? CompletedFileValidator { get; }
        public Task<DownloadCompletionResult> Task => _completion.Task;

        public void SetResult(DownloadCompletionResult result)
        {
            _completion.TrySetResult(result);
        }
    }
}
