# InterceptorTGUI — local TGUI integration

A local aggregation host for explicitly authorized client-side exports, synthetic recordings and optional allowlisted interface actions. No server permission bypass. On Windows the service can automatically modify compatible local DreamSeeker cache HTML to export explicitly authorized interface fields. Enable only on servers where this integration is permitted.

## Quick installation (Windows x64, no .NET SDK)

Open PowerShell in an **empty directory where you want the service installed**. The following command installs the latest stable GitHub Release directly into that directory, verifies its SHA-256 and file manifest, configures the service, exports keys locally, and starts the console launcher.

Enable capture and actions only for interfaces and servers where you have explicit permission. The example authorizes GPS and Telescience; change the list as needed.

```powershell
$installer = Join-Path ([IO.Path]::GetTempPath()) ("InterceptorTGUI-install-" + [Guid]::NewGuid().ToString("N") + ".ps1")
try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -UseBasicParsing -ErrorAction Stop -Uri "https://raw.githubusercontent.com/Dominig12/InterceptorTGUI/master/tools/install.ps1" -OutFile $installer
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File $installer -Interfaces "Gps,Telesci" -EnableActions -Start
    if ($LASTEXITCODE -ne 0) { throw "InterceptorTGUI installation failed." }
} finally {
    Remove-Item -LiteralPath $installer -ErrorAction SilentlyContinue
}
```

Omit -Start to install without launching, omit -EnableActions for read-only mode, or add -Port 5050 to use another loopback port. The bootstrap script is downloaded from this repository; review it before execution if required by your environment. The execution policy override applies only to the launched PowerShell process. Releases are unsigned; the checksum detects corruption, not authenticity independent of GitHub.

After installation, double-click these files in the current directory:

| File | Purpose |
| --- | --- |
| Start.cmd | Start the host in a console; Ctrl+C stops it |
| Tray.cmd | Open the tray manager; select Start service |
| Update.cmd | Update the distribution while the host and tray are stopped |
| Export-Keys.cmd | Refresh keys.txt from current Windows DPAPI settings |
| keys.txt | Private BaseAddress, ReadKey, ActionKey, IngestKey and AdminKey |

The export is plaintext but its Windows file ACL is restricted to the installing account. Never commit or share the whole file. Give normal SDK applications only ReadKey and, when needed and authorized, ActionKey. IngestKey is for trusted producers; AdminKey is for management. The action key is empty in read-only mode. The service stores its encrypted credentials and settings in app/data inside this installation. Each new installation generates independent keys. Only one host/launcher should run at a time; stop the other host and close its tray first.

The root contains only Start.cmd, Tray.cmd, Update.cmd, Export-Keys.cmd, keys.txt and the app directory. All binaries, scripts, SDK packages and recorder files live in app; configuration and DPAPI keys live in app/data. Updates modify app distribution files, not app/data or the root launchers. The installer refuses nonempty directories. For an existing flat installation, stop the host and tray, keep the old directory as a backup, and run the bootstrap from a new empty directory. To retain old DPAPI keys from LocalAppData, add -ImportLegacyKeys to the bootstrap invocation (same Windows user and machine); new settings still come from the specified options. Old flat installs remain compatible until migrated. The new layout requires a release containing tools/instance.ps1 (1.0.2 or newer).

## Run from source (.NET 10 SDK, PowerShell)

```powershell
$env:Interceptor__IngestKey = [Guid]::NewGuid().ToString("N")
$env:Interceptor__ReadKey = [Guid]::NewGuid().ToString("N")
$env:Interceptor__AllowedInterfaces__0 = "Gps"
dotnet run --project InterceptorTGUI.csproj --no-launch-profile
```

Open http://127.0.0.1:5000/ and enter the read key. The enabled cache injector starts automatically after Kestrel is ready when at least one authorized interface has a field policy. In another terminal, set the same ingest key and run `./tools/replay.ps1`. The two keys are separate and must be at least 32 characters; there are no default keys. Only loopback is bound, cross-origin browser requests are rejected. Enable additional interfaces only when explicitly authorized by the server/operator.

## DreamSeeker cache source

