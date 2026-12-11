using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Interceptor.Core;

namespace Interceptor.Sdk;

public sealed class InterceptorClient
{
    private readonly HttpClient http;
    private readonly string key;
    public InterceptorClient(HttpClient http, string readKey)
    {
        this.http = http;
        key = readKey;
        if (http.BaseAddress is not { IsLoopback: true }) throw new ArgumentException("Local service URI required");
    }
    private HttpRequestMessage Request(string route)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, route);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return request;
    }
    public async Task<InterfaceSnapshot[]> GetInterfacesAsync(CancellationToken ct = default)
    {
        using var request = Request("/api/v1/interfaces");
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<InterfaceSnapshot[]>(cancellationToken: ct) ?? [];
    }
    public async Task<Dataset[]> GetDatasetsAsync(string module, CancellationToken ct = default)
    {
        using var request = Request("/api/v1/modules/" + Uri.EscapeDataString(module) + "/datasets");
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<Dataset[]>(cancellationToken: ct) ?? [];
    }
    public async IAsyncEnumerable<InterfaceSnapshot> SubscribeAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        using var request = Request("/api/v1/events");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        while (await reader.ReadLineAsync(ct) is { } line)
            if (line.StartsWith("data: ", StringComparison.Ordinal))
                yield return JsonSerializer.Deserialize<InterfaceSnapshot>(line[6..], options)
                    ?? throw new JsonException("Invalid event");
    }
}

