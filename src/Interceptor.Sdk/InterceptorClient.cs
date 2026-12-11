using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Interceptor.Core;
using Interceptor.Core.Datasets;
using Interceptor.Core.Modules;

namespace Interceptor.Sdk;

public sealed class InterceptorClient
{
    private readonly HttpClient http;
    private readonly string key;
    private readonly InterceptorActionClient? actions;
    public bool CanSubmitActions => actions is not null;
    public InterceptorActionClient Actions => actions ??
        throw new InvalidOperationException("An ActionKey must be configured to use actions.");

    public InterceptorClient(HttpClient http, string readKey) : this(http, readKey, null) { }

    public InterceptorClient(HttpClient http, string readKey, string? actionKey)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(readKey);
        var uri = http.BaseAddress;
        if (uri is null || !uri.IsAbsoluteUri || !uri.IsLoopback ||
            (uri.Scheme != "http" && uri.Scheme != "https") || uri.UserInfo.Length != 0 ||
            uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new ArgumentException("Local service origin required.", nameof(http));
        this.http = http;
        key = readKey;
        if (actionKey is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(actionKey);
            if (actionKey == readKey) throw new ArgumentException("ReadKey and ActionKey must differ.", nameof(actionKey));
            actions = new InterceptorActionClient(http, actionKey);
        }
    }

    // Existing read and stream methods remain available directly on this client.
    public IAsyncEnumerable<Interceptor.Core.Actions.ActionReceipt> WatchActionAsync(Guid id,
        CancellationToken ct = default) => Actions.WatchAsync(id, ct);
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
    public async Task<CaptureHealth> GetSourceHealthAsync(CancellationToken ct = default)
    {
        using var request = Request("/api/v1/source-health");
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<CaptureHealth>(cancellationToken: ct)
            ?? throw new JsonException("Missing source health response");
    }

    public async Task<InterfaceCatalogEntry[]> GetCatalogAsync(CancellationToken ct = default)
    {
        using var request = Request("/api/v1/catalog");
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<InterfaceCatalogEntry[]>(cancellationToken: ct) ?? [];
    }

