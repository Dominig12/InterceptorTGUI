# Optional input API: Telescience and GPS

The service remains read-only by default. Use action automation only on a server that permits it, with the current player's normally accessible open interface. Actions never bypass server validation, range, access, resource or cooldown checks. No generic BYOND topic, href, JavaScript or arbitrary selectors are accepted.

## Enable

Stop the host and close the tray. Reprovision explicitly, preserving the existing authorized interface list and adding Telesci:

```powershell
.\tools\setup.ps1 -AuthorizedInterfaces Gps,Telesci -EnableActions -ReplaceSettings
.\tools\start.ps1 -ShowKeys
.\tools\start.ps1
```

The example replaces the authorized interface list. Add any other interfaces you already use. The ActionKey is separate from the ReadKey, IngestKey and AdminKey, and stored using Windows DPAPI in the installation's data/action-key.txt (app/data/action-key.txt with the bootstrap). Run setup again without EnableActions to disable input. In unmanaged mode configure Interceptor__Actions__Enabled=true and a distinct Interceptor__ActionKey. Replay never accepts input. Reopen TGUI windows after changing settings/restarting the host.

## Protocol

The page polls the local capture action endpoint at one-second intervals while the window is interactive, visible and synchronized. The broker binds commands to a live stream identity and generation, and validates arguments against the allowlisted UI actions. One outstanding command per window, ten-second deadline, five-second listener lease, 256 stored receipts for up to five minutes. Command IDs deduplicate while retained; never blindly resubmit a command with a new ID after a timeout. No queued actions survive restart. The browser only invokes the known visible control's normal handler, so the real TGUI sendAct and its sequencing remain responsible for game transport. DOM/renderer compatibility must be validated in the live BYOND client. Unavailable, ambiguous or stale controls are rejected.

All public action endpoints use Bearer ActionKey, not ReadKey:

| Method | Route |
| --- | --- |
| GET | /api/v1/actions/catalog |
| GET | /api/v1/actions/targets |
| POST | /api/v1/actions |
| GET | /api/v1/actions/{id} |
| GET | /api/v1/actions/{id}/feed (SSE, current receipt then changes until terminal) |

POST body: id (UUID), identity (sourceId/sessionId/streamId), generation, action, parameters (object). Read targets before submission. The response is 202 for a stored command and 409 for a rejected request. The receipt state is queued, delivered, dispatched, rejected, expired or unknown. Dispatched indicates that a local control event was invoked, NOT that the server accepted the action or that a teleport succeeded. Confirm results with subsequent dataset updates. Do not send further dependent commands until the previous command and expected state have been reconciled. The current OpenAPI document describes the existing read endpoints only.

## Telescience

TGUI interface Telesci, dataset research/telescience, DatasetKeys.Telescience. Source contracts verified against BlueMoon 78b58d2452bda1a3f1f002d8f272578fdc7271f7 (Telesci.js and telesci_computer.dm). Actions:

| Action | Parameter | Valid values |
| --- | --- | --- |
| setRotation | ref | integer -900..900 |
| setAngle | ref | integer 1..90 |
| setSector | ref | integer 5..15 |
| set_power | power | currently available listed option |
| send / receive / recalibrate / eject / eject_gps | none | empty object |
| GPS power / updating / globalmode | none | empty object |

The power state values are the raw display flags: 0 unavailable, 1 available, 2 selected. The dataset includes bearing, elevation, sector, crystals, messages and last teleportation display lines. It does not expose hidden calibration values or calculate hidden server state.

## SDK

```csharp
using Interceptor.Sdk;
using Interceptor.Core.Actions;

using var http = new HttpClient(new HttpClientHandler
{
    AllowAutoRedirect = false,
    UseProxy = false,
    UseCookies = false
}) { BaseAddress = new Uri("http://127.0.0.1:5000"), Timeout = Timeout.InfiniteTimeSpan };

var client = new InterceptorClient(http, readKey, actionKey);
var targets = await client.Actions.GetTargetsAsync(ct);
// Choose explicitly if more than one console is open.
var target = targets.Single(t => t.InterfaceName == "Telesci");
var receipt = await client.SetElevationAsync(target, 45, ct);
receipt = await client.Actions.WaitAsync(receipt, ct);
Console.WriteLine(receipt.State);
// Use client.WatchDatasetAsync(DatasetKeys.Telescience, ct) to observe state independently.
```

Register one client with AddInterceptorClient(uri, readKey, actionKey). Omitting ActionKey preserves read-only behavior. Existing standalone action clients and DI registrations remain compatible. WatchActionAsync(id, ct) observes an individual receipt via ActionKey-authenticated SSE; WaitAsync uses SSE with a GET fallback for older hosts or interrupted streams. Use cancellation deadlines for ordinary requests and long-lived subscriptions independently. The overload accepting ActionRequest allows caller-defined command IDs. Do not automatically retry on ambiguous transport failures. Cancellation of WaitAsync cancels waiting only, not a delivered command.
