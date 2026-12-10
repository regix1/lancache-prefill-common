# Prefill protocol v2

Protocol v2 allows independent runs in one daemon. Steam, Epic, and Xbox reuse
one persistent account session; Battle.net and Riot remain anonymous. Items stay
sequential inside a run, while separate runs may transfer concurrently.

## Configuration

| Setting | Default | Range | Applied |
| --- | ---: | ---: | --- |
| `PREFILL_MAX_RUNS` | `4` | `1..16` | Daemon restart |
| `PREFILL_MAX_REQUESTS` | Per service | `1..128` | Daemon restart |

Request defaults are 30 for Steam, Epic, and Xbox, 25 for Battle.net, and 20 for
Riot. The request ceiling is process-wide and independent of the run limit.
Per-run `maxConcurrency` can lower, but not replace, that ceiling. Steam's
explicit `--max-threads` value remains authoritative.

## Wire contract

Framing remains a four-byte little-endian JSON length with a 10 MB maximum.
Command parameters remain strings; `appIds` is a JSON array encoded as a string.

Status enables v2 only when it contains all of the following:

| Field | Required value |
| --- | --- |
| `protocolVersion` | `2` |
| `features` | `concurrentPrefill`, `operationProgress`, `targetedCancel`, `inlineSelection`, `activeOperations`; optional: `changeConcurrency` (in the shared list), `addressProbe` (added by each daemon itself, like `cacheStatusV2`) |
| `daemonInstanceId` | Valid current boot ID |
| `maxConcurrentRuns` / `maxConcurrentRequests` | Valid advertised limits |
| `activeOperations` / `recentOperations` | Bounded run summaries |

Starts send `protocolVersion="2"` and the probed `daemonInstanceId`. The
request ID is the operation ID. An accepted response includes `state="running"`,
`runId`, and `daemonInstanceId`. Equal duplicate input replays the retained
operation; changed input returns `operation-conflict`. An explicit `[]`
selection remains empty.

Start replies report `state="running"`. Each new item snapshot defaults to
`state="queued"` and commits a finished download with `result="completed"`.
Error progress messages report `state="failed"`.

Progress and terminal messages include `operationId`, `daemonInstanceId`, and a
strictly increasing per-run `sequence`. Terminal states are `completed`,
`failed`, and `canceled`. Overlap is `skippedOverlap`, never cached.
`cancel-prefill` targets one operation; `canceling` is an acknowledgment, not
the terminal result. `get-operation` provides bounded recovery pages. Terminal
runs are retained for 24 hours, up to 256 operations and 10,000 item snapshots.

`change-concurrency` (params `operationId`, `daemonInstanceId`, `maxConcurrency`
from 1 through 128) changes an active run's request limit, capped at the process
ceiling. A lowered limit stops new requests until the run's active requests fall
under it; nothing in flight is cut. A raised limit starts waiting requests at
once. It answers the run snapshot, `operation-not-found`, or `instance-changed`.
A manager sends it only to a daemon that advertises `changeConcurrency`.

A daemon that advertises `addressProbe` sends, once per run before its first
download, `GET /lancache-heartbeat` to the LANCache address it downloads from,
with its service's download `Host` and
`User-Agent: lancache-prefill-run/<operationId>`. The manager records the client
address the cache logs for that line as the run's prefill address. A failed
request is logged and the run goes on.

A daemon that advertises `phoneApprovalCode` (Steam) takes a Steam Guard code
while Steam waits for the phone approval. After the client answers the
`device-confirmation` challenge, the daemon keeps polling for the approval and
also sends a `2fa` challenge; the code that answers it goes into the same Steam
sign-in, and whichever arrives first signs in. A code Steam refuses gets a new
`2fa` challenge, and the end of the sign-in withdraws the open one. The manager
marks that challenge `duringPhoneApproval` for its clients and keeps the phone
wait's state and deadline. A manager offers the code only on a daemon that
advertises the feature; an older daemon stays phone-only.

## Compatibility and release

Missing, malformed, or partial v2 capability data selects legacy exclusive mode
before work starts. Active v2 work never downgrades mid-run. Old and new
managers and daemons remain compatible because each service negotiates
independently.

For an authorized release: publish common first, update every daemon gitlink to
that commit, release daemon images, then release the manager. Drain active v2
runs before downgrade. The conservative fallback is
`PREFILL_MAX_RUNS=1` followed by restart; keep additive manager history columns.
Local publish artifacts are not releases, and no registry or deployment action
is implied.
