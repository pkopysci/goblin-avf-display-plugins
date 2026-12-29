# Proposal: `NecProjectorTcpNet8`

## Purpose

Add a second plugin entry point, `NecProjector/NecProjectorTcpNet8.cs`, that is functionally
identical to [`NecProjectorTcp.cs`](../NecProjectorTcp.cs) but replaces the Crestron-specific
`gcu_common_utils.NetComs.BasicTcpClient` (which wraps `Crestron.SimplSharp.CrestronSockets.TCPClient`)
with a client built directly on `System.Net.Sockets.TcpClient` from the .NET 8 BCL. This removes
the dependency on Crestron's socket API for this device while keeping every observable behavior
(commands, RX parsing, timers, state machine, events, interfaces) the same.

Class name: `NecProjectorTcpNet8`, namespace `NecProjector`, same file location as the existing
class. Implements the same interfaces: `IDisplayDevice`, `IVideoRoutable`, `IVideoFreezeDevice`,
`IVideoBlankDevice`, `ISupportsHoursUsed`, `IDisposable`.

## What stays identical

Everything that is not the socket transport is copied verbatim from `NecProjectorTcp.cs`:
- Constructor / `_rxHandlers` dictionary and all RX parsing methods (`HandleQueryRx`, `HandleFreezeRx`,
  `CheckStateChangeRx`, `HandleUseTimeRx`, `HandleStateError`, `HandleFreezeError`, `HandleInputRx`).
- All public command methods (`PowerOn`, `PowerOff`, `FreezeOn/Off`, `VideoBlankOn/Off`, `RouteVideo`,
  `ClearVideoRoute`, `EnablePolling`, `DisablePolling`, `GetCurrentVideoSource`).
- `CTimer`-based offline timer, poll timer, and power-change timer logic (unrelated to the socket
  layer, out of scope for this change, left using `Crestron.SimplSharp.CTimer` exactly as-is).
- Checksum calculation, event surface (`ConnectionChanged`, `HoursUsedChanged`, `PowerChanged`,
  `VideoBlankChanged`, `VideoFreezeChanged`, `VideoRouteChanged`), and all public properties.

## What changes: the socket layer

`BasicTcpClient` exposes this surface (confirmed from
`gcu-common-utils/NetComs/BasicTcpClient.cs`):

| Member | Behavior |
|---|---|
| `ctor(hostname, port, bufferSize)` | validates args, creates underlying `TCPClient` |
| `Connect()` | recreates underlying client, connects async, callback-driven |
| `Disconnect()` | marks user-initiated disconnect, tears down retry timer, disconnects |
| `Send(byte[])` | async send, fire-and-forget from caller's perspective |
| `Connected` | `true` when underlying socket status is `SOCKET_STATUS_CONNECTED` |
| `EnableReconnect` / `ReconnectTime` | auto-retry-on-failure toggle + interval (ms) |
| `ClientConnected` (event) | raised on successful connect |
| `ConnectionFailed` (event, `SocketStatus` payload) | raised on failed connect/DNS/no-connect |
| `StatusChanged` (event) | raised on other status transitions (e.g., unexpected disconnect) |
| `RxBytesReceived` (event, `byte[]` payload) | raised per received chunk |

`NecProjectorTcpNet8` will replace this with private fields/methods built directly on
`System.Net.Sockets.TcpClient` + `NetworkStream`, preserving the same *effective* behavior that
`NecProjectorTcp.cs`'s handler methods (`Client_ClientConnected`, `Client_ConnectionFailed`,
`Client_StatusChanged`, `Client_RxBytesReceived`) rely on, but calling them directly as private
methods instead of via event subscriptions on a separate client object (there's no longer a
separate client object to subscribe to — the socket is managed inline):

- **Connect**: `Connect()` stays a synchronous, non-blocking call. Internally it fires an
  `async Task ConnectAsync()` (fire-and-forget, exceptions caught and logged) that calls
  `TcpClient.ConnectAsync(host, port)`. On success: wrap the `NetworkStream`, start a background
  read loop, invoke the connected-handling logic. On failure/timeout: invoke the
  connection-failed-handling logic and, if `EnableReconnect` is set, schedule a retry after
  `ReconnectTime` ms (via `CTimer`, consistent with the rest of the class's timer usage).
- **Read loop**: a single background `Task` loops on `NetworkStream.ReadAsync` into a 1024-byte
  buffer (matching the buffer size the original passes to `BasicTcpClient`). Each read with
  `count > 0` is copied into a right-sized array and dispatched to the same RX-handling logic
  as `Client_RxBytesReceived`. A read of `0` bytes (graceful remote close) or a thrown
  `IOException`/`SocketException` is treated as an unexpected disconnect: tear down the socket,
  invoke the disconnect-handling logic, and reconnect if `EnableReconnect` is set and the
  disconnect wasn't user-initiated.
- **Disconnect**: `Disconnect()` marks the disconnect as user-initiated (suppressing
  auto-reconnect), cancels the read loop, and closes/disposes the stream and `TcpClient`.
- **Send**: `Send(byte[])` stays synchronous/non-blocking from the caller's side. Internally it
  awaits `NetworkStream.WriteAsync` via fire-and-forget, serialized with a `SemaphoreSlim(1,1)`
  so concurrent calls (e.g., a command sent while a poll response is being processed) can't
  interleave partial writes on the stream. Exceptions are caught and logged, matching the
  original's silent-callback (`SendDataCallback` does nothing on completion).
- **Connection-failure payload**: `BasicTcpClient.ConnectionFailed` carries a
  `Crestron.SimplSharp.CrestronSockets.SocketStatus`, which only exists in that Crestron socket
  API and is only used today for a log message (`Client_ConnectionFailed` logs `e.Arg`). Since
  removing the Crestron socket dependency means this enum is no longer available, the new class's
  internal failure path will log the actual `Exception`/reason string instead of a `SocketStatus`
  value. This is an internal implementation detail — no public interface member is affected.
- **Reconnect timing/semantics**: preserved 1:1 — `EnableReconnect` and `ReconnectTime` (set to
  `4500` in `Initialize`, same as today) drive the same retry-after-failure and
  retry-after-unexpected-disconnect behavior as `BasicTcpClient`.

## Non-goals

- No change to `NecProjectorTcp.cs` itself — it remains unmodified, using `BasicTcpClient`.
- No change to timer usage (`CTimer` for offline/poll/power-change timers stays as-is).
- No new NuGet packages — `System.Net.Sockets.TcpClient` is part of the .NET 8 BCL.
- No project file changes — `NecProjectorTcpNet8` is added to the existing `NecProjector.csproj`.

## Risk / review notes

- The read loop is a fire-and-forget `Task` started from `Connect()`; it's tracked in a field so
  `Dispose()`/`Disconnect()` can cancel it via a `CancellationTokenSource` cleanly.
- Because everything funnels through direct method calls instead of event subscriptions, there's
  slightly less indirection than the original, but the observable behavior (what fires when, in
  what order) is preserved.

## Sign-off

Please confirm this approach (or flag changes) before I write `NecProjectorTcpNet8.cs`.
