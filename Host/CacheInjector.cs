using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Interceptor.Core;

namespace Interceptor.Host;

public sealed class CacheInjector(
    IConfiguration configuration, CacheCapturePolicy policy,
    ILogger<CacheInjector> logger, IHostApplicationLifetime lifetime, CaptureDiagnostics diagnostics) : BackgroundService
{
    private readonly Dictionary<string, (long Length, DateTime WriteTime)> checkedFiles =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> patchedFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> unsupportedFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly string exporter = LoadExporter();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!policy.Enabled || policy.Fields.Count == 0)
        {
            diagnostics.SetMode(!policy.Enabled ? "disabled" : "no_interfaces");
            logger.LogInformation("Cache injector inactive: enable it and configure allowed interface fields.");
            return;
        }
        if (!OperatingSystem.IsWindows())
        {
            diagnostics.SetMode("unsupported_platform");
            logger.LogInformation("DreamSeeker cache discovery is supported on Windows; use replay on this host.");
            return;
        }
        // Wait for Kestrel to be ready before modifying a page.
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        try
        {
            await started.Task.WaitAsync(stoppingToken);
            diagnostics.SetMode("scanning");
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            do
            {
                var start = Stopwatch.GetTimestamp();
                try { diagnostics.RecordScan(Scan()); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    diagnostics.RecordScan(new(0, 0, 0, 0, 0, 0, 1, 0,
                        Stopwatch.GetElapsedTime(start).TotalMilliseconds));
                    logger.LogWarning("Cache discovery failed ({Type})", ex.GetType().Name);
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            diagnostics.SetMode("stopped");
            foreach (var path in patchedFiles)
            {
                try { Restore(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { logger.LogDebug("Cache restore could not complete for {File}", Path.GetFileName(path)); }
            }
        }
    }

    private CacheScanSummary Scan()
    {
        var started = Stopwatch.GetTimestamp();
        int processes = 0, directories = 0, candidates = 0, compatible = 0, unsupported = 0, skipped = 0, errors = 0, modified = 0;
        var config = configuration.GetSection("Interceptor:Cache");
        var root = config["Root"];
        if (string.IsNullOrWhiteSpace(root))
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "BYOND", "cache");
        var port = configuration.GetValue("Interceptor:Port", 5000);
        var live = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcessesByName("dreamseeker"))
        {
            using (process)
            {
                try
                {
                    if (process.HasExited) continue;
                    processes++;
                    var session = policy.InstanceId + "-" + process.Id + "-" + process.StartTime.ToUniversalTime().Ticks;
                    var folder = Path.Combine(root, "tmp" + process.Id);
                    if (!Directory.Exists(folder)) continue;
                    if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) { skipped++; continue; }
                    directories++;
                    var settings = JsonSerializer.Serialize(new
                    {
                        endpoint = $"http://127.0.0.1:{port}/api/v1/capture",
                        key = policy.Key, session, fields = policy.Fields, actions = policy.ActionsEnabled
                    });
                    var script = exporter.Replace("/*__INTERCEPTOR_CONFIG__*/null", settings, StringComparison.Ordinal);
                    foreach (var path in Directory.EnumerateFiles(folder, "tgui-window-*.html", SearchOption.TopDirectoryOnly))
                    {
                        live.Add(path);
                        candidates++;
                        try
                        {
                            switch (Patch(path, script))
                            {
                                case FileOutcome.Modified: compatible++; modified++; break;
                                case FileOutcome.Compatible: compatible++; break;
                                case FileOutcome.Unsupported: unsupported++; break;
                                default: skipped++; break;
                            }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        { errors++; logger.LogDebug("Cache file busy: {File}", Path.GetFileName(path)); }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
                { errors++; logger.LogDebug("DreamSeeker cache scan skipped: {Reason}", ex.GetType().Name); }
            }
        }
        foreach (var path in checkedFiles.Keys.Where(p => !live.Contains(p)).ToArray()) checkedFiles.Remove(path);
        unsupportedFiles.RemoveWhere(p => !live.Contains(p));
        patchedFiles.RemoveWhere(p => !File.Exists(p));
        return new(processes, directories, candidates, compatible, unsupported, skipped, errors, modified,
            Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    private enum FileOutcome { Compatible, Modified, Unsupported, Skipped }

    private FileOutcome Patch(string path, string script)
    {
        var info = new FileInfo(path);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length > 4 * 1024 * 1024) return FileOutcome.Skipped;
        var signature = (info.Length, info.LastWriteTimeUtc);
        if (checkedFiles.TryGetValue(path, out var previous) && previous == signature) return unsupportedFiles.Contains(path) ? FileOutcome.Unsupported : FileOutcome.Compatible;
        var content = File.ReadAllText(path);
        if (!CachePatch.TryPatch(content, script, out var patched, out var profile))
        {
            checkedFiles[path] = signature;
            if (unsupportedFiles.Add(path))
                logger.LogWarning("Unsupported TGUI cache template: {File}", Path.GetFileName(path));
            return FileOutcome.Unsupported;
        }
        unsupportedFiles.Remove(path);
        var changed = patched != content;
        if (changed)
        {
            ReplaceIfUnchanged(path, content, patched);
            logger.LogInformation("Patched TGUI cache {File} ({Profile})", Path.GetFileName(path), profile);
        }
        patchedFiles.Add(path);
        info.Refresh();
        checkedFiles[path] = (info.Length, info.LastWriteTimeUtc);
        return changed ? FileOutcome.Modified : FileOutcome.Compatible;
    }

    private static void Restore(string path)
    {
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return;
        var content = File.ReadAllText(path);
        if (CachePatch.TryRemove(content, out var clean) && clean != content)
            ReplaceIfUnchanged(path, content, clean);
    }

    private static void ReplaceIfUnchanged(string path, string original, string replacement)
    {
        var temp = Path.Combine(Path.GetDirectoryName(path)!, ".interceptor-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temp, replacement, new UTF8Encoding(false));
            // Do not knowingly replace a regenerated cache file.
            if (File.ReadAllText(path) != original) throw new IOException("Cache changed during patch");
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static string LoadExporter()
    {
        using var stream = typeof(CacheInjector).Assembly.GetManifestResourceStream("InterceptorTGUI.CacheExporter.js")
            ?? throw new InvalidOperationException("Embedded cache exporter missing");
        using var reader = new StreamReader(stream);
        using var actions = typeof(CacheInjector).Assembly.GetManifestResourceStream("InterceptorTGUI.CacheActions.js")
            ?? throw new InvalidOperationException("Embedded action adapter missing");
        using var actionReader = new StreamReader(actions);
        return reader.ReadToEnd().Replace("/*__INTERCEPTOR_ACTION_ADAPTER__*/null",actionReader.ReadToEnd().Trim(),StringComparison.Ordinal);
    }
}

public sealed class CaptureExpiry(StateStore store) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        while (await timer.WaitForNextTickAsync(stoppingToken))
            store.ExpireSource(CacheCapturePolicy.SourceId, TimeSpan.FromSeconds(60), TimeSpan.FromMinutes(3));
    }
}
