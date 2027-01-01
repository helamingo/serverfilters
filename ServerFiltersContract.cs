namespace LocalExile.Mods.ServerFilters;

/// <summary>Shared wire protocol for the server and LECE client halves of <c>serverfilters</c>.</summary>
public static class ServerFiltersProtocol
{
    public const string ModId = "serverfilters";
    public const string Channel = "serverfilters";
    public const int ProtocolVersion = 1;

    /// <summary>File name prefix used for managed server filter files in the user's filter folder.</summary>
    public const string FilterFilePrefix = "LocalExile Server - ";

    /// <summary>Largest accepted filter text (bytes, UTF-8).</summary>
    public const int MaxFilterBytes = 2 * 1024 * 1024;

    /// <summary>
    /// Largest reassembled bridge message. A max-size filter can expand up to 6x in JSON escaping
    /// (<c>\u00XX</c> for control characters); reserve extra room for envelope and catalog overhead.
    /// </summary>
    public const int MaxBridgeMessageBytes = MaxFilterBytes * 6 + 1024 * 1024;

    // Server -> Client message types
    public const string MsgCatalog = "Catalog";
    public const string MsgSubscriptions = "Subscriptions";
    public const string MsgFilterContent = "FilterContent";
    public const string MsgSyncStatus = "SyncStatus";
    public const string MsgOpenPanel = "OpenPanel";
    public const string MsgCursor = "Cursor";
    public const string MsgCustomizations = "Customizations";
    public const string MsgPresets = "Presets";

    // Client -> Server message types
    public const string MsgRequestSync = "RequestSync";
    public const string MsgRequestFilter = "RequestFilter";
    public const string MsgFollow = "Follow";
    public const string MsgUnfollow = "Unfollow";
    public const string MsgRequestCustomizations = "RequestCustomizations";
    public const string MsgSaveCustomizations = "SaveCustomizations";
    public const string MsgDeleteCustomizations = "DeleteCustomizations";

    /// <summary>Largest accepted per-account customization JSON payload.</summary>
    public const int MaxCustomizationsBytes = 256 * 1024;

    /// <summary>Valid filter id: starts alphanumeric, then ASCII letters, digits, '.', '_' or '-'.</summary>
    public static bool IsValidId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 64) return false;
        char first = id[0];
        if (!char.IsAsciiLetterOrDigit(first)) return false;
        foreach (char c in id)
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')) return false;
        return !id.Contains("..", StringComparison.Ordinal);
    }
}

/// <summary>One filter as advertised by the server catalog.</summary>
public sealed record FilterSummary(
    string Id,
    string Name,
    string Description,
    string Version,
    string Sha256,
    int Size,
    List<string>? Tags = null);

public sealed record CatalogSnapshot(List<FilterSummary> Filters);

public sealed record SubscriptionState(List<string> FilterIds);

public sealed record FilterContent(
    string Id,
    string Name,
    string Version,
    string Sha256,
    string Content);

public sealed record FilterRequest(string Id);

public sealed record FollowRequest(string FilterId);

public sealed record UnfollowRequest(string FilterId);

public sealed record RequestSync();

public sealed record SyncStatus(string Message, bool Ok = true);

public sealed record OpenPanel();

/// <summary>Active cursor art base name from the player's equipped Cursor cosmetic, or empty for the config
/// cursor.</summary>
public sealed record CursorState(string Art);

public sealed record RequestCustomizations();

public sealed record SaveCustomizationsRequest(string Json);

public sealed record DeleteCustomizationsRequest();

/// <summary>Server-stored per-account customizations JSON; null when none saved, Error explains failures.</summary>
public sealed record CustomizationsSnapshot(string? Json, string? Error = null);

/// <summary>One shared quick-rule template published by the server (rule text uses quick-rule syntax).</summary>
public sealed record QuickPreset(string Name, string Rule);

public sealed record PresetSnapshot(List<QuickPreset> Presets);
