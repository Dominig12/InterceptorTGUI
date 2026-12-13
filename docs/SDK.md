# InterceptorTGUI SDK

Read-only typed client for an independently running InterceptorTGUI host. Target: .NET 10. The host must be running on the same machine; the SDK does not start BYOND, inject files, or send game actions.

## Installation from CI or a local feed

Download the `InterceptorTGUI-NuGet` artifact from a successful GitHub Actions run. Extract all .nupkg files into a directory. CI artifacts remain available independently of registry publication. Use the actual version in the filenames (standalone verification builds use 0.0.<run-number>-preview.<attempt>; published releases use the configured major.minor series).

```powershell
dotnet nuget add source "C:\NuGet\InterceptorTGUI" --name InterceptorLocal
dotnet add package InterceptorTGUI.Sdk --version <version>
```

The Core package is a transitive dependency; keep it in the same feed. For ASP.NET Core / Generic Host, install `InterceptorTGUI.Sdk.DependencyInjection` instead (it pulls SDK and Core). The optional DI package uses Microsoft.Extensions.Http.

To build locally: `./tools/pack-sdk.ps1`. Output: artifacts/nuget/1.0.0. Use a distinct -Version for changed builds. No license is declared by this packaging configuration; consult the repository owner before redistribution.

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

## Automated releases

Every push to master runs `publish-sdk.yml`. It calculates a stable version from `.github/release-version-prefix.txt` (major.minor) and the workflow run number minus `.github/release-first-run.txt` (patch). The 1.0 series starts at run 13 with 1.0.0. The reusable Build and verify workflow tests the host, SDK, NuGet packages and Windows distribution before any publishing. After successful verification, NuGet.org receives all three packages using Trusted Publishing and GitHub Releases receives the self-contained Windows x64 ZIP, SHA-256 checksum, and matching NuGet packages. The ZIP also contains the SDK packages. Ordinary pull requests and standalone Build and verify runs create test artifacts, not releases. GitHub Packages is no longer an automatic target; NuGet.org is the canonical SDK registry.

The Trusted Publishing policy remains:

| Field | Value |
| --- | --- |
| Package owner | 1DarkWater1 |
| CI/CD provider | GitHub Actions |
| Repository owner | Dominig12 |
| Repository | InterceptorTGUI |
| Workflow file | publish-sdk.yml |
| Environment | nuget |
| Scope | Push new packages and package versions |

The exact permitted package IDs are InterceptorTGUI.Core, InterceptorTGUI.Sdk and InterceptorTGUI.Sdk.DependencyInjection. No permanent API key is needed. The GitHub environment should allow master. Required reviewers, if configured, will pause automatic publication. GitHub Releases are created only after NuGet push succeeds; registries do not offer a shared atomic transaction, so an interrupted push can leave a partial version. Retry failed jobs within the same workflow run after resolving external failures; the version stays fixed. NuGet publication checks each package version before push, skips versions already present, and handles concurrent 409 conflicts with --skip-duplicate. A new run creates a new version. A workflow code fix requires a new run because GitHub reruns use the old commit. Stable releases install without a prerelease flag.

Install a version actually listed on NuGet.org, for example:

```powershell
dotnet add package InterceptorTGUI.Sdk
dotnet add package InterceptorTGUI.Sdk.DependencyInjection
```

Package visibility, licensing and trusted policies remain owner-controlled.

## Optional input client

The unified InterceptorClient exposes queries, subscriptions and Actions using a single HttpClient. Configure a distinct optional ActionKey via AddInterceptorClient(uri, readKey, actionKey). Typed TelescienceActions methods work directly on InterceptorClient. Legacy standalone InterceptorActionClient and DI registration remain available for compatibility. See [action API](https://github.com/Dominig12/InterceptorTGUI/blob/master/docs/ACTIONS.md) for local opt-in, supported operations and receipt semantics. A dispatched receipt is not game-server success.

## Games datasets

Use DatasetKeys.Tetris and DatasetKeys.ProblemComputer with the existing GetDatasetAsync/WatchDatasetAsync methods. See [games integration](GAMES.md) for limitations and supported actions.
