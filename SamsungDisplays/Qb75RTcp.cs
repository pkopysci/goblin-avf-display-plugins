using Crestron.SimplSharp;
using goblin_tools.GenericEventArgs;
using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;
using goblin_tools.NetComs;
using GoblinHardware.AudioDevices;
using GoblinHardware.BaseDevice;
using GoblinHardware.DisplayDevices;
using GoblinHardware.Routable;
using SamsungDisplays.SamsungMdc;

namespace SamsungDisplays;

/// <summary>
/// TCP control for the Samsung QB75R-T commercial display over the Samsung MDC protocol, using
/// <see cref="Net8TcpClient"/> (a .NET 8 <see cref="System.Net.Sockets.TcpClient"/> wrapper) for the
/// transport.
/// </summary>
/// <remarks>
/// The display listens for MDC commands on fixed TCP port 1515. Power on over LAN requires the
/// display's Network Standby setting to be on, otherwise the MDC server is unavailable in standby.
/// <para>
/// Video routing selects the display's video input (<see cref="IVideoRoutable"/>). Audio control
/// (<see cref="IAudioControl"/>) targets the display's built-in speakers as a single output channel;
/// the display has no separately addressable audio inputs or presets, so those members are no-ops.
/// </para>
/// </remarks>
public class Qb75RTcp : BaseDevice, IDisplayDevice, IVideoRoutable, IAudioControl, IDisposable
{
    private const int DefaultPort = 1515;     // Samsung MDC fixed TCP port
    private const int PollTime = 60000;       // 60 seconds
    private const int OfflineTimeout = 90000; // 90 seconds
    private const int TcpBufferSize = 1024;
    private const int MaxRxBufferLength = 256;

    /// <summary>The display has a single video output (the panel).</summary>
    private const uint PanelOutput = 1;

    /// <summary>Maps configuration source numbers to the MDC input-select value they select.</summary>
    private static readonly Dictionary<uint, byte> SourceInputs = new()
    {
        [1] = MdcCommands.InputHdmi1,
        [2] = MdcCommands.InputHdmi2,
        [3] = MdcCommands.InputHdmi3,
        [4] = MdcCommands.InputDisplayPort,
    };

    private Net8TcpClient? _client;
    private CTimer? _pollTimer;
    private CTimer? _offlineTimer;
    private bool _pollEnabled;
    private bool _disposed;
    private ushort _offlineErrorCount;
    private uint _currentSource;
    private AudioChannelData _audioChannel = new();

    private readonly List<byte> _rxBuffer = [];
    private readonly object _rxLock = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="Qb75RTcp"/> class.
    /// </summary>
    public Qb75RTcp()
    {
        Manufacturer = "Samsung";
        Model = "QB75R-T";
    }

    /// <summary>Allows an object to try to free resources and perform other cleanup operations before it is reclaimed by garbage collection.</summary>
    ~Qb75RTcp()
    {
        Dispose(disposing: false);
    }

    /// <inheritdoc/>
    public event EventHandler<GenericSingleEventArgs<string>>? PowerChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericDualEventArgs<string, uint>>? VideoRouteChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericDualEventArgs<string, string>>? AudioInputLevelChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericDualEventArgs<string, string>>? AudioInputMuteChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericDualEventArgs<string, string>>? AudioOutputLevelChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericDualEventArgs<string, string>>? AudioOutputMuteChanged;

    /// <inheritdoc/>
    public bool EnableReconnect { get; set; } = true;

    /// <inheritdoc/>
    public bool PowerState { get; private set; }

    /// <summary>
    /// Gets or sets the Display ID assigned to the display in the OSD menu. Valid range is 0-254;
    /// defaults to 0 (direct connection). Set to 254 (0xFE) to broadcast to every display.
    /// </summary>
    public byte DisplayId { get; set; } = MdcCommands.DirectId;

    /// <inheritdoc/>
    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc/>
    public override void Connect()
    {
        if (!IsInitialized || IsOnline) return;

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"{nameof(Connect)}()"
        );

