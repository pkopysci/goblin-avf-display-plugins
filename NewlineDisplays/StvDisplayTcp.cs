using Crestron.SimplSharp;
using goblin_tools.GenericEventArgs;
using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;
using goblin_tools.NetComs;
using GoblinHardware.BaseDevice;
using GoblinHardware.DisplayDevices;
using GoblinHardware.Routable;

namespace NewlineDisplays;

/// <summary>
/// Same implementation as <see cref="StvDisplayTcp"/>, using <see cref="Net8TcpClient"/> (a .NET 8
/// <see cref="System.Net.Sockets.TcpClient"/> wrapper) for the transport instead of the
/// Crestron-specific BasicTcpClient.
/// </summary>
public class StvDisplayTcp : BaseDevice, IDisplayDevice, IVideoRoutable, IDisposable
{
    private const int OfflineTimeout = 60000;
    private const int PollTime = 60000;

    private readonly Dictionary<StvCommands, Action<byte[]>> _commandHandlers;

    private CTimer? _pollTimer;
    private CTimer? _offlineTimer;
    private Net8TcpClient? _client;
    private bool _pollEnabled;
    private bool _disposed;
    private uint _currentSource;
    private AudioChannelData _audioChannel = new();
    private bool _offlineTimerActive;

    public StvDisplayTcp()
    {
        Manufacturer = "Newline";
        Model = "STV+ Smart TV";
        _commandHandlers = new Dictionary<StvCommands, Action<byte[]>>()
        {
            [StvCommands.PowerOn] = _ => HandlePowerAck(true),
            [StvCommands.PowerOff] = _ => HandlePowerAck(false),
            [StvCommands.PowerQuery] = HandlePowerQueryResponse,
            [StvCommands.MuteOn] = _ => HandleMuteAck(true),
            [StvCommands.MuteOff] = _ => HandleMuteAck(false),
            [StvCommands.MuteQuery] = HandleMuteQueryResponse,
            [StvCommands.InputHdmi1] = _ => HandleInputAck(StvCommands.InputHdmi1),
            [StvCommands.InputHdmi2] = _ => HandleInputAck(StvCommands.InputHdmi2),
            [StvCommands.InputHdmi3] = _ => HandleInputAck(StvCommands.InputHdmi3),
            [StvCommands.InputQuery] = HandleInputQueryResponse,
            [StvCommands.VolumeQuery] = HandleVolumeQueryResponse,
            [StvCommands.VolumeSet] = HandleVolumeSetAck
        };
    }

    ~StvDisplayTcp()
    {
        Dispose(false);
    }

    public event EventHandler<GenericDualEventArgs<string, uint>>? VideoRouteChanged;
    public event EventHandler<GenericSingleEventArgs<string>>? PowerChanged;
    public event EventHandler<GenericDualEventArgs<string, string>>? AudioOutputLevelChanged;
    public event EventHandler<GenericDualEventArgs<string, string>>? AudioOutputMuteChanged;
    public bool PowerState { get; private set; }
    public bool EnableReconnect { get; set; }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    public override void Connect()
    {
        Logger.Debug(LogServiceTypes.Hardware, LogDeviceTypes.Display, Id, $"{nameof(Connect)}()");

        if (CheckIfNotInitialized(nameof(Connect)) || IsOnline) return;
        _client?.Connect();
        base.Connect();
    }

    public override void Disconnect()
    {
        Logger.Debug(LogServiceTypes.Hardware, LogDeviceTypes.Display, Id, $"{nameof(Disconnect)}()");

        if (CheckIfNotInitialized(nameof(Disconnect)) || !IsOnline) return;
        _pollTimer?.Dispose();
        _offlineTimer?.Dispose();
        _offlineTimer = null;
        _client?.Disconnect();
        base.Disconnect();
    }

    public void PowerOn()
    {
        if (CheckIfNotInitialized(nameof(PowerOn)) || !IsOnline) return;

        Logger.Debug(LogServiceTypes.Hardware, LogDeviceTypes.Display, Id, $"{nameof(PowerOn)}()");
        RunPowerOnLogic();
    }

    public void PowerOff()
    {
        if (CheckIfNotInitialized(nameof(PowerOff)) || !IsOnline) return;
        Logger.Debug(LogServiceTypes.Hardware, LogDeviceTypes.Display, Id, $"{nameof(PowerOff)}()");
        Send(StvCommandTools.Commands[StvCommands.PowerOff]);
        PowerState = true;
        var temp = PowerChanged;
        temp?.Invoke(this, new GenericSingleEventArgs<string>(Id));
    }

    public void EnablePolling()
    {
        _pollEnabled = true;
    }

