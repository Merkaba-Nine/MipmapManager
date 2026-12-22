using SPTarkov.Server.Core.Models.Spt.Mod;
using Range = SemanticVersioning.Range;
using Version = SemanticVersioning.Version;

namespace MipmapManager.Server;

public record ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "com.merkabanine.mipmapmanager";
    public string Name { get; init; } = "MipmapManager";
    public string Author { get; init; } = "MerkabaNine";
    public List<string>? Contributors { get; init; }
    public Version Version { get; init; } = new("2.1.2");
    public Range SptVersion { get; init; } = new("~4.1.0");
    public bool HasPrepatcher { get; init; } = false;
    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, Range>? ModDependencies { get; init; }
    public string? Url { get; init; } = "https://github.com/Merkaba-Nine/MipmapManager";
    public string License { get; init; } = "MIT";
}
