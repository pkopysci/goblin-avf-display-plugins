using Crestron.SimplSharp;
using goblin_tools.GenericEventArgs;
using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;
using goblin_tools.NetComs;
using GoblinHardware.DisplayDevices;

namespace PlanarSimplicityDisplays;

/// <summary>
/// Uses <see cref="Net8TcpClient"/>
/// (a .NET 8 <see cref="System.Net.Sockets.TcpClient"/> wrapper) for the transport instead of the
/// Crestron-specific BasicTcpClient.
/// </summary>
public class PlanarSimplicityDisplayTcp : IDisplayDevice, IDisposable
{
    private const int PollTime = 30000;
    private const int OfflineTimeout = 60000;
    private const byte AckRx = 0x00;
    private const byte PowerRx = 0x19;
    private static readonly byte[] PowerQueryCmd = [0x01, 0x00, 0x00, 0x00, 0x03, 0x01, 0x19];
    private static readonly byte[] PowerOnCmd = [0x01, 0x00, 0x00, 0x00, 0x04, 0x01, 0x18, 0x02];
    private static readonly byte[] PowerOffCmd = [0x01, 0x00, 0x00, 0x00, 0x04, 0x01, 0x18, 0x01];

    private bool _disposed;
    private bool _pollingEnabled;
    private bool _offlineTimerActive;
    private bool _reconnectEnabled;
    private Net8TcpClient? _client;
    private CTimer? _pollTimer;
    private CTimer? _offlineTimer;

    ~PlanarSimplicityDisplayTcp()
    {
        Dispose(false);
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    public event EventHandler<GenericSingleEventArgs<string>>? PowerChanged;

    public event EventHandler<GenericSingleEventArgs<string>>? ConnectionChanged;

    public bool EnableReconnect
    {
        get => _client != null && _reconnectEnabled;
        set
        {
            if (_client == null) return;
            _client.EnableReconnect = value;
            _reconnectEnabled = value;
        }
    }

    public bool PowerState { get; private set; }

    public string Id { get; private set; } = string.Empty;

    public bool IsInitialized { get; private set; }

    public bool IsOnline { get; private set; }

    public string Label { get; private set; } = string.Empty;

    /// <inheritdoc/>
    public string Manufacturer { get; set; } = "Panasonic";

    /// <inheritdoc/>
    public string Model { get; set; } = "Flat-panel Display";

    public void Initialize(string ipAddress, int port, string label, string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(ipAddress, nameof(ipAddress));
        ArgumentException.ThrowIfNullOrEmpty(label, nameof(label));
        ArgumentException.ThrowIfNullOrEmpty(id, nameof(id));
        if (port < 1)
        {
            throw new ArgumentException(
                "PlanarSimplicityDisplayTcpNet8.Initialize() - argument 'port' must be greater than zero.");
        }

        IsInitialized = false;

        Id = id;
        Label = label;

        if (_client != null)
        {
            _client.ClientConnected -= Client_ClientConnected;
            _client.ConnectionFailed -= Client_ConnectionFailed;
            _client.StatusChanged -= Client_StatusChanged;
            _client.RxBytesReceived -= Client_RxBytesReceived;
            _client.Dispose();
        }

        _client = new Net8TcpClient(ipAddress, port, 1024);
        _client.ClientConnected += Client_ClientConnected;
        _client.ConnectionFailed += Client_ConnectionFailed;
        _client.StatusChanged += Client_StatusChanged;
        _client.RxBytesReceived += Client_RxBytesReceived;
        _client.ReconnectTime = 4500;

        IsInitialized = true;
    }

    public void DisablePolling()
    {
        _pollingEnabled = false;
        if (_pollTimer == null) return;
        _pollTimer.Dispose();
        _pollTimer = null;
    }

    public void EnablePolling()
    {
        if (!CheckIfInitialized("EnablePolling")) return;
        if (!IsOnline)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                "EnablePolling() - Not connected to the device.");

            return;
        }

