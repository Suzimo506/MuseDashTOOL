using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Services;

namespace MdModManager.ViewModels;

public sealed partial record ManagementRow
{
    public bool IsGameBan => BanVersion != null;
    public bool BasicRow => !IsGameBan && !HasLogin;
    public string GameName => string.IsNullOrWhiteSpace(Title) ? ManagementViewModel.L("gameUnknown") : Title;
    public string BanReason => BanKinds is not { Length: > 0 } || BanKinds.Contains("manual") ? Detail :
        string.Join(" · ", BanKinds.Select(k => ManagementViewModel.L("cause_" + k)));
    public string BanExpiry => BanUntil > 0
        ? DateTimeOffset.FromUnixTimeSeconds(BanUntil).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") : "";
}

public sealed partial class ManagementEntry
{
    [ObservableProperty] private string _banTime = "";
    internal bool UpdateTime(long elapsed)
    {
        var seconds = Row.BanUntil - Row.BanNow - elapsed;
        if (Row.BanUntil <= 0) BanTime = ManagementViewModel.L("gamePermanent");
        else if (seconds <= 0) BanTime = ManagementViewModel.L("gameExpired");
        else BanTime = string.Format(ManagementViewModel.L("gameLeft"),
            $"{seconds/3600:00}:{seconds/60%60:00}:{seconds%60:00}");
        return Row.BanUntil > 0 && seconds <= 0;
    }
}

public sealed partial class ManagementViewModel
{
    public bool GameBans => Group == "gameBans";
    [ObservableProperty] private bool _addingBan;
    [ObservableProperty] private string _gameUid = "";
    [ObservableProperty] private string _gameReason = "";
    [ObservableProperty] private string _gameLookup = "";
    partial void OnGameUidChanged(string value) => GameLookup = "";
    private DispatcherTimer? _banTimer;
    private long _pageTick;

    private void UpdateBanTimer()
    {
        _banTimer?.Stop();
        if (!GameBans) return;
        _pageTick = Environment.TickCount64;
        foreach (var entry in Items) entry.UpdateTime(0);
        if (!Items.Any(e => e.Row.BanUntil > 0)) return;
        if (_banTimer == null)
        {
            _banTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _banTimer.Tick += OnBanTick;
        }
        _banTimer.Start();
    }

    private void OnBanTick(object? sender, EventArgs args)
    {
        if (_disposed || !GameBans || Busy) return;
        var elapsed = (Environment.TickCount64 - _pageTick) / 1000;
        bool expired = false;
        foreach (var entry in Items) expired |= entry.UpdateTime(elapsed);
        if (!expired) return;
        _banTimer?.Stop();
        _ = RunAsync(ct => LoadAsync(Page, ct));
    }

    [RelayCommand] private void ToggleBan()
    {
        if (!GameBans || !CanModerate || Busy) return;
        if (AddingBan) ClearBanForm();
        else AddingBan = true;
    }

    private void ClearBanForm()
    {
        AddingBan = false;
        GameUid = GameReason = "";
    }

    private string CheckedGameUid()
    {
        var uid = GameUid.Trim().ToLowerInvariant();
        if (uid.Length != 32 || !uid.All(char.IsAsciiHexDigit))
            throw new InvalidOperationException(L("gameInvalid"));
        return uid;
    }

    [RelayCommand] private Task LookupGameUidAsync() => RunAsync(async ct =>
    {
        if (!CanModerate || !GameBans || !AddingBan) return;
        GameLookup = "";
        var uid = CheckedGameUid();
        var result = await FetchAsync("gameBans", uid, 1, ct);
        if (!AddingBan || !GameBans || !uid.Equals(GameUid.Trim(), StringComparison.OrdinalIgnoreCase)) return;
        var ban = result.Items.FirstOrDefault(row => row.IsGameBan && uid.Equals(row.Id, StringComparison.OrdinalIgnoreCase));
        GameLookup = ban == null ? L("gameNoBan") : $"{ban.GameName} · {ban.Label} · {ban.BanReason}";
    });

    [RelayCommand] private Task SubmitBanAsync() => RunAsync(async ct =>
    {
        if (!CanModerate || !GameBans || !AddingBan || Window is not { } window) return;
        var uid = CheckedGameUid();
        var reason = GameReason.Trim();
        if (reason.Length is < 1 or > 100 || reason.Any(char.IsControl))
            throw new InvalidOperationException(L("gameReason"));
        if (!await window.ShowConfirmMessageBoxAsync(string.Format(L("gameConfirm"), uid, reason))) return;
        CheckSession();
        await TimingZoneService.CommunityAsync(new { manage = "gameBan", id = uid, reason },ct);
        CheckSession();
        ClearBanForm();
        Query = uid;
        Status = L("gameBanned");
        await LoadAsync(1,ct,search:uid);
    });

    private async Task ReleaseGameBanAsync(ManagementRow row, CancellationToken ct)
    {
        if (!CanModerate || !GameBans || row.BanVersion == null || Window is not { } window) return;
        if (!await window.ShowConfirmMessageBoxAsync(string.Format(L("gameRelease"),row.GameName,row.Id,row.BanReason))) return;
        CheckSession();
        await TimingZoneService.CommunityAsync(new { manage = "gameUnban", id = row.Id, version = row.BanVersion },ct);
        CheckSession();
        if (row.Id.Equals(GameUid.Trim(), StringComparison.OrdinalIgnoreCase)) GameLookup = "";
        Status = L("gameReleased");
        await LoadAsync(Page,ct);
    }
}
