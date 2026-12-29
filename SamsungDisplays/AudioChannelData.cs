namespace SamsungDisplays;

/// <summary>
/// Tracks the configuration and last-known state of the display's single audio output channel
/// (the built-in speakers) for the <see cref="Qb75RTcp"/> plugin.
/// </summary>
public class AudioChannelData
{
    public int Level { get; set; }
    public bool Mute { get; set; }
    public List<string> Tags { get; init; } = [];
    public string Id { get; init; } = string.Empty;
    public string LevelTag { get; init; } = string.Empty;
    public string MuteTag { get; init; } = string.Empty;
    public string RouterTag { get; init; } = string.Empty;
    public int RouterIndex { get; init; }
}
