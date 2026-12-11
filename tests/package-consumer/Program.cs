using System.Net;
using System.Text;
using Interceptor.Sdk;
using Interceptor.Sdk.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;

// This source is copied into a temporary project with ONLY NuGet PackageReference.
var services = new ServiceCollection();
services.AddInterceptorClient(new Uri("http://127.0.0.1:5000"),"synthetic-read-key")
    .ConfigurePrimaryHttpMessageHandler(() => new DemoHandler());
using var provider = services.BuildServiceProvider();
var client = provider.GetRequiredService<InterceptorClient>();
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
var values = await client.GetDatasetAsync(DatasetKeys.Techweb, timeout.Token);
if (values.Length != 1 || values[0].Value.Points?.Single().Points != 1234)
    throw new Exception("Packaged SDK returned an unexpected typed value.");
try
{
    new ServiceCollection().AddInterceptorClient(new Uri("https://example.com/"),"test");
    throw new Exception("Non-local endpoint was accepted.");
}
catch (ArgumentException) {}
Console.WriteLine("PASS independent NuGet consumer: DI, authorization and typed research data");

sealed class DemoHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        if (request.RequestUri?.AbsoluteUri != "http://127.0.0.1:5000/api/v1/datasets/research/techweb" ||
            request.Headers.Authorization?.Scheme != "Bearer" ||
            request.Headers.Authorization?.Parameter != "synthetic-read-key")
            throw new Exception("Unexpected SDK request");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
[{"module":"research","name":"techweb","schemaVersion":1,"identity":{"sourceId":"demo","sessionId":"s","streamId":"w"},"generation":1,"revision":1,"dataUpdatedAt":null,"value":{"organization":"Synthetic","locked":false,"points":[{"type":"General Research","points":1234,"pointsPerSecond":10}],"nodes":[]}}]
""",Encoding.UTF8,"application/json")
        });
    }
}
