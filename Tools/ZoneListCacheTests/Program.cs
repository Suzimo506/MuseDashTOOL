using System.Text.Json;
using MdModManager.Services;

void Check(bool ok,string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine("PASS "+name);
}

int calls = 0;
JsonElement Page(int n,int length = 0) => JsonSerializer.SerializeToElement(new { charts = new[] { n }, note = new string('x',length) });
Task<JsonElement> Get(string key,ZoneList kind=ZoneList.Assets,bool refresh=false,int length=0) =>
    ZoneListCache.ReadAsync(kind,key,"charts",_ => Task.FromResult(Page(++calls,length)),default,refresh);
int Value(JsonElement page) => page.GetProperty("charts")[0].GetInt32();

var first = await Get("1");
Check(Value(await Get("1"))==Value(first) && calls==1,"warm read");
await Get("2");
await Get("1",ZoneList.Favorites);
Check(calls==3,"page and resource isolation");
ZoneListCache.Clear(ZoneList.Favorites);
await Get("1");
await Get("1",ZoneList.Favorites);
Check(calls==4,"selective invalidation");
await Get("1",refresh:true);
Check(calls==5,"explicit refresh");
TimingUploadPage.SessionVersion++;
await Get("1");
Check(calls==6,"account isolation");

var source = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
using var leaving = new CancellationTokenSource();
var a = ZoneListCache.ReadAsync(ZoneList.Assets,"join","charts",_=>source.Task,leaving.Token);
var b = Get("join");
leaving.Cancel();
source.SetResult(Page(321));
try { await a; throw new Exception("cancellation"); } catch (OperationCanceledException) { }
Check(Value(await b)==321 && calls==6,"concurrent readers and independent cancellation");

source = new(TaskCreationOptions.RunContinuationsAsynchronously);
var stale = ZoneListCache.ReadAsync(ZoneList.Assets,"edit","charts",_=>source.Task,default);
ZoneListCache.Clear(ZoneList.Assets);
var after = await Get("edit");
source.SetResult(Page(123));
await stale;
Check(Value(await Get("edit"))==Value(after),"late response cannot overwrite an edit");

source = new(TaskCreationOptions.RunContinuationsAsynchronously);
var previous = ZoneListCache.ReadAsync(ZoneList.Assets,"session","charts",_=>source.Task,default);
TimingUploadPage.SessionVersion++;
source.SetResult(Page(456));
try { await previous; throw new Exception("stale session"); } catch (OperationCanceledException) { }
Check(Value(await Get("session"))!=456,"late response after account switch");
try
{
    await ZoneListCache.ReadAsync(ZoneList.Assets,"fail","charts",_=>throw new IOException(),default);
    throw new Exception("expected failure");
}
catch (IOException) { }
Check(Value(await Get("fail"))>0,"retry failed read");
await ZoneListCache.ReadAsync(ZoneList.Assets,"wrong","charts",_=>Task.FromResult(JsonSerializer.SerializeToElement(new {error=true})),default);
Check(Value(await Get("wrong"))>0,"invalid shape ignored");
var oversized = await Get("large",length:550000);
Check(Value(await Get("large"))!=Value(oversized),"oversize bypass");
ZoneListCache.Clear();
var oldest = await Get("0");
for (int i=1;i<=32;i++) await Get(i.ToString());
Check(Value(await Get("0"))!=Value(oldest),"entry cap");
ZoneListCache.Clear();
oldest = await Get("0",length:480000);
for (int i=1;i<=9;i++) await Get(i.ToString(),length:480000);
Check(Value(await Get("0"))!=Value(oldest),"payload cap");
var shortLived = await Get("pending",ZoneList.Packs);
await Task.Delay(15100);
Check(Value(await Get("pending",ZoneList.Packs))!=Value(shortLived),"review status expiry");

namespace MdModManager.Services
{
    internal static class TimingUploadPage { internal static int SessionVersion; }
}