- Default path: Documents/BYOND/cache/tmp{processId}/tgui-window-*.html. Override the parent directory using Interceptor__Cache__Root.
- Detects all DreamSeeker processes once per second; checks cache changes, patches only a recognized template, replaces its own old markers and restores the original text at normal shutdown when possible.
- BlueMoon 516 profile uses the incoming-message observer present in tgui/public/tgui.html. Legacy profile recognizes the original Byond.parseJson declaration. Unknown templates remain unchanged. No browser settings, CSP or server-side code are modified.
- The script is read-only and sends allowlisted interface state to /api/v1/capture over IPv4 loopback. An ephemeral write-only key is used for this route; reader and general ingest keys are never placed in the cache. Local browser origins (including file/null if enabled) are allowed only on capture; other API routes remain restricted. Disable file origins with Interceptor__Cache__AllowFileOrigin=false.
- Export fields default to the explicitly selected supported interfaces (see Host/CacheCapturePolicy.cs). Add authorized fields for a new interface through Interceptor__Cache__Fields__InterfaceName__0, etc. Client identifiers, credentials and shared state are not exported by the cache source.
- A per-page stream sends initial reset, merged updates, suspension and heartbeat; stale capture streams are closed after 60 seconds without observation and evicted later. Session identity corresponds to the local process/service instance, not a confirmed game round.
- Existing loaded windows do not execute modified files retroactively. Reopen an interface or restart the client if needed. Cache regeneration can race discovery; unsupported cache paths or WebView network policy may prevent live capture. This must be verified on a real Windows client.
- Set Interceptor__Cache__Enabled=false to disable patching. After abnormal termination, restart the service to replace stale markers (or clear the BYOND cache with the client closed). No automatic browser security bypass is attempted.

## Producer contract

POST /api/v1/ingest, Authorization: Bearer INGEST_KEY, JSON body:
```json
{"sourceId":"demo","sessionId":"round-1","streamId":"gps","sequence":1,"eventType":"reset","payload":{"config":{"interface":"Gps","window":{"key":"example"}},"data":{"tag":"DEMO","power":1}}}
```

Use a new session ID per round/connection and distinct stream IDs per physical window. Start with a complete authorized snapshot (reset); send ordered update events, suspend/close on lifecycle transitions, and heartbeat for liveness. After suspend, a new full reset is required. After a gap or an identity change, resend a complete reset with a sequence greater than the last accepted one. Retries with the same sequence are idempotent. Do not send client identifiers, credentials, hidden/admin-only data, or sensitive payload fields; key-based filtering is defense in depth, not a substitute for source-side allowlisting. The stream limit is 128 (including closed streams); restart clears history. No persistent storage by default.

## Consumer API

All endpoints below require the read key. REST /api/v1/health, capabilities, sources, sessions, interfaces, interfaces/{source}/{session}/{stream}, modules, modules/{module}/datasets. /api/v1/events streams initial snapshots then full revisions as SSE. /stream is a SignalR hub with Subscribe streaming method (native client Authorization header). On stream interruption/overflow reconnect and replace the local cache with the new initial state. The C# SDK provides REST and SSE; callers own HttpClient and reconnect policy. Observe Status and DataUpdatedAt; no update is not proof of disconnection because BlueMoon suppresses duplicate updates.

## Architecture

Host -> bounded ingestion channel -> protocol reducer -> immutable stream snapshots -> independent projections -> REST/SSE/SignalR. Core has no ASP.NET dependency. BlueMoon projections are selected fields, not complete normalized domain models. New source adapters can emit the same envelope; add new IStateProjection implementations via DI. Protocol merge mirrors BlueMoon backend.ts (shallow, static before dynamic, shared snapshot replacement). Reference BlueMoon master 78b58d2452bda1a3f1f002d8f272578fdc7271f7.

## Verify

```sh
dotnet build InterceptorTGUI.csproj
dotnet build src/Interceptor.Sdk/Interceptor.Sdk.csproj
dotnet run --project tests/Interceptor.Core.Tests
```

The dependency-free executable checks exit nonzero on failure. CI runs all three commands and `node --test tests/cache-exporter.test.cjs`. Current limits: live capture not yet validated on Windows, no durable history, no automatic round detection, no multi-tenant isolation, no generated OpenAPI or reconnecting SDK yet. This is a working-scope foundation, not a complete production release.

## Reliable consumer subscriptions and diagnostics

GET /api/v1/diagnostics (read key) returns bounded queue statistics, outcomes, average processing time, stream counts and subscription counts. It contains no payloads or credentials.

