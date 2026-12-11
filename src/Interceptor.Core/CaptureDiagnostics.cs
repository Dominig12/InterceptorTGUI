namespace Interceptor.Core;

public sealed record CacheScanSummary(int Processes, int CacheDirectories, int CandidateFiles,
    int CompatibleFiles, int UnsupportedFiles, int SkippedFiles, int Errors,
    int ModifiedFiles, double DurationMs);

public sealed record CaptureHealth(string DiscoveryStatus, string TrafficStatus,
    DateTimeOffset? LastScanAt, CacheScanSummary? LastScan,
    long Scans, long ModifiedFiles, long ScanErrors, long Posts, long Preflights,
    long Accepted, long Rejected, DateTimeOffset? LastPostAt, DateTimeOffset? LastAcceptedAt,
    DateTimeOffset? LastRejectedAt, int? LastPostStatus,
    IReadOnlyDictionary<string, long> HttpOutcomes);

/// <summary>Bounded aggregate diagnostics; never stores URLs, origins, keys, filenames or payloads.</summary>
public sealed class CaptureDiagnostics(TimeProvider? timeProvider = null)
{
    private readonly object gate = new();
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private readonly Dictionary<string, long> outcomes = new(StringComparer.Ordinal);
    private string mode = "starting";
    private CacheScanSummary? scan;
    private DateTimeOffset? lastScan, lastPost, lastAccepted, lastRejected;
    private int? lastStatus;
    private long scans, modified, scanErrors, posts, preflights, accepted, rejected;

    public void SetMode(string value)
    {
        if (value is not ("starting" or "scanning" or "disabled" or "no_interfaces" or "unsupported_platform" or "stopped"))
            throw new ArgumentOutOfRangeException(nameof(value));
        lock (gate) mode = value;
    }

    public void RecordScan(CacheScanSummary value)
    {
        lock (gate)
        {
            scan = value;
            lastScan = clock.GetUtcNow();
            scans++;
            modified += value.ModifiedFiles;
            scanErrors += value.Errors;
        }
    }

    public void RecordHttp(bool isPost, bool isPreflight, int statusCode)
    {
        if (!isPost && !isPreflight) return;
        lock (gate)
        {
            var category = statusCode switch
            {
                200 => "200", 204 => "204", 400 => "400", 401 => "401",
                403 => "403", 404 => "404", 409 => "409", 413 => "413",
                429 => "429", >= 500 => "5xx", _ => "other"
            };
            var key = (isPost ? "POST " : "OPTIONS ") + category;
            outcomes[key] = outcomes.GetValueOrDefault(key) + 1;
            if (isPreflight) { preflights++; return; }
            posts++;
            lastPost = clock.GetUtcNow();
            lastStatus = statusCode;
            if (statusCode is >= 200 and < 300) { accepted++; lastAccepted = lastPost; }
            else { rejected++; lastRejected = lastPost; }
        }
    }

    public CaptureHealth Read()
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            var discovery = mode != "scanning" ? mode :
                scan is null ? "awaiting_scan" :
                now - lastScan!.Value > TimeSpan.FromSeconds(10) ? "scan_stale" :
                scan.Errors > 0 ? "scan_degraded" :
                scan.Processes == 0 ? "waiting_for_client" :
                scan.CacheDirectories == 0 ? "waiting_for_cache" :
                scan.CandidateFiles == 0 ? "waiting_for_windows" :
                scan.CompatibleFiles > 0 ? "compatible_windows" :
                scan.UnsupportedFiles > 0 ? "unsupported_templates" : "skipped_windows";

            var traffic = lastPost is null ? (preflights > 0 ? "preflight_only" : "awaiting_post") :
                now - lastPost.Value > TimeSpan.FromSeconds(60) ? "stale" :
                lastStatus is >= 200 and < 300 ? "receiving" : "rejected";
            return new(discovery, traffic, lastScan, scan, scans, modified, scanErrors,
                posts, preflights, accepted, rejected, lastPost, lastAccepted, lastRejected, lastStatus,
                new Dictionary<string, long>(outcomes));
        }
    }
}
