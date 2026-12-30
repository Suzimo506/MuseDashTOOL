using System.Text.Json;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Services;
using static MdModManager.ViewModels.MonitorText;

namespace MdModManager.ViewModels;

internal static class MonitorText
{
    public static string M(string key, params object[] args) =>
        string.Format(I18nService.Instance["Ops_" + key], args);
    public static string Size(long? value) => value switch
    {
        null => "—",
        >= 1_000_000_000 => $"{value / 1e9:0.##} GB",
        >= 1_000_000 => $"{value / 1e6:0.##} MB",
        >= 1000 => $"{value / 1e3:0.##} KB",
        _ => $"{value} B"
    };
    public static string Stamp(long? unix, string format = "MM-dd HH:mm") => unix.HasValue
        ? DateTimeOffset.FromUnixTimeSeconds(unix.Value).ToOffset(TimeSpan.FromHours(8)).ToString(format) : "—";
    public static double Percent(long value, long total) => total <= 0 ? 0 : value * 100d / total;
}

public sealed record TrafficCount(int Devices, int Grants, int Complete, int Unique, long Bytes)
{
    public string Amount => Size(Bytes);
    public string Sub => M("counts", Devices, Grants, Complete);
}
public sealed record TrafficHour(string Label, string Tip, double Height, bool Peak);
public sealed record ListedResourceCount(int Total, int Added)
{
    public string Count => Total.ToString("N0");
    public string Growth => M("added24h", Added);
}
public sealed record ListedResources(ListedResourceCount? Charts, ListedResourceCount? Mods, ListedResourceCount? Replays)
{
    public long? ChartDownloads { get; init; }
    public long? ModDownloads { get; init; }
    public string ChartDownloadText => ChartDownloads?.ToString("N0") ?? "—";
    public string ModDownloadText => ModDownloads?.ToString("N0") ?? "—";
}
public sealed record TrafficBlock(string Title, int Count, double Share);
public sealed record CdnMeter(long Hour, long? Day, long Month, long Peak, long Limit, long? Sample)
{
    public string LastHour => Size(Hour);
    public string LastDay => Size(Day);
    public string Monthly => $"{Size(Month)} / {Size(Limit)}";
    public string High => Size(Peak);
    public double Used => Percent(Month, Limit);
    public string PercentText => $"{Used:0.#}%";
}
public sealed record CdnSnapshot(string Status, long Checked, string Month, CdnMeter Edge, CdnMeter Origin)
{
    public IBrush Tone => Brush.Parse(Status == "ready" ? "#68CFB8" : "#FF758D");
    public string State => M(Status);
    public string Since => M("sample", Stamp(Edge.Sample), Stamp(Origin.Sample), Stamp(Checked), Month);
}
public sealed record CosBucket(string Kind, long Hour, long Day, long Month, long Peak)
{
    public string Title => M("cos_" + Kind);
    public string LastHour => Size(Hour);
    public string LastDay => Size(Day);
    public string Monthly => Size(Month);
    public string High => Size(Peak);
    public double Share { get; init; }
    public string PercentText => $"{Share:0.##}%";
}
public sealed record CosSnapshot(long Sample, string Month, long Peak, CosBucket[] Buckets)
{
    public string Since => M("cosSample", Month, Stamp(Sample));
    public CosBucket Total => new("total", Buckets.Sum(b => b.Hour), Buckets.Sum(b => b.Day),
        Buckets.Sum(b => b.Month), Peak);
    public CosBucket[] ByVolume
    {
        get
        {
            var total = Total.Month;
            return Buckets.OrderByDescending(b => b.Month)
                .Select(b => b with { Share = Percent(b.Month, total) }).ToArray();
        }
    }
}
public sealed record CosBilling(DateOnly Start, DateOnly Through, decimal Gb, decimal? PriorGb)
{
    public string Amount => $"{Gb:0.00} GB";
    public string Period => M("billPeriod",Start.ToString("MM-dd"),Through.ToString("MM-dd"));
    public string Previous => PriorGb.HasValue ? M("billPrevious",Through.AddDays(-1).ToString("MM-dd"),PriorGb.Value) : "";
}
public sealed record RepeatPause(long Event, string Title, long At, long Until, bool Active);
public sealed record TrafficUser(int Uid, string Name, int Devices, int Networks, int Grants, int Complete,
    int Unique, int Resumes, long Bytes, long? First, long? Last, double? Median, int Peak, int Level, int Clears,
    bool Bound, long? Joined, int? Games, int? Logins, long? Entered, long? Left)
{
    public int Position { get; set; }
    public string RankLabel => Position > 0 ? Position.ToString() : "—";
    public double Share { get; internal set; }
    public RepeatPause? Pause { get; init; }
    public bool Paused => Pause?.Active == true;
    public bool HasPause => Pause != null;
    public string PauseReason => Pause == null ? "" : M(Paused ? "pauseReason" : "pauseHistory",
        Pause.Title, Stamp(Pause.At), Stamp(Pause.Until,"MM-dd HH:mm:ss"));
    public string DisplayName => Uid == 0 ? M("guestEvent") : Name;
    public string Number => Uid == 0 ? $"#{Pause?.Event}" : $"UID {Uid}";
    public string Amount => Size(Bytes);
    public string Fraction => $"{Share:0.#}%";
    public string Counts => $"{Grants:N0} / {Unique:N0}";
    public string Signal => Paused ? M("paused") : Grants == 0 ? "—" : M("level" + Level);
    public IBrush Tone => (Paused ? 2 : Level) switch { 2 => Brush.Parse("#FF758D"), 1 => Brush.Parse("#F3AE63"), _ => Brush.Parse("#79CFC1") };
    public string Timing => Grants == 0 ? M("noGrants") : M("timing", Stamp(First,"MM-dd HH:mm:ss"), Stamp(Last,"MM-dd HH:mm:ss"),
        Median.HasValue ? $"{Median:0.#} s" : "—", Peak);
    public string Access => M("access", Devices, Networks, Complete, Resumes, Grants - Unique);
    public string Game => Uid == 0 ? M("guestEvent") : !Bound ? M("unbound") : M("game", Stamp(Joined,"yyyy-MM-dd HH:mm"), Logins?.ToString() ?? "—",
        Games?.ToString() ?? "—", Clears);
    public bool HasSession => Entered != null;
    public string Online => M("online", Stamp(Entered,"MM-dd HH:mm:ss"), Stamp(Left,"MM-dd HH:mm:ss"),
        Left.HasValue ? TimeSpan.FromSeconds(Left.Value - Entered!.Value).ToString(@"hh\:mm\:ss") : "—");
}