The legacy /api/v1/events endpoint remains compatible. New applications should use /api/v1/state-feed (SSE) or the SDK WatchAsync method. A connection emits reset, zero or more snapshot frames, ready, then change frames. The baseline and subscription are registered atomically. A reset begins a new view; never combine it with a previous connection's state. Closed changes remove entries from the active view. Revision is process-local, not a persistent cursor.

```csharp
var cache = new InterfaceCache();
await foreach (var frame in client.WatchAsync(cancellationToken))
{
    cache.Apply(frame);
    var view = cache.Read();
    if (view.IsSynchronized)
    {
        // Consume view.Interfaces (closed streams are omitted).
    }
}
```

WatchAsync reconnects on end-of-stream, transient HTTP errors and IO failures, with bounded backoff. It emits disconnected before reconnecting; authentication and malformed protocol errors are surfaced to the caller. InterfaceCache clears the view on disconnect and publishes an initial baseline only after ready. Applications should cancel the iterator on shutdown.

Additional verification: `dotnet run --project tests/Interceptor.Sdk.Tests`.

## Interface catalog

`GET /api/v1/catalog` lists the built-in versioned schemas with interface aliases, module, dataset, description, enablement and fields. `GET /api/v1/catalog/{name}` looks up a single built-in interface. Both require the read key. `InterceptorClient.GetCatalogAsync()` exposes the same typed metadata. The catalog describes supported display datasets; it does not grant capture permissions or imply an interface is currently open.

Built-in defaults and projection registrations now originate in `BuiltInInterfaceCatalog` instead of duplicated host-side lists. Existing explicit allowlists and custom field configuration still take precedence for capture; custom interfaces outside the built-in registry remain available through generic ingestion when explicitly configured. Dataset schema version 1 describes the existing field projection (not a fully normalized game domain model). To add a built-in schema, register its definition and tests; no controller switch is needed.

## Interface Inspector dashboard

Open http://127.0.0.1:5000/ and enter the read key. Inspector consumes the authenticated state-feed endpoint using fetch streaming (no token in URL). Browse source / session / interface instances, search by identity, inspect flattened JSON paths in data/config/shared, pin a revision, compare with the previous retained revision in the same generation, or copy the selected section as JSON. Closed streams are hidden by default. Catalog and Diagnostics are separate views; diagnostics refresh while visible.

History is bounded and browser-local: 12 revisions per stream, up to 256 retained revisions (subject to keeping the current revision), up to 32 closed streams retained. Disconnect or a new baseline clears the prior view. No credentials or payloads are persisted in localStorage or sent to external endpoints. Dashboard files are embedded in the host, with no npm install, CDN or separate server required. It does not configure capture permissions or modify game state.

Run dashboard logic tests with `node --test tests/dashboard.test.cjs`; check browser script syntax with `node --check Host/Dashboard/app.js`.

## Source health diagnostics

The Dashboard's Source health view separates scanner discovery from HTTP receipt. The scanner reports current process, directory, compatible/unsupported/skipped file counts, scan errors and duration. HTTP diagnostics count POST and OPTIONS outcomes independently; a successful preflight or compatible file does not prove that the loaded game page is exporting data. A successful POST includes an idempotent duplicate accepted by the API, not necessarily a new revision. Traffic becomes stale after 60 seconds without a POST; scan freshness is tracked separately (10 seconds).

`GET /api/v1/source-health` and `InterceptorClient.GetSourceHealthAsync()` return typed diagnostics, also available under capture in `GET /api/v1/diagnostics`. Counters are process-local; they contain no payloads, credentials, origins or filenames. No change to capture permissions or the exporter script.

## Managed Windows setup

For a persistent local setup, stop the service and run:

```powershell
./tools/setup.ps1 -AuthorizedInterfaces Gps
./tools/start.ps1 -ShowKeys
./tools/start.ps1
```

Only select interfaces explicitly authorized for the deployment. The setup creates settings.json and DPAPI-encrypted keys.json under the installation's data directory. Keys are tied to the Windows user and machine; do not copy them into the repository or share console output. ShowKeys prints the three keys and exits; normal startup does not print them. The .NET 10 SDK is still required. Use the same Windows account for setup and launch.