    public void DisablePolling()
    {
        _pollEnabled = false;
        _pollTimer?.Dispose();
    }

    public void Initialize(string ipAddress, int port, string label, string id)
    {
        Logger.Debug(LogServiceTypes.Hardware, LogDeviceTypes.Display, Id, $"{nameof(Initialize)}()");

        if (string.IsNullOrWhiteSpace(ipAddress))
        {
            Logger.Error(LogServiceTypes.Hardware, LogDeviceTypes.Display, "StvDisplayTcpNet8",
                "Initialize() - ipAddress must contain data.");
            return;
        }

        if (string.IsNullOrWhiteSpace(label))
        {
            Logger.Error(LogServiceTypes.Hardware, LogDeviceTypes.Display, "StvDisplayTcpNet8",
                "Initialize() - label must contain data.");
            return;
        }

        if (string.IsNullOrWhiteSpace(id))
        {
            Logger.Error(LogServiceTypes.Hardware, LogDeviceTypes.Display, "StvDisplayTcpNet8",
                "Initialize() - id must contain data.");
            return;
        }

        if (port < 1)
        {
            Logger.Error(LogServiceTypes.Hardware, LogDeviceTypes.Display, "StvDisplayTcpNet8",
                "Initialize() - port must be greater than zero.");
            return;
        }

        IsInitialized = false;
        CleanupClient();

        Id = id;
        Label = label;
        CreateClient(ipAddress, port);
        IsInitialized = true;
    }

    public uint GetCurrentVideoSource(uint output)
    {
        return _currentSource;
    }

