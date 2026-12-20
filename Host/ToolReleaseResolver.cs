using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Interceptor.Host;

internal sealed record ToolRelease(Version Version, string Tag, string Url, string? Digest, bool Sidecar);

/// <summary>Finds releases of the fixed first-party tools. The public GitHub
/// API can be rate-limited independently of browser/release asset access.
/// The fallback resolves only a stable tag in the same repository and requires
/// both the expected archive and checksum asset; installation still hashes it.</summary>
internal sealed class ToolReleaseResolver(HttpClient api, HttpClient redirects)
{
    private static readonly TimeSpan LookupTimeout = TimeSpan.FromSeconds(8);
    private static readonly Regex StableTag = new(@"^v\d+\.\d+\.\d+$", RegexOptions.CultureInvariant);
    private static readonly Regex Sha256 = new(@"^sha256:[a-fA-F0-9]{64}$", RegexOptions.CultureInvariant);

    public async Task<ToolRelease> FindAsync(string repository, bool preview, CancellationToken ct)
    {
        if (!Regex.IsMatch(repository, @"^[A-Za-z0-9_-]+$"))
            throw new ArgumentException("Invalid tool repository.", nameof(repository));

        string apiError;
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            limit.CancelAfter(LookupTimeout);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get,
                    $"https://api.github.com/repos/Dominig12/{repository}/releases?per_page=100");
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                using var response = await api.SendAsync(request, limit.Token);
                if (response.IsSuccessStatusCode)
                {
                    using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(limit.Token));
                    if (Select(repository, preview, document.RootElement) is { } release)
                        return release;
                    apiError = "API не вернул совместимый релиз с SHA-256";
                }
                else apiError = response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests
                    ? $"GitHub API ограничил запросы (HTTP {(int)response.StatusCode})"
                    : $"GitHub API вернул HTTP {(int)response.StatusCode}";
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            { apiError = "GitHub API не ответил вовремя"; }
            catch (HttpRequestException)
            { apiError = "GitHub API недоступен"; }
            catch (JsonException)
            { apiError = "GitHub API вернул некорректный ответ"; }
            catch (IOException)
            { apiError = "Не удалось прочитать ответ GitHub API"; }
        }

        ct.ThrowIfCancellationRequested();
        using var fallbackLimit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        fallbackLimit.CancelAfter(LookupTimeout);
        try
        {
            return await FindStableRedirectAsync(repository, fallbackLimit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException($"{apiError}; резервная проверка github.com не ответила вовремя.");
        }
        catch (HttpRequestException)
        {
            throw new InvalidOperationException($"{apiError}; github.com недоступен. Проверьте подключение к GitHub.");
        }
        catch (IOException)
        {
            throw new InvalidOperationException($"{apiError}; не удалось проверить резервный релиз.");
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException($"{apiError}; {ex.Message}");
        }
    }

    internal static ToolRelease? Select(string repository, bool preview, JsonElement releases)
    {
        if (releases.ValueKind != JsonValueKind.Array) return null;
        ToolRelease? best = null;
        var name = repository + "-win-x64.zip";
        foreach (var item in releases.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("tag_name", out var tagElement) ||
                tagElement.ValueKind != JsonValueKind.String ||
                !item.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False ||
                !item.TryGetProperty("prerelease", out var pre) || pre.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                (pre.ValueKind == JsonValueKind.True && !preview) ||
                !item.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                continue;
            var tag = tagElement.GetString()!;
            if (!TryVersion(tag, out var version)) continue;
            var named = assets.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.Object &&
                a.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String).ToArray();
            var matches = named.Where(a => a.GetProperty("name").GetString() == name).ToArray();
            if (matches.Length != 1) continue;
            string? digest = matches[0].TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
            if (digest is not null && !Sha256.IsMatch(digest)) continue;
            bool sidecar = named.Any(a => a.GetProperty("name").GetString() == name + ".sha256");
            if (digest is null && !sidecar) continue;
            if (best is null || version > best.Version)
                best = new(version, tag, AssetUrl(repository, tag), digest, sidecar);
        }
        return best;
    }

    private async Task<ToolRelease> FindStableRedirectAsync(string repository, CancellationToken ct)
    {
        var latest = new Uri($"https://github.com/Dominig12/{repository}/releases/latest");
        using var request = new HttpRequestMessage(HttpMethod.Get, latest);
        using var response = await redirects.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        // No redirect is followed by this client. Accept only the exact stable tag
        // URL for the requested repo, never an arbitrary redirect or login page.
        var location = ResolveLocation(latest, response);
        string prefix = $"/Dominig12/{repository}/releases/tag/";
        if (!IsGitHub(location) || !location!.AbsolutePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !TryVersion(location.AbsolutePath[prefix.Length..], out var version))
            throw new InvalidOperationException("не удалось определить стабильный тег github.com/releases/latest.");
        var tag = location.AbsolutePath[prefix.Length..];
        var url = AssetUrl(repository, tag);
        // Verify existence without downloading the potentially large archive.
        if (!await HasAssetAsync(url, ct) || !await HasAssetAsync(url + ".sha256", ct))
            throw new InvalidOperationException($"релиз {tag} не содержит ожидаемый ZIP и файл SHA-256.");
        return new(version, tag, url, null, true);
    }

    private async Task<bool> HasAssetAsync(string url, CancellationToken ct)
    {
        var uri = new Uri(url);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        using var response = await redirects.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.IsSuccessStatusCode)
            return response.Content.Headers.ContentType?.MediaType is not "text/html";
        var location = ResolveLocation(uri, response);
        return location is { Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0 } &&
            (location.Host.Equals("release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
             location.Host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
             location.Host.Equals("github-releases.githubusercontent.com", StringComparison.OrdinalIgnoreCase));
    }

    private static Uri? ResolveLocation(Uri request, HttpResponseMessage response)
    {
        if ((int)response.StatusCode is < 300 or >= 400 || response.Headers.Location is not { } location)
            return null;
        return location.IsAbsoluteUri ? location : new Uri(request, location);
    }

    private static bool IsGitHub(Uri? uri) =>
        uri is { Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0, Query.Length: 0, Fragment.Length: 0 } &&
        uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase);

    private static bool TryVersion(string tag, out Version version)
    {
        version = new Version(0, 0, 0);
        if (!StableTag.IsMatch(tag) || !Version.TryParse(tag[1..], out var parsed) || parsed.Build < 0 || parsed.Revision != -1)
            return false;
        version = parsed;
        return true;
    }

    private static string AssetUrl(string repository, string tag) =>
        $"https://github.com/Dominig12/{repository}/releases/download/{tag}/{repository}-win-x64.zip";
}
