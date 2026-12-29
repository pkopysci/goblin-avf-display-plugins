using System.Text;

namespace ViewSonicDisplays.Cdeg3;

/// <summary>
/// LAN/RS-232 control commands for the ViewSonic CDEG3 series commercial display, per the
/// ViewSonic LFD RS-232 &amp; LAN Protocol v3.1.1. Com spec: TCP port 5000 (fixed), plain ASCII
/// packets terminated with CR (0x0D).
/// </summary>
/// <remarks>
/// Set and get packets share the same 9-byte format:
/// [Length][ID x2][Type][Command][Value x3][CR], where Length is the total byte count excluding
/// CR (always '8'). Get packets always send a value of "000".
/// <para>
/// Replies: set commands return [Length][ID x2]['+' or '-'][CR]. Get commands return
/// [Length][ID x2]['r'][Command][Value x3][CR], or [Length][ID x2]['-'][CR] if not supported.
/// </para>
/// </remarks>
internal static class Cdeg3Commands
{
    public const byte CarriageReturn = 0x0D;

    /// <summary>
    /// Packet length (total bytes excluding CR) for both set and get commands.
    /// </summary>
    public const char PacketLength = '8';

    /// <summary>
    /// Monitor ID that applies a set command to every connected display. Only display #1 replies.
    /// Not valid for get commands.
    /// </summary>
    public const int AllDisplaysId = 99;

    // ── Command types ────────────────────────────────────────────────────────────
    public const char SetCommandType = 's';
    public const char GetCommandType = 'g';

    /// <summary>
    /// Value sent with every get command.
    /// </summary>
    public const string GetValue = "000";

    // ── Set: Power ──────────────────────────────────────────────────────────────
    // Note: power on over LAN only works when the display's Power Save setting is Mode 3 or 4
    // (TCP on). In Mode 1 or 2 the TCP server is off while in standby, so Wake-on-LAN must be used.
    public const char Power = '!';
    public const string PowerOnValue = "001";
    public const string PowerStandbyValue = "000";

    // ── Set: Basic functions ────────────────────────────────────────────────────
    public const char InputSelect = '"';
    public const char Brightness = '$';
    public const char PowerLock = '4';
    public const char Volume = '5';
    public const char Mute = '6';

    // Input select values supported by the CDEG3 (see user guide Set-Function table).
    public const string InputHdmi1 = "004";
    public const string InputHdmi2 = "014";
    public const string InputHdmi3 = "024";
    public const string InputVga = "006";
    public const string InputTypeC = "019";

    // Volume/brightness step values. Absolute levels are "000"-"100".
    public const string StepDownValue = "900";
    public const string StepUpValue = "901";

    // Shared values for on/off and lock settings.
    public const string OffValue = "000";
    public const string OnValue = "001";

    // ── Get: Basic functions ────────────────────────────────────────────────────
    public const char GetBrightness = 'b';
    public const char GetVolume = 'f';
    public const char GetMute = 'g';

    /// <summary>
    /// Input select query. Reply value: 1st digit is signal detection (0 = no signal,
    /// 1 = signal detected), 2nd and 3rd digits match the Set-Function input value.
    /// </summary>
    public const char GetInputSelect = 'j';

    /// <summary>
    /// Power status query. Reply value: "001" = on, "000" = standby.
    /// </summary>
    public const char GetPowerStatus = 'l';
    public const char GetPowerLock = 'o';

    /// <summary>
    /// Communication link test. Reply value: "000".
    /// </summary>
    public const char GetAck = 'z';

    /// <summary>
    /// Reply command type characters returned by the display.
    /// </summary>
    internal static class Responses
    {
        public const char Ack = '+';
        public const char Nak = '-';
        public const char GetReply = 'r';
    }

    /// <summary>
    /// Builds a set-function packet, e.g. "801s!001\r" to power on display #01.
    /// </summary>
    /// <param name="monitorId">The display's Monitor ID (1-98, or 99 for all displays).</param>
    /// <param name="command">The one-byte command code.</param>
    /// <param name="value">The three-byte ASCII value.</param>
    public static byte[] BuildSet(int monitorId, char command, string value)
    {
        return Encoding.ASCII.GetBytes($"{PacketLength}{monitorId:D2}{SetCommandType}{command}{value}\r");
    }

    /// <summary>
    /// Builds a get-function packet, e.g. "801gl000\r" to query display #01's power status.
    /// </summary>
    /// <param name="monitorId">The display's Monitor ID (1-98).</param>
    /// <param name="command">The one-byte command code.</param>
    public static byte[] BuildGet(int monitorId, char command)
    {
        return Encoding.ASCII.GetBytes($"{PacketLength}{monitorId:D2}{GetCommandType}{command}{GetValue}\r");
    }
}
