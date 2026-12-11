using System.Security.Cryptography;
using System.Text.Json;

namespace Interceptor.Core;

public sealed record ManagedSettings(int Port, bool CacheEnabled, string[] AuthorizedInterfaces,
    string[] EnabledInterfaces, bool ActionsEnabled = false);
public sealed record SettingsUpdate(string Revision, int Port, bool CacheEnabled, string[] EnabledInterfaces);
public sealed record SettingsDocument(string Revision, ManagedSettings Settings);
public sealed record SettingsWriteResult(string Outcome, SettingsDocument? Document = null, string? Detail = null);

/// <summary>Single-host settings store. Authorization scope is provisioned locally;
/// an API update may only select a subset of that scope. No credentials in this file.</summary>
public sealed class ManagedSettingsStore(string path, InterfaceRegistry registry)
{
    private readonly object gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    { WriteIndented = true };

    public SettingsDocument Read()
    {
        lock (gate) return ReadLocked();
    }

    private SettingsDocument ReadLocked()
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > 65536) throw new InvalidDataException("Managed settings missing or too large.");
        var bytes = File.ReadAllBytes(path);
        var settings = JsonSerializer.Deserialize<ManagedSettings>(bytes, JsonOptions)
            ?? throw new InvalidDataException("Missing settings document.");
        var error = Validate(settings);
        if (error is not null) throw new InvalidDataException(error);
        return new(Convert.ToHexString(SHA256.HashData(bytes)), settings);
    }

    public string? Validate(ManagedSettings settings)
    {
        if (settings.ActionsEnabled && !settings.CacheEnabled) return "Actions require cache capture.";
        if (settings.Port is < 1024 or > 65535) return "Port must be between 1024 and 65535.";
        if (settings.AuthorizedInterfaces is null || settings.EnabledInterfaces is null ||
            settings.AuthorizedInterfaces.Length > 128 || settings.EnabledInterfaces.Length > 128)
            return "Invalid interface list.";
        if (settings.AuthorizedInterfaces.Any(x => string.IsNullOrWhiteSpace(x) || registry.Find(x) is null))
            return "Unknown authorized interface.";
        var authorized = settings.AuthorizedInterfaces.ToHashSet(StringComparer.Ordinal);
        var enabled = settings.EnabledInterfaces.ToHashSet(StringComparer.Ordinal);
        if (authorized.Count != settings.AuthorizedInterfaces.Length || enabled.Count != settings.EnabledInterfaces.Length ||
            settings.EnabledInterfaces.Any(x => x is null || !authorized.Contains(x)))
            return "Enabled interfaces must be a unique subset of the local authorization scope.";
        return null;
    }

    public SettingsWriteResult Update(SettingsUpdate update)
    {
        lock (gate)
        {
            var current = ReadLocked();
            if (!string.Equals(update.Revision, current.Revision, StringComparison.Ordinal))
                return new("conflict", current, "Settings changed; reload before saving.");
            var next = current.Settings with
            {
                Port = update.Port, CacheEnabled = update.CacheEnabled,
                EnabledInterfaces = update.EnabledInterfaces
            };
            var error = Validate(next);
            if (error is not null) return new("invalid", Detail: error);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(next, JsonOptions);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes);
                    stream.Flush(flushToDisk: true);
                }
                // Refuse to knowingly overwrite a locally edited file.
                if (ReadLocked().Revision != current.Revision)
                    return new("conflict", ReadLocked(), "Settings changed; reload before saving.");
                File.Move(temporary, path, overwrite: true);
                return new("saved", new(Convert.ToHexString(SHA256.HashData(bytes)), next));
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }

    public static bool Same(ManagedSettings a, ManagedSettings b) =>
        a.Port == b.Port && a.CacheEnabled == b.CacheEnabled && a.ActionsEnabled == b.ActionsEnabled &&
        a.AuthorizedInterfaces.ToHashSet(StringComparer.Ordinal).SetEquals(b.AuthorizedInterfaces) &&
        a.EnabledInterfaces.ToHashSet(StringComparer.Ordinal).SetEquals(b.EnabledInterfaces);
}
