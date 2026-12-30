using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MdModManager.Models;

namespace MdModManager.Services;

internal sealed record SharedResource(string Kind, string Id)
{
    // 暂停资源分享；恢复时改为 true，同时启用分享按钮和链接跳转。
    private static bool Enabled => false;

    private const string Origin = "https://lemon.jiazuidi.com/s/";
    public string Link => $"{Origin}{Kind}/{Id}";

    public static string ModId(string filename) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(filename)))[..24];

    public static SharedResource? From(object? item) => !Enabled ? null : item switch
    {
        TimingZoneChart chart when chart.ShareUid > 0 =>
            new("chart", chart.ShareUid.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        LocalMod { CanViewHistory: true, RemoteInfo.FileName: { Length: > 0 } filename } =>
            new("mod", ModId(filename)),
        ReplayInfo { PublicReplayId: { } id } when Regex.IsMatch(id, @"\A[a-f0-9]{64}\z") => new("replay", id),
        _ => null
    };

    // Do not interpret query strings, paths or escaped input as resource identifiers.
    public static SharedResource? Parse(string input)
    {
        if (!Enabled || input.Length > 100) return null;
        var m = Regex.Match(input,
            @"\Amusedashtool://(?:(chart)/([1-9][0-9]{0,17})|(mod)/([0-9a-f]{24})|(replay)/([0-9a-f]{64}))\z");
        if (!m.Success) return null;
        int i = m.Groups[1].Success ? 1 : m.Groups[3].Success ? 3 : 5;
        return new(m.Groups[i].Value, m.Groups[i + 1].Value);
    }
}