public sealed record TrafficDashboard(long At, TrafficCount Total, TrafficCount Guest, TrafficCount Member,
    int Accounts, int Capped, int Legacy, long[] Hours, Dictionary<string,int>? Blocked, bool GameAvailable,
    TrafficUser[] Ranking, CdnSnapshot? Cdn, long Charged, long Cap, long Mods, long ModCap)
{
    public string Updated => M("updated",Stamp(At));
    public string Confirmed => M("confirmed",Total.Complete,Total.Grants-Total.Complete);
    public string Audience => M("audience",Accounts,Guest.Devices);
    public string LimitNote => M("capNote",Capped,Guest.Devices + Member.Devices - Total.Devices);
    public string Budget => M("budget",Size(Charged),Size(Cap),Size(Mods),Size(ModCap));
    public CosSnapshot? Cos { get; init; }
    public CosBilling? CosBilling { get; init; }
    public ListedResources? Resources { get; init; }
    public string Receipts => M("receiptNote",Legacy);
    public string Distinct => M("distinct",Total.Unique);
    public string GuestPercent => $"{Percent(Guest.Bytes,Total.Bytes):0.#}%";
    public string MemberPercent => $"{Percent(Member.Bytes,Total.Bytes):0.#}%";
    public double GuestAngle => Percent(Guest.Bytes,Total.Bytes) * 3.6;
    public bool HasTraffic => Total.Bytes>0;
    public string PeakHour => M("peakHour",Size(Hours.Max()));
    public TrafficHour[] Histogram { get; private set; } = [];
    public TrafficBlock[] Reasons { get; private set; } = [];
    public string Stops => Blocked == null ? "—" : Blocked.Where(b=>b.Key!="errors").Sum(b=>b.Value).ToString("N0");
    public string Failures => Blocked == null ? M("logGap") : M("errors", Blocked.GetValueOrDefault("errors"));
    public bool LogsMissing => Blocked == null;
    public int? Matches { get; init; }
    public int? RankCount { get; init; }
    public string RankingTitle => M(Matches.HasValue ? "searchTitle" : "rankingTitle",Ranking.Length,Matches ?? RankCount ?? Accounts);
    public bool NoResults => Matches == 0;
    public string RankHint => M(Matches.HasValue ? "searchHint" : "sort");
    public string GameNote => M(GameAvailable ? "gameNote" : "gameGap");
    public string Window => $"{Stamp(At-86400)}  –  {Stamp(At)}";
    public TrafficDashboard Prepare()
    {
        if (Hours.Length != 24 || Ranking.Length > 100) throw new InvalidDataException();
        long max = Math.Max(1,Hours.Max());
        Histogram = Hours.Select((v,i) =>
        {
            long t = At - (24-i)*3600;
            return new TrafficHour(i%4==0 ? Stamp(t,"HH") : "",
                $"{Stamp(t)} – {Stamp(t+3600,"HH:mm")}  ·  {Size(v)}",
                v == 0 ? 0 : Math.Max(3, 95d*v/max), v == max);
        }).ToArray();
        if (Blocked != null)
        {
            int Sum(params string[] tags) => tags.Sum(tag=>Blocked.GetValueOrDefault(tag));
            var values = new (string Key,int Value)[] {
                ("chartRepeat",Sum("chartRepeat")), ("chartLimit",Sum("chartLimit")), ("chartGeo",Sum("chartGeo")),
                ("chartRate",Sum("chartRate")), ("modGeo",Sum("modGeo")), ("modRate",Sum("modRate")),
                ("update",Sum("updateGeo","updateLimit","updateRate","updateDenied","updateBudget")),
                ("other",Sum("chartBudget","chartDenied","modLimit","modBudget","modDenied")) };
            Reasons = values.OrderByDescending(x=>x.Value).Select(x=>new TrafficBlock(M(x.Key),x.Value,
                Percent(x.Value,values.Max(v=>v.Value)))).ToArray();
        }
        for(int i=0;i<Ranking.Length;i++)
        {
            if (!Matches.HasValue) Ranking[i].Position=i+1;
            Ranking[i].Share=Percent(Ranking[i].Bytes,Total.Bytes);
        }
        return this;
    }
}

public sealed partial class ManagementViewModel
{
    public bool Monitoring => Group == "monitor" && Super;
    public bool RegularList => !Monitoring && !News;
    [ObservableProperty] private TrafficDashboard? _dashboard;
    [ObservableProperty] private bool _showRanking;
    [ObservableProperty] private string? _monitorQuery;
    [RelayCommand] private void MonitorSection(string view) => ShowRanking = view == "ranking";

    private async Task LoadMonitorAsync(CancellationToken ct)
    {
        if (!Super) return;
        try
        {
            var result = await TimingZoneService.CommunityAsync(new { manage = "monitor", q = MonitorQuery?.Trim() ?? "" }, ct);
            ct.ThrowIfCancellationRequested();
            CheckSession();
            Dashboard = result.Deserialize<TrafficDashboard>(JsonSerializerOptions.Web)?.Prepare()
                ?? throw new InvalidDataException();
        }
        catch { Dashboard = null; throw; }
    }
}
