# InterceptorTGUI 2.0 — local aggregation foundation

A read-only local aggregation host for explicitly authorized client-side exports and synthetic recordings. No game actions, automatic cache modification, or server permission bypass. The old PoC remains in Git history, but is no longer built or executed. Live DreamSeeker integration is **not included**; use a server-approved exporter or the replay fixture.

## Run (.NET 10 SDK, PowerShell)

```powershell
$env:Interceptor__IngestKey = [Guid]::NewGuid().ToString("N")
$env:Interceptor__ReadKey = [Guid]::NewGuid().ToString("N")
$env:Interceptor__AllowedInterfaces__0 = "Gps"
dotnet run --project InterceptorTGUI.csproj --no-launch-profile
```

Open http://127.0.0.1:5000/ and enter the read key. In another terminal, set the same ingest key and run `./tools/replay.ps1`. The two keys are separate and must be at least 32 characters; there are no default keys. Only loopback is bound, cross-origin browser requests are rejected. Enable additional interfaces only when explicitly authorized by the server/operator.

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

The dependency-free executable checks exit nonzero on failure. CI runs all three commands. Current limits: no live capture adapter, no durable history, no automatic round detection, no multi-tenant isolation, no generated OpenAPI or reconnecting SDK yet. This is a working-scope foundation, not a complete production release.