        _pollingEnabled = true;
        _pollTimer ??= new CTimer(SendPollCommand, PollTime);
    }

    public void PowerOff()
    {
        if (!CheckIfInitialized("PowerOff")) return;
        if (!IsOnline)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                "PowerOff() - Not connected to the device.");

            return;
        }

        Send(PowerOffCmd);
        PowerState = false;
        Notify(PowerChanged);
    }

    public void PowerOn()
    {
        if (!CheckIfInitialized("PowerOn")) return;
        if (!IsOnline)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                "PowerOn() - Not connected to the device.");

            return;
        }

        Send( PowerOnCmd);
        PowerState = true;
        Notify(PowerChanged);
    }

    public void Connect()
    {
        if (!CheckIfInitialized("Connect") || IsOnline) return;
        _client?.Connect();
    }

    public void Disconnect()
    {
        if (!CheckIfInitialized("Disconnect") || !IsOnline) return;
        _client?.Disconnect();
    }

    private void Dispose(bool disposing)
    {
        if (_disposed) return;
        if (disposing)
        {
            if (_pollTimer != null)
            {
                DisablePolling();
            }

            if (_offlineTimer != null)
            {
                _offlineTimer.Dispose();
                _offlineTimer = null;
            }

            EnableReconnect = false;
            if (_client != null)
            {
                _client.Disconnect();
                _client.Dispose();
                _client = null;
            }
        }

        _disposed = true;
    }

    private void Client_RxBytesReceived(object? sender, GenericSingleEventArgs<byte[]> e)
    {
        if (e.Arg.Length < 7)
        {
            Logger.Warn(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"Client_RxBytesReceived() - incomplete RX received. Length = {e.Arg.Length}.");
            return;
        }

        switch (e.Arg[6])
        {
            case AckRx:
                // ACK received
                HandleAckNakRx(e.Arg);
                break;
            case PowerRx:
                // power status rx received
                HandlePowerRx(e.Arg);
                break;
            default:
            {
                var rx = "";
                foreach (var b in e.Arg)
                {
                    rx += $"{b:X2} ";
                }

                Logger.Warn(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"Client_RxBytesReceived() - Unknown response received: = {rx}.");
                break;
            }
        }
    }

    private void Client_StatusChanged(object? sender, EventArgs e)
    {
        if (_client == null) return;
        if (_client.Connected)
        {
            StopOfflineTimer();
            IsOnline = true;
            Notify(ConnectionChanged);
        }
        else
        {
            BeginOfflineTimer();
        }
    }

    private void HandleAckNakRx(byte[] rx)
    {
        switch (rx[7])
        {
            case 0x00:
                // ACK
                Logger.Debug(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    "ACK response received");
                break;
            case 0x01:
                //NAK
                Logger.Debug(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    "NAK response received");
                break;
            case 0x04:
                // Not Available
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    "Command not available response received");
                break;
        }
    }

    private void HandlePowerRx(byte[] rx)
    {
        PowerState = rx[7] == 0x02;
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"HandlePowerRX() - power arg = {rx[7]:X2}.");
        Notify(PowerChanged);
    }

    private void Client_ConnectionFailed(object? sender, GenericSingleEventArgs<Exception> e)
    {
        Logger.Error(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"Connection failed: {e.Arg.Message}.");

        IsOnline = false;
        BeginOfflineTimer();
        Notify(ConnectionChanged);
    }

    private void Client_ClientConnected(object? sender, EventArgs e)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            "Client connected.");

        IsOnline = true;
        StopOfflineTimer();
        Notify(ConnectionChanged);
        SendPollCommand(null);
    }

    private void BeginOfflineTimer()
    {
        if (_offlineTimerActive)
        {
            return;
        }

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

                Notify(ConnectionChanged);
            }, OfflineTimeout);
        }
    }

    private void StopOfflineTimer()
    {
        _offlineTimer?.Stop();

        _offlineTimerActive = false;
    }

    private void Send(byte[] command)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            "Send()");

        List<byte> cmd = [];
        foreach (var b in command)
        {
            cmd.Add(b);
        }

        var convertedCmd = CalculateChecksumAndConvert(cmd);
        _client?.Send(convertedCmd);
    }

    private void SendPollCommand(object? callbackObject)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            "SendPollCommand()");

        if (!IsOnline)
        {
            return;
        }

        Send(PowerQueryCmd);
        if (_pollingEnabled && _pollTimer != null)
        {
            _pollTimer.Reset(PollTime);
        }
    }

    private static byte[] CalculateChecksumAndConvert(List<byte> command)
    {
        byte checksum = 0x00;
        foreach (var b in command)
        {
            checksum = (byte)(checksum ^ b);
        }

        command.Add(checksum);
        return command.ToArray();
    }

    private void Notify(EventHandler<GenericSingleEventArgs<string>>? handler)
    {
        handler?.Invoke(this, new GenericSingleEventArgs<string>(Id));
    }

    private bool CheckIfInitialized(string methodName)
    {
        if (!IsInitialized)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"{methodName}() - object not initialized.");
        }

        return IsInitialized;
    }
}