The Settings dashboard uses a separate admin key and manages port, source enablement and selected registered interfaces. All module checkboxes are selectable; saving newly selected interfaces requires explicit local authorization confirmation. The dashboard groups interfaces into modules with a master checkbox (including partial selection), individual toggles and running state. The authorization scope can also be expanded in the authenticated loopback dashboard, or changed locally using setup.ps1 -ReplaceSettings or the Windows tray's Modules dialog while stopped. The dialog discovers the built-in catalog from the executable, asks for explicit confirmation for newly authorized interfaces, and preserves keys, port and action settings. Disabling an interface leaves its existing authorization in place. Saving writes atomically with a revision check and does not restart the host. Use Restart service in the tray to apply pending dashboard changes, or Stop service → Modules → Save and start to change local scope. Reopen affected game windows after the service restarts. Existing environment-variable startup remains supported; admin settings routes are disabled in legacy mode. Managed mode owns port, cache enablement and enabled interface list, while other existing cache options remain in appsettings/environment. No keys are exposed by the admin API.

Admin API: GET /api/v1/admin/settings returns active and pending settings plus restartRequired. PUT accepts revision, port, cacheEnabled, enabledInterfaces and optional newlyAuthorizedInterfaces; the latter must exactly match the newly selected interfaces outside the existing authorization scope. Ordinary requests without explicit confirmation cannot expand authorization. Stale revisions return 409. Stop the service before manually editing or reprovisioning the settings file. The store is designed for one service process per managed settings directory.

Setup builds the host and validates a temporary settings document using the same registry as startup before replacing the saved configuration. Invalid settings or a build failure leave the existing settings file unchanged. The launcher uses the project directory regardless of the caller's working directory. You can also validate a document without starting the service using `dotnet run --project InterceptorTGUI.csproj --no-launch-profile -- --validate-settings <path>`.

## Normalized Dataset API

The existing /api/v1/modules/{module}/datasets JSON projections remain unchanged. The normalized API offers a separate versioned contract:
- GET /api/v1/datasets — discover normalized model names, versions and source interfaces.
- GET /api/v1/datasets/{module}/{name} — active dataset instances with provenance.
- GET /api/v1/datasets/{module}/{name}/feed — authenticated SSE for a single dataset family.
- GET /api/v1/openapi.json — OpenAPI 3.1 specification for the normalized Dataset API (read key required).

The six built-in model families are navigation/gps, personnel/manifest, engineering/power, engineering/supermatter, atmospherics/scan and atmospherics/alerts. They normalize only the existing authorized fields; no capture policy is expanded. Missing or invalid scalars become null, not zero; missing collections become null, explicitly empty arrays remain empty. GPS coordinates are parsed as integer tile coordinates; atmosphere temperature is Celsius, pressure kPa, power watts, crystal temperature Kelvin. Supermatter gas amount retains the source unit (not inferred). Window instances are not fused by tag, area, or name.

```csharp
using Interceptor.Core.Datasets;

var gps = await client.GetDatasetAsync<GpsReading>("navigation","gps",cancellationToken);
await foreach (var frame in client.SubscribeDatasetAsync<PowerReading>("engineering","power",cancellationToken))
{
    // reset: clear local view; snapshot: stage; ready: publish baseline;
    // upsert: replace by Identity; remove: delete by Identity.
}
```

The dataset feed is filtered, so global revision numbers need not be contiguous. A reset/snapshot/ready sequence is the baseline; upsert and remove follow. Remove is emitted when a previously visible instance closes, suspends, becomes desynchronized, or changes dataset family. On disconnect discard the cached baseline and reconnect. This SDK method is a single connection, not the automatic reconnect wrapper used for the generic state feed. Normalizers are registered by module/name through IDatasetNormalizer; adding a model requires a registry definition and updating its OpenAPI schema and tests.

### Typed dataset subscriptions and dashboard

Use the built-in typed keys to avoid mismatching a CLR type and dataset family:

```csharp
var current = await client.GetDatasetAsync(DatasetKeys.Gps, cancellationToken);
await foreach (var view in client.WatchDatasetCacheAsync(DatasetKeys.Gps, cancellationToken))
{
    if (!view.IsSynchronized) continue; // the cache is invalid during reconnect
    foreach (var record in view.Records)
        Console.WriteLine(record.Value.Position);
}
```