    public async Task<ModuleDescriptor[]> GetModuleCatalogAsync(CancellationToken ct=default)
    {
        using var request=Request("/api/v1/module-catalog");
        using var response=await http.SendAsync(request,ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ModuleDescriptor[]>(cancellationToken:ct) ?? [];
    }

    public async Task<DatasetDefinition[]> GetDatasetDefinitionsAsync(CancellationToken ct=default)
    {
        using var request=Request("/api/v1/datasets");
        using var response=await http.SendAsync(request,ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<DatasetDefinition[]>(cancellationToken:ct) ?? [];
    }

    private static string DatasetPath(string module,string name) =>
        "/api/v1/datasets/"+Uri.EscapeDataString(module)+"/"+Uri.EscapeDataString(name);

    public async Task<DatasetRecord<T>[]> GetDatasetAsync<T>(string module,string name,CancellationToken ct=default)
    {
        using var request=Request(DatasetPath(module,name));
        using var response=await http.SendAsync(request,ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<DatasetRecord<T>[]>(cancellationToken:ct) ?? [];
    }

    public async IAsyncEnumerable<DatasetFeedFrame<T>> SubscribeDatasetAsync<T>(string module,string name,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct=default)
    {
        using var request=Request(DatasetPath(module,name)+"/feed");
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
        response.EnsureSuccessStatusCode();
        using var reader=new StreamReader(await response.Content.ReadAsStreamAsync(ct));
        var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);
        while(await reader.ReadLineAsync(ct) is {} line)
            if(line.StartsWith("data: ",StringComparison.Ordinal))
                yield return JsonSerializer.Deserialize<DatasetFeedFrame<T>>(line[6..],options)
                    ?? throw new JsonException("Invalid dataset frame");
    }

    public async Task<DatasetRecord<T>[]> GetDatasetAsync<T>(DatasetKey<T> dataset,CancellationToken ct=default)
    {
        var records=await GetDatasetAsync<T>(dataset.Module,dataset.Name,ct);
        if(records.Any(r=>r.Module!=dataset.Module||r.Name!=dataset.Name||r.SchemaVersion!=dataset.SchemaVersion||r.Value is null))
            throw new InvalidDataException("Unexpected dataset schema.");
        return records;
    }

    /// <summary>Reconnects on transient transport failures. A disconnected frame invalidates
    /// the cache. Authentication errors and malformed data are not silently retried.</summary>
    public async IAsyncEnumerable<DatasetFeedFrame<T>> WatchDatasetAsync<T>(string module,string name,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct=default)
    {
        var delay=TimeSpan.FromMilliseconds(250);
        while(true)
        {
            ct.ThrowIfCancellationRequested();
            await using(var reader=SubscribeDatasetAsync<T>(module,name,ct).GetAsyncEnumerator(ct))
            {
                while(true)
                {
                    bool next;
                    try { next=await reader.MoveNextAsync(); }
                    catch(HttpRequestException ex) when(IsTransient(ex)){break;}
                    catch(IOException){break;}
                    catch(OperationCanceledException) when(!ct.IsCancellationRequested){break;}
                    if(!next)break;
                    var frame=reader.Current;
                    if(frame.Kind=="ready")delay=TimeSpan.FromMilliseconds(250);
                    yield return frame;
                }
            }
            ct.ThrowIfCancellationRequested();
            yield return new("disconnected",0);
            await Task.Delay(delay,ct);
            delay=TimeSpan.FromMilliseconds(Math.Min(8000,delay.TotalMilliseconds*2));
        }
    }

    public IAsyncEnumerable<DatasetFeedFrame<T>> WatchDatasetAsync<T>(DatasetKey<T> dataset,CancellationToken ct=default)
        =>WatchDatasetAsync<T>(dataset.Module,dataset.Name,ct);

    /// <summary>Automatic synchronization for one typed family. The returned view is
    /// invalidated on disconnect, and published only after a complete baseline.</summary>
    public async IAsyncEnumerable<DatasetCacheView<T>> WatchDatasetCacheAsync<T>(DatasetKey<T> dataset,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct=default)
    {
        var cache=new DatasetCache<T>(dataset);
        await foreach(var frame in WatchDatasetAsync(dataset,ct))
        {
            cache.Apply(frame);
            if(frame.Kind!="snapshot")yield return cache.Read();
        }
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

    public async IAsyncEnumerable<StateFeedFrame> ReadStateFeedAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        using var request = Request("/api/v1/state-feed");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        while (await reader.ReadLineAsync(ct) is { } line)
            if (line.StartsWith("data: ", StringComparison.Ordinal))
                yield return JsonSerializer.Deserialize<StateFeedFrame>(line[6..], options)
                    ?? throw new JsonException("Invalid state feed frame");
    }

    /// <summary>Reconnect on transient transport failures. A disconnected frame invalidates
    /// any consumer cache; the next reset/ready pair establishes a new baseline.</summary>
    public async IAsyncEnumerable<StateFeedFrame> WatchAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var delay = TimeSpan.FromMilliseconds(250);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            await using var reader = ReadStateFeedAsync(ct).GetAsyncEnumerator(ct);
            while (true)
            {
                bool hasNext;
                try { hasNext = await reader.MoveNextAsync(); }
                catch (HttpRequestException ex) when (IsTransient(ex)) { break; }
                catch (IOException) { break; }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { break; }
                if (!hasNext) break;
                var frame = reader.Current;
                if (frame.Kind == "ready") delay = TimeSpan.FromMilliseconds(250);
                yield return frame;
            }
            ct.ThrowIfCancellationRequested();
            yield return new StateFeedFrame("disconnected", 0);
            await Task.Delay(delay, ct);
            delay = TimeSpan.FromMilliseconds(Math.Min(8000, delay.TotalMilliseconds * 2));
        }
    }

    private static bool IsTransient(HttpRequestException ex) =>
        ex.StatusCode is null || (int)ex.StatusCode.Value is 408 or 429 || (int)ex.StatusCode.Value >= 500;
}
