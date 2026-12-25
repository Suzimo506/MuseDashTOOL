using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace MdModManager.Services;

// Shared by the chooser and the isolated server-side verifier. Never load a submitted assembly.
internal static class ModVersionReader
{
    public static string? Read(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata || pe.PEHeaders.IsDll == false) return null;
            var reader = pe.GetMetadataReader();
            if (!reader.IsAssembly) return null;
            string? version = null;
            foreach (var handle in reader.GetAssemblyDefinition().GetCustomAttributes())
            {
                var attribute = reader.GetCustomAttribute(handle);
                if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
                var ctor = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
                if (ctor.Parent.Kind != HandleKind.TypeReference || !reader.StringComparer.Equals(ctor.Name, ".ctor")) continue;
                var type = reader.GetTypeReference((TypeReferenceHandle)ctor.Parent);
                if (!reader.StringComparer.Equals(type.Namespace, "MelonLoader") ||
                    !reader.StringComparer.Equals(type.Name, "MelonInfoAttribute") &&
                    !reader.StringComparer.Equals(type.Name, "MelonModInfoAttribute")) continue;
                if (version != null || type.ResolutionScope.Kind != HandleKind.AssemblyReference ||
                    !reader.StringComparer.Equals(reader.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name, "MelonLoader"))
                    return null;
                // MelonInfo(Type entryPoint, string name, string version, string author, ...)
                var blob = reader.GetBlobReader(attribute.Value);
                if (blob.Length > 65536 || blob.ReadUInt16() != 1 ||
                    string.IsNullOrWhiteSpace(blob.ReadSerializedString()) || string.IsNullOrWhiteSpace(blob.ReadSerializedString()))
                    return null;
                var text = blob.ReadSerializedString()?.Trim();
                if (string.IsNullOrEmpty(text)) return null;
                if (text[0] is 'v' or 'V') text = text[1..];
                var parts = text.Split('.');
                if (parts.Length is < 2 or > 4 ||
                    parts.Any(part => part.Length is < 1 or > 5 || !part.All(char.IsAsciiDigit))) return null;
                version = text;
            }
            return version;
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or ArgumentException or
            InvalidOperationException or OverflowException or IndexOutOfRangeException)
        {
            return null;
        }
    }
}
