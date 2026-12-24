using Avalonia.Media;

namespace MdModManager.ViewModels;

public sealed record LoginAlert(string Code, int Level, long At);

public sealed record LoginStatus(long? LastLogin, string Location, LoginAlert[] Alerts)
{
    private static string L(string key) => ManagementViewModel.L(key);
    private static string Time(long value) => DateTimeOffset.FromUnixTimeSeconds(value)
        .ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss");
    public string When => LastLogin is long date ? Time(date) : L("unknownLogin");
    public string Region => string.IsNullOrWhiteSpace(Location) ? L("unknownLocation") : Location;
    public bool Flagged => Alerts.Length > 0;
    private int Severity => Alerts.Select(a => a.Level).DefaultIfEmpty().Max();
    public string SeverityLabel => L("risk" + Severity);
    public IBrush Tone => Severity switch
    {
        3 => Brushes.White,
        2 => Brush.Parse("#FF717D"),
        _ => Brush.Parse("#FF989E")
    };
    public IBrush Chip => Brush.Parse(Severity == 3 ? "#BA2648" : "#27FF4359");
    public string Reasons => string.Join("  ·  ", Alerts.Select(a => L("signal_" + a.Code)));
    public string Explanation => string.Join("\n", Alerts.Select(a => $"{Time(a.At)}   {L("signal_" + a.Code)}"))
        + "\n" + L("advice" + Severity);
}