`WatchDatasetAsync` reconnects on transient HTTP/network failures and emits a client-local disconnected frame. `DatasetCache<T>` atomically publishes the initial baseline, validates family/version and strictly increasing (not necessarily contiguous) live revisions, handles removals, and clears on malformed sequences or disconnect. Returned DTOs are detached copies so mutating an array cannot corrupt the cache. `WatchDatasetCacheAsync` combines these primitives; it emits views on reset, ready, live updates and disconnect, not on each baseline snapshot. Malformed protocol/schema errors are surfaced to callers. The single-connection `SubscribeDatasetAsync` remains unchanged.

The Datasets dashboard view discovers available families, subscribes to one at a time, lists active instances, shows normalized values and provenance, and supports searching and copying a selected record. It releases its extra subscription when leaving the view or disconnecting. No change to source permissions, capture configuration, or server dataset contract. Test with `node --test tests/dataset-model.test.cjs` and the SDK executable checks.

## Session Recorder and isolated Replay host

Recording is opt-in. The CLI subscribes to the existing authenticated state feed, records only explicitly selected built-in interface families and their schema fields, and saves a new local JSON file after a complete time-limited recording. It does not record original source/session/window identifiers, raw transport, configuration, shared state or credentials; it replaces stream identities with w1, w2, etc. Game data in permitted fields can still contain identifying or sensitive values. Treat recordings as sensitive; do not share them without review. The schema filter is not a guarantee of anonymization.

From a terminal with the running service's read key:

```powershell
dotnet run --project tools/Interceptor.Recorder -- ./gps-session.json 60 Gps
```

Set Interceptor__RecorderUrl for a non-default loopback port. The recorder refuses to overwrite a file and rejects interrupted/incomplete recordings. Limits: 1 hour, 10,000 events, 128 streams, 16 MiB. Unchanged snapshots and heartbeats are omitted; inactive snapshots become close events; reactivation, generation changes or removed top-level fields become resets. The timeline represents observations, not the original network packets.

Validate offline:

```powershell
dotnet run --project InterceptorTGUI.csproj --no-launch-profile -- --validate-recording ./gps-session.json
```

Replay in a separate host (new terminal; use distinct local keys):

```powershell
$env:Interceptor__ReadKey = [Guid]::NewGuid().ToString("N")
$env:Interceptor__IngestKey = [Guid]::NewGuid().ToString("N")
dotnet run --project InterceptorTGUI.csproj --no-launch-profile -- --replay ./gps-session.json 2
```

Default replay port is 5001 (override Interceptor__Port explicitly); open http://127.0.0.1:5001/. Replay mode validates the complete recording in a private state store before startup, disables managed settings and cache discovery, rejects /capture and /ingest, and uses the recording's registered interface list for its isolated state engine. It generates a new session identity, never reuses live identities, and does not send game actions. Speed range 0.25–100; playback starts 2 seconds after host startup. The final state is retained until this test host is stopped. GET /api/v1/replay-status (read key) returns playback state/progress; health and capabilities identify live vs replay. Observed timestamps/revisions are generated anew in playback; this is a snapshot-based test source, not a byte-exact packet recorder.

A replay-only host displays an explicit REPLAY MODE banner in the dashboard. For a fully synthetic example use `fixtures/replay-gps.json`. CI validates this fixture and starts a separate replay host, checks that live ingestion is rejected, verifies authenticated health/progress, and reads the final GPS dataset through REST and SSE. Run the same smoke test locally after a Release build: `python3 tests/replay-host.test.py`.

## Module system

Four independent, explicitly referenced assemblies under src/Modules implement Navigation, Personnel, Engineering and Atmospherics. They depend on Interceptor.Core; the host and recorder select them via Interceptor.Modules.BlueMoon. SDK consumers continue referencing only the SDK/Core contracts, not server-side modules. No automatic DLL scanning or runtime plugins.

To add a module implement IInterceptorModule with a stable id, description and DatasetRegistration.Create<T> declarations. Each declaration owns its interface aliases, allowed default fields, schema version, and CLR normalizer. Add its project reference and explicit construction in BlueMoonModules.Create. ModuleCatalog rejects conflicting module ids, dataset keys, interface aliases and model names. Registration is not capture permission: the deployment's explicit interface/field policy still applies. Existing wire DTOs and endpoints remain unchanged. The compatibility helpers BuiltInInterfaceCatalog, BlueMoonProfile and BlueMoonDatasets now live in the BlueMoon composition assembly; direct source consumers of those helpers need a reference to it.

