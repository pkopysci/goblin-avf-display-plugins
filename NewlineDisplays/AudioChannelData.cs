namespace NewlineDisplays;

public class AudioChannelData()
{
  public int Level { get; set; }
  public bool Mute { get; set; }
  public List<string> Tags { get; init; } = [];
  public string Id { get; init; } = string.Empty;
  public string LevelTag { get; init; } = string.Empty;
  public string MuteTag { get; init; } = string.Empty;
  public string RouterTag{ get; init; } = string.Empty;
  public int RouterIndex { get; init; }
}