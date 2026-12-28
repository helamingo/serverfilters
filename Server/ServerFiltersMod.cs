using GameServer.Modding;

namespace ServerFilters;

/// <summary>Entry point for the Server Filters mod (skeleton; server/client sync to follow).</summary>
public sealed class ServerFiltersMod : IMod
{
    public void Load(IModContext mod) => mod.Log($"{mod.Manifest.Id} {mod.Manifest.Version} loaded");
}
