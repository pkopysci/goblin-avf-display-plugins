namespace SunBriteDisplays.Veranda4;

/// <summary>
/// IP Control command strings for the SunBrite Veranda 4 series display.
/// Com spec: TCP port 9761, commands AES-128-CBC encrypted per
/// <see cref="Veranda4CryptoProvider"/>. A command is composed of a main command and,
/// where applicable, a sub-command/parameter separated by a space (e.g. "POWER off").
/// </summary>
internal static class Veranda4Commands
{
    // ── Power ────────────────────────────────────────────────────────────────────
    // Note: the display does not support powering on via IP control - the manual is explicit
    // that "Always Ready" is unsupported and the display must be turned on using Wake-on-LAN.
    // See IWakeOnLanDevice.SetWakeOnLanData().
    public const string PowerOff = "POWER off";

    // ── Status queries ──────────────────────────────────────────────────────────
    // Response is "Power Status: active" or "Power Status: always ready" (standby).
    public const string GetPowerStatus = "POWER_STATUS";

    /// <summary>
    /// Response text fragments returned by the display for status queries.
    /// </summary>
    internal static class Responses
    {
        public const string PowerActive = "active";

        public const string ScreenSaver = "screenSaver";
        
        public const string PowerStandby = "always ready";
    }
}
