namespace SunBriteDisplays;

/// <summary>
/// RS-232 command strings and response strings for the SunBrite Pro 2 Series display.
/// Com spec: 9600 baud, 8 data bits, 1 stop bit, no parity.
/// All commands are prefixed with the ESC character (0x1B).
/// </summary>
internal static class Pro2Rs232Commands
{
    private const string Esc = "\x1B";

    // ── Status queries ──────────────────────────────────────────────────────────
    // Response is variable: "[B3220AHD-X.XX]" or "[B4610AHD-X.XX]"
    public const string GetModelClassId = Esc + "?";
    // Response is variable: "XXXXX-X.XX" (main board firmware version)
    public const string GetFirmwareVersion = Esc + ".";
    // Response is Responses.PowerOn or Responses.PowerOff
    public const string GetPowerStatus = Esc + "!";

    // ── Power ────────────────────────────────────────────────────────────────────
    public const string PowerToggle = Esc + "$";
    public const string PowerOn = Esc + "A";
    public const string PowerOff = Esc + "B";

    // ── Input selection ──────────────────────────────────────────────────────────
    public const string InputTuner = Esc + "C";
    public const string InputAv = Esc + "D";
    public const string InputNa = Esc + "E";
    public const string InputHdBaseT = Esc + "F";
    public const string InputUsb = Esc + "G";
    public const string InputComponent1 = Esc + "H";
    public const string InputComponent2 = Esc + "I";
    // Note: HDMI1 (J) and VGA (K) are out of alphabetical order to preserve
    // backwards-compatibility with legacy SunBrite RS-232 commands per spec.
    public const string InputHdmi1 = Esc + "J";
    public const string InputVga = Esc + "K";
    public const string InputHdmi2 = Esc + "L";

    // ── Audio ────────────────────────────────────────────────────────────────────
    public const string Mute = Esc + "X";
    public const string VolumeUp = Esc + "Y";
    public const string VolumeDown = Esc + "Z";

    // ── Channel ──────────────────────────────────────────────────────────────────
    public const string ChannelUp = Esc + "V";
    public const string ChannelDown = Esc + "W";
    public const string ChannelReturn = Esc + "r";

    // ── Numeric keypad ───────────────────────────────────────────────────────────
    public const string Digit0 = Esc + "0";
    public const string Digit1 = Esc + "1";
    public const string Digit2 = Esc + "2";
    public const string Digit3 = Esc + "3";
    public const string Digit4 = Esc + "4";
    public const string Digit5 = Esc + "5";
    public const string Digit6 = Esc + "6";
    public const string Digit7 = Esc + "7";
    public const string Digit8 = Esc + "8";
    public const string Digit9 = Esc + "9";
    public const string Dash = Esc + "-";

    // ── Navigation ───────────────────────────────────────────────────────────────
    public const string SourceToggle = Esc + "b";
    public const string Enter = Esc + "e";
    public const string Menu = Esc + "m";
    public const string ArrowUp = Esc + "^";
    public const string ArrowDown = Esc + "v";
    public const string ArrowLeft = Esc + ">";
    public const string ArrowRight = Esc + "<";

    // ── Display controls ─────────────────────────────────────────────────────────
    public const string Aspect = Esc + "a";
    public const string Info = Esc + "i";
    public const string ClosedCaption = Esc + "c";
    public const string Sleep = Esc + "z";
    public const string Picture = Esc + "p";
    public const string Sound = Esc + "s";

    // ── Picture modes ────────────────────────────────────────────────────────────
    public const string PictureModePersonal = Esc + "P";
    public const string PictureModeStandard = Esc + "Q";
    public const string PictureModeSunBriteDay = Esc + "R";
    public const string PictureModeSunBriteNight = Esc + "S";

    /// <summary>
    /// Response strings sent from the display to the control system.
    /// "Ack" prefix: immediate received-acknowledgement sent before execution.
    /// "Executed" prefix: confirmation sent after the command has been carried out.
    /// Status queries return their result as the received-acknowledgement (no executed response).
    /// </summary>
    internal static class Responses
    {
        // ── Power status (returned by GetPowerStatus and as executed responses) ──
        public const string PowerOn = "[PWRON]";
        public const string PowerOff = "[PWROFF]";

        // ── Received acknowledgements ────────────────────────────────────────────
        public const string AckPowerToggle = "[$]";
        public const string AckPowerOn = "[A]";
        public const string AckPowerOff = "[B]";
        public const string AckInputTuner = "[C]";
        public const string AckInputAv = "[D]";
        public const string AckInputNa = "[E]";
        public const string AckInputHdBaseT = "[F]";
        public const string AckInputUsb = "[G]";
        public const string AckInputComponent1 = "[H]";
        public const string AckInputComponent2 = "[I]";
        public const string AckInputHdmi1 = "[J]";
        public const string AckInputVga = "[K]";
        public const string AckInputHdmi2 = "[L]";
        public const string AckMute = "[X]";
        public const string AckVolumeUp = "[Y]";
        public const string AckVolumeDown = "[Z]";
        public const string AckChannelUp = "[V]";
        public const string AckChannelDown = "[W]";
        public const string AckDigit1 = "[1]";
        public const string AckDigit2 = "[2]";
        public const string AckDigit3 = "[3]";
        public const string AckDigit4 = "[4]";
        public const string AckDigit5 = "[5]";
        public const string AckDigit6 = "[6]";
        public const string AckDigit7 = "[7]";
        public const string AckDigit8 = "[8]";
        public const string AckDigit9 = "[9]";
        public const string AckDigit0 = "[0]";
        public const string AckDash = "[-]";
        public const string AckChannelReturn = "[r]";
        public const string AckSourceToggle = "[b]";
        public const string AckAspect = "[a]";
        public const string AckEnter = "[e]";
        public const string AckInfo = "[i]";
        public const string AckClosedCaption = "[c]";
        public const string AckSleep = "[z]";
        public const string AckPicture = "[p]";
        public const string AckSound = "[s]";
        public const string AckMenu = "[m]";
        public const string AckArrowUp = "[^]";
        public const string AckArrowDown = "[v]";
        public const string AckArrowLeft = "[<]";
        public const string AckArrowRight = "[>]";
        public const string AckPictureModePersonal = "[P]";
        public const string AckPictureModeStandard = "[Q]";
        public const string AckPictureModeSunBriteDay = "[R]";
        public const string AckPictureModeSunBriteNight = "[S]";

        // ── Executed responses ───────────────────────────────────────────────────
        public const string ExecutedPowerToggle = "[PWR]";
        public const string ExecutedInputTuner = "[TN1]";
        public const string ExecutedInputAv = "[AV]";
        public const string ExecutedInputNa = "[N/A]";
        public const string ExecutedInputHdBaseT = "[HDBaseT]";
        public const string ExecutedInputUsb = "[USB]";
        public const string ExecutedInputComponent1 = "[Component 1]";
        public const string ExecutedInputComponent2 = "[Component2]";
        public const string ExecutedInputVga = "[VGA]";
        public const string ExecutedInputHdmi1 = "[HDMI1]";
        public const string ExecutedInputHdmi2 = "[HDMI2]";
        public const string ExecutedMute = "[MUTE]";
        public const string ExecutedVolumeUp = "[VOL+]";
        public const string ExecutedVolumeDown = "[VOL-]";
        public const string ExecutedChannelUp = "[CH+]";
        public const string ExecutedChannelDown = "[CH-]";
    }
}
