# InterceptorTGUI SDK

Read-only typed client for an independently running InterceptorTGUI host. Target: .NET 10. The host must be running on the same machine; the SDK does not start BYOND, inject files, or send game actions.

## Installation from CI or a local feed

Download the `InterceptorTGUI-NuGet` artifact from a successful GitHub Actions run. Extract all .nupkg files into a directory. The packages are not published to nuget.org. Use the actual version in the filenames (the CI version is 0.1.0-preview.<run-id>.<attempt>).

```powershell
dotnet nuget add source "C:\NuGet\InterceptorTGUI" --name InterceptorLocal
dotnet add package InterceptorTGUI.Sdk --version <version>
```

The Core package is a transitive dependency; keep it in the same feed. For ASP.NET Core / Generic Host, install `InterceptorTGUI.Sdk.DependencyInjection` instead (it pulls SDK and Core). The optional DI package uses Microsoft.Extensions.Http.

To build locally: `./tools/pack-sdk.ps1`. Output: artifacts/nuget/0.1.0-preview.1. Use a distinct -Version for changed builds. No license is declared by this packaging configuration; consult the repository owner before redistribution.

## Standalone client

```csharp
using Interceptor.Sdk;

var readKey = Environment.GetEnvironmentVariable("Interceptor__ReadKey")
    ?? throw new InvalidOperationException("Set Interceptor__ReadKey.");
using var http = new HttpClient(new HttpClientHandler
{
    AllowAutoRedirect = false,
    UseProxy = false,
    UseCookies = false
})
{
    BaseAddress = new Uri("http://127.0.0.1:5000"),
    Timeout = Timeout.InfiniteTimeSpan
};
var client = new InterceptorClient(http, readKey);
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
var readings = await client.GetDatasetAsync(DatasetKeys.Techweb, deadline.Token);
foreach (var reading in readings)
    foreach (var point in reading.Value.Points ?? [])
        Console.WriteLine($"{point.Type}: {point.Points}");
```

## ASP.NET Core

```csharp
using Interceptor.Sdk.DependencyInjection;

builder.Services.AddInterceptorClient(
    new Uri("http://127.0.0.1:5000"),
    builder.Configuration["Interceptor:ReadKey"]
        ?? throw new InvalidOperationException("Missing ReadKey"));
```

Inject InterceptorClient into application services. This is a typed HttpClient registration, not a singleton. For long-lived subscriptions resolve a client for the lifetime of the consumer. Use caller-controlled cancellation and deadlines. Do not log or publish the read key. No admin/ingest credentials required.

## Streaming

```csharp
await foreach (var view in client.WatchDatasetCacheAsync(DatasetKeys.Techweb, stoppingToken))
{
    if (!view.IsSynchronized)
    {
        // Clear displayed live state.
        continue;
    }
    foreach (var record in view.Records)
        Console.WriteLine(record.Value.Organization);
}
```

WatchDatasetCacheAsync handles transient reconnects and baseline synchronization. Use each complete view to replace the application state, including empty views and removals. Unknown values are null. Several windows can represent the same network; do not sum them automatically. The source only provides explicitly enabled, authorized open-interface data. Use the server's /api/v1/datasets and /api/v1/openapi.json endpoints for discovery.

Package IDs: InterceptorTGUI.Sdk, InterceptorTGUI.Core, InterceptorTGUI.Sdk.DependencyInjection. Namespaces remain Interceptor.Sdk and Interceptor.Core.Datasets. Unity and older .NET targets are not supported by these packages; use HTTP/SSE directly.
