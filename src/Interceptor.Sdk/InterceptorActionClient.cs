using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Interceptor.Core.Actions;

namespace Interceptor.Sdk;

/// <summary>Separate write-capable client. Requires the explicitly provisioned ActionKey.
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
        using var response=await http.SendAsync(request,ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ActionDefinition[]>(cancellationToken:ct)??[];
    }
    public async Task<ActionTarget[]> GetTargetsAsync(CancellationToken ct=default)
    {
        using var request=Request(HttpMethod.Get,"/api/v1/actions/targets");
        using var response=await http.SendAsync(request,ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ActionTarget[]>(cancellationToken:ct)??[];
    }
    public async Task<ActionReceipt> SubmitAsync(ActionRequest command,CancellationToken ct=default)
    {
        using var request=Request(HttpMethod.Post,"/api/v1/actions");
        request.Content=JsonContent.Create(command);
        using var response=await http.SendAsync(request,ct);
        if(response.StatusCode!=HttpStatusCode.Conflict)response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ActionReceipt>(cancellationToken:ct)
            ??throw new JsonException("Missing action receipt.");
    }
    public Task<ActionReceipt> SubmitAsync(ActionTarget target,string action,object? parameters=null,
        CancellationToken ct=default)
        =>SubmitAsync(new ActionRequest(Guid.NewGuid(),target.Identity,target.Generation,action,
            JsonSerializer.SerializeToElement(parameters??new{})),ct);

    public async Task<ActionReceipt?> GetAsync(Guid id,CancellationToken ct=default)
    {
        using var request=Request(HttpMethod.Get,"/api/v1/actions/"+id.ToString("D"));
        using var response=await http.SendAsync(request,ct);
        if(response.StatusCode==HttpStatusCode.NotFound)return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ActionReceipt>(cancellationToken:ct)
            ??throw new JsonException("Missing action receipt.");
    }
    public async Task<ActionReceipt> WaitAsync(ActionReceipt receipt,CancellationToken ct=default)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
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
