using System.IO.Compression;
using MdModManager.Services;

internal static class LoaderBundle
{
    private const string Root = "MelonLoader/Dependencies/Il2CppAssemblyGenerator/";
    private const string Plugin = "Cpp2IL.Plugin.StrippedCodeRegSupport.dll";
    private const string Unity = "UnityDependencies_2019.4.41.zip";

    internal static Dictionary<string,string> Split(string source,string destination)
    {
        using var original = ZipFile.OpenRead(source);
        var groups = original.Entries.Where(e => e.Name.Length!=0).GroupBy(e => e.FullName switch
        {
            "winhttp.dll" => "entry",
            Root + Unity => "unity",
            Root + "Cpp2IL/Cpp2IL.exe" or Root + "Cpp2IL/Plugins/" + Plugin => "cpp2il",
            _ => "core"
        });
        var files = new Dictionary<string,string>();
        foreach (var group in groups)
        {
            var path = Path.Combine(destination,group.Key+".zip");
            using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var entry in group)
            {
                using var input = entry.Open();
                var part = archive.CreateEntry(entry.FullName,CompressionLevel.Optimal);
                part.LastWriteTime = new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
                using var output = part.Open();
                input.CopyTo(output);
            }
            files.Add(group.Key,path);
        }
        if (files.Count!=4) throw new InvalidDataException("Missing loader components");
        return files;
    }

    public static void Build(string source, string target)
    {
        byte[] Read(string name, string hash)
        {
            var data = File.ReadAllBytes(Path.Combine(source,name));
            if (ClientRelease.Digest(new MemoryStream(data))!=hash)
                throw new InvalidDataException($"Unexpected file: {name}");
            return data;
        }
        var loader = Read("MelonLoader.x64.zip","d9907a43f57b8301e5564273e06c143b2acff10df1dfa3722f07ef7ad628e9fc");
        var exe = Read("Cpp2IL.exe","07be5e3c2ccd6530f9e149d2811886fd82b5b76e33c8e550263e6215cd20fea5");
        var plugin = Read(Plugin,"1ad03d4a95bc6bb340c04c4a075bdd6029d17a0d59921f3ec9289dc9ab12c892");
        var unity = Read(Unity,"788f2b8070d319642eb9403baa94c30d1074b547cc29ee5e794c1de705cb49aa");
        using var file = new FileStream(target,FileMode.CreateNew,FileAccess.ReadWrite);
        file.Write(loader);
        using var archive = new ZipArchive(file,ZipArchiveMode.Update);
        Add(archive,Root+"Cpp2IL/Cpp2IL.exe",exe);
        Add(archive,Root+"Cpp2IL/Plugins/"+Plugin,plugin);
        Add(archive,Root+Unity,unity);
    }

    private static void Add(ZipArchive zip, string name, byte[] data)
    {
        if (zip.GetEntry(name)!=null) throw new InvalidDataException(name);
        var entry = zip.CreateEntry(name,CompressionLevel.Optimal);
        entry.LastWriteTime = new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
        using var output = entry.Open();
        output.Write(data);
    }
}