GET /api/v1/module-catalog and InterceptorClient.GetModuleCatalogAsync discover registered modules and dataset versions. OpenAPI is generated at startup using .NET 10 System.Text.Json schema metadata from registered CLR models; the document describes the normalized consumer API only. Model component names remain based on CLR type names; nested model schemas can be inline rather than separate components. Existing version 1 DTOs remain in Core for SDK compatibility.

Example consumer (use the read key of the synthetic replay host described above):

```powershell
dotnet run --project examples/Interceptor.Consumer -- http://127.0.0.1:5001
```

The example requires no module or host reference and watches the typed GPS cache. Ctrl+C cancels the subscription.

The replay smoke test also compares the module catalog with the public dataset catalog, checks read-key protection, and resolves every local reference in the actual generated OpenAPI document. DatasetService rejects normalizers whose schema versions disagree with the registered interfaces.

## Windows distribution

Build on a machine with the .NET 10 SDK using `./tools/publish-windows.ps1`. The output under artifacts is a versioned win-x64 ZIP and SHA-256 checksum. The host and recorder are self-contained and untrimmed; end users do not need the .NET SDK or Node.js. Extract before running, use Windows PowerShell for the tools, and use the same Windows account for DPAPI-protected settings. The package is unsigned and is not an installer.

From the extracted folder, run `./tools/setup.ps1` once with the explicitly authorized interface list, then `./tools/start.ps1` for console mode or `./tools/tray.ps1` for a tray menu. Start service is an explicit action. The tray reports process lifetime, not confirmed source health, and requests graceful shutdown through private redirected stdin. It does not expose a shutdown endpoint or configure autostart. If setup is already provisioned, do not overwrite it. Use start.ps1 -ShowKeys only in a private console.

CI builds the archive on Windows after Linux verification and runs the existing synthetic replay smoke test against its extracted native executable. Windows scripts receive syntax checks; interactive tray use still requires manual validation. Download the artifact from a successful Actions run or the verified GitHub Release.

## Synthetic performance checks

`dotnet run --project tests/Interceptor.LoadTests -c Release -- 20000` warms up and measures 64 synthetic streams with 75% updates and 25% heartbeats, throughput, p50/p95/p99 reducer latency, allocations per event, managed heap before/after, 1000 normalized reads and bounded slow-subscriber behavior. This is a core microbenchmark/smoke test, not a live game or HTTP load benchmark. Results are hardware-dependent; no latency threshold is asserted. CI uploads the report. Heartbeats reuse immutable state; normalization is memoized per snapshot via weak keys and a thread-safe Lazy, so the cache does not retain historical revisions on its own.

The HTTP smoke/load test (`python3 tests/http-load.test.py` after a Release build) uses eight concurrent synthetic streams, 2,000 updates over loopback HTTP, verifies final normalized values and SSE removal, and emits p50/p95/p99 latency. It disables cache capture and does not require BYOND. The Windows package test is designed only for a disposable CI account: it provisions settings with cache disabled, verifies DPAPI and authenticated managed startup, and requests graceful shutdown through redirected stdin. It refuses to modify an existing settings directory. Neither test claims to validate the interactive tray UI or live capture.

## Research interfaces (BlueMoon)

ResearchModule supports Techweb and NtosTechweb (research/techweb), RDServerControl (research/servers), and Experimentor (research/experimentor). The profile now has five modules and nine normalized dataset families. Based on BlueMoon source revision 78b58d2452bda1a3f1f002d8f272578fdc7271f7.

The Techweb snapshot contains research-point balances and display rates, organization, research control flag, source tiers, costs, and affordability of visible nodes. The global compressed static node/design cache is deliberately omitted (large and includes undisplayed entries); node IDs are not resolved to names. Tier is retained as a raw source value. Affordability is not permission to research. Locked or unknown-lock consoles are not exported by the cache source; unlocking requires a fresh baseline. The server monitor reports RP/tick and Celsius; the experimentor reports item display name and boost values, not the action reference.

Stop the service before changing the local authorization scope:

```powershell
./tools/setup.ps1 -AuthorizedInterfaces Gps,Techweb,NtosTechweb,RDServerControl,Experimentor -ReplaceSettings
./tools/start.ps1
```

Open an authorized console and select research/techweb, research/servers or research/experimentor in Dashboard Datasets. Use DatasetKeys.Techweb, DatasetKeys.ResearchServers or DatasetKeys.Experimentor in the SDK. No actions are issued to the game. Existing payload limits remain unchanged; exceptionally large visible node lists may exceed the current exporter budget, in which case live validation is needed.

