namespace HitachiDisplays;

/// <summary>
/// Command byte arrays and response parsing for the Hitachi LP-WU6500 projector over TCP #23.
/// Command format: 7-byte header (BE EF 03 06 00 [CRC lo] [CRC hi]) + 6-byte command ([action lo] [action hi] [type lo] [type hi] [setting lo] [setting hi])
/// Set/Execute commands respond with ACK or NAK. Get commands respond with a Data reply or NAK.
/// </summary>
internal static class HitachiCommands
{
    /// <summary>
    /// Device response framing constants and helpers.
    /// All responses are preceded by at least 40ms after the previous code per the spec.
    /// </summary>
    internal static class Responses
    {
        /// <summary>Acknowledge — set/execute command accepted. Single byte: 0x06.</summary>
        internal static readonly byte[] Ack = [0x06];

        /// <summary>Negative acknowledge — command rejected or not accepted. Single byte: 0x15.</summary>
        internal static readonly byte[] Nak = [0x15];

        /// <summary>Error reply — undefined command or data received. Three bytes: 0x1C 0x00 0x00.</summary>
        internal static readonly byte[] Error = [0x1C, 0x00, 0x00];

        internal static bool IsAck(byte[] response)   => response.Length >= 1 && response[0] == 0x06;
        internal static bool IsNak(byte[] response)   => response.Length >= 1 && response[0] == 0x15;
        internal static bool IsError(byte[] response) => response.Length >= 3 && response[0] == 0x1C;

        /// <summary>Returns true if the response is a Data reply (0x1D lo hi).</summary>
        internal static bool IsData(byte[] response)  => response.Length >= 3 && response[0] == 0x1D;

        /// <summary>
        /// Extracts the 16-bit little-endian data value from a Data reply (0x1D [lo] [hi]).
        /// Returns null if the response is not a valid Data reply.
        /// </summary>
        internal static int? ExtractData(byte[] response)
        {
            if (!IsData(response)) return null;
            return response[1] | (response[2] << 8);
        }
    }

    internal static class Power
    {
        internal enum Status
        {
            Off     = 0,
            On      = 1,
            Cooling = 2,
            Warning = 4,
        }

