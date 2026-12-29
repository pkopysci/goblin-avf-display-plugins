# Veranda4Tcp Plugin — Session State

Last updated: 2026-08-25

## Status: Core implementation complete, build passing, not yet hardware-tested

The Veranda 4 display plugin (power on/off only, per original scope) has been implemented,
compiles cleanly (`dotnet build SunBriteDisplays/SunbriteDisplays.csproj` → 0 warnings,
0 errors), and the AES encryption logic has been verified in a standalone scratch console app
against the worked example in the owner's manual (byte-for-byte match on the padding scheme,
plus self-consistent encrypt/decrypt round trips). It has **not** been tested against real
hardware.

## Original request

See [`../prompt.md`](../prompt.md) for the full original spec. Summary: build a GCU AV
Framework display plugin for the SunBrite Veranda 4 HDR (SB-V4-55-BL), implementing power
on/off only, using the encrypted IP-control protocol described in
[`../Veranda_4_Owners_Manual.pdf`](../Veranda_4_Owners_Manual.pdf) (page 86) and Wake-on-LAN
for power on. Target: .NET 8 class library, no third-party NuGet packages, XML doc comments
on every method, SOLID separation of concerns.

## Naming decision

The prompt spells the class/file "Verdana4Tcp" throughout (a likely typo for "Veranda", the
actual product line and PDF filename). **The user was asked and chose "Veranda4Tcp"** — this
is reflected in the class name, filename, and namespace. If this surfaces again, the answer is
already decided; no need to re-ask.

## Files created

- **`SunBriteDisplays/Veranda4Tcp.cs`** — plugin entry point (namespace `SunBriteDisplays`).
  Implements `BaseDevice`, `IDisplayDevice`, `IWakeOnLanDevice`, `IDisposable`. Structurally
  mirrors `Pro2Tcp.cs` in the same project (connect/reconnect/offline-timer/poll-timer
  pattern), but:
  - Subscribes to `BasicTcpClient.RxBytesReceived` (raw bytes) instead of `RxReceived`
    (string), since responses are binary/encrypted.
  - `PowerOn()` sends a WOL magic packet via `gcu_common_utils.NetComs.WakeOnLan.SendWakeOnLan()`
    (the **LAN** adapter, not `SendWakeOnSubnet`/control-subnet adapter) — see "Key technical
    decisions" below for why.
  - `PowerOff()` and the status-poll timer send AES-encrypted commands over the persistent TCP
    connection (port comes from `Initialize(ipAddress, port, ...)`, expected to be 9761 per the
    manual).
  - `EncryptionPassword` is a public settable string property, defaulting to `"V00T9UZ3"` (the
    password given in the prompt). Must be set before `Initialize()`. See "Open items" — this
    is the one piece explicitly flagged in the prompt as "will be set dynamically later."
- **`SunBriteDisplays/Veranda4/Veranda4CryptoProvider.cs`** (namespace
  `SunBriteDisplays.Veranda4`) — implements the manual's AES-128-CBC protocol:
  PBKDF2-HMAC-SHA256 key derivation (fixed salt + 2^14 iterations, both from the manual),
  AES-128-ECB-encrypted IV sent as a 16-byte prefix, AES-128-CBC-encrypted command body, and
  the manual's non-standard padding rule (pad only if not already a multiple of 16 bytes — a
  true PKCS7 implementation would still add a full padding block in that case; this one does
  not, matching the manual exactly).
- **`SunBriteDisplays/Veranda4/Veranda4Commands.cs`** — command/response string constants
  (`POWER off`, `POWER_STATUS`, response fragments `active` / `always ready`). Scoped to power
  only, matching the task's scope (the manual documents a much larger command set — volume,
  input, aspect ratio, etc. — that was intentionally not implemented).

## Key technical decisions

