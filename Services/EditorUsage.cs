using System.Text.Json;
using System.Diagnostics;

namespace MdModManager.Services;

internal sealed record UsageCounter(string Source, long Seconds, long Sent = 0, long Total = 0)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public long Display => Math.Max(Seconds, Total + Seconds - Sent);
}

internal sealed class UsageLedger
{
    public long Guest { get; set; }
    public Dictionary<string, UsageCounter> Accounts { get; set; } = new();

    public UsageCounter? Add(string? account, long elapsed)
    {
        if (account == null)
        {
            Guest += elapsed;
            return null;
        }
        var counter = Accounts.GetValueOrDefault(account) ?? new(Guid.NewGuid().ToString("N"), 0);
        Accounts[account] = counter = counter with { Seconds = counter.Seconds + Guest + elapsed };
        Guest = 0;
        return counter;
    }

    public void Acknowledge(string account, UsageCounter sent, long total)
    {
        if (Accounts.TryGetValue(account, out var current) && current.Source == sent.Source &&
            sent.Seconds >= current.Sent && total >= sent.Seconds)
            Accounts[account] = current with { Sent = sent.Seconds, Total = total };
    }
}

internal sealed class EditorUsage : IDisposable
{
    private readonly bool _editor;
    private readonly Timer _timer;
    private readonly object _gate = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private FileStream? _activeEditor;
    private long _last;
    private long _retry;
    private string? _account;
    private bool _sending;
    private int _failures;
    private bool _disposed;
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MuseDashTOOL", "Timing", "editor-" + Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(TimingZoneService.Website))) + ".json");

    internal EditorUsage(bool editor)
    {
        _editor = editor;
        _account = TimingUploadPage.UsageAccount;
        _timer = new Timer(_ => Tick(), null, TimeSpan.Zero, TimeSpan.FromSeconds(10));
        TimingUploadPage.AccountChanged += Tick;
    }

    private static UsageCounter? Update(string? account, long seconds, UsageCounter? sent = null, long total = 0)
    {
        using var mutex = new Mutex(false, @"Local\MDT.EditorUsage.v1");
        try { if (!mutex.WaitOne(2000)) throw new IOException(); }
        catch (AbandonedMutexException) { }
        try
        {
            var ledger = File.Exists(FilePath)
                ? JsonSerializer.Deserialize<UsageLedger>(File.ReadAllBytes(FilePath)) ?? throw new InvalidDataException()
                : new UsageLedger();
            if (sent != null && account != null) ledger.Acknowledge(account, sent, total);
            if (seconds == 0 && (ledger.Guest == 0 || account == null) && sent == null)
                return account == null ? null : ledger.Accounts.GetValueOrDefault(account);
            var counter = sent == null ? ledger.Add(account, seconds) : sent;
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllBytes(FilePath + ".tmp", JsonSerializer.SerializeToUtf8Bytes(ledger));
            File.Move(FilePath + ".tmp", FilePath, true);
            return counter;
        }
        finally { mutex.ReleaseMutex(); }
    }

    internal static long LocalSeconds()
    {
        try
        {
            var key = TimingUploadPage.UsageAccount;
            if (!File.Exists(FilePath)) return 0;
            var ledger = JsonSerializer.Deserialize<UsageLedger>(File.ReadAllBytes(FilePath));
            return key == null ? ledger?.Guest ?? 0 : ledger?.Accounts.GetValueOrDefault(key)?.Display ?? 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return 0; }
    }

    // 多开窗口时只让持有文件的进程累计，退出后其他窗口可以接管
    private bool IsCounting()
    {
        if (!_editor) return false;
        if (_activeEditor != null) return true;
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        try
        {
            _activeEditor = new FileStream(FilePath + ".active", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        }
        catch (IOException) { }
        // 接管前的时间已由上一个窗口记录
        return false;
    }

    private void Tick()
    {
        lock (_gate)
        {
            if (_disposed) return;
            try
            {
                var now = _clock.ElapsedMilliseconds / 1000;
                var current = TimingUploadPage.UsageAccount;
                var elapsed = IsCounting() && now - _last <= 30 ? now - _last : 0;
                if (current != _account)
                {
                    if (elapsed > 0) Update(_account, elapsed);
                    _last = now;
                    _account = current;
                    _failures = 0;
                    elapsed = _retry = 0;
                }
                _last = now;
                if (current == null && elapsed == 0) return;
                var counter = Update(current, elapsed);
                if (_sending || now < _retry || current == null || counter == null || counter.Seconds <= counter.Sent) return;
                _retry = now + (60L << Math.Min(4, _failures));
                _sending = true;
                _ = SendAsync(current, counter);
            }
            catch (Exception e) { RuntimeLog.Write("EditorUsage", e.GetType().Name); }
        }
    }

    private async Task SendAsync(string account, UsageCounter counter)
    {
        try
        {
            var response = await TimingUploadPage.SocialAsync<JsonElement>(
                new { assets = "editorUsage", source = counter.Source, seconds = counter.Seconds },
                CancellationToken.None, expectedAccount: account).ConfigureAwait(false);
            if (!response.TryGetProperty("editorSeconds", out var seconds)) throw new InvalidDataException();
            Update(account, 0, counter, seconds.GetInt64());
            lock (_gate) _failures = 0;
        }
        catch (Exception e)
        {
            lock (_gate) _failures++;
            RuntimeLog.Write("EditorUsage", e.GetType().Name);
        }
        finally { lock (_gate) _sending = false; }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _timer.Dispose();
            TimingUploadPage.AccountChanged -= Tick;
            Tick();
            _activeEditor?.Dispose();
            _disposed = true;
        }
    }
}
