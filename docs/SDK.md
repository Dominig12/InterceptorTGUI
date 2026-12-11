# InterceptorTGUI SDK

Read-only typed client for an independently running InterceptorTGUI host. Target: .NET 10. The host must be running on the same machine; the SDK does not start BYOND, inject files, or send game actions.

## Installation from CI or a local feed

Download the `InterceptorTGUI-NuGet` artifact from a successful GitHub Actions run. Extract all .nupkg files into a directory. CI artifacts remain available independently of registry publication. Use the actual version in the filenames (the CI version is 0.1.0-preview.<run-id>.<attempt>).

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

## Registry publication

The Publish SDK workflow builds and verifies the explicit release version in `.github/sdk-release-version.txt`. A push changing that file on master publishes to GitHub Packages. Alternatively, run Publish SDK manually from master and select github or nuget.org. The three release packages share one version; ordinary CI builds remain separate prerelease artifacts. Publishing uses immutable versions, without silently skipping duplicates. If publication fails partway through, inspect the published versions and use a new version for a fresh complete release.

### GitHub Packages

The workflow authenticates with its repository GITHUB_TOKEN (packages: write). New packages may be private by default. In the account's Packages settings, review visibility and grant consuming repositories access where necessary. To restore locally, create a classic GitHub PAT with read:packages and the required package access. Never commit it.

```powershell
dotnet nuget add source "https://nuget.pkg.github.com/Dominig12/index.json" --name InterceptorGitHub --username YOUR_GITHUB_USERNAME --password $env:GITHUB_PACKAGES_TOKEN
dotnet add package InterceptorTGUI.Sdk --version 0.1.0-preview.1
```

On Windows the NuGet CLI can encrypt stored credentials for the current machine/account. On other platforms use an appropriate credential provider or environment-backed NuGet configuration. Keep nuget.org enabled for standard Microsoft dependencies; source mapping for InterceptorTGUI.* is recommended. GitHub's NuGet registry requires authentication even for public packages.

### NuGet.org

Review package ID ownership and license/redistribution terms. Configure a GitHub Actions environment named `nuget` in the repository settings, preferably restricting deployment branches to master. On NuGet.org, signed in as 1DarkWater1, create a Trusted Publishing policy with these values:

| Field | Value |
| --- | --- |
| Policy name | InterceptorTGUI SDK |
| Package owner | 1DarkWater1 |
| CI/CD provider | GitHub Actions |
| Repository owner | Dominig12 |
| Repository | InterceptorTGUI |
| Workflow file | publish-sdk.yml |
| Environment | nuget |
| Scope | Push new packages and package versions |

Enter the following exact package IDs, one per line:

```text
InterceptorTGUI.Core
InterceptorTGUI.Sdk
InterceptorTGUI.Sdk.DependencyInjection
```

Run Publish SDK on master with registry nuget.org. The dedicated publish-nuget job uses `id-token: write` and `NuGet/login@v1` to obtain a short-lived push key after build verification, without storing a long-lived API key. GitHub Packages publication remains independent. After successful indexing:

```powershell
dotnet add package InterceptorTGUI.Sdk --version 0.1.0-preview.1
```

The version and registry must actually be published before installation is possible. Public visibility, NuGet.org trusted policies, and GitHub environment settings are owner-controlled; the workflow does not modify account settings or assign a license.
