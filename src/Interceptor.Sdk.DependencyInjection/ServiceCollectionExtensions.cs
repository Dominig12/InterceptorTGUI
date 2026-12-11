using Microsoft.Extensions.DependencyInjection;
using Interceptor.Sdk;

namespace Interceptor.Sdk.DependencyInjection;

/// <summary>Registers a unified client with a dedicated loopback HTTP handler.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers InterceptorClient. Supply a ReadKey and optionally a distinct ActionKey; never an ingest or admin key.
    /// Use a CancellationToken for every operation, especially streaming subscriptions.
    /// </summary>
    public static IHttpClientBuilder AddInterceptorClient(this IServiceCollection services,
        Uri baseAddress, string readKey) => AddInterceptorClient(services, baseAddress, readKey, null);

    public static IHttpClientBuilder AddInterceptorClient(this IServiceCollection services,
        Uri baseAddress, string readKey, string? actionKey)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(baseAddress);
        ArgumentException.ThrowIfNullOrWhiteSpace(readKey);
        if (actionKey is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(actionKey);
            if (actionKey == readKey) throw new ArgumentException("ReadKey and ActionKey must differ.", nameof(actionKey));
        }
        if (!baseAddress.IsAbsoluteUri || !baseAddress.IsLoopback ||
            baseAddress.Scheme != Uri.UriSchemeHttp && baseAddress.Scheme != Uri.UriSchemeHttps ||
            baseAddress.UserInfo.Length != 0 || baseAddress.AbsolutePath != "/" ||
            baseAddress.Query.Length != 0 || baseAddress.Fragment.Length != 0)
            throw new ArgumentException("Expected a loopback service origin.", nameof(baseAddress));

        return services.AddHttpClient("InterceptorTGUI.ReadOnly", http =>
            {
                http.BaseAddress = baseAddress;
                // SSE is long-lived. Callers control deadlines and cancellation.
                http.Timeout = Timeout.InfiniteTimeSpan;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                UseCookies = false
            })
            .RedactLoggedHeaders(new[] { "Authorization" })
            .AddTypedClient<InterceptorClient>((http, _) => new InterceptorClient(http, readKey, actionKey));
    }
    public static IHttpClientBuilder AddInterceptorActionClient(this IServiceCollection services,
        Uri baseAddress,string actionKey)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(baseAddress);
        ArgumentException.ThrowIfNullOrWhiteSpace(actionKey);
        if (!baseAddress.IsAbsoluteUri || !baseAddress.IsLoopback ||
            baseAddress.Scheme != Uri.UriSchemeHttp && baseAddress.Scheme != Uri.UriSchemeHttps ||
            baseAddress.UserInfo.Length != 0 || baseAddress.AbsolutePath != "/" ||
            baseAddress.Query.Length != 0 || baseAddress.Fragment.Length != 0)
            throw new ArgumentException("Expected a loopback service origin.", nameof(baseAddress));
        return services.AddHttpClient("InterceptorTGUI.Actions",http=>
            {
                http.BaseAddress=baseAddress;
                http.Timeout=TimeSpan.FromSeconds(10);
            })
            .ConfigurePrimaryHttpMessageHandler(()=>new HttpClientHandler
            {
                AllowAutoRedirect=false,UseProxy=false,UseCookies=false
            })
            .RedactLoggedHeaders(new[]{"Authorization"})
            .AddTypedClient<InterceptorActionClient>((http,_)=>new InterceptorActionClient(http,actionKey));
    }
}