        internal static readonly byte[] SetOff = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x2A, 0xD3, 0x01, 0x00, 0x00, 0x60, 0x00, 0x00];
        internal static readonly byte[] SetOn  = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xBA, 0xD2, 0x01, 0x00, 0x00, 0x60, 0x01, 0x00];
        internal static readonly byte[] Get    = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x19, 0xD3, 0x02, 0x00, 0x00, 0x60, 0x00, 0x00];

        /// <summary>Returns null if the response is not a valid Data reply or contains an unrecognized value.</summary>
        internal static Status? ParseGetResponse(byte[] response)
        {
            var data = Responses.ExtractData(response);
            if (data is null) return null;
            return Enum.IsDefined((Status)data.Value) ? (Status)data.Value : null;
        }
    }

    internal static class ErrorStatus
    {
        internal enum Code
        {
            Normal     = 0,
            CoverError = 1,
            FanError   = 2,
            LaserError = 3,
            TempError  = 4,
            OtherError = 7,
            OtherError2 = 128,
        }

        internal static readonly byte[] Get = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xD9, 0xD8, 0x02, 0x00, 0x20, 0x60, 0x00, 0x00];

        /// <summary>Returns null if the response is not a valid Data reply or contains an unrecognized value.</summary>
        internal static Code? ParseGetResponse(byte[] response)
        {
            var data = Responses.ExtractData(response);
            if (data is null) return null;
            return Enum.IsDefined((Code)data.Value) ? (Code)data.Value : null;
        }
    }

    internal static class Freeze
    {
        internal static readonly byte[] SetOff = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x83, 0xD2, 0x01, 0x00, 0x02, 0x30, 0x00, 0x00];
        internal static readonly byte[] SetOn  = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x13, 0xD3, 0x01, 0x00, 0x02, 0x30, 0x01, 0x00];
        internal static readonly byte[] Get    = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xB0, 0xD2, 0x02, 0x00, 0x02, 0x30, 0x00, 0x00];

        /// <summary>Returns true=frozen, false=not frozen, null if response is not a valid Data reply.</summary>
        internal static bool? ParseGetResponse(byte[] response)
        {
            var data = Responses.ExtractData(response);
            if (data is null) return null;
            return data.Value != 0;
        }
    }

    internal static class AvMute
    {
        internal static readonly byte[] SetOff = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xFE, 0xF0, 0x01, 0x00, 0xA0, 0x20, 0x00, 0x00];
        internal static readonly byte[] SetOn  = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x6E, 0xF1, 0x01, 0x00, 0xA0, 0x20, 0x01, 0x00];
        internal static readonly byte[] Get    = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xCD, 0xF0, 0x02, 0x00, 0xA0, 0x20, 0x00, 0x00];

        /// <summary>Returns true=muted, false=not muted, null if response is not a valid Data reply.</summary>
        internal static bool? ParseGetResponse(byte[] response)
        {
            var data = Responses.ExtractData(response);
            if (data is null) return null;
            return data.Value != 0;
        }
    }

    internal static class Source
    {
        internal enum Input
        {
            Vga            = 0x00,
            CompositeVideo = 0x01,
            Hdmi1          = 0x03,
            Bnc            = 0x04,
            DviD           = 0x09,
            Hdmi2Mhl       = 0x0D,
            HdBaseT        = 0x11,
        }

        internal static readonly byte[] SetHdmi1          = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x0E, 0xD2, 0x01, 0x00, 0x00, 0x20, 0x03, 0x00];
        internal static readonly byte[] SetHdmi2Mhl       = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x6E, 0xD6, 0x01, 0x00, 0x00, 0x20, 0x0D, 0x00];
        internal static readonly byte[] SetDviD           = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xAE, 0xD4, 0x01, 0x00, 0x00, 0x20, 0x09, 0x00];
        internal static readonly byte[] SetVga            = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xFE, 0xD2, 0x01, 0x00, 0x00, 0x20, 0x00, 0x00];
        internal static readonly byte[] SetBnc            = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x3E, 0xD0, 0x01, 0x00, 0x00, 0x20, 0x04, 0x00];
        internal static readonly byte[] SetCompositeVideo = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x6E, 0xD3, 0x01, 0x00, 0x00, 0x20, 0x01, 0x00];
        internal static readonly byte[] SetHdBaseT        = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xAE, 0xDE, 0x01, 0x00, 0x00, 0x20, 0x11, 0x00];
        internal static readonly byte[] Get               = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xCD, 0xD2, 0x02, 0x00, 0x00, 0x20, 0x00, 0x00];

        /// <summary>Returns null if the response is not a valid Data reply or contains an unrecognized input code.</summary>
        internal static Input? ParseGetResponse(byte[] response)
        {
            var data = Responses.ExtractData(response);
            if (data is null) return null;
            return Enum.IsDefined((Input)data.Value) ? (Input)data.Value : null;
        }
    }

    internal static class DisplayMode
    {
        internal enum Mode
        {
            SRgb         = 0x00,
            Movie        = 0x01,
            Game         = 0x03,
            Vivid        = 0x05,
            User1        = 0x10,
            User2        = 0x11,
            DicomSim     = 0x41,
            Bright       = 0x50,
            Presentation = 0x51,
            Tv           = 0x52,
        }

        internal static readonly byte[] SetPresentation = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xB3, 0xCB, 0x01, 0x00, 0xBA, 0x30, 0x51, 0x00];
        internal static readonly byte[] SetBright       = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x23, 0xCA, 0x01, 0x00, 0xBA, 0x30, 0x50, 0x00];
        internal static readonly byte[] SetGame         = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xD3, 0xF6, 0x01, 0x00, 0xBA, 0x30, 0x03, 0x00];
        internal static readonly byte[] SetMovie        = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xB3, 0xF7, 0x01, 0x00, 0xBA, 0x30, 0x01, 0x00];
        internal static readonly byte[] SetVivid        = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x73, 0xF5, 0x01, 0x00, 0xBA, 0x30, 0x05, 0x00];
        internal static readonly byte[] SetTv           = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x43, 0xCB, 0x01, 0x00, 0xBA, 0x30, 0x52, 0x00];
        internal static readonly byte[] SetSRgb         = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x23, 0xF6, 0x01, 0x00, 0xBA, 0x30, 0x00, 0x00];
        internal static readonly byte[] SetDicomSim     = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x73, 0xC6, 0x01, 0x00, 0xBA, 0x30, 0x41, 0x00];
        internal static readonly byte[] SetUser1        = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xE3, 0xFB, 0x01, 0x00, 0xBA, 0x30, 0x10, 0x00];
        internal static readonly byte[] SetUser2        = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x73, 0xFA, 0x01, 0x00, 0xBA, 0x30, 0x11, 0x00];
        internal static readonly byte[] Get             = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x10, 0xF6, 0x02, 0x00, 0xBA, 0x30, 0x00, 0x00];

        /// <summary>Returns null if the response is not a valid Data reply or contains an unrecognized mode code.</summary>
        internal static Mode? ParseGetResponse(byte[] response)
        {
            var data = Responses.ExtractData(response);
            if (data is null) return null;
            return Enum.IsDefined((Mode)data.Value) ? (Mode)data.Value : null;
        }
    }

    internal static class Brightness
    {
        internal static readonly byte[] Increment = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xEF, 0xD2, 0x04, 0x00, 0x03, 0x20, 0x00, 0x00];
        internal static readonly byte[] Decrement = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x3E, 0xD3, 0x05, 0x00, 0x03, 0x20, 0x00, 0x00];
        internal static readonly byte[] Get       = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x89, 0xD2, 0x02, 0x00, 0x03, 0x20, 0x00, 0x00];

        /// <summary>Returns the brightness level, or null if the response is not a valid Data reply.</summary>
        internal static int? ParseGetResponse(byte[] response) => Responses.ExtractData(response);
    }

    internal static class Contrast
    {
        internal static readonly byte[] Increment = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x9B, 0xD3, 0x04, 0x00, 0x04, 0x20, 0x00, 0x00];
        internal static readonly byte[] Decrement = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x4A, 0xD2, 0x05, 0x00, 0x04, 0x20, 0x00, 0x00];
        internal static readonly byte[] Get       = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xFD, 0xD3, 0x02, 0x00, 0x04, 0x20, 0x00, 0x00];

        /// <summary>Returns the contrast level, or null if the response is not a valid Data reply.</summary>
        internal static int? ParseGetResponse(byte[] response) => Responses.ExtractData(response);
    }

    internal static class Aspect
    {
        internal enum Ratio
        {
            FourByThree  = 0x00,
            SixteenByNine  = 0x01,
            LetterBox    = 0x06,
            Native       = 0x08,
            SixteenByTen = 0x0A,
            TwoThreeFiveByOne = 0x0D,
        }

        internal static readonly byte[] Set16x10     = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x3E, 0xD6, 0x01, 0x00, 0x08, 0x20, 0x0A, 0x00];
        internal static readonly byte[] Set4x3       = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x9E, 0xD0, 0x01, 0x00, 0x08, 0x20, 0x00, 0x00];
        internal static readonly byte[] Set16x9      = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x0E, 0xD1, 0x01, 0x00, 0x08, 0x20, 0x01, 0x00];
        internal static readonly byte[] SetLetterBox = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x3E, 0xD3, 0x01, 0x00, 0x08, 0x20, 0x06, 0x00];
        internal static readonly byte[] SetNative    = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x5E, 0xD7, 0x01, 0x00, 0x08, 0x20, 0x08, 0x00];
        internal static readonly byte[] Set235x1     = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x0E, 0xD4, 0x01, 0x00, 0x08, 0x20, 0x0D, 0x00];
        internal static readonly byte[] Get          = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xAD, 0xD0, 0x02, 0x00, 0x08, 0x20, 0x00, 0x00];

        /// <summary>Returns null if the response is not a valid Data reply or contains an unrecognized ratio code.</summary>
        internal static Ratio? ParseGetResponse(byte[] response)
        {
            var data = Responses.ExtractData(response);
            if (data is null) return null;
            return Enum.IsDefined((Ratio)data.Value) ? (Ratio)data.Value : null;
        }
    }

    internal static class Projection
    {
        internal enum Mode
        {
            NormalFront  = 0,
            Rear         = 1,
            RearCeiling  = 2,
            Ceiling      = 3,
        }

        internal static readonly byte[] SetNormalFront = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xC7, 0xD2, 0x01, 0x00, 0x01, 0x30, 0x00, 0x00];
        internal static readonly byte[] SetRear        = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x57, 0xD3, 0x01, 0x00, 0x01, 0x30, 0x01, 0x00];
        internal static readonly byte[] SetCeiling     = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x37, 0xD2, 0x01, 0x00, 0x01, 0x30, 0x03, 0x00];
        internal static readonly byte[] SetRearCeiling = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xA7, 0xD3, 0x01, 0x00, 0x01, 0x30, 0x02, 0x00];
        internal static readonly byte[] Get            = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xF4, 0xD2, 0x02, 0x00, 0x01, 0x30, 0x00, 0x00];

        /// <summary>Returns null if the response is not a valid Data reply or contains an unrecognized mode code.</summary>
        internal static Mode? ParseGetResponse(byte[] response)
        {
            var data = Responses.ExtractData(response);
            if (data is null) return null;
            return Enum.IsDefined((Mode)data.Value) ? (Mode)data.Value : null;
        }
    }

    internal static class Volume
    {
        internal static readonly byte[] Increment = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x57, 0xD3, 0x04, 0x00, 0x01, 0x20, 0x00, 0x00];
        internal static readonly byte[] Decrement = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x86, 0xD2, 0x05, 0x00, 0x01, 0x20, 0x00, 0x00];
        internal static readonly byte[] Get       = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x31, 0xD3, 0x02, 0x00, 0x01, 0x20, 0x00, 0x00];

        /// <summary>Returns the volume level, or null if the response is not a valid Data reply.</summary>
        internal static int? ParseGetResponse(byte[] response) => Responses.ExtractData(response);
    }

    internal static class Mute
    {
        internal static readonly byte[] SetOff = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x46, 0xD3, 0x01, 0x00, 0x02, 0x20, 0x00, 0x00];
        internal static readonly byte[] SetOn  = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xD6, 0xD2, 0x01, 0x00, 0x02, 0x20, 0x01, 0x00];
        internal static readonly byte[] Get    = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x75, 0xD3, 0x02, 0x00, 0x02, 0x20, 0x00, 0x00];

        /// <summary>Returns true=muted, false=not muted, null if response is not a valid Data reply.</summary>
        internal static bool? ParseGetResponse(byte[] response)
        {
            var data = Responses.ExtractData(response);
            if (data is null) return null;
            return data.Value != 0;
        }
    }

    internal static class InternalSpeaker
    {
        internal static readonly byte[] SetOff = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x6E, 0xD5, 0x01, 0x00, 0x1C, 0x20, 0x00, 0x00];
        internal static readonly byte[] SetOn  = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xFE, 0xD4, 0x01, 0x00, 0x1C, 0x20, 0x01, 0x00];
        internal static readonly byte[] Get    = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x5D, 0xD5, 0x02, 0x00, 0x1C, 0x20, 0x00, 0x00];

        /// <summary>Returns true=enabled, false=disabled, null if response is not a valid Data reply.</summary>
        internal static bool? ParseGetResponse(byte[] response)
        {
            var data = Responses.ExtractData(response);
            if (data is null) return null;
            return data.Value != 0;
        }
    }

    internal static class LaserMode
    {
        internal enum Mode
        {
            Normal         = 0x00,
            Eco            = 0x01,
            EcoPlus        = 0x02,
            Dimming        = 0x03,
            ExtremeDimming = 0x04,
            CustomLight    = 0x30,
        }

        internal static readonly byte[] SetNormal         = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x3B, 0x23, 0x01, 0x00, 0x00, 0x33, 0x00, 0x00];
        internal static readonly byte[] SetEco            = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xAB, 0x22, 0x01, 0x00, 0x00, 0x33, 0x01, 0x00];
        internal static readonly byte[] SetEcoPlus        = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x5B, 0x22, 0x01, 0x00, 0x00, 0x33, 0x02, 0x00];
        internal static readonly byte[] SetDimming        = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xCB, 0x23, 0x01, 0x00, 0x00, 0x33, 0x03, 0x00];
        internal static readonly byte[] SetExtremeDimming = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xFB, 0x21, 0x01, 0x00, 0x00, 0x33, 0x04, 0x00];
        internal static readonly byte[] SetCustomLight    = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x3B, 0x37, 0x01, 0x00, 0x00, 0x33, 0x30, 0x00];
        internal static readonly byte[] Get               = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x08, 0x23, 0x02, 0x00, 0x00, 0x33, 0x00, 0x00];

        /// <summary>Returns null if the response is not a valid Data reply or contains an unrecognized mode code.</summary>
        internal static Mode? ParseGetResponse(byte[] response)
        {
            var data = Responses.ExtractData(response);
            if (data is null) return null;
            return Enum.IsDefined((Mode)data.Value) ? (Mode)data.Value : null;
        }
    }

    internal static class CustomLight
    {
        internal static readonly byte[] Increment = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x1A, 0x22, 0x04, 0x00, 0x07, 0x33, 0x00, 0x00];
        internal static readonly byte[] Decrement = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xCB, 0x23, 0x05, 0x00, 0x07, 0x33, 0x00, 0x00];
        internal static readonly byte[] Get       = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x7C, 0x22, 0x02, 0x00, 0x07, 0x33, 0x00, 0x00];

        /// <summary>Returns the custom light level, or null if the response is not a valid Data reply.</summary>
        internal static int? ParseGetResponse(byte[] response) => Responses.ExtractData(response);
    }

    internal static class HorizontalKeystone
    {
        internal static readonly byte[] Increment = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x8F, 0xD0, 0x04, 0x00, 0x0B, 0x20, 0x00, 0x00];
        internal static readonly byte[] Decrement = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x5E, 0xD1, 0x05, 0x00, 0x0B, 0x20, 0x00, 0x00];
        internal static readonly byte[] Get       = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xE9, 0xD0, 0x02, 0x00, 0x0B, 0x20, 0x00, 0x00];

        /// <summary>Returns the horizontal keystone value, or null if the response is not a valid Data reply.</summary>
        internal static int? ParseGetResponse(byte[] response) => Responses.ExtractData(response);
    }

    internal static class VerticalKeystone
    {
        internal static readonly byte[] Increment = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xDF, 0xD3, 0x04, 0x00, 0x07, 0x20, 0x00, 0x00];
        internal static readonly byte[] Decrement = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x0E, 0xD2, 0x05, 0x00, 0x07, 0x20, 0x00, 0x00];
        internal static readonly byte[] Get       = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xB9, 0xD3, 0x02, 0x00, 0x07, 0x20, 0x00, 0x00];

        /// <summary>Returns the vertical keystone value, or null if the response is not a valid Data reply.</summary>
        internal static int? ParseGetResponse(byte[] response) => Responses.ExtractData(response);
    }

    internal static class DigitalZoom
    {
        internal static readonly byte[] Increment = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x5B, 0x5F, 0x04, 0x00, 0x94, 0x22, 0x00, 0x00];
        internal static readonly byte[] Decrement = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x8A, 0x5E, 0x05, 0x00, 0x94, 0x22, 0x00, 0x00];
        internal static readonly byte[] Get       = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x3D, 0x5F, 0x02, 0x00, 0x94, 0x22, 0x00, 0x00];

        /// <summary>Returns the digital zoom level, or null if the response is not a valid Data reply.</summary>
        internal static int? ParseGetResponse(byte[] response) => Responses.ExtractData(response);
    }

    internal static class AutoSource
    {
        internal static readonly byte[] SetOff = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xB6, 0xD6, 0x01, 0x00, 0x16, 0x20, 0x00, 0x00];
        internal static readonly byte[] SetOn  = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x26, 0xD7, 0x01, 0x00, 0x16, 0x20, 0x01, 0x00];
        internal static readonly byte[] Get    = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x85, 0xD6, 0x02, 0x00, 0x16, 0x20, 0x00, 0x00];

        /// <summary>Returns true=enabled, false=disabled, null if response is not a valid Data reply.</summary>
        internal static bool? ParseGetResponse(byte[] response)
        {
            var data = Responses.ExtractData(response);
            if (data is null) return null;
            return data.Value != 0;
        }
    }

    internal static class AutoPowerOn
    {
        internal static readonly byte[] SetOff = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x3B, 0x89, 0x01, 0x00, 0x20, 0x31, 0x00, 0x00];
        internal static readonly byte[] SetOn  = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xAB, 0x88, 0x01, 0x00, 0x20, 0x31, 0x01, 0x00];
        internal static readonly byte[] Get    = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x08, 0x89, 0x02, 0x00, 0x20, 0x31, 0x00, 0x00];

        /// <summary>Returns true=enabled, false=disabled, null if response is not a valid Data reply.</summary>
        internal static bool? ParseGetResponse(byte[] response)
        {
            var data = Responses.ExtractData(response);
            if (data is null) return null;
            return data.Value != 0;
        }
    }

    internal static class KeypadLock
    {
        internal static readonly byte[] SetOff = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x03, 0x96, 0x01, 0x00, 0x11, 0x24, 0x00, 0x00];
        internal static readonly byte[] SetOn  = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x93, 0x97, 0x01, 0x00, 0x11, 0x24, 0x01, 0x00];
        internal static readonly byte[] Get    = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x30, 0x96, 0x02, 0x00, 0x11, 0x24, 0x00, 0x00];

        /// <summary>Returns true=locked, false=unlocked, null if response is not a valid Data reply.</summary>
        internal static bool? ParseGetResponse(byte[] response)
        {
            var data = Responses.ExtractData(response);
            if (data is null) return null;
            return data.Value != 0;
        }
    }

    internal static class LowPowerMode
    {
        internal enum Mode
        {
            OnByLan = 0,
            On      = 1,
        }

        internal static readonly byte[] SetOn      = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x46, 0xD3, 0x01, 0x00, 0x01, 0x60, 0x01, 0x00];
        internal static readonly byte[] SetOnByLan = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xD6, 0xD2, 0x01, 0x00, 0x01, 0x60, 0x00, 0x00];
        internal static readonly byte[] Get        = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xE5, 0xD2, 0x02, 0x00, 0x01, 0x60, 0x00, 0x00];

        /// <summary>Returns null if the response is not a valid Data reply or contains an unrecognized mode code.</summary>
        internal static Mode? ParseGetResponse(byte[] response)
        {
            var data = Responses.ExtractData(response);
            if (data is null) return null;
            return Enum.IsDefined((Mode)data.Value) ? (Mode)data.Value : null;
        }
    }

    internal static class FanSpeed
    {
        internal enum Speed
        {
            Normal = 0,
            High   = 1,
        }

        internal static readonly byte[] SetNormal = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xE3, 0x12, 0x01, 0x00, 0x00, 0x4C, 0x00, 0x00];
        internal static readonly byte[] SetHigh   = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x73, 0x13, 0x01, 0x00, 0x00, 0x4C, 0x01, 0x00];
        internal static readonly byte[] Get       = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xD0, 0x12, 0x02, 0x00, 0x00, 0x4C, 0x00, 0x00];

        /// <summary>Returns null if the response is not a valid Data reply or contains an unrecognized speed code.</summary>
        internal static Speed? ParseGetResponse(byte[] response)
        {
            var data = Responses.ExtractData(response);
            if (data is null) return null;
            return Enum.IsDefined((Speed)data.Value) ? (Speed)data.Value : null;
        }
    }

    internal static class LaserHours
    {
        internal static readonly byte[] GetHigh            = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x2A, 0xFD, 0x02, 0x00, 0x9E, 0x10, 0x00, 0x00];
        internal static readonly byte[] GetLow             = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xC2, 0xFF, 0x02, 0x00, 0x90, 0x10, 0x00, 0x00];
        internal static readonly byte[] GetNormalHigh      = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x31, 0x54, 0x02, 0x00, 0xB1, 0x22, 0x00, 0x00];
        internal static readonly byte[] GetNormalLow       = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xCD, 0x55, 0x02, 0x00, 0xB0, 0x22, 0x00, 0x00];
        internal static readonly byte[] GetEcoHigh         = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x89, 0x55, 0x02, 0x00, 0xB3, 0x22, 0x00, 0x00];
        internal static readonly byte[] GetEcoLow          = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x75, 0x54, 0x02, 0x00, 0xB2, 0x22, 0x00, 0x00];
        internal static readonly byte[] GetEcoPlusHigh     = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x01, 0x55, 0x02, 0x00, 0xB5, 0x22, 0x00, 0x00];
        internal static readonly byte[] GetEcoPlusLow      = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xFD, 0x54, 0x02, 0x00, 0xB4, 0x22, 0x00, 0x00];
        internal static readonly byte[] GetDimmingHigh     = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xB9, 0x54, 0x02, 0x00, 0xB7, 0x22, 0x00, 0x00];
        internal static readonly byte[] GetDimmingLow      = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x45, 0x55, 0x02, 0x00, 0xB6, 0x22, 0x00, 0x00];
        internal static readonly byte[] GetExtremeDimHigh  = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x51, 0x56, 0x02, 0x00, 0xB9, 0x22, 0x00, 0x00];
        internal static readonly byte[] GetExtremeDimLow   = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xAD, 0x57, 0x02, 0x00, 0xB8, 0x22, 0x00, 0x00];
        internal static readonly byte[] GetCustomLightHigh = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xE9, 0x57, 0x02, 0x00, 0xBB, 0x22, 0x00, 0x00];
        internal static readonly byte[] GetCustomLightLow  = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x15, 0x56, 0x02, 0x00, 0xBA, 0x22, 0x00, 0x00];

        /// <summary>
        /// Combines the High and Low 16-bit Data replies into a single 32-bit hour count.
        /// Returns null if either response is not a valid Data reply.
        /// </summary>
        internal static int? CombineHighLow(byte[] highResponse, byte[] lowResponse)
        {
            var high = Responses.ExtractData(highResponse);
            var low  = Responses.ExtractData(lowResponse);
            if (high is null || low is null) return null;
            return (high.Value << 16) | low.Value;
        }
    }

    internal static class VideoInformation
    {
        internal static readonly byte[] GetVActive       = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x7A, 0x86, 0x02, 0x00, 0x12, 0x11, 0x00, 0x00];
        internal static readonly byte[] GetHActive       = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x7A, 0x89, 0x02, 0x00, 0x22, 0x11, 0x00, 0x00];
        internal static readonly byte[] GetVertFrequency = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x8A, 0x83, 0x02, 0x00, 0x06, 0x11, 0x00, 0x00];

        /// <summary>Returns the vertical active line count, or null if the response is not a valid Data reply.</summary>
        internal static int? ParseVActiveResponse(byte[] response) => Responses.ExtractData(response);

        /// <summary>Returns the horizontal active pixel count, or null if the response is not a valid Data reply.</summary>
        internal static int? ParseHActiveResponse(byte[] response) => Responses.ExtractData(response);

        /// <summary>
        /// Returns the vertical frequency in Hz. The device reports fV[Hz] x 100, so this divides by 100.
        /// Returns null if the response is not a valid Data reply.
        /// </summary>
        internal static float? ParseVertFrequencyResponse(byte[] response)
        {
            var data = Responses.ExtractData(response);
            if (data is null) return null;
            return data.Value / 100.0f;
        }
    }

    internal static class NetworkStatus
    {
        internal static readonly byte[] Get = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xB5, 0x5F, 0x02, 0x00, 0x92, 0x22, 0x00, 0x00];

        /// <summary>Returns true=connected, false=disconnected, null if response is not a valid Data reply.</summary>
        internal static bool? ParseGetResponse(byte[] response)
        {
            var data = Responses.ExtractData(response);
            if (data is null) return null;
            return data.Value != 0;
        }
    }

    internal static class SecurityLockStatus
    {
        internal static readonly byte[] Get = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xC9, 0x37, 0x02, 0x00, 0x10, 0x36, 0x00, 0x00];

        /// <summary>Returns true=locked, false=unlocked, null if response is not a valid Data reply.</summary>
        internal static bool? ParseGetResponse(byte[] response)
        {
            var data = Responses.ExtractData(response);
            if (data is null) return null;
            return data.Value != 0;
        }
    }

    internal static class ResetAll
    {
        internal static readonly byte[] Execute = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0x98, 0x8D, 0x06, 0x00, 0x30, 0x71, 0x00, 0x00];
    }

    internal static class ActiveSource
    {
        /// <summary>Same command bytes as <see cref="Source.Get"/>.</summary>
        internal static readonly byte[] Get = [0xBE, 0xEF, 0x03, 0x06, 0x00, 0xCD, 0xD2, 0x02, 0x00, 0x00, 0x20, 0x00, 0x00];

        /// <summary>Returns null if the response is not a valid Data reply or contains an unrecognized input code.</summary>
        internal static Source.Input? ParseGetResponse(byte[] response) => Source.ParseGetResponse(response);
    }
}