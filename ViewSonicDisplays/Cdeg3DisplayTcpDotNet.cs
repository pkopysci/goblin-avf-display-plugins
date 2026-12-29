using System.Text;
using Crestron.SimplSharp;
using goblin_tools.GenericEventArgs;
using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;
using goblin_tools.NetComs;
using GoblinHardware.BaseDevice;
using GoblinHardware.Communication;
using GoblinHardware.DisplayDevices;
using ViewSonicDisplays.Cdeg3;

namespace ViewSonicDisplays;

/// <summary>
/// TCP control for the ViewSonic CDEG3 series commercial display, using <see cref="Net8TcpClient"/>
/// (a .NET 8 <see cref="System.Net.Sockets.TcpClient"/> wrapper) for the transport.
/// </summary>
/// <remarks>
/// Power on over LAN only works when the display's Power Save setting is Mode 3 or 4 (TCP on).
/// In Mode 1 or 2 the display's TCP server is off while in standby, so Wake-on-LAN must be used.
/// Call <see cref="SetWakeOnLanData"/> to enable Wake-on-LAN as part of <see cref="PowerOn"/>.
/// </remarks>
public class Cdeg3DisplayTcpDotNet : BaseDevice, IDisplayDevice, IWakeOnLanDevice, IDisposable
{
    private const int DefaultPort = 5000;
    private const int PollTime = 60000;      // 60 seconds
    private const int OfflineTimeout = 90000; // 90 seconds
    private const int TcpBufferSize = 1024;
    private const int MaxRxBufferLength = 256;
    private bool _pollEnabled;
    private ushort _offlineErrorCount;

    private Net8TcpClient? _client;
    private CTimer? _pollTimer;
    private CTimer? _offlineTimer;
    private bool _disposed;

    private readonly StringBuilder _rxBuffer = new();
    private readonly object _rxLock = new();

    private readonly WakeOnLan _wakeOnLan = new();
    private byte[] _macAddress = [];
    private string _broadcastAddress = "255.255.255.255";
    private int _broadcastPort = 9;

    /// <summary>
    /// Initializes a new instance of the <see cref="Cdeg3DisplayTcpDotNet"/> class.
    /// </summary>
    public Cdeg3DisplayTcpDotNet()
    {
        Manufacturer = "ViewSonic";
        Model = "CDEG3";
    }

    /// <summary>Allows an object to try to free resources and perform other cleanup operations before it is reclaimed by garbage collection.</summary>
    ~Cdeg3DisplayTcpDotNet()
    {
        Dispose(disposing: false);
    }

    /// <inheritdoc/>
    public event EventHandler<GenericSingleEventArgs<string>>? PowerChanged;

    /// <inheritdoc/>
    public bool EnableReconnect { get; set; } = true;

    /// <inheritdoc/>
    public bool PowerState { get; private set; }

    /// <summary>
    /// Gets or sets the Monitor ID assigned to the display in the OSD menu (Advanced > Others >
    /// Monitor ID). Valid range is 1-98; defaults to 1.
    /// </summary>
    public int MonitorId { get; set; } = 1;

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
    /// <remarks>If 'port' is 0 or less, the display's fixed control port (5000) is used.</remarks>
    public void Initialize(string ipAddress, int port, string label, string id)
    {
        IsInitialized = false;
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(ipAddress))
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                nameof(Cdeg3DisplayTcpDotNet),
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
            _client.Send(Cdeg3Commands.BuildSet(MonitorId, Cdeg3Commands.Power, Cdeg3Commands.PowerStandbyValue));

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