The synthetic fixture replay-research.json is also included in the Windows package. Run the separate replay executable in a terminal with distinct read/ingest keys, using `./InterceptorTGUI.exe --replay ./replay-research.json` (default port 5001). It does not need DreamSeeker. The replay integration test supports `python3 tests/replay-host.test.py --research` and verifies all three research datasets and the Techweb SSE baseline, both on Linux and in the Windows package.

## SDK NuGet distribution

The SDK and its Core dependency can now be packed as NuGet packages. An optional InterceptorTGUI.Sdk.DependencyInjection package provides AddInterceptorClient for IHttpClientFactory consumers. See [SDK installation and usage](docs/SDK.md). Run tools/pack-sdk.ps1 locally or download the InterceptorTGUI-NuGet artifact from a successful Actions run. CI uses a unique prerelease version per run/attempt, checks package manifests and restores and executes an independent consumer using only a PackageReference. The Publish SDK and Windows release workflow publishes verified releases to NuGet.org through Trusted Publishing and to GitHub Releases; see the SDK documentation.

## Automatic releases and updates

Each push to master now triggers Publish SDK and Windows release. The stable version is derived from major.minor in .github/release-version-prefix.txt and the workflow run number minus .github/release-first-run.txt. The 1.0 series starts at run 13 with 1.0.0. The Windows x64 self-contained ZIP includes the host, recorder, setup/start/tray/update scripts, replay fixtures, SDK documentation and all three matching NuGet packages. GET /api/v1/health reports the running binary's release version. Tests must pass before publishing to NuGet.org (Trusted Publishing, skipping existing package versions) and then GitHub Releases. Stable releases are published without the prerelease flag. Standalone Build and verify and PR jobs produce CI artifacts only. See [SDK documentation](docs/SDK.md) and [update guide](docs/UPDATES.md).

## Optional input API

Telescience (Telesci) is available as research/telescience. Explicitly enabled installations can submit bounded, allowlisted commands to an interactive visible TGUI window via a distinct ActionKey and unified InterceptorClient.Actions. See [action API and SDK](docs/ACTIONS.md). Existing installations remain read-only by default. Replay remains read-only. Receipt dispatch is not confirmation from the game server.

## Games integration

The games module registers ArcadeTetris, NtosTetris and ProblemComputer. Authorize these explicitly at setup if your server permits this integration. See [games integration](docs/GAMES.md). Tetris board observation is a sampled visible Canvas view; it is not the engine state. Problem Computer exports displayed task fields, not hidden solutions. No automated solver or score submission API is provided.

## BM-Tools service manager

On a Windows managed installation, open **Services** in the local dashboard and unlock it using the separate admin key. Install, check for updates, start and stop GPS Tracker, ArcadeScienceBM and AutoChemMaster. The manager only uses the fixed Dominig12 release repositories; downloads must have SHA-256 metadata, contain the expected executable and declare managed launch contract v1. AutoChemMaster currently uses its prerelease channel. Existing packages without the contract marker cannot be installed by this manager.

Applications are isolated in versioned directories under app/data/services, with a separate per-tool data directory. Switching the current package occurs only after verification and extraction. Earlier versions remain on disk for recovery. No updates run in the background. On opening the manager, missing version information is checked once; periodic status refreshes do not query GitHub. Manual Check refreshes a release on demand. The resolver uses the public GitHub API first, then a bounded stable-tag fallback through github.com/releases/latest if the API is unavailable, rate limited or does not yield a compatible release. The fallback requires both the expected archive and SHA-256 sidecar in the fixed repository; the installer still verifies the downloaded checksum. The dashboard displays release discovery errors for each application. Stop a running service before updating it. The manager passes the loopback endpoint and read key to each child process; action access is off by default and requires an explicit start option plus enabled host actions. Admin and ingest keys are not passed. The managed processes are not sandboxed from the current Windows user.

The manager never changes interface authorization or starts game operations. Existing application-level permission and validation remain in force. Stopping requests graceful close first; after ten seconds it terminates the tracked process tree if necessary. Standalone instances are not taken over. Host shutdown attempts to stop managed services. AutoChemMaster's UI is available at http://127.0.0.1:5092/ while running. The chemistry catalog/source setup and GPS map setup remain application-specific.

