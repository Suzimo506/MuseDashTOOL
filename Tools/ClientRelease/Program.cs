using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using MdModManager.Services;

if (args.Length < 3)
    throw new ArgumentException("baseline <setup-folder> <1.6.0.exe> <out> | loader <previous.json> <sources> <out> | parts <previous.json> <loader.zip> <out> | next <previous.json> <old.exe> <new.exe> <out> | test <old.exe> <new.exe>");
static string Hash(string path) { using var input = File.OpenRead(path); return ClientRelease.Digest(input); }
static string VersionOf(string path)
{
    var v = FileVersionInfo.GetVersionInfo(path);
    if (v.OriginalFilename != "MuseDashTOOL.dll" && v.InternalName != "MuseDashTOOL.dll" && v.ProductName != "MuseDashTOOL")
        throw new InvalidDataException("Expected a MuseDashTOOL single-file publish.");
    return $"{v.FileMajorPart}.{v.FileMinorPart}.{v.FileBuildPart}";
}
static ClientFile Asset(string kind,string file,string version) => new(kind,Hash(file),new FileInfo(file).Length,version);
var test = args[0]=="test";
var dir = test ? Directory.CreateTempSubdirectory("mdt-delta-test-").FullName : Directory.CreateDirectory(args[^1]).FullName;
ClientRelease release;
if (args[0]=="baseline" && args.Length==4)
{
    if (VersionOf(args[2])!="1.6.0") throw new InvalidDataException("Expected version 1.6.0.");
    ClientFile Setup(string kind,string name,string version)
    {
        var output=Path.Combine(dir,name);
        File.Copy(Path.Combine(args[1],name),output);
        return Asset(kind,output,version);
    }
    var loader = Setup("melonloader","melonloader.zip","0.7.5");
    if (loader.Hash!="d9907a43f57b8301e5564273e06c143b2acff10df1dfa3722f07ef7ad628e9fc")
        throw new InvalidDataException("Expected official MelonLoader.x64.zip v0.7.5.");
    release = new(1,"1.6.0",Hash(args[2]),[
        loader,Setup("bettermd","bettermd.zip","1.3.12"),
        Setup("runtime","runtime.exe","6.0.36")],[]);
}
else if (args[0]=="loader" && args.Length==4)
{
    var previous = ClientRelease.Verify(File.ReadAllBytes(args[1]));
    var original = previous.Setup.Single(x => x.Kind=="melonloader");
    if (original.Version!="0.7.5") throw new InvalidDataException("Expected loader 0.7.5.");
    var output = Path.Combine(dir,"melonloader.zip");
    LoaderBundle.Build(args[2],output);
    var loader = Asset("melonloader",output,original.Version);
    release = previous with { Setup = previous.Setup.Select(x => x==original ? loader : x).ToArray(), LoaderParts=null };
    Console.WriteLine($"{loader.Hash} {loader.Size}");
}
else if (args[0]=="parts" && args.Length==4)
{
    var previous = ClientRelease.Verify(File.ReadAllBytes(args[1]));
    var loader = previous.Setup.Single(x=>x.Kind=="melonloader");
    if (loader.Version!="0.7.5" || loader.Hash!=Hash(args[2])) throw new InvalidDataException("Incorrect original bundle.");
    var files = LoaderBundle.Split(args[2],dir);
    release = previous with { LoaderParts = files.ToDictionary(x=>x.Key,x=>Asset("melonloader",x.Value,loader.Version)) };
    foreach (var part in release.LoaderParts) Console.WriteLine($"{part.Key} {part.Value.Size}");
}
else if (test || (args[0]=="next" && args.Length==5))
{
    string old = args[test?1:2], next = args[test?2:3];
    var previous = test ? null : ClientRelease.Verify(File.ReadAllBytes(args[1]));
    var version = test ? "test" : VersionOf(next);
    var from = Hash(old);
    if (previous!=null && (previous.Target!=from || VersionOf(old)!=previous.Version ||
        Version.Parse(version)<=Version.Parse(previous.Version))) throw new InvalidDataException("Incorrect base or version.");
    var file = Path.Combine(dir,"update.mdt");
    MakePatch(File.ReadAllBytes(old),File.ReadAllBytes(next),file);
    var step = new ClientDelta(from,Hash(next),new FileInfo(next).Length,Asset("updates",file,version));
    var check = Path.Combine(dir,Guid.NewGuid()+".verified");
    try { ClientRelease.Apply(old,file,check,step,default); }
    finally { File.Delete(check); }
    Console.WriteLine($"Verified {step.Target}   {step.Patch.Size:N0} / {step.Length:N0} bytes");
    if (test) { File.Delete(file); Directory.Delete(dir); return; }
    if (step.Patch.Size>=step.Length) throw new InvalidDataException("Patch is not smaller than the new build.");
    release = previous! with { Version=version,Target=step.Target,Updates=[..previous.Updates,step] };
}
else throw new ArgumentException("Invalid publish arguments.");
using var publisher = new ECDsaCng(CngKey.Open("MuseDashTOOL.Publisher.v1"));
var payload = JsonSerializer.SerializeToUtf8Bytes(release);
var signed = JsonSerializer.SerializeToUtf8Bytes(new ClientRelease.Envelope(payload,publisher.SignData(payload,HashAlgorithmName.SHA256)));
ClientRelease.Verify(signed);
using var manifest = new FileStream(Path.Combine(dir,"client.json"),FileMode.CreateNew);
manifest.Write(signed);
Console.WriteLine($"{release.Version} {release.Target}");

static void MakePatch(byte[] basis,byte[] next,string file)
{
    // Index 4 KiB anchors. Scan by byte until a run matches, then extend it in both directions.
    const int block=4096;
    static ulong Anchor(byte[] data,int pos) => BitConverter.ToUInt64(data,pos) ^
        BitConverter.ToUInt64(data,pos+127)*31 ^ BitConverter.ToUInt64(data,pos+block-8)*131;
    var index = new Dictionary<ulong,int>();
    for (int p=0;p<=basis.Length-block;p+=block) index.TryAdd(Anchor(basis,p),p);
    using var output = new FileStream(file,FileMode.CreateNew);
    using var compressed = new BrotliStream(output,CompressionLevel.Optimal);
    using var writer = new BinaryWriter(compressed);
    int literal=0;
    void FlushTo(int pos)
    {
        if (pos<=literal) return;
        writer.Write(-1L);writer.Write(pos-literal);writer.Write(next,literal,pos-literal);
    }
    for (int p=0;p<=next.Length-block;)
    {
        if (!index.TryGetValue(Anchor(next,p),out var src) ||
            !basis.AsSpan(src,block).SequenceEqual(next.AsSpan(p,block))) { p++;continue; }
        int end=p+block, limit=Math.Min(next.Length-p,basis.Length-src)+p;
        while (end<limit && basis[src+(end-p)]==next[end]) end++;
        while (p>literal && src>0 && basis[src-1]==next[p-1]) { p--;src--; }
        FlushTo(p);
        writer.Write((long)src);writer.Write(end-p);
        literal=p=end;
    }
    FlushTo(next.Length);
}
