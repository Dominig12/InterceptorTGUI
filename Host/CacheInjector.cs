using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Interceptor.Core;

namespace Interceptor.Host;

public sealed class CacheInjector(
    IConfiguration configuration, CacheCapturePolicy policy,
    ILogger<CacheInjector> logger, IHostApplicationLifetime lifetime) : BackgroundService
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
            logger.LogInformation("Cache injector inactive: enable it and configure allowed interface fields.");
            return;
        }
        if (!OperatingSystem.IsWindows())
        {
            logger.LogInformation("DreamSeeker cache discovery is supported on Windows; use replay on this host.");
            return;
        }
        // Wait for Kestrel to be ready before modifying a page.
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        try
        {
            await started.Task.WaitAsync(stoppingToken);
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            do { Scan(); } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            foreach (var path in patchedFiles)
            {
                try { Restore(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { logger.LogDebug("Cache restore could not complete for {File}", Path.GetFileName(path)); }
            }
        }
    }

    private void Scan()
    {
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
                    var session = policy.InstanceId + "-" + process.Id + "-" + process.StartTime.ToUniversalTime().Ticks;
                    var folder = Path.Combine(root, "tmp" + process.Id);
                    if (!Directory.Exists(folder)) continue;
                    if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) continue;
                    var settings = JsonSerializer.Serialize(new
                    {
                        endpoint = $"http://127.0.0.1:{port}/api/v1/capture",
                        key = policy.Key, session, fields = policy.Fields
                    });
                    var script = exporter.Replace("/*__INTERCEPTOR_CONFIG__*/null", settings, StringComparison.Ordinal);
                    foreach (var path in Directory.EnumerateFiles(folder, "tgui-window-*.html", SearchOption.TopDirectoryOnly))
                    {
                        live.Add(path);
                        try { Patch(path, script); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        { logger.LogDebug("Cache file busy: {File}", Path.GetFileName(path)); }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
                { logger.LogDebug("DreamSeeker cache scan skipped: {Reason}", ex.GetType().Name); }
            }
        }
        foreach (var path in checkedFiles.Keys.Where(p => !live.Contains(p)).ToArray()) checkedFiles.Remove(path);
        unsupportedFiles.RemoveWhere(p => !live.Contains(p));
        patchedFiles.RemoveWhere(p => !File.Exists(p));
    }

    private void Patch(string path, string script)
    {
        var info = new FileInfo(path);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length > 4 * 1024 * 1024) return;
        var signature = (info.Length, info.LastWriteTimeUtc);
        if (checkedFiles.TryGetValue(path, out var previous) && previous == signature) return;
        var content = File.ReadAllText(path);
        if (!CachePatch.TryPatch(content, script, out var patched, out var profile))
        {
            checkedFiles[path] = signature;
            if (unsupportedFiles.Add(path))
                logger.LogWarning("Unsupported TGUI cache template: {File}", Path.GetFileName(path));
            return;
        }
        if (patched != content)
        {
            ReplaceIfUnchanged(path, content, patched);
            logger.LogInformation("Patched TGUI cache {File} ({Profile})", Path.GetFileName(path), profile);
        }
        patchedFiles.Add(path);
        info.Refresh();
        checkedFiles[path] = (info.Length, info.LastWriteTimeUtc);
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
        return reader.ReadToEnd();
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
