namespace SamsungDisplays.SamsungMdc;

/// <summary>
/// Samsung MDC (Multiple Display Control) protocol commands and framing for the Samsung commercial
/// display line, per the Samsung MDC protocol. Com spec: TCP port 1515 (same packets as RS-232),
/// binary packets framed by an explicit data-length byte and terminated with a checksum.
/// </summary>
/// <remarks>
/// Command packets use the format [Header][Command][ID][Length][Data...][Checksum], where Header is
/// always 0xAA, Length is the number of data bytes, and Checksum is
/// (Command + ID + Length + Sum(Data)) &amp; 0xFF (the header is not included).
/// <para>
/// Replies use the format [Header][0xFF][ID][Length][ACK/NAK][Command][Data...][Checksum]; the
/// ACK/NAK and original command bytes are counted in Length. A reply checksum covers every byte
/// except the header and the checksum itself.
/// </para>
/// </remarks>
internal static class MdcCommands
{
    /// <summary>First byte of every command and reply packet.</summary>
    public const byte Header = 0xAA;

    /// <summary>Second byte of every reply packet (fixed by the protocol).</summary>
    public const byte ReplyMarker = 0xFF;

    /// <summary>Display ID for a direct one-to-one connection.</summary>
    public const byte DirectId = 0x00;

    /// <summary>Display ID that broadcasts a command to every display on the bus.</summary>
    public const byte BroadcastId = 0xFE;

    /// <summary>Smallest possible packet: header, marker/id, id/len, len, checksum.</summary>
    public const int MinFrameLength = 5;

    // ── Command codes ─────────────────────────────────────────────────────────────
    /// <summary>Status control: queries power, volume, mute, input, aspect and timers at once.</summary>
    public const byte StatusControl = 0x00;

    /// <summary>Power control: sets or queries the display's power state.</summary>
    public const byte PowerControl = 0x11;

    /// <summary>Volume control: sets or queries the speaker volume (0-100).</summary>
    public const byte VolumeControl = 0x12;

    /// <summary>Mute control: sets or queries the speaker mute state.</summary>
    public const byte MuteControl = 0x13;

    /// <summary>Input select: sets or queries the active video source.</summary>
    public const byte InputControl = 0x14;

    // ── Power values ──────────────────────────────────────────────────────────────
    public const byte PowerOffValue = 0x00;
    public const byte PowerOnValue = 0x01;
    public const byte RebootValue = 0x02;

    // ── On/off values (shared by mute and other toggles) ──────────────────────────
    public const byte OffValue = 0x00;
    public const byte OnValue = 0x01;

    // ── Volume range ──────────────────────────────────────────────────────────────
    public const byte MinVolume = 0x00; // 0
    public const byte MaxVolume = 0x64; // 100

    // ── Input source values ───────────────────────────────────────────────────────
    public const byte InputHdmi1 = 0x21;
    public const byte InputHdmi2 = 0x23;
    public const byte InputHdmi3 = 0x31;
    public const byte InputDisplayPort = 0x25;

    // ── Reply ACK/NAK markers ─────────────────────────────────────────────────────
    public const byte Ack = 0x41; // 'A'
    public const byte Nak = 0x4E; // 'N'

    /// <summary>
    /// Builds a command packet, e.g. <c>AA 11 00 01 01 13</c> to power on the directly connected
    /// display.
    /// </summary>
    /// <param name="id">The display ID (0x00 direct, 0xFE broadcast, or a configured ID).</param>
    /// <param name="command">The command code.</param>
    /// <param name="data">The command's data bytes; omit for a query.</param>
    public static byte[] Build(byte id, byte command, params byte[] data)
    {
        var length = (byte)data.Length;
        var packet = new byte[MinFrameLength + data.Length];

        packet[0] = Header;
        packet[1] = command;
        packet[2] = id;
        packet[3] = length;
        Array.Copy(data, 0, packet, 4, data.Length);
        packet[^1] = Checksum(command, id, length, data);

        return packet;
    }

    /// <summary>Builds a query packet (no data bytes) for the given command.</summary>
    public static byte[] BuildQuery(byte id, byte command) => Build(id, command);

    /// <summary>
    /// Pulls every complete, checksum-valid frame out of a running receive buffer. Leading noise is
    /// discarded, a trailing partial frame is left in place for the next read, and frames that fail
    /// the checksum are dropped. Consumed bytes are removed from <paramref name="buffer"/>.
    /// </summary>
    public static List<byte[]> ExtractFrames(List<byte> buffer)
    {
        var frames = new List<byte[]>();

        while (true)
        {
            // Resync: drop anything before the next header byte.
            while (buffer.Count > 0 && buffer[0] != Header)
            {
                buffer.RemoveAt(0);
            }

            if (buffer.Count < MinFrameLength) break;

            var total = buffer[3] + MinFrameLength;
            if (buffer.Count < total) break;

            var frame = buffer.GetRange(0, total).ToArray();
            buffer.RemoveRange(0, total);

            if (ValidateChecksum(frame))
            {
                frames.Add(frame);
            }
        }

        return frames;
    }

    /// <summary>True if the frame is a reply packet (second byte is the reply marker).</summary>
    public static bool IsReply(byte[] frame) => frame.Length >= MinFrameLength && frame[1] == ReplyMarker;

    /// <summary>The display ID a reply was sent by.</summary>
    public static byte ReplyId(byte[] frame) => frame[2];

    /// <summary>True if the reply is an acknowledgement, false if it is a NAK.</summary>
    public static bool IsAck(byte[] frame) => frame[4] == Ack;

    /// <summary>The original command code a reply is answering.</summary>
    public static byte ReplyCommand(byte[] frame) => frame[5];

    /// <summary>
    /// A response-data byte of a reply by its position after the original command byte. Index 0 is
    /// the first value (e.g. power state, volume level, mute state or input source for the matching
    /// single-value replies, or power in a status-control reply). Returns -1 if the reply is too
    /// short to contain the requested byte.
    /// </summary>
    /// <remarks>
    /// The status-control reply (<see cref="StatusControl"/>) packs several values: index 0 = power,
    /// 1 = volume, 2 = mute, 3 = input, 4 = aspect.
    /// </remarks>
    public static int ReplyValue(byte[] frame, int index = 0)
        => frame.Length > 6 + index ? frame[6 + index] : -1;

    /// <summary>Verifies a frame's trailing checksum against its contents.</summary>
    public static bool ValidateChecksum(byte[] frame)
    {
        if (frame.Length < MinFrameLength) return false;

        var sum = 0;
        for (var i = 1; i < frame.Length - 1; i++)
        {
            sum += frame[i];
        }

        return (byte)(sum & 0xFF) == frame[^1];
    }

    private static byte Checksum(byte command, byte id, byte length, byte[] data)
    {
        var sum = command + id + length;
        foreach (var b in data)
        {
            sum += b;
        }

        return (byte)(sum & 0xFF);
    }
}
