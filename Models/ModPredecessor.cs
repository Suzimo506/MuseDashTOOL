using System.Text.Json.Serialization;

namespace MdModManager.Models;

public sealed record ModPredecessor(
    [property: JsonPropertyName("fileName")] string FileName,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("name")] string Name);
