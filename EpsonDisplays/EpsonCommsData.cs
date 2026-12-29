namespace EpsonDisplays;

internal static class EpsonCommands
{
    public const string PowerOn = "PWR ON\r";
    public const string PowerOff = "PWR OFF\r";
    public const string PowerQuery = "PWR?\r";
    public const string FreezeOn = "FREEZE ON\r";
    public const string FreezeOff = "FREEZE OFF\r";
    public const string FreezeQuery = "FREEZE?\r";
    public const string BlankOn = "MUTE ON\r";
    public const string BlankOff = "MUTE OFF\r";
    public const string BlankQuery = "MUTE?\r";
    public const string LampHoursQuery = "LAMP?\r";
    public const string ErrorQuery = "ERR?\r";
}

internal static class EpsonResponses
{
    public const string ResponsePattern = @"(?<command>\w+)=(?<data>\w+)\r";
    public const string Power = "PWR";
    public const string Freeze = "FREEZE";
    public const string Blank = "MUTE";
    public const string LampHours = "LAMP";
}