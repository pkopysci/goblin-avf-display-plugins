namespace NewlineDisplays;

internal enum StvCommands {
    Unknown,
    PowerOn,
    PowerOff,
    PowerQuery,
    VolumeUp,
    VolumeDown,
    VolumeSet,
    VolumeQuery,
    MuteOn,
    MuteOff,
    MuteQuery,
    InputHdmi1,
    InputHdmi2,
    InputHdmi3,
    InputQuery
}

/// <summary>
/// Command lengths = 11 bytes, response length = 12 bytes.
/// command: [header][command][CF]
/// Response length = 12 bytes.
/// ACK = [header][command][value]
/// </summary>
internal static class StvCommandTools
{
    public static readonly Dictionary<StvCommands, byte[]> Commands = new()
    {
        [StvCommands.PowerOn] = [0x7F, 0x08, 0x99, 0xA2, 0xB3, 0xC4, 0x02, 0xFF, 0x01, 0x03, 0xCF],
        [StvCommands.PowerOff] = [0x7F, 0x08, 0x99, 0xA2, 0xB3, 0xC4, 0x02, 0xFF, 0x01, 0x04, 0xCF],
        [StvCommands.PowerQuery] = [0x7F, 0x08, 0x99, 0xA2, 0xB3, 0xC4, 0x02, 0xFF, 0x01, 0x45, 0xCF],
        [StvCommands.VolumeDown] = [0x7F, 0x08, 0x99, 0xA2, 0xB3, 0xC4, 0x02, 0xFF, 0x01, 0x17, 0xCF],
        [StvCommands.VolumeUp] = [0x7F, 0x08, 0x99, 0xA2, 0xB3, 0xC4, 0x02, 0xFF, 0x01, 0x18, 0xCF],
        [StvCommands.VolumeSet] = [0x7F, 0x08, 0x99, 0xA2, 0xB3, 0xC4, 0x02, 0xFF, 0x05, 0x00, 0xCF],
        [StvCommands.VolumeQuery] = [0x7F, 0x08, 0x99, 0xA2, 0xB3, 0xC4, 0x02, 0xFF, 0x01, 0x33, 0xCF],
        [StvCommands.MuteOn] = [0x7F, 0x09, 0x99, 0xA2, 0xB3, 0xC4, 0x02, 0xFF, 0x0F, 0x00, 0xCF],
        [StvCommands.MuteOff] = [0x7F, 0x09, 0x99, 0xA2, 0xB3, 0xC4, 0x02, 0xFF, 0x0F, 0x01, 0xCF],
        [StvCommands.MuteQuery] = [0x7F, 0x08, 0x99, 0xA2, 0xB3, 0xC4, 0x02, 0xFF, 0x01, 0x82, 0xCF],
        [StvCommands.InputHdmi1] = [0x7F, 0x08, 0x99, 0xA2, 0xB3, 0xC4, 0x02, 0xFF, 0x01, 0x0A, 0xCF],
        [StvCommands.InputHdmi2] = [0x7F, 0x08, 0x99, 0xA2, 0xB3, 0xC4, 0x02, 0xFF, 0x01, 0x52, 0xCF],
        [StvCommands.InputHdmi3] = [0x7F, 0x08, 0x99, 0xA2, 0xB3, 0xC4, 0x02, 0xFF, 0x01, 0x53, 0xCF],
        [StvCommands.InputQuery] = [0x7F, 0x08, 0x99, 0xA2, 0xB3, 0xC4, 0x02, 0xFF, 0x01, 0x50, 0xCF],
    };

    public static StvCommands GetResponseSubject(byte[] response)
    {
        if (response.Length < 12) return StvCommands.Unknown;
        var subjectByte = response[8];
        return subjectByte switch
        {
            0x01 => HandleGenericSubject(response),
            0x05 => StvCommands.VolumeSet,
            0x0F => response[9] == 0x00 ? StvCommands.MuteOff : StvCommands.MuteOn,
            _ => StvCommands.Unknown
        };
    }

    public static byte[] GetVolumeSetCommand(int level)
    {
        var command = (byte[])Commands[StvCommands.VolumeSet].Clone();
        command[9] = (byte)level;
        return command;
    }

    public static int ParseVolumeQueryResponse(byte[] response)
    {
        if (response.Length < 12) return -1;
        return response[10];
    }

    public static int ParseVolumeSetResponse(byte[] response)
    {
        if (response.Length < 12) return -1;
        return response[9];
    }
    
    public static bool ParseMuteQueryResponse(byte[] response)
    {
        if (response.Length < 12) return false;
        return response[10] == 0x01;
    }

    public static bool ParsePowerQueryResponse(byte[] response)
    {
        if (response.Length < 12) return false;
        return response[10] == 0x01;
    }
    
    public static StvCommands ParseInputQueryResponse(byte[] response)
    {
        if (response.Length < 12) return StvCommands.Unknown;
        return response[10] switch
        {
            0x19 => StvCommands.InputHdmi1,
            0x1F => StvCommands.InputHdmi2,
            0x1E => StvCommands.InputHdmi3,
            _ => StvCommands.Unknown
        };
    }
    
    private static StvCommands HandleGenericSubject(byte[] response)
    {
        var command = response[9];
        return command switch
        {
            0x03 => StvCommands.PowerOn,
            0x04 => StvCommands.PowerOff,
            0x45 => StvCommands.PowerQuery,
            0x18 => StvCommands.VolumeUp,
            0x17 => StvCommands.VolumeDown,
            0x33 => StvCommands.VolumeQuery,
            0x82 => StvCommands.MuteQuery,
            0x0A => StvCommands.InputHdmi1,
            0x52 => StvCommands.InputHdmi2,
            0x53 => StvCommands.InputHdmi3,
            0x50 => StvCommands.InputQuery,
            _ => StvCommands.Unknown
        };
    }
}