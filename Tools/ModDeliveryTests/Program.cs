using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using MdModManager.Services;

// Offline: use the real transfer/verification code, never sign requests or spend a download grant.
byte[] content = "test mod"u8.ToArray();
string hash = Convert.ToHexStringLower(SHA256.HashData(content));
var link = new Uri("https://example.invalid/mod.dll?ticket=fixture");
HttpResponseMessage FileResponse(int code = 206, byte[]? bytes = null)
{
    var response = new HttpResponseMessage((HttpStatusCode)code) { Content = new ByteArrayContent(bytes ?? content) };
    if (code == 206) response.Content.Headers.ContentRange = new(0, content.Length - 1, content.Length);
    return response;
}

void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine("PASS " + name);
}
async Task Test(string name, Func<int,HttpResponseMessage> respond, int calls = 1, string? error = null, bool old = false)
{
    int sent = 0;
    using var http = new HttpClient(new Handler(r =>
    {
        if (r.RequestUri != link || r.Headers.Range?.ToString() != $"bytes=0-{content.Length-1}" ||
            r.Headers.Authorization != null || r.Headers.Contains("X-Zone-Sign")) throw new Exception("unsafe retry");
        return respond(++sent);
    }));
    var start = Stopwatch.GetTimestamp() - (old ? Stopwatch.Frequency * 18 : 0);
    try
    {
        var actual = await ModDelivery.FetchAsync(http,link,content.Length,hash,start,default);
        Check(error == null && actual.SequenceEqual(content) && sent == calls, name);
    }
    catch (InvalidDataException e) { Check(e.Message == error && sent == calls, name); }
}

await Test("206", _=> FileResponse());
await Test("200", _=> FileResponse(200));
await Test("chunked", _=> new(HttpStatusCode.OK){ Content = new UnknownLength(content) });
await Test("extra data", _=> new(HttpStatusCode.OK){ Content = new UnknownLength([..content,1]) }, error:"Mods_FileIncomplete");
await Test("truncated", _=> FileResponse(200,[1]), error:"Mods_FileIncomplete");
await Test("wrong range", _=> {var r=FileResponse();r.Content.Headers.ContentRange=new(1,content.Length,content.Length+1);return r;},error:"Mods_FileIncomplete");
await Test("hash mismatch", _=> FileResponse(206,new byte[content.Length]),error:"Mods_FileHash");
await Test("no redirect", _=> FileResponse(302),error:"Mods_FileStatus");
await Test("403", _=> FileResponse(403),error:"Mods_FileDenied");
await Test("429", _=> FileResponse(429),error:"Mods_FileStatus");
await Test("retry 502", n=> FileResponse(n==1?502:206),2);
await Test("retry disconnect", n=> n==1?throw new HttpRequestException():FileResponse(),2);
await Test("retry interrupted stream", n=> n==1?new(HttpStatusCode.OK){Content=new UnknownLength([1])}:FileResponse(),2);
await Test("retry once", _=> throw new HttpRequestException(),2,"Mods_FileNetwork");
await Test("do not retry stale link", _=> FileResponse(503),1,"Mods_FileStatus",true);

var whole = new byte[200000];
Random.Shared.NextBytes(whole);
var digest = Convert.ToHexStringLower(SHA256.HashData(whole));
byte[]? prefix = null;
using (var interrupted = new HttpClient(new Handler(_ => new(HttpStatusCode.OK){Content=new UnknownLength(whole[..80000])})))
{
    try { await ModDelivery.FetchAsync(interrupted,link,whole.Length,digest,Stopwatch.GetTimestamp(),default,null,x=>prefix=x); }
    catch (ModDelivery.Interrupted) { }
}
Check(prefix?.Length==80000,"retain only received bytes");
using (var resume = new HttpClient(new Handler(request =>
{
    Check(request.Headers.Range?.ToString()=="bytes=80000-199999","resume exact range");
    var response = FileResponse(206,whole[80000..]);
    response.Content.Headers.ContentRange = new(80000,199999,200000);
    return response;
})))
{
    var restored=await ModDelivery.FetchAsync(resume,link,whole.Length,digest,Stopwatch.GetTimestamp(),default,prefix);
    Check(restored.SequenceEqual(whole),"full hash after resume");
}
using (var ignored = new HttpClient(new Handler(_=>FileResponse(200,whole))))
{
    try { await ModDelivery.FetchAsync(ignored,link,whole.Length,digest,Stopwatch.GetTimestamp(),default,prefix); throw new Exception("accepted 200 for resume"); }
    catch(InvalidDataException) { Check(true,"reject ignored resume range"); }
}

var transfers = new ModTransfers();
int started = 0;
var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
async Task<ModTransfers.Result> Get(CancellationToken token)
{
    Interlocked.Increment(ref started);
    await ready.Task.WaitAsync(token);
    return new(content,1);
}
using var cancel = new CancellationTokenSource();
var first = transfers.RunAsync(hash,Get,cancel.Token);
var second = transfers.RunAsync(hash,Get,default);
var third = transfers.RunAsync("B",Get,default);
var fourth = transfers.RunAsync("C",Get,default);
Check(started == 2,"only two concurrent transfers");
cancel.Cancel();
try { await first; throw new Exception("ignored cancellation"); } catch(OperationCanceledException) {}
ready.SetResult();
await Task.WhenAll(second,third,fourth);
Check(started == 3 && second.Result.Bytes == content,"coalescing and independent cancellation");
int limited = 0;
for(int i=0;i<2;i++)
{
    try
    {
        await transfers.RunAsync("limited", _=> {limited++;throw new ModTransfers.Cooldown(new Exception("limited"),30);},default);
        throw new Exception("missed limit");
    }
    catch(InvalidDataException) {}
}
Check(limited==1,"rate limit prevents repeat authorization");

var dir = Directory.CreateTempSubdirectory("mdt-mod-tests-");
var path = Path.Combine(dir.FullName,"sample.dll");
try
{
    await ModDelivery.SaveAsync(path, content);
    if (OperatingSystem.IsWindows())
    {
        using (File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None))
        {
            try {await ModDelivery.SaveAsync(path,[1]); throw new Exception("unexpected overwrite");}
            catch(InvalidDataException) {}
        }
        Check(File.ReadAllBytes(path).SequenceEqual(content) && dir.GetFiles().Length==1,"locked original preserved");
    }
    await ModDelivery.SaveAsync(path,[1]);
    Check(File.ReadAllBytes(path).SequenceEqual(new byte[]{1}),"atomic replacement");
}
finally {File.Delete(path);dir.Delete();}

sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        => Task.FromResult(respond(request));
}
sealed class UnknownLength(byte[] bytes) : ByteArrayContent(bytes)
{
    protected override bool TryComputeLength(out long length) { length=0;return false; }
}
namespace MdModManager.Services
{
    static class TimingZoneService
    {
        public static string Website => throw new NotSupportedException();
        public static string CacheDir => throw new NotSupportedException();
        public static string CacheWrite(string path,byte[] bytes)=>throw new NotSupportedException();
    }
    static class TimingDevice { public static void Sign(HttpRequestMessage m,string route)=>throw new NotSupportedException(); }
    static class RuntimeLog { public static void Write(string source,string message,string op,int status=0){} }
    sealed class I18nService
    {
        public static I18nService Instance {get;} = new();
        public string this[string key] => key;
    }
}
