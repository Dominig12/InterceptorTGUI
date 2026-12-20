# Games integration

Source inspected: BlueMoon master 549847fc2f88c9f73efdc38c54de9e6323e9da37. TGUI files ArcadeTetris.js, NtosTetris.js, ProblemComputer.tsx. The two Tetris games maintain live game state entirely in their React class and Canvas. Server data only includes personal best, leaderboard, admin flag and variant-specific cooldown/high score. We exclude leaderboard identifiers and admin controls.

Authorize ArcadeTetris,NtosTetris,ProblemComputer via local setup only where permitted. The games module is discoverable through module catalog and OpenAPI.

| Dataset | Interfaces | SDK |
| --- | --- | --- |
| games/tetris | ArcadeTetris, NtosTetris | DatasetKeys.Tetris |
| games/problem-computer | ProblemComputer | DatasetKeys.ProblemComputer |

Tetris display is sampled every 50 ms from the visible board and preview canvas plus statistics. Board contains 20 rows of 10 characters (dot or I/O/T/S/Z/J/L), sampled from the solid cell centers. The active piece and settled blocks are not separated. Ghost shading is omitted. Preview is a piece letter when identifiable. Unsupported/hidden canvas yields null. No internal React state, hidden RNG, score modification or score submission. The 50 ms sampling is best-effort and not a frame-accurate engine trace.

Problem Computer has menu, game and result screens; math question, signal sequence/hint and wire color/ID pairs are exposed only for the current game. No hidden solutions or wire internal coordinates. Charges and reward type are included, result fields only on the result screen. The exact server-side DM implementation was not located; contracts are based on the visible TGUI. 

Read with client.WatchDatasetAsync(DatasetKeys.Tetris, ct) or client.WatchDatasetAsync(DatasetKeys.ProblemComputer, ct). Optional actions require the ActionKey: StartTetrisAsync, ToggleTetrisPauseAsync, BackToProblemMenuAsync and PlayProblemAgainAsync. They use the actual visible UI controls, not arbitrary TGUI messages. Manual controls also include MoveTetrisAsync (left/right/down/rotate/drop), SelectProblemGameAsync (math/wires/signal + Easy/Medium/Hard), SubmitProblemAnswerAsync (explicit numeric string), ClickProblemWireAsync (left/right and visible color), SubmitProblemConnectionsAsync and ResetProblemConnectionsAsync. They use actual visible controls, and never calculate answers or submit scores directly. Wire and input DOM layouts must be verified in live DreamSeeker; ambiguous controls are rejected. Tetris action polling is 50 ms while ProblemComputer uses 100 ms and unrelated interfaces retain a one-second interval. This is best-effort, not frame-accurate; capture backpressure and window checks remain in force. Only use automation where explicitly permitted. No direct score submission. Dispatch is not server-side acceptance. Live DreamSeeker verification is required; the UI and renderer can change.

Existing bootstrap installation: close the host and tray, update with Update.cmd, then run in its root:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "& .\app\tools\setup.ps1 -AuthorizedInterfaces Gps,Telesci,ArcadeTetris,NtosTetris,ProblemComputer -EnableActions -ReplaceSettings"
.\Export-Keys.cmd
.\Start.cmd
```

This replaces the authorization list; include any additional authorized interfaces you previously used. Existing local credentials are preserved. For a fresh installation use the README bootstrap with -Interfaces "Gps,Telesci,ArcadeTetris,NtosTetris,ProblemComputer".

The optional move_sequence action accepts a bounded sequence of native movement/rotation/drop inputs plus the confirmed fixed board, active cells and predicted landing. It validates the visible canvas and the whole plan before dispatching and checks the canvas between inputs. It rejects stale plans rather than applying them to a new piece. A partially dispatched sequence is unknown and must not be replayed. No score or game-engine state is modified. Use only in authorized environments. High-level timing and DreamSeeker compatibility require live verification.

Guarded move sequences may complete after a newer capture revision within the same active window epoch. The adapter verifies visible score/line counters, exact fixed board, current shape and predicted landing before dispatch. Ordinary individual actions still require the exact capture revision. A different turn, hidden/closed window or partial dispatch stops the sequence.



## Multiple game windows / ArcadeScienceBM

The normalized game datasets contain one record per captured active stream. Do not select by interface name or TGUI window key alone, since a slot may be reused across sessions. Match a dataset to an action target using the full `identity` (sourceId, sessionId, streamId) and `generation`. The action-target endpoint lists current interactive listeners in stable order, including multiple ProblemComputer or Tetris windows. A readable window may temporarily lack a listener; it must not be used for writes. A reset changes the generation; closing a window invalidates its listener. Never fall back to another window when the selected stream disappears.

Run ArcadeScienceBM from the managed Services dashboard for automatic local connection provisioning. Install/update it there, enable action access only when authorized, start it, then choose the desired window on its Wires or Tetris tab. Read-only mode still supports window discovery. The application preserves the selected stream across unrelated changes and requires a new selection after closure/reset. Existing API/SDK contracts are unchanged.