    /// <inheritdoc/>
    /// <remarks>
    /// Sends the power on command over TCP when connected (display in Power Save Mode 3 or 4), and
    /// a Wake-on-LAN magic packet when <see cref="SetWakeOnLanData"/> has been called (required
    /// for Power Save Mode 1 or 2, where TCP is unavailable in standby).
    /// </remarks>
    public void PowerOn()
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"PowerOn() - TCP: {_client?.Connected}, Wake-on-LAN: {_macAddress.Length > 6}");

        if (!IsInitialized || _client == null || !_client.Connected) return;

        try
        {
            _offlineErrorCount = 0;

            if (_macAddress.Length < 6)
            {
                _client.Send(Cdeg3Commands.BuildSet(MonitorId, Cdeg3Commands.Power, Cdeg3Commands.PowerOnValue));
            }
            else
            {
                _wakeOnLan.SendWakeOnSubnet(_macAddress, _broadcastAddress, _broadcastPort);
            }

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
    public void SetWakeOnLanData(byte[] macAddress, string broadcastAddress = "255.255.255.255", uint broadcastPort = 9)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"{nameof(SetWakeOnLanData)}()"
        );

        if (macAddress.Length != 6)
        {
            Logger.Warn(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                nameof(Cdeg3DisplayTcpDotNet),
                $"SetWakeOnLanData() - argument 'macAddress' less than 6 bytes. Using POWER ON command instead of WOL.");
        }

        if (broadcastPort > 65535)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                nameof(Cdeg3DisplayTcpDotNet),
                $"SetWakeOnLanData() - argument 'broadcastPort' must be 0-65535. Actual value: {broadcastPort}.");

            return;
        }

        _macAddress = macAddress;
        _broadcastAddress = broadcastAddress;
        _broadcastPort = (int)broadcastPort;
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

    private void UnsubscribeClient()
    {
        if (_client == null) return;
        _client.RxBytesReceived -= ClientBytesReceived;
        _client.ClientConnected -= ClientConnected;
        _client.StatusChanged -= ClientStatusChanged;
        _client.ConnectionFailed -= ClientConnectionFailed;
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

            _client!.Send(Cdeg3Commands.BuildGet(MonitorId, Cdeg3Commands.GetPowerStatus));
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

    private void ClientBytesReceived(object? sender, GenericSingleEventArgs<byte[]> args)
    {
        // Replies can arrive split across reads or several to a read, so buffer until CR.
        var replies = new List<string>();
        lock (_rxLock)
        {
            _rxBuffer.Append(Encoding.ASCII.GetString(args.Arg));

            var data = _rxBuffer.ToString();
            var end = data.LastIndexOf((char)Cdeg3Commands.CarriageReturn);
            if (end >= 0)
            {
                replies.AddRange(data[..end].Split((char)Cdeg3Commands.CarriageReturn,
                    StringSplitOptions.RemoveEmptyEntries));
                _rxBuffer.Remove(0, end + 1);
            }

            if (_rxBuffer.Length > MaxRxBufferLength)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"ClientBytesReceived() - discarding {_rxBuffer.Length} unterminated bytes.");
                _rxBuffer.Clear();
            }
        }

        foreach (var reply in replies)
        {
            HandleReply(reply);
        }
    }

    private void HandleReply(string reply)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"HandleReply() - {reply}");

        // [Length][ID x2][Type]...
        if (reply.Length < 4) return;

        // When commanding all displays (ID 99), only display #1 replies, using its own ID.
        var expectedId = MonitorId == Cdeg3Commands.AllDisplaysId ? 1 : MonitorId;
        if (!int.TryParse(reply.AsSpan(1, 2), out var replyId) || replyId != expectedId)
        {
            Logger.Debug(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"HandleReply() - ignoring reply for monitor ID {reply.Substring(1, 2)}. Expected {expectedId:D2}.");
            return;
        }

        switch (reply[3])
        {
            case Cdeg3Commands.Responses.Ack:
                break;
            case Cdeg3Commands.Responses.Nak:
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"HandleReply() - display rejected command. Reply: {reply}");
                break;
            case Cdeg3Commands.Responses.GetReply:
                // [Length][ID x2]['r'][Command][Value x3]
                if (reply.Length < 8) return;
                HandleGetReply(reply[4], reply.Substring(5, 3));
                break;
        }
    }

    private void HandleGetReply(char command, string value)
    {
        if (command != Cdeg3Commands.GetPowerStatus) return;

        bool newState;
        if (value == Cdeg3Commands.PowerOnValue)
        {
            newState = true;
        }
        else if (value == Cdeg3Commands.PowerStandbyValue)
        {
            newState = false;
        }
        else
        {
            return;
        }

        PowerState = newState;
        PowerChanged?.Invoke(this, new GenericSingleEventArgs<string>(Id));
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
            _client.Send(Cdeg3Commands.BuildGet(MonitorId, Cdeg3Commands.GetPowerStatus));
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
