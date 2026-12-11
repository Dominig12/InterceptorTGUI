using System.Net;
using System.Runtime.CompilerServices;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Interceptor.Core.Actions;

namespace Interceptor.Sdk;

/// <summary>Action operations exposed through InterceptorClient.Actions (also usable standalone for compatibility). Requires the explicitly provisioned ActionKey.
/// Never automatically retries a game command.</summary>
public sealed class InterceptorActionClient
{
    private readonly HttpClient http;
    private readonly string key;

    public InterceptorActionClient(HttpClient http,string actionKey)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(actionKey);
        var uri=http.BaseAddress;
        if(uri is null||!uri.IsAbsoluteUri||!uri.IsLoopback||
            uri.Scheme!="http"&&uri.Scheme!="https"||uri.UserInfo.Length!=0||
            uri.AbsolutePath!="/"||uri.Query.Length!=0||uri.Fragment.Length!=0)
            throw new ArgumentException("Local service origin required.",nameof(http));
        this.http=http;key=actionKey;
    }

    private HttpRequestMessage Request(HttpMethod method,string path)
    {
        var request=new HttpRequestMessage(method,path);
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);
        return request;
    }
    public async Task<ActionDefinition[]> GetCatalogAsync(CancellationToken ct=default)
    {
        using var request=Request(HttpMethod.Get,"/api/v1/actions/catalog");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        using var response=await http.SendAsync(request,deadline.Token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ActionDefinition[]>(cancellationToken:deadline.Token)??[];
    }
    public async Task<ActionTarget[]> GetTargetsAsync(CancellationToken ct=default)
    {
        using var request=Request(HttpMethod.Get,"/api/v1/actions/targets");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        using var response=await http.SendAsync(request,deadline.Token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ActionTarget[]>(cancellationToken:deadline.Token)??[];
    }
    public async Task<ActionReceipt> SubmitAsync(ActionRequest command,CancellationToken ct=default)
    {
        using var request=Request(HttpMethod.Post,"/api/v1/actions");
        request.Content=JsonContent.Create(command);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        using var response=await http.SendAsync(request,deadline.Token);
        if(response.StatusCode!=HttpStatusCode.Conflict)response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ActionReceipt>(cancellationToken:deadline.Token)
            ??throw new JsonException("Missing action receipt.");
    }
    public Task<ActionReceipt> SubmitAsync(ActionTarget target,string action,object? parameters=null,
        CancellationToken ct=default)
        =>SubmitAsync(new ActionRequest(Guid.NewGuid(),target.Identity,target.Generation,action,
            JsonSerializer.SerializeToElement(parameters??new{})),ct);

    public async Task<ActionReceipt?> GetAsync(Guid id,CancellationToken ct=default)
    {
        using var request=Request(HttpMethod.Get,"/api/v1/actions/"+id.ToString("D"));
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        using var response=await http.SendAsync(request,deadline.Token);
        if(response.StatusCode==HttpStatusCode.NotFound)return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ActionReceipt>(cancellationToken:deadline.Token)
            ??throw new JsonException("Missing action receipt.");
    }
    public async IAsyncEnumerable<ActionReceipt> WatchAsync(Guid id,
        [EnumeratorCancellation] CancellationToken ct=default)
    {
        using var request=Request(HttpMethod.Get,"/api/v1/actions/"+id.ToString("D")+"/feed");
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
        response.EnsureSuccessStatusCode();
        using var reader=new StreamReader(await response.Content.ReadAsStreamAsync(ct));
        var json=new JsonSerializerOptions(JsonSerializerDefaults.Web);
        while(await reader.ReadLineAsync(ct) is {} line)
        {
            if(!line.StartsWith("data: ",StringComparison.Ordinal))continue;
            var receipt=JsonSerializer.Deserialize<ActionReceipt>(line[6..],json)
                ??throw new JsonException("Missing action receipt.");
            if(receipt.Id!=id)throw new JsonException("Mismatched action receipt ID.");
            yield return receipt;
            if(receipt.State is not ("queued" or "delivered"))yield break;
        }
    }

    public async Task<ActionReceipt> ExecuteAsync(ActionTarget target,string action,object? parameters=null,
        CancellationToken ct=default)
        =>await WaitAsync(await SubmitAsync(target,action,parameters,ct),ct);

    public async Task<ActionReceipt> WaitAsync(ActionReceipt receipt,CancellationToken ct=default)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            if(receipt.State is not ("queued" or "delivered"))return receipt;
            try
            {
                await foreach(var update in WatchAsync(receipt.Id,deadline.Token))
                {
                    receipt=update;
                    if(receipt.State is not ("queued" or "delivered"))return receipt;
                }
            }
            catch(HttpRequestException ex) when(ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed ||
                ex.StatusCode is null || (int)ex.StatusCode.Value>=500) { }
            catch(IOException) { }
            // Older hosts or interrupted streams: reconcile by ID, never resubmit.
            while(receipt.State is "queued" or "delivered")
            {
                await Task.Delay(250,deadline.Token);
                receipt=await GetAsync(receipt.Id,deadline.Token) ??
                    (receipt with{State="unknown",Detail="Receipt no longer available."});
            }
            return receipt;
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested)
        {
            return receipt with{State="unknown",Detail="Client wait timed out; reconcile game state."};
        }
    }
}