        _client?.Connect();
    }

    /// <inheritdoc/>
    public override void Disconnect()
    {
        if (!IsInitialized || !(_client?.Connected ?? false)) return;

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"{nameof(Disconnect)}()"
        );

        _client?.Disconnect();
    }

    /// <inheritdoc/>
    public void EnablePolling()
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"{nameof(EnablePolling)}()"
        );

        _pollEnabled = true;
        if (!IsInitialized || !(_client?.Connected ?? false)) return;

        _pollTimer ??= new CTimer(PollTimerCallback, PollTime);
    }

    /// <inheritdoc/>
    public void DisablePolling()
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"{nameof(DisablePolling)}()"
        );

        _pollEnabled = false;
        if (!IsInitialized || !(_client?.Connected ?? false)) return;

        _pollTimer?.Stop();
        _pollTimer?.Dispose();
        _pollTimer = null;
    }

    /// <inheritdoc/>
    /// <remarks>If 'port' is 0 or less, the display's fixed control port (1515) is used.</remarks>
    public void Initialize(string ipAddress, int port, string label, string id)
    {
        IsInitialized = false;
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(ipAddress))
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                nameof(Qb75RTcp),
                "Initialize() - arguments 'ipAddress' and 'id' cannot be empty. Aborting device initialization."
            );

            return;
        }

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            id,
            $"Initialize({ipAddress}, {port}, {label}, {id})"
        );

        try
        {
            Label = label;
            Id = id;

            if (_client != null)
            {
                UnsubscribeClient();
                _client.Disconnect();
                _client.Dispose();
            }

            _client = new Net8TcpClient(ipAddress, port > 0 ? port : DefaultPort, TcpBufferSize);
            SubscribeClient();

            IsInitialized = true;
        }
        catch (Exception ex)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                id,
                $"Failed to initialize device: {ex.Message}");
        }
    }

    /// <inheritdoc/>
    public void PowerOn()
    {
        if (!IsInitialized || _client == null || !_client.Connected) return;

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"{nameof(PowerOn)}()"
        );

        try
        {
            _offlineErrorCount = 0;
            _client.Send(MdcCommands.Build(DisplayId, MdcCommands.PowerControl, MdcCommands.PowerOnValue));
            EnablePolling();

            PowerState = true;
            PowerChanged?.Invoke(this, new GenericSingleEventArgs<string>(Id));
        }
        catch (Exception ex)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"PowerOn() - failed to send command: {ex.Message}");
        }
    }

    /// <inheritdoc/>
    public void PowerOff()
    {
        if (!IsInitialized || _client == null) return;

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"{nameof(PowerOff)}()"
        );

        try
        {
            _client.Send(MdcCommands.Build(DisplayId, MdcCommands.PowerControl, MdcCommands.PowerOffValue));

            PowerState = false;
            PowerChanged?.Invoke(this, new GenericSingleEventArgs<string>(Id));
        }
        catch (Exception ex)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"PowerOff() - failed to send command: {ex.Message}");
        }
    }

    // ── IVideoRoutable ────────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public uint GetCurrentVideoSource(uint output) => _currentSource;

    /// <inheritdoc/>
    /// <remarks>
    /// The display has a single output (the panel), so <paramref name="output"/> is ignored.
    /// <paramref name="source"/> maps 1 = HDMI1, 2 = HDMI2, 3 = HDMI3, 4 = DisplayPort.
    /// </remarks>
    public void RouteVideo(uint source, uint output)
    {
        if (!IsInitialized || _client == null || !_client.Connected) return;

        if (!SourceInputs.TryGetValue(source, out var input))
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"RouteVideo() - source {source} is out of range.");
            return;
        }

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"RouteVideo({source}, {output})");

        _client.Send(MdcCommands.Build(DisplayId, MdcCommands.InputControl, input));
    }

    /// <inheritdoc/>
    /// <remarks>The display cannot blank a single output, so this is a no-op.</remarks>
    public void ClearVideoRoute(uint output)
    {
        Logger.Warn(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            string.IsNullOrEmpty(Id) ? nameof(Qb75RTcp) : Id,
            "ClearVideoRoute() - display does not support clearing a video route.");
    }

    // ── IAudioControl ─────────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public IEnumerable<string> GetAudioPresetIds()
    {
        return [];
    }

    /// <inheritdoc/>
    public IEnumerable<string> GetAudioInputIds()
    {
        return [];
    }

    /// <inheritdoc/>
    public IEnumerable<string> GetAudioOutputIds()
    {
        if (!IsInitialized || string.IsNullOrEmpty(_audioChannel.Id)) return [];
        return [_audioChannel.Id];
    }

    /// <inheritdoc/>
    public void SetAudioInputLevel(string id, int level)
    {
        Logger.Warn(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            string.IsNullOrEmpty(Id) ? nameof(Qb75RTcp) : Id,
            "SetAudioInputLevel() - device does not support input audio controls.");
    }

    /// <inheritdoc/>
    public int GetAudioInputLevel(string id)
    {
        Logger.Warn(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            string.IsNullOrEmpty(Id) ? nameof(Qb75RTcp) : Id,
            "GetAudioInputLevel() - device does not support input audio controls.");
        return 0;
    }

    /// <inheritdoc/>
    public void SetAudioInputMute(string id, bool mute)
    {
        Logger.Warn(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            string.IsNullOrEmpty(Id) ? nameof(Qb75RTcp) : Id,
            "SetAudioInputMute() - device does not support input audio controls.");
    }

    /// <inheritdoc/>
    public bool GetAudioInputMute(string id)
    {
        Logger.Warn(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            string.IsNullOrEmpty(Id) ? nameof(Qb75RTcp) : Id,
            "GetAudioInputMute() - device does not support input audio controls.");
        return false;
    }

    /// <inheritdoc/>
    public void SetAudioOutputLevel(string id, int level)
    {
        if (!IsInitialized || _client == null || !_client.Connected) return;
        if (!IsOutputChannel(id, nameof(SetAudioOutputLevel))) return;

        if (level is < 0 or > 100)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"SetAudioOutputLevel() - level {level} is out of range 0-100.");
            return;
        }

        _client.Send(MdcCommands.Build(DisplayId, MdcCommands.VolumeControl, (byte)level));
    }

    /// <inheritdoc/>
    public int GetAudioOutputLevel(string id)
    {
        return IsOutputChannel(id, nameof(GetAudioOutputLevel)) ? _audioChannel.Level : 0;
    }

    /// <inheritdoc/>
    public void SetAudioOutputMute(string id, bool mute)
    {
        if (!IsInitialized || _client == null || !_client.Connected) return;
        if (!IsOutputChannel(id, nameof(SetAudioOutputMute))) return;

        var value = mute ? MdcCommands.OnValue : MdcCommands.OffValue;
        _client.Send(MdcCommands.Build(DisplayId, MdcCommands.MuteControl, value));
    }

    /// <inheritdoc/>
    public bool GetAudioOutputMute(string id)
    {
        return IsOutputChannel(id, nameof(GetAudioOutputMute)) && _audioChannel.Mute;
    }

    /// <inheritdoc/>
    public void RecallAudioPreset(string id)
    {
        Logger.Warn(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            string.IsNullOrEmpty(Id) ? nameof(Qb75RTcp) : Id,
            "RecallAudioPreset() - device does not support audio presets.");
    }

    /// <inheritdoc/>
    public void AddInputChannel(
        string id,
        string levelTag,
        string muteTag,
        int bankIndex,
        int levelMax,
        int levelMin,
        int routerIndex,
        List<string> tags)
    {
        Logger.Warn(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            string.IsNullOrEmpty(Id) ? nameof(Qb75RTcp) : Id,
            "AddInputChannel() - device does not support input audio controls.");
    }

    /// <inheritdoc/>
    /// <remarks>The display has one audio output (the speakers); adding another replaces it.</remarks>
    public void AddOutputChannel(
        string id,
        string levelTag,
        string muteTag,
        string routerTag,
        int routerIndex,
        int bankIndex,
        int levelMax,
        int levelMin,
        List<string> tags)
    {
        if (!IsInitialized) return;
        if (!string.IsNullOrEmpty(_audioChannel.Id))
        {
            Logger.Warn(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"AddOutputChannel() - device only supports one output channel. Overriding {_audioChannel.Id} with {id}.");
        }

        _audioChannel = new AudioChannelData
        {
            Id = id,
            LevelTag = levelTag,
            MuteTag = muteTag,
            RouterTag = routerTag,
            RouterIndex = routerIndex,
            Tags = tags
        };
    }

    /// <inheritdoc/>
    public void AddPreset(string id, string bank, int index)
    {
        Logger.Warn(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            string.IsNullOrEmpty(Id) ? nameof(Qb75RTcp) : Id,
            "AddPreset() - device does not support audio presets.");
    }

    /// <summary>
    /// Releases managed and unmanaged resources used by this instance.
    /// </summary>
    /// <param name="disposing">true if called from Dispose(), false if called from the finalizer.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (_disposed) return;
        if (disposing)
        {
            _pollTimer?.Dispose();
            _offlineTimer?.Dispose();

            UnsubscribeClient();
            _client?.Disconnect();
            _client?.Dispose();
        }

        _disposed = true;
    }

    private void SubscribeClient()
    {
        if (_client == null) return;
        _client.RxBytesReceived += ClientBytesReceived;
        _client.ClientConnected += ClientConnected;
        _client.StatusChanged += ClientStatusChanged;
        _client.ConnectionFailed += ClientConnectionFailed;
        _client.ReconnectTime = 3000;
        _client.EnableReconnect = true;
    }

    private void UnsubscribeClient()
    {
        if (_client == null) return;
        _client.RxBytesReceived -= ClientBytesReceived;
        _client.ClientConnected -= ClientConnected;
        _client.StatusChanged -= ClientStatusChanged;
        _client.ConnectionFailed -= ClientConnectionFailed;
    }

    private void ClientConnected(object? sender, EventArgs args)
    {
        _offlineTimer?.Stop();
        _offlineTimer?.Dispose();
        _offlineTimer = null;
        _offlineErrorCount = 0;

        lock (_rxLock)
        {
            _rxBuffer.Clear();
        }

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"{nameof(ClientConnected)}()"
        );

        try
        {
            IsOnline = true;
            NotifyOnlineStatus();

            _client!.Send(MdcCommands.BuildQuery(DisplayId, MdcCommands.StatusControl));
            EnablePolling();
        }
        catch (Exception ex)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"ClientConnected() - Failed to start polling: {ex.Message}");
        }
    }

    private void ClientStatusChanged(object? sender, EventArgs args)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"ClientStatusChanged() - Connected: {_client?.Connected ?? false}");

        IsOnline = _client?.Connected ?? false;

        if (PowerState)
        {
            NotifyConnectionChange(string.Empty);
        }

        if (!IsOnline && EnableReconnect)
        {
            _pollTimer?.Stop();
            _pollTimer?.Dispose();
            _pollTimer = null;
            _offlineTimer ??= new CTimer(OfflineTimerCallback, OfflineTimeout);
        }
    }

    private void ClientConnectionFailed(object? sender, GenericSingleEventArgs<Exception> args)
    {
        _pollTimer?.Stop();
        _pollTimer?.Dispose();
        _pollTimer = null;

        IsOnline = false;
        if (PowerState)
        {
            NotifyConnectionChange($"{nameof(ClientConnectionFailed)}() - Connection failed with status: {args.Arg.Message}");
        }

        if (EnableReconnect)
        {
            _offlineTimer ??= new CTimer(OfflineTimerCallback, OfflineTimeout);
        }
    }

    private void ClientBytesReceived(object? sender, GenericSingleEventArgs<byte[]> args)
    {
        // Replies are binary and can arrive split across reads or several to a read, so buffer the
        // bytes and pull out whole frames as they complete.
        List<byte[]> frames;
        lock (_rxLock)
        {
            _rxBuffer.AddRange(args.Arg);
            frames = MdcCommands.ExtractFrames(_rxBuffer);

            if (_rxBuffer.Count > MaxRxBufferLength)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"ClientBytesReceived() - discarding {_rxBuffer.Count} unframed bytes.");
                _rxBuffer.Clear();
            }
        }

        foreach (var frame in frames)
        {
            HandleReply(frame);
        }
    }

    private void HandleReply(byte[] frame)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"HandleReply() - {Convert.ToHexString(frame)}");

        if (!MdcCommands.IsReply(frame)) return;

        // When broadcasting (ID 0xFE), each display replies with its own ID, so accept any.
        if (DisplayId != MdcCommands.BroadcastId && MdcCommands.ReplyId(frame) != DisplayId)
        {
            Logger.Debug(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"HandleReply() - ignoring reply for display ID {MdcCommands.ReplyId(frame)}. Expected {DisplayId}.");
            return;
        }

        if (!MdcCommands.IsAck(frame))
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"HandleReply() - display rejected command {MdcCommands.ReplyCommand(frame):X2}.");
            return;
        }

        switch (MdcCommands.ReplyCommand(frame))
        {
            case MdcCommands.StatusControl:
                // [power][volume][mute][input][aspect]...
                HandlePowerReply(MdcCommands.ReplyValue(frame, 0));
                HandleVolumeReply(MdcCommands.ReplyValue(frame, 1));
                HandleMuteReply(MdcCommands.ReplyValue(frame, 2));
                HandleInputReply(MdcCommands.ReplyValue(frame, 3));
                break;
            case MdcCommands.PowerControl:
                HandlePowerReply(MdcCommands.ReplyValue(frame));
                break;
            case MdcCommands.VolumeControl:
                HandleVolumeReply(MdcCommands.ReplyValue(frame));
                break;
            case MdcCommands.MuteControl:
                HandleMuteReply(MdcCommands.ReplyValue(frame));
                break;
            case MdcCommands.InputControl:
                HandleInputReply(MdcCommands.ReplyValue(frame));
                break;
        }
    }

    private void HandlePowerReply(int value)
    {
        bool newState;
        if (value == MdcCommands.PowerOnValue)
        {
            newState = true;
        }
        else if (value == MdcCommands.PowerOffValue)
        {
            newState = false;
        }
        else
        {
            return;
        }

        if (newState == PowerState) return;

        PowerState = newState;
        PowerChanged?.Invoke(this, new GenericSingleEventArgs<string>(Id));
    }

    private void HandleVolumeReply(int value)
    {
        if (value is < 0 or > 100 || value == _audioChannel.Level) return;
        if (string.IsNullOrEmpty(_audioChannel.Id)) return;

        _audioChannel.Level = value;
        AudioOutputLevelChanged?.Invoke(this, new GenericDualEventArgs<string, string>(Id, _audioChannel.Id));
    }

    private void HandleMuteReply(int value)
    {
        if (value < 0) return;
        var newState = value == MdcCommands.OnValue;
        if (newState == _audioChannel.Mute || string.IsNullOrEmpty(_audioChannel.Id)) return;

        _audioChannel.Mute = newState;
        AudioOutputMuteChanged?.Invoke(this, new GenericDualEventArgs<string, string>(Id, _audioChannel.Id));
    }

    private void HandleInputReply(int value)
    {
        uint source = value switch
        {
            MdcCommands.InputHdmi1 => 1,
            MdcCommands.InputHdmi2 => 2,
            MdcCommands.InputHdmi3 => 3,
            MdcCommands.InputDisplayPort => 4,
            _ => 0
        };

        if (source == 0 || source == _currentSource) return;

        _currentSource = source;
        VideoRouteChanged?.Invoke(this, new GenericDualEventArgs<string, uint>(Id, PanelOutput));
    }

    private bool IsOutputChannel(string id, string callingMethod)
    {
        if (!string.IsNullOrEmpty(_audioChannel.Id) && _audioChannel.Id == id) return true;

        Logger.Error(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            string.IsNullOrEmpty(Id) ? nameof(Qb75RTcp) : Id,
            $"{callingMethod}() - unknown output channel '{id}'.");
        return false;
    }

    private void PollTimerCallback(object? cbObj)
    {
        if (!_pollEnabled || !(_client?.Connected ?? false)) return;

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"{nameof(PollTimerCallback)}()"
        );

        try
        {
            // Status control returns power, volume, mute and input in a single reply.
            _client.Send(MdcCommands.BuildQuery(DisplayId, MdcCommands.StatusControl));
            _pollTimer?.Reset(PollTime);
        }
        catch (Exception ex)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"PollTimerCallback() - Failed to send poll command: {ex.Message}");
        }
    }

    private void OfflineTimerCallback(object? obj)
    {
        try
        {
            IsOnline = false;

            if (PowerState)
            {
                NotifyConnectionChange(string.Empty);
            }

            _client?.Disconnect();
            _client?.Connect();
            _offlineTimer?.Reset(OfflineTimeout);
        }
        catch (Exception ex)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"OfflineTimerCallback() - Failed to reconnect: {ex.Message}");
        }
    }

    private void NotifyConnectionChange(string message)
    {
        if (IsOnline)
        {
            _offlineErrorCount = 0;
            NotifyOnlineStatus();
            return;
        }

        if (_offlineErrorCount > 5) return;

        _offlineErrorCount++;
        NotifyOnlineStatus();

        if (string.IsNullOrEmpty(message)) return;

        Logger.Error(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            message
        );
    }
}
