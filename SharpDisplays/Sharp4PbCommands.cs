namespace SharpDisplays;

public static class Sharp4PbCommands
{
    public const string EnablePowerControl = "RSPW   2\r";
    public const string PowerOn = "POWR   1\r";
    public const string PowerOff = "POWR   0\r";
    public const string PowerQuery = "POWR????\r";
    public const string ChannelUp = "CHUP    \r";
    public const string ChannelDown = "CHDW    \r";
    public const string ErrorRx = "ERR\r";
    public const string AckRx = "OK\r";
    public const string LoginRx = "Username:";
    public const string LoginPasswordRx = "Password:";
}