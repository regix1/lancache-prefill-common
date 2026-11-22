using System.Collections.Generic;

#nullable enable

namespace LancachePrefill.Common;

public sealed record RunOptions
{
    public IReadOnlyList<string>? AppIds { get; init; }
    public string Selection { get; init; } = "selected";
    public bool Force { get; init; }
    public IReadOnlyList<string> OperatingSystems { get; init; } = Array.Empty<string>();
    public int MaxConcurrency { get; init; }
    public int? TopCount { get; init; }
    public IReadOnlyList<string> CachedDepots { get; init; } = Array.Empty<string>();
    public IReadOnlyList<CachedAppInput> CachedApps { get; init; } = Array.Empty<CachedAppInput>();
}

public sealed record CachedAppInput
{
    public required string AppId { get; init; }
    public string? Revision { get; init; }

    // A blank version is unknown, never proof that the app is current.
    public static bool IsCached(IReadOnlyList<CachedAppInput> cachedApps, string appId, string revision)
        => !string.IsNullOrWhiteSpace(revision)
            && cachedApps.Any(app => string.Equals(app.AppId, appId, StringComparison.OrdinalIgnoreCase)
                && StringComparer.Ordinal.Equals(app.Revision, revision));

    // A manager request carries the list the run decides from, empty included; only a request from an
    // older manager has no list, and then the container's own markers decide.
    public static bool IsUpToDateForStatus(IReadOnlyList<CachedAppInput>? cachedApps, string appId,
        string currentVersion, bool locallyUpToDate)
        => cachedApps is null ? locallyUpToDate : IsCached(cachedApps, appId, currentVersion);
}

public sealed record OperationPage(
    RunSnapshot Operation,
    RunOptions Options,
    bool SelectionResolved,
    int TotalItems,
    IReadOnlyList<RunItemSnapshot> Items,
    int? NextOffset);