1. **TCP port 9761** — from the manual: "TCP port number 9761 is used on TV to receive all IP
   control commands." This is passed in via `Initialize(ipAddress, port, ...)` by the caller
   (the AV Framework's `DisplayDeviceFactory`), not hardcoded in the plugin.
2. **WOL on the LAN adapter, not the control subnet adapter** — the manual states WOL requires
   the display and the sending device to be on the same subnet. The display is a general
   AV/LAN device, not a Crestron control-subnet endpoint (touch panels, IO extenders, etc.), so
   `WakeOnLan.SendWakeOnLan()` (LAN adapter) is correct; `SendWakeOnSubnet()` would not reach
   the display in a normal install.
3. **`IWakeOnLanDevice.SetWakeOnLanData`'s `broadcastPort` parameter is accepted but has no
   effect** — the underlying `gcu_common_utils.NetComs.WakeOnLan` utility hardcodes UDP port 9
   for both bind and send. This is fine per the manual: "Port number 4343 (Wake-on-LAN port) or
   any number can be used" — the display doesn't care what port the magic packet arrives on.
   Documented via XML `<remarks>` on `SetWakeOnLanData`.
4. **Power-on cannot happen over IP control** — the manual is explicit ("the TV does not
   support Always Ready and must be turned on using Wake-on-LAN"), so `PowerOn()` never touches
   the TCP client at all, only WOL.
5. **`PowerChanged` event arg is the device `Id`**, not the raw response text. This follows the
   documented contract on `IPowerControllable.PowerChanged` ("Arg = the id of the device that
   changed") rather than replicating `Pro2Tcp.cs`'s existing behavior (which passes the raw
   response string) — that looked like a pre-existing discrepancy/bug in `Pro2Tcp.cs` between
   its behavior and the interface's own documented contract, not a pattern worth copying.
6. **No third-party NuGet packages needed** — `System.Security.Cryptography` (`Aes`,
   `Rfc2898DeriveBytes.Pbkdf2`, `RandomNumberGenerator`) in the BCL covers everything; assumed
   available because the CP4N runs actual .NET 8 (not the older, more restrictive SIMPL#/Mono
   3-series runtime), and the csproj already targets `net8.0` directly.

## Reference material used (outside this repo)

Per user correction mid-session, all AV Framework context should come **only** from
`C:\Users\philip.kopyscinski\Documents\repos\gcu-avf` (the framework source repo), not from
grepping across all local repos. Key files read there this session:
- `gcu-hardware-service/BaseDevice/{BaseDevice,IBaseDevice}.cs`
- `gcu-hardware-service/DisplayDevices/IDisplayDevice.cs`
- `gcu-hardware-service/PowerControl/IPowerControllable.cs`
- `gcu-hardware-service/Communication/{IWakeOnLanDevice,ITcpDevice}.cs`
- `gcu-hardware-service/DisplayDevices/DisplayDeviceFactory.cs` — shows the exact call order the
  framework uses when instantiating a plugin display: set `Manufacturer`/`Model` → if
  `IWakeOnLanDevice`, call `SetWakeOnLanData(GetMacAddressData(...))` → if `ICrestronDevice`,
  `SetControlSystem(...)` → if `ISerialDevice`, wire a com port → **then** call
  `Initialize(host, port, label, id)`. This confirms `SetWakeOnLanData` is always called before
  `Initialize` in practice, matching the interface's documented requirement.
- `gcu-common-utils/NetComs/{BasicTcpClient,WakeOnLan}.cs`
- `gcu-common-utils/Logging/Logger.cs`

`gcu-hardware-service`/`gcu-common-utils` NuGet package versions actually restored by this
project (`SunBriteDisplays/obj/project.assets.json`): `gcu-hardware-service 4.4.0`,
`gcu-common-utils 4.3.3`. The source repo above is newer/HEAD, not necessarily pinned to those
exact versions, but the relevant interfaces read match what's referenced in the `.xml` doc
files shipped in the NuGet packages (`~/.nuget/packages/gcu-hardware-service/4.4.0/lib/net8.0/`
and `.../gcu-common-utils/4.3.3/lib/net8.0/`), which were cross-checked before reading the
source repo.

## Verification performed

- `dotnet build SunBriteDisplays/SunbriteDisplays.csproj` — succeeds, 0 warnings/errors.
- Standalone scratch console app (created and deleted this session, not committed) verified:
  - The padding logic reproduces the manual's own worked example
    (`"VOLUME_MUTE on\r"` → `56 4f 4c 55 4d 45 5f 4d 55 54 45 20 6f 6e 0d 01`) byte-for-byte.
  - Full encrypt→decrypt round trip is self-consistent for `POWER off`, `POWER_STATUS`, and an
    exact-16-byte edge case (no padding block appended when already block-aligned).
- **Not verified**: the manual's own AES-ECB ciphertext example (`D2 82 1C A0 AD 64 86 CB 20 56
  AB 88 15 03 35 08` for an all-zero IV) — the manual doesn't state which password/key produced
  that example, so it couldn't be checked against. The algorithm structure matches the manual's
  prose description exactly; only real-hardware testing can confirm the key derivation is
  bit-for-bit what the actual display expects.

## Open items / follow-ups

1. **No hardware validation yet.** This is the biggest open risk — the encryption scheme is
   implemented faithfully from the manual's prose + one worked (unencrypted) example, but has
   never been exercised against a real Veranda 4 display or its TCP port 9761 listener.
2. **`EncryptionPassword` is a static default, not wired to config.** The prompt explicitly
   scoped this as acceptable for now ("This will be set dynamically later on"). When the AV
   Framework's config/domain data model grows a per-display password field (likely
   `Connection.Authentication.Password`, which other device types already use — see
   `gcu-hardware-service/{AudioDevices,CameraDevices,LightingDevices,VideoWallDevices}/*Factory.cs`
   in the framework repo), whoever wires that up just needs to set
   `veranda4Tcp.EncryptionPassword = ...` before calling `Initialize(...)`. No plugin-side
   changes should be needed for that — the property already exists for this purpose.
3. **Scope is power on/off only**, matching the prompt. The manual documents a much larger
   command set (volume, mute, aspect ratio, picture mode, input/app switching, lamp hours,
   etc.) that was deliberately not implemented. If a future task expands scope, `IDisplayDevice`
   companion interfaces already exist in the framework for some of these
   (`IVideoBlankDevice`, `IChannelControlDevice`, `ISupportsHoursUsed` — see
   `gcu-hardware-service/DisplayDevices/*.cs`) and should be implemented rather than inventing
   new device-specific members, following the same pattern used for `IWakeOnLanDevice` here.
4. Nothing has been committed to git yet — `Veranda4Tcp.cs`, `Veranda4/`, and this
   `documentation/session/` folder are all untracked (`git status --short` shows them as `??`).

## How to resume

1. Re-read this file plus [`../prompt.md`](../prompt.md).
2. Skim `SunBriteDisplays/Veranda4Tcp.cs`,
   `SunBriteDisplays/Veranda4/Veranda4CryptoProvider.cs`, and
   `SunBriteDisplays/Veranda4/Veranda4Commands.cs` — all three are complete and building.
3. If picking up hardware testing: you'll need a real Veranda 4 (or at least something
   listening on TCP 9761 that speaks this protocol) to validate the crypto against actual
   device responses — the standalone verification only proved internal self-consistency, not
   correctness against the real display.
4. If picking up the config/password wiring: check whether
   `gcu-domain-service/Data/DisplayData/Display.cs` (or equivalent) and
   `DisplayDeviceFactory.LoadPluginDisplay()` in the framework repo have grown a way to pass a
   per-device password through yet; if so, wire `EncryptionPassword` there the same way
   `SetWakeOnLanData` is already wired.
