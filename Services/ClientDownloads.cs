using System.Net;
using System.Net.Http;
using System.Net.Http.Json;

namespace MdModManager.Services;

internal static class ClientDownloads
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false })
        { Timeout=TimeSpan.FromSeconds(25), MaxResponseContentBufferSize=524288 };
    private static string Endpoint => TimingZoneService.Website + "api/charts?client=";

    internal static async Task<ClientRelease> ManifestAsync(CancellationToken ct)
    {
        var json = await Client.GetByteArrayAsync(Endpoint+"manifest",ct);
        return ClientRelease.Verify(json);
    }

    private sealed record Ticket(string Url);
    private static readonly SemaphoreSlim SetupLock = new(1,1);

    internal static async Task DownloadAsync(ClientFile file, string path, Action<double> progress, CancellationToken ct)
    {
        if (file.Kind=="updates" || file.Size>64*1024*1024)
        {
            await FetchAsync(file,path,progress,ct);
            return;
        }
        if (file.Size<=0 || file.Hash.Length!=64 || !file.Hash.All(char.IsAsciiHexDigit) ||
            file.Kind is not ("melonloader" or "runtime" or "bettermd")) throw new InvalidDataException();
        await SetupLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var cached = await PackageCache.ReadAsync("setup",file.Hash,file.Size,ct).ConfigureAwait(false);
            if (cached != null)
            {
                await using var output = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true);
                await output.WriteAsync(cached,ct).ConfigureAwait(false);
                progress(100);
                return;
            }
            await FetchAsync(file,path,progress,ct).ConfigureAwait(false);
            var verified = await PackageCache.ReadAsync("setup",file.Hash,file.Size,ct,path).ConfigureAwait(false);
            if (verified!=null) PackageCache.Save("setup",file.Hash,verified);
        }
        finally { SetupLock.Release(); }
    }

    private static async Task FetchAsync(ClientFile file, string path, Action<double> progress, CancellationToken ct)
    {
        if (file.Size is <= 0 or > 536870912 || file.Hash.Length!=64 || !file.Hash.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("无效的下载清单。");
        var folder = file.Kind switch
        {
            "melonloader" or "runtime" or "bettermd" => "setup/"+file.Kind,
            "updates" => "updates",
            _ => throw new InvalidDataException("未知组件。")
        };
        var ext = file.Kind switch { "runtime"=>"exe","updates"=>"mdt",_=>"zip" };
        using var request = new HttpRequestMessage(HttpMethod.Get,Endpoint+"download");
        TimingDevice.Sign(request,"charts",grant:file.Hash);
        using var grant = await Client.SendAsync(request,ct);
        if (!grant.IsSuccessStatusCode)
            throw new InvalidOperationException(grant.StatusCode switch {
                HttpStatusCode.TooManyRequests => "下载请求过多或超过流量额度，请稍后重试。",
                HttpStatusCode.Unauthorized => "设备校验失败，请检查系统时间。",
                _ => $"组件下载暂不可用（{(int)grant.StatusCode}）。"
            });
        var ticket = await grant.Content.ReadFromJsonAsync<Ticket>(ct);
        if (!Uri.TryCreate(ticket?.Url,UriKind.Absolute,out var uri) || uri.Scheme!="https" ||
            uri.Host!="charts.jiazuidi.com" || !uri.IsDefaultPort || uri.UserInfo!="" || uri.Fragment!="" ||
            uri.AbsolutePath!=$"/charts/client/{folder}/{file.Hash}.{ext}" || !uri.Query.StartsWith("?sign=",StringComparison.Ordinal))
            throw new InvalidDataException("下载地址校验失败。");
        using var response = await Client.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,ct);
        if (response.StatusCode!=HttpStatusCode.OK || response.Content.Headers.ContentLength!=file.Size)
            throw new InvalidDataException($"下载响应不完整（{(int)response.StatusCode}）。");
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        await using var output = new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,131072,true);
        var buffer = new byte[131072];
        int n, previous=-1;
        while ((n=await stream.ReadAsync(buffer,ct))>0)
        {
            if (output.Position+n>file.Size) throw new InvalidDataException("下载内容超出预期大小。");
            await output.WriteAsync(buffer.AsMemory(0,n),ct);
            var percent=(int)(output.Position*100/file.Size);
            if (previous!=percent) progress(previous=percent);
        }
        output.Position=0;
        if (output.Length!=file.Size || ClientRelease.Digest(output)!=file.Hash)
            throw new InvalidDataException("文件下载不完整或校验失败，已停止安装。");
    }
}
