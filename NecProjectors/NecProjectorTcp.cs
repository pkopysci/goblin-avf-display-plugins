using Crestron.SimplSharp;
using goblin_tools.GenericEventArgs;
using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;
using goblin_tools.NetComs;
using GoblinHardware.DisplayDevices;
using GoblinHardware.Routable;

namespace NecProjectors;

/// <summary>
/// GCU C# framework plugin for controlling an NEC projector, using <see cref="Net8TcpClient"/>
/// (a .NET 8 <see cref="System.Net.Sockets.TcpClient"/> wrapper) for the transport instead of the
/// Crestron-specific BasicTcpClient.
/// </summary>
public class NecProjectorTcp : IDisplayDevice, IVideoRoutable, IVideoFreezeDevice, IVideoBlankDevice,
    ISupportsHoursUsed, IDisposable
{
    private const int OfflineTimeout = 60000;
    private const int PollTime = 60000;
    private const int PowerChangeTimeout = 0000;

    private static readonly byte[] Inputs =
    [
        0xA1, // HDMI 1
        0xA2, // HDMI 2
        0xA6 // Display Port
    ];

    private readonly Dictionary<byte, Action<byte[]>> _rxHandlers;
    private Net8TcpClient? _client;
    private CTimer? _pollTimer;
    private CTimer? _offlineTimer;
    private bool _pollingEnabled;
    private uint _selectedInput;
    private bool _disposed;
    private bool _tempFreezeState;
    private uint _tempSelectedInput;
    private bool _offlineTimerActive;
    private CTimer? _powerChangeTimer;
    private bool _powerChangePending;

    /// <summary>
    /// Instantiates a new instance of <see cref="NecProjectorTcpNet8"/>.  Call Initialize() to begin control.
    /// </summary>
    public NecProjectorTcp()
    {
        _rxHandlers = new Dictionary<byte, Action<byte[]>>()
        {
            { 0x20, HandleQueryRx },
            { 0x21, HandleFreezeRx },
            { 0x22, CheckStateChangeRx },
            { 0x23, HandleUseTimeRx },
            { 0xA2, HandleStateError },
            { 0xA0, HandleStateError },
            { 0xA1, HandleFreezeError }
        };
    }

    ~NecProjectorTcp()
    {
        Dispose(false);
    }

    /// <inheritdoc/>
    public event EventHandler<GenericSingleEventArgs<string>>? ConnectionChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericSingleEventArgs<string>>? HoursUsedChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericSingleEventArgs<string>>? PowerChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericSingleEventArgs<string>>? VideoBlankChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericSingleEventArgs<string>>? VideoFreezeChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericDualEventArgs<string, uint>>? VideoRouteChanged;

    /// <inheritdoc/>
    public uint HoursUsed { get; private set; }

    /// <inheritdoc/>
    public bool PowerState { get; private set; }

    /// <inheritdoc/>
    public string Id { get; private set; } = string.Empty;

    /// <inheritdoc/>
    public bool IsOnline { get; private set; }

    /// <inheritdoc/>
    public string Label { get; private set; } = string.Empty;

    /// <inheritdoc/>
    public string Manufacturer { get; set; } = "NEC";

    /// <inheritdoc/>
    public string Model { get; set; } = "Projector";

    /// <inheritdoc/>
    public bool EnableReconnect
    {
        get => _client?.EnableReconnect ?? false;
        set
        {
            if (!CheckIfInitialized("EnableReconnect") || _client == null) return;
            _client.EnableReconnect = value;
        }
    }

    /// <inheritdoc/>
    public bool BlankState { get; private set; }

    /// <inheritdoc/>
    public bool FreezeState { get; private set; }

    public bool IsInitialized { get; private set; }

    /// <inheritdoc/>
    public void Initialize(string ipAddress, int port, string label, string id)
    {
        if (_client != null)
        {
            Logger.Warn(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                "Initialize() - Connection object already exists.");
            return;
        }

        IsInitialized = false;
        if (port <= 0)
        {
            throw new ArgumentException($"NecProjectorTcpNet8.Initialize() - invalid port number: {port}");
        }

        Id = id;
        Label = label;

        _client = new Net8TcpClient(ipAddress, port, 1024);
        _client.ClientConnected += Client_ClientConnected;
        _client.ConnectionFailed += Client_ConnectionFailed;
        _client.StatusChanged += Client_StatusChanged;
        _client.RxBytesReceived += Client_RxBytesReceived;
        _client.ReconnectTime = 4500;
        IsInitialized = true;
    }

    /// <inheritdoc/>
    public void Connect()
    {
        CheckIfInitialized("Connect");
        _client?.Connect();
    }

    /// <inheritdoc/>
    public void Disconnect()
    {
        if (_client is { Connected: true })
        {
            _client.Disconnect();
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc/>
    public void PowerOff()
    {
        if (!CheckIfInitialized("PowerOff") || !IsOnline) return;
        var cmd = new List<byte>() { 0x02, 0x01, 0x00, 0x00, 0x00 };
        cmd.Add(CalculateChecksum(cmd));
        _client?.Send(cmd.ToArray());
        StartPowerChangeTimer();
    }

    /// <inheritdoc/>
    public void PowerOn()
    {
        if (!CheckIfInitialized("PowerOn") || !IsOnline) return;
        var cmd = new List<byte>() { 0x02, 0x00, 0x00, 0x00, 0x00 };
        cmd.Add(CalculateChecksum(cmd));
        _client?.Send(cmd.ToArray());
        StartPowerChangeTimer();
    }

    /// <inheritdoc/>
    public void FreezeOff()
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            "FreezeOff()");

        if (!CheckIfInitialized("FreezeOff") || !IsOnline) return;
        if (_powerChangePending) return;
        _tempFreezeState = false;
        var cmd = new List<byte>() { 0x01, 0x98, 0x00, 0x00, 0x01, 0x02 };
        cmd.Add(CalculateChecksum(cmd));
        _client?.Send(cmd.ToArray());
    }

    /// <inheritdoc/>
    public void FreezeOn()
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            "FreezeOn()");

        if (!CheckIfInitialized("FreezeOn") || !IsOnline) return;
        if (_powerChangePending) return;
        _tempFreezeState = true;
        var cmd = new List<byte>() { 0x01, 0x98, 0x00, 0x00, 0x01, 0x01 };
        cmd.Add(CalculateChecksum(cmd));
        _client?.Send(cmd.ToArray());
    }

    /// <inheritdoc/>
    public void VideoBlankOff()
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            "VideoBlankOff()");

        if (!CheckIfInitialized("VideoBlankOff") || !IsOnline) return;
        if (_powerChangePending) return;
        var cmd = new List<byte>() { 0x02, 0x11, 0x00, 0x00, 0x00 };
        cmd.Add(CalculateChecksum(cmd));
        _client?.Send(cmd.ToArray());
    }

    /// <inheritdoc/>
    public void VideoBlankOn()
    {

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            "VideoBlankOn()");

        if (!CheckIfInitialized("VideoBlank") || !IsOnline) return;
        if (_powerChangePending) return;
        var cmd = new List<byte>() { 0x02, 0x10, 0x00, 0x00, 0x00 };
        cmd.Add(CalculateChecksum(cmd));
        _client?.Send(cmd.ToArray());
    }

    /// <inheritdoc/>
    public void EnablePolling()
    {
        if (!CheckIfInitialized("EnablePolling")) return;
        if (!IsOnline)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                "EnablePolling() - Not connected to device, cannot enable polling.");
            return;
        }

        _pollTimer ??= new CTimer(SendPollCommand, PollTime);
        _pollingEnabled = true;
    }

    /// <inheritdoc/>
    public void DisablePolling()
    {
        _pollingEnabled = false;
        if (_pollTimer == null) return;
        _pollTimer.Dispose();
        _pollTimer = null;
    }

    /// <inheritdoc/>
    public uint GetCurrentVideoSource(uint output)
    {
        return _selectedInput;
    }

    /// <inheritdoc/>
    public void RouteVideo(uint source, uint output)
    {
        if (output > 1)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"RouteVideo() - invalid output {output}");
            return;
        }

        if (source > Inputs.Length || source == 0)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"RouteVideo() - invalid source {source}");
            return;
        }

        if (!CheckIfInitialized("RouteVideo") || !IsOnline) return;
        if (_powerChangePending) return;
        _tempSelectedInput = source;
        var cmd = new List<byte>() { 0x02, 0x03, 0x00, 0x00, 0x02, 0x01, Inputs[source - 1] };
        cmd.Add(CalculateChecksum(cmd));
        _client?.Send(cmd.ToArray());
    }

    /// <inheritdoc/>
    public void ClearVideoRoute(uint output)
    {
        Logger.Warn(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            "ClearVideoRoute() - clearing input selection is not supported.");
    }

    private void NotifyOnlineStatusChanged()
    {
        var temp = ConnectionChanged;
        temp?.Invoke(this, new GenericSingleEventArgs<string>(Id));
    }

    private void BeginOfflineTimer()
    {
        if (_offlineTimerActive)
        {
            return;
        }

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            "BeginOfflineTimer()");

        _offlineTimerActive = true;
        if (_offlineTimer != null)
        {
            _offlineTimer.Reset(OfflineTimeout);
        }
        else
        {
            _offlineTimer = new CTimer(_ =>
            {
                Logger.Debug(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    "Offline timer callback triggered.");

                NotifyOnlineStatusChanged();
            }, OfflineTimeout);
        }
    }

    private void StartPowerChangeTimer()
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            "StartPowerChangeTimer() - Commands paused during power state change.");

        _powerChangePending = true;
        if (_powerChangeTimer != null)
        {
            _powerChangeTimer.Reset(PowerChangeTimeout);
        }
        else
        {
            _powerChangeTimer = new CTimer(_ =>
            {
                SendStatusQuery();
                _powerChangePending = false;
                Logger.Debug(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    "StartPowerChangeTimer() - Power change window elapsed, commands resumed.");
            }, PowerChangeTimeout);
        }
    }

    private void StopOfflineTimer()
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            "StopOfflineTimer()");

        _offlineTimer?.Stop();
        _offlineTimerActive = false;
    }

    private void Client_RxBytesReceived(object? sender, GenericSingleEventArgs<byte[]> e)
    {
        if (e.Arg.Length < 1)
        {
            return;
        }

        if (_rxHandlers.TryGetValue(e.Arg[0], out var found))
        {
            found.Invoke(e.Arg);
        }
        else if (e.Arg[0] != 0xA3) // lamp hours request fail, probably in standby
        {
            Logger.Warn(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"RX handler - Unknown header byte received: {e.Arg[0]:X2}");
        }
    }

    private void Client_StatusChanged(object? sender, EventArgs e)
    {
        IsOnline = _client?.Connected ?? false;
        if (IsOnline)
        {
            StopOfflineTimer();
            NotifyOnlineStatusChanged();
        }
        else
        {
            BeginOfflineTimer();
        }
    }

    private void Client_ConnectionFailed(object? sender, GenericSingleEventArgs<Exception> e)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"connection failed - {e.Arg.Message}");

        if (_powerChangePending) return;

        IsOnline = false;
        BeginOfflineTimer();
    }

    private void Client_ClientConnected(object? sender, EventArgs e)
    {
        IsOnline = true;
        StopOfflineTimer();
        NotifyOnlineStatusChanged();
        SendStatusQuery();
    }

    private byte CalculateChecksum(List<byte> command)
    {
        ushort checksum = 0;
        foreach (var b in command)
        {
            checksum += b;
        }

        return (byte)(checksum & 0xFF);
    }

    private void Dispose(bool disposing)
    {
        if (_disposed) return;
        if (disposing)
        {
            if (_client != null)
            {
                _client.ClientConnected -= Client_ClientConnected;
                _client.ConnectionFailed -= Client_ConnectionFailed;
                _client.StatusChanged -= Client_StatusChanged;
                _client.RxBytesReceived -= Client_RxBytesReceived;
                _client.Dispose();
            }

            _pollTimer?.Dispose();
            _offlineTimer?.Dispose();
            _powerChangeTimer?.Dispose();
        }

        _disposed = true;
    }

    private void UpdatePowerState(bool newState)
    {
        if (newState == PowerState)
        {
            return;
        }

        PowerState = newState;
        Notify(this, PowerChanged);
    }

    private void UpdateBlankState(bool newState)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"UpdateBlankState({newState})");

        BlankState = newState;
        Notify(this, VideoBlankChanged);
    }

    private void UpdateFreezeState(bool newState)
    {
        FreezeState = newState;
        Notify(this, VideoFreezeChanged);
    }

    private void UpdateInput(uint newInput)
    {
        if (newInput == _selectedInput)
        {
            return;
        }

        _selectedInput = newInput;
        var temp = VideoRouteChanged;
        temp?.Invoke(this, new GenericDualEventArgs<string, uint>(Id, 1));
    }

    private void HandleQueryRx(byte[] cmd)
    {
        if (cmd.Length < 15)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                "HandleQueryRx() - invalid command length.");
            return;
        }

        if (cmd[4] == 0x10)
        {
            UpdatePowerState(cmd[6] == 0x04);
            UpdateBlankState(cmd[11] == 0x01);
            UpdateFreezeState(cmd[14] == 0x01);
        }
    }

    private void HandleFreezeRx(byte[] cmd)
    {
        if (cmd.Length < 6)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                "HandleFreezeRx() - invalid command length.");
            return;
        }

        if (cmd[5] == 0x00)
        {
            UpdateFreezeState(_tempFreezeState);
        }
        else
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                "HandleFreezeRx() - Device was unable to modify display freeze status.");
        }
    }

    private void CheckStateChangeRx(byte[] cmd)
    {
        if (cmd.Length < 2)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                "CHeckStateChangeRx() - invalid command length.");

            return;
        }

        switch (cmd[1])
        {
            case 0x00:
                // power on
                UpdatePowerState(true);
                break;
            case 0x01:
                // power off
                UpdatePowerState(false);
                break;
            case 0x03:
                // input changed
                HandleInputRx(cmd);
                break;
            case 0x10:
                // blank on
                UpdateBlankState(true);
                break;
            case 0x11:
                // blank off
                UpdateBlankState(false);
                break;
            default:
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"CheckStateChangeRx() - Unknown status byte: 0x{cmd[1]:X2}.");
                break;
        }
    }

    private void HandleUseTimeRx(byte[] cmd)
    {
        if (cmd.Length < 11)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                "HandleUseTimeRx() - Invalid command length.");
            return;
        }

        if (cmd[1] == 0x96)
        {
            try
            {
                byte[] timeBytes = [cmd[7], cmd[8], cmd[9], cmd[10]];

                uint seconds = BitConverter.ToUInt32(timeBytes, 0);
                uint hours = seconds / 3600;
                if (hours != HoursUsed)
                {
                    HoursUsed = hours;
                    Notify(this, HoursUsedChanged);
                }
            }
            catch (Exception e)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"HandleUseTimeRx() - failed to parse time data: {e.Message}");
            }
        }
    }

    private void HandleStateError(byte[] cmd)
    {
        Logger.Error(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"HandleStateError() - State command or query error received.");
    }

    private void HandleFreezeError(byte[] cmd)
    {
        Logger.Error(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            "HandleFreezeError() - Freeze command or query error received.");
    }

    private void HandleInputRx(byte[] cmd)
    {
        if (cmd.Length < 6)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                "HandleInputRx() - invalid command length.");
            return;
        }

        if (cmd[5] == 0x00)
        {
            UpdateInput(_tempSelectedInput);
        }
        else
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                "HandleInputRx() - Device was unable to change input selection.");
        }
    }

    private void SendStatusQuery()
    {
        if (_powerChangePending) return;
        List<byte> cmd = [0x00, 0xBF, 0x00, 0x00, 0x01, 0x02];
        cmd.Add(CalculateChecksum(cmd));
        _client?.Send(cmd.ToArray());
    }

    private void SendPollCommand(object? callbackObject)
    {

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"NecProjectorTcpNet8.SendPollCommand() for ID {Id}");

        if (!CheckIfInitialized("SendPollCommand") || !IsOnline) return;

        if (!_powerChangePending) SendStatusQuery();

        var timer = _pollTimer;
        if (timer != null && _pollingEnabled)
        {
            timer.Reset(PollTime);
        }
    }

    private static void Notify(IDisplayDevice sender, EventHandler<GenericSingleEventArgs<string>>? handler)
    {
        handler?.Invoke(sender, new GenericSingleEventArgs<string>(sender.Id));
    }

    private bool CheckIfInitialized(string methodName)
    {
        if (!IsInitialized)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"{methodName}() Not yet initialized.");
        }

        return IsInitialized;
    }
}