    public void RouteVideo(uint source, uint output)
    {
        if (CheckIfNotInitialized(nameof(RouteVideo)) || !IsOnline) return;
        if (source is > 3 or 0)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"RouteVideo() - source {source} is out of range.");
            return;
        }

        var command = source switch
        {
            1 => StvCommandTools.Commands[StvCommands.InputHdmi1],
            2 => StvCommandTools.Commands[StvCommands.InputHdmi2],
            3 => StvCommandTools.Commands[StvCommands.InputHdmi3],
            _ => throw new ArgumentOutOfRangeException(nameof(source), source, null)
        };

        _client?.Send(command);
    }

    public void ClearVideoRoute(uint output)
    {
    }

    public IEnumerable<string> GetAudioPresetIds()
    {
        Logger.Warn(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            string.IsNullOrEmpty(Id) ? "StvDisplayTcpNet8" : Id,
            $"GetAudioPresetIds() - device does not support audio presets.");
        return [];
    }

    public IEnumerable<string> GetAudioInputIds()
    {
        Logger.Warn(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            string.IsNullOrEmpty(Id) ? "StvDisplayTcpNet8" : Id,
            $"GetAudioInputIds() - device does not support input audio controls.");
        return [];
    }

    public IEnumerable<string> GetAudioOutputIds()
    {
        if (CheckIfNotInitialized(nameof(GetAudioOutputIds)) || !IsOnline) return [];
        return [_audioChannel.Id];
    }

    public void SetAudioInputLevel(string id, int level)
    {
        Logger.Warn(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            string.IsNullOrEmpty(Id) ? "StvDisplayTcpNet8" : Id,
            $"SetAudioInputLevel() - device does not support input audio controls.");
    }

    public int GetAudioInputLevel(string id)
    {
        Logger.Warn(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            string.IsNullOrEmpty(Id) ? "StvDisplayTcpNet8" : Id,
            $"GetAudioInputLevel() - device does not support input audio controls.");
        return 0;
    }

    public void SetAudioInputMute(string id, bool mute)
    {
        Logger.Warn(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            string.IsNullOrEmpty(Id) ? "StvDisplayTcpNet8" : Id,
            $"SetAudioInputMute() - device does not support input audio controls.");
    }

    public bool GetAudioInputMute(string id)
    {
        Logger.Warn(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            string.IsNullOrEmpty(Id) ? "StvDisplayTcpNet8" : Id,
            $"GetAudioInputMute() - device does not support input audio controls.");
        return false;
    }

    public void SetAudioOutputLevel(string id, int level)
    {
        if (CheckIfNotInitialized(nameof(SetAudioOutputLevel)) || !IsOnline) return;
        if (level is < 0 or > 100)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"SetAudioOutputLevel() - level {level} is out of range 0-100.");
            return;
        }

        Send(StvCommandTools.GetVolumeSetCommand(level));
    }

    public int GetAudioOutputLevel(string id)
    {
        return _audioChannel.Level;
    }

    public void SetAudioOutputMute(string id, bool mute)
    {
        if (CheckIfNotInitialized(nameof(SetAudioOutputMute)) || !IsOnline) return;
        var command = StvCommandTools.Commands[mute ? StvCommands.MuteOn : StvCommands.MuteOff];
        Send(command);
    }

    public bool GetAudioOutputMute(string id)
    {
        return _audioChannel.Mute;
    }

    public void RecallAudioPreset(string id)
    {
        Logger.Warn(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            string.IsNullOrEmpty(Id) ? "StvDisplayTcpNet8" : Id,
            $"RecallAudioPreset() - device does not support audio presets.");
    }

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
            string.IsNullOrEmpty(Id) ? "StvDisplayTcpNet8" : Id,
            $"AddInputChannel() - device does not support input audio controls.");
    }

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
        if (CheckIfNotInitialized(nameof(AddOutputChannel))) return;
        if (!string.IsNullOrEmpty(_audioChannel.Id))
        {
            Logger.Warn(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"AddOutputChannel() - Device only supports one output channel. overriding {_audioChannel.Id} with {id}.");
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

    public void AddPreset(string id, int index)
    {
        Logger.Warn(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            string.IsNullOrEmpty(Id) ? "StvDisplayTcpNet8" : Id,
            $"AddPreset() - device does not support audio presets.");
    }

    protected virtual void RunPowerOnLogic()
    {
        Send(StvCommandTools.Commands[StvCommands.PowerOn]);
        PowerState = true;
        var temp = PowerChanged;
        temp?.Invoke(this, new GenericSingleEventArgs<string>(Id));
    }

    private bool CheckIfNotInitialized(string callingMethod)
    {
        var result = !IsInitialized;
        if (result)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                string.IsNullOrWhiteSpace(Id) ? "StvDisplayTcpNet8" : Id,
                $"{callingMethod}() - Call Initialize() first.");
        }

        return result;
    }

    private void Dispose(bool disposing)
    {
        if (_disposed) return;
        if (disposing)
        {
            _offlineTimer?.Dispose();
            _offlineTimer = null;
            _pollTimer?.Dispose();
            CleanupClient();
        }

        _disposed = true;
    }

    private void CleanupClient()
    {
        if (_client == null) return;

        _client.Disconnect();

        _client.ClientConnected -= ClientOnClientConnected;
        _client.ConnectionFailed -= ClientOnConnectionFailed;
        _client.StatusChanged -= ClientOnStatusChanged;
        _client.RxBytesReceived -= ClientOnRxBytesReceived;

        _client.Dispose();
        _client = null;
    }

    private void CreateClient(string ipAddress, int port)
    {
        Logger.Debug(LogServiceTypes.Hardware, LogDeviceTypes.Display, Id, $"{nameof(CreateClient)}({ipAddress}, {port})");

        _client = new Net8TcpClient(ipAddress, port);
        _client.ClientConnected += ClientOnClientConnected;
        _client.ConnectionFailed += ClientOnConnectionFailed;
        _client.StatusChanged += ClientOnStatusChanged;
        _client.RxBytesReceived += ClientOnRxBytesReceived;
        _client.ReconnectTime = 4500;
        _client.EnableReconnect = true;
    }

    private void Send(byte[] command)
    {
        _client?.Send(command);
    }

    private void StartPollTimer()
    {
        _pollTimer?.Dispose();
        _pollTimer = new CTimer(_ =>
        {
            if (!IsOnline || !_pollEnabled || _client == null) return;
            _client.Send(StvCommandTools.Commands[StvCommands.PowerQuery]);
            _client.Send(StvCommandTools.Commands[StvCommands.VolumeQuery]);
            _client.Send(StvCommandTools.Commands[StvCommands.MuteQuery]);
            _client.Send(StvCommandTools.Commands[StvCommands.InputQuery]);
            _pollTimer?.Reset(PollTime);
        }, PollTime);
    }

    private void StartOfflineTimer()
    {
        if (_offlineTimerActive) return;

        _offlineTimerActive = true;
        if (_offlineTimer != null)
        {
            _offlineTimer.Reset(OfflineTimeout);
            return;
        }

        _offlineTimer = new CTimer(_ => { NotifyOnlineStatus(); }, OfflineTimeout);
    }

    private void ClientOnRxBytesReceived(object? sender, GenericSingleEventArgs<byte[]> e)
    {
        var subject = StvCommandTools.GetResponseSubject(e.Arg);

        Logger.Debug(LogServiceTypes.Hardware, LogDeviceTypes.Display, Id, $"{nameof(ClientOnRxBytesReceived)}() - {subject}");

        if (subject == StvCommands.Unknown)
        {
            Logger.Warn(LogServiceTypes.Hardware, LogDeviceTypes.Display, Id, $"ClientOnRxBytesReceived() - Unrecognized response received.");
            return;
        }

        try
        {
            if (!_commandHandlers.TryGetValue(subject, out var handler))
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"ClientOnRxBytesReceived() - Failed to find a handler for subject {subject}. No action taken.");
                return;
            }

            handler.Invoke(e.Arg);
        }
        catch (Exception exception)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"ClientOnRxBytesReceived() - Failed to parse command for subject {subject}: {exception.Message}");
        }
    }

    private void ClientOnStatusChanged(object? sender, EventArgs e)
    {
        Logger.Debug(LogServiceTypes.Hardware, LogDeviceTypes.Display, Id, $"{nameof(ClientOnStatusChanged)}() - {_client?.Connected}");

        IsOnline = _client?.Connected ?? false;
        if (IsOnline)
        {
            NotifyOnlineStatus();
        }
        else
        {
            _pollTimer?.Dispose();
            StartOfflineTimer();
        }
    }

    private void ClientOnConnectionFailed(object? sender, GenericSingleEventArgs<Exception> e)
    {
        Logger.Debug(LogServiceTypes.Hardware, LogDeviceTypes.Display, Id, $"{nameof(ClientOnConnectionFailed)}() - {e.Arg.Message}");

        IsOnline = false;
        Logger.Error(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"Connection attempt failed: {e.Arg.Message}");

        StartOfflineTimer();
    }

    private void ClientOnClientConnected(object? sender, EventArgs e)
    {
        Logger.Debug(LogServiceTypes.Hardware, LogDeviceTypes.Display, Id, $"{nameof(ClientOnClientConnected)}() - {_client?.Connected}");

        _offlineTimer?.Dispose();
        _offlineTimer = null;
        _offlineTimerActive = false;

        _client?.Send(StvCommandTools.Commands[StvCommands.PowerQuery]);

        if (_pollEnabled) StartPollTimer();

        IsOnline = true;
        NotifyOnlineStatus();
    }

    private void HandlePowerAck(bool state)
    {
        if (state == PowerState) return;

        PowerState = state;
        var temp = PowerChanged;
        temp?.Invoke(this, new GenericSingleEventArgs<string>(Id));
    }

    private void HandlePowerQueryResponse(byte[] response)
    {
        var state = StvCommandTools.ParsePowerQueryResponse(response);
        if (state == PowerState) return;

        PowerState = state;
        var temp = PowerChanged;
        temp?.Invoke(this, new GenericSingleEventArgs<string>(Id));
    }

    private void HandleMuteQueryResponse(byte[] response)
    {
        var newState = StvCommandTools.ParseMuteQueryResponse(response);
        if (newState == _audioChannel.Mute) return;

        _audioChannel.Mute = newState;
        var temp = AudioOutputMuteChanged;
        temp?.Invoke(this, new GenericDualEventArgs<string, string>(Id, _audioChannel.Id));
    }

    private void HandleVolumeQueryResponse(byte[] response)
    {
        var level = StvCommandTools.ParseVolumeQueryResponse(response);
        if (level == _audioChannel.Level) return;

        _audioChannel.Level = level;
        var temp = AudioOutputLevelChanged;
        temp?.Invoke(this, new GenericDualEventArgs<string, string>(Id, _audioChannel.Id));
    }

    private void HandleVolumeSetAck(byte[] response)
    {
        var level = StvCommandTools.ParseVolumeSetResponse(response);
        if (level == _audioChannel.Level) return;

        _audioChannel.Level = level;
        var temp = AudioOutputLevelChanged;
        temp?.Invoke(this, new GenericDualEventArgs<string, string>(Id, _audioChannel.Id));
    }

    private void HandleInputQueryResponse(byte[] response)
    {
        HandleInputAck(StvCommandTools.ParseInputQueryResponse(response));
    }

    private void HandleInputAck(StvCommands input)
    {
        uint source = input switch
        {
            StvCommands.InputHdmi1 => 1,
            StvCommands.InputHdmi2 => 2,
            StvCommands.InputHdmi3 => 3,
            _ => 0
        };

        if (source == 0 || source == _currentSource) return;

        _currentSource = source;
        var temp = VideoRouteChanged;
        temp?.Invoke(this, new GenericDualEventArgs<string, uint>(Id, 1));
    }

    private void HandleMuteAck(bool state)
    {
        if (state == _audioChannel.Mute) return;

        _audioChannel.Mute = state;
        var temp = AudioOutputMuteChanged;
        temp?.Invoke(this, new GenericDualEventArgs<string, string>(Id, _audioChannel.Id));
    }
}
