using System.Text;
using Crestron.SimplSharp;
using goblin_tools.GenericEventArgs;
using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;
using goblin_tools.NetComs;
using GoblinHardware.DisplayDevices;
using GoblinHardware.Routable;

namespace NecDisplays;

/// <summary>
/// Display control plugin used with the GCU C# Framework. This plugin is for basic controls
/// of an NEC Multisync display, such as the V552 or V554. Uses <see cref="Net8TcpClient"/>
/// (a .NET 8 <see cref="System.Net.Sockets.TcpClient"/> wrapper) for the transport instead of the
/// Crestron-specific BasicTcpClient.
/// Display ID must be 1 for commands to work.
///
/// Inputs: 1 = HDMI 1, 2 = HDMI 2, 3 = display port.
/// </summary>
public class NecMultisyncDisplayTcpNet8 : IDisplayDevice, IVideoRoutable, IChannelControlDevice, IDisposable
{
    private const int OfflineTimeout = 60000;
    private const int PollTime = 60000;

    private readonly Dictionary<InputRxTypes, Action> _inputNotifications;

    private bool _disposed;
    private Net8TcpClient? _client;
    private CTimer? _pollTimer;
    private CTimer? _offlineTimer;
    private bool _offlineTimerActive;
    private bool _pollingEnabled;
    private int _currentVideoSource;

    /// <summary>
    /// Instantiates an instance of <see cref="NecMultisyncDisplayTcpNet8"/>.
    /// </summary>
    public NecMultisyncDisplayTcpNet8()
    {
        _inputNotifications = new Dictionary<InputRxTypes, Action>()
        {
            { InputRxTypes.AckHdmi1, UpdateInputHdmi1 },
            { InputRxTypes.AckHdmi2, UpdateInputHdmi2 },
            { InputRxTypes.AckDp, UpdateInputDisplayPort },
            { InputRxTypes.QueryHdmi1, UpdateInputHdmi1 },
            { InputRxTypes.QueryHdmi2, UpdateInputHdmi2 },
            { InputRxTypes.QueryDp, UpdateInputDisplayPort }
        };
    }

    /// <summary>
    /// Finalizes this instance of <see cref="NecMultisyncDisplayTcpNet8"/>.
    /// </summary>
    ~NecMultisyncDisplayTcpNet8()
    {
        Dispose(false);
    }

    /// <inheritdoc/>
    public event EventHandler<GenericSingleEventArgs<string>>? PowerChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericSingleEventArgs<string>>? ConnectionChanged;

    /// <inheritdoc/>
    public event EventHandler<GenericDualEventArgs<string, uint>>? VideoRouteChanged;

    /// <inheritdoc/>
    public bool EnableReconnect
    {
        get => _client?.EnableReconnect ?? false;
        set
        {
            if (_client == null)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    "Cannot set EnableReconnect before initializing.");

                return;
            }

            _client.EnableReconnect = value;
        }
    }

    /// <inheritdoc/>
    public bool PowerState { get; private set; }

    /// <inheritdoc/>
    public string Id { get; private set; } = string.Empty;

    /// <inheritdoc/>
    public bool IsInitialized { get; private set; }

    /// <inheritdoc/>
    public bool IsOnline => _client?.Connected ?? false;

    /// <inheritdoc/>
    public string Label { get; private set; } = string.Empty;

    /// <inheritdoc/>
    public string Manufacturer { get; set; } = "NEC";

    /// <inheritdoc/>
    public string Model { get; set; } = "Multisync Display";

    /// <inheritdoc/>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc/>
    public void Initialize(string ipAddress, int port, string label, string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(ipAddress, nameof(ipAddress));
        ArgumentException.ThrowIfNullOrEmpty(label, nameof(label));
        ArgumentException.ThrowIfNullOrEmpty(id, nameof(id));
        if (port < 1)
        {
            throw new ArgumentException(
                "NecMultisyncDisplayTcpNet8.Initialize() - argument 'port' must be greater than zero.");
        }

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

    /// <inheritdoc/>
    public void PowerOff()
    {
        if (!CheckIfInitialized("PowerOff") || !IsOnline) return;
        _client?.Send(MultisyncRxTools.PowerOffCommand);
    }

    /// <inheritdoc/>
    public void PowerOn()
    {
        if (!CheckIfInitialized("PowerOn") || !IsOnline) return;
        _client?.Send(MultisyncRxTools.PowerOnCommand);
    }

    public void ChannelUp()
    {
        if (!CheckIfInitialized("ChannelUp") || !IsOnline) return;

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            "ChannelUp()");

        _client?.Send(MultisyncRxTools.ChannelUpCommand);
    }

    public void ChannelDown()
    {
        if (!CheckIfInitialized("ChannelDown") || !IsOnline) return;

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            "ChannelDown()");

        _client?.Send(MultisyncRxTools.ChannelDownCommand);
    }

    /// <inheritdoc/>
    public void DisablePolling()
    {
        if (_pollTimer != null)
        {
            _pollTimer.Dispose();
            _pollTimer = null;
        }

        _pollingEnabled = false;
    }

    /// <inheritdoc/>
    public void EnablePolling()
    {
        if (!CheckIfInitialized("EnablePolling") || !IsOnline) return;
        _pollTimer ??= new CTimer(SendPollCommand, PollTime);
        _pollingEnabled = true;
    }

    /// <inheritdoc/>
    public void Connect()
    {
        if (_client == null || !IsInitialized)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                "Connect() - object not initialized.");
            return;
        }

        if (!_client.Connected)
        {
            _client.Connect();
        }
    }

    /// <inheritdoc/>
    public void Disconnect()
    {
        if (_client == null || !IsInitialized)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                "Disconnect() - object not initialized.");
            return;
        }

        if (_client.Connected)
        {
            _client.Disconnect();
        }
    }

    /// <summary>
    /// Not Supported by display devices.
    /// </summary>
    /// <param name="output"></param>
    public void ClearVideoRoute(uint output)
    {
    }

    /// <inheritdoc/>
    public uint GetCurrentVideoSource(uint output)
    {
        return (uint)_currentVideoSource;
    }

    /// <inheritdoc/>
    public void RouteVideo(uint source, uint output)
    {
        if (!CheckIfInitialized("RouteVideo") || !IsOnline) return;
        var idx = (int)source;
        if (idx > MultisyncRxTools.InputSelectCommands.Count)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"RouteVideo({source},  {output}) - input out of range.");
            return;
        }

        _currentVideoSource = idx;
        _client?.Send(MultisyncRxTools.InputSelectCommands[idx]);
    }

    /******************************************************************
     * PRIVATE UTILITY METHODS
     *****************************************************************/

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
        }

        _disposed = true;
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

    private void SendPollCommand(object? callbackObj)
    {
        if (!IsOnline || !_pollingEnabled)
        {
            return;
        }

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"{nameof(NecMultisyncDisplayTcpNet8)}.{nameof(SendPollCommand)}()"
        );


        _client?.Send(MultisyncRxTools.PowerQueryCommand);
        _client?.Send(MultisyncRxTools.InputQueryCommand);
        _pollTimer?.Reset(PollTime);
    }

    private bool TryHandlePowerRx(byte[] rxCommand)
    {
        var header = rxCommand.AsSpan(0, rxCommand.Length - 1);
        var isPowerRx = header.SequenceEqual(MultisyncRxTools.PowerSetRxHeader)
                        || header.SequenceEqual(MultisyncRxTools.PowerGetRxHeader);

        if (!isPowerRx) return false;

        // index from end
        switch (rxCommand[^1])
        {
            case MultisyncRxTools.PowerOnByte:
                if (PowerState) break;
                PowerState = true;
                Notify(PowerChanged);
                break;
            case MultisyncRxTools.PowerOffByte:
            case MultisyncRxTools.PowerStandbyByte:
                if (!PowerState) break;
                PowerState = false;
                Notify(PowerChanged);
                break;
            default:
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"Unknown power status byte: {rxCommand[^1]:X2}.");
                break;
        }

        return true;
    }

    private void HandleInputRx(byte[] rxCommand)
    {
        Logger.Debug(LogServiceTypes.Hardware, LogDeviceTypes.Display, Id, "HandleInputRx()");

        if (rxCommand.Length < 26)
        {
            return;
        }

        try
        {
            var data = new byte[4];
            Array.Copy(rxCommand, 22, data, 0, 4);
            var matchFound = false;
            foreach (var kvp in MultisyncRxTools.InputRxData)
            {
                if (MultisyncRxTools.CompareByteArrays(kvp.Value, data))
                {
                    matchFound = true;
                    _inputNotifications[kvp.Key].Invoke();
                    break;
                }
            }

            if(!matchFound)
            {
                StringBuilder builder = new();
                foreach (var b in data)
                {
                    builder.Append($"{b:X2}, ");
                }

                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"No match found for input rx: {builder.ToString()}");
            }
        }
        catch (Exception ex)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"Failed to parse input RX: {ex.Message}");
        }
    }

    private void Client_RxBytesReceived(object? sender, GenericSingleEventArgs<byte[]> e)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            "Client_RxBytesReceived()");

        var builder = new StringBuilder();
        foreach (var b in e.Arg)
        {
            builder.Append($"{b:X2}, ");
        }

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            builder.ToString());

        var rx = e.Arg;
        if (rx.Length < 5)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                "Bad or unexpected response length received..");
            return;
        }

        byte[] commandData = MultisyncRxTools.GetCommand(rx);
        if (commandData.Length <= 0)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                "Command data in device response was empty.");
            return;
        }

        if (!TryHandlePowerRx(commandData))
        {
            HandleInputRx(rx);
        }
    }

    private void Client_StatusChanged(object? sender, EventArgs e)
    {
        if (IsOnline)
        {
            StopOfflineTimer();
            Notify(ConnectionChanged);
        }
        else
        {
            BeginOfflineTimer();
        }
    }

    private void Client_ConnectionFailed(object? sender, GenericSingleEventArgs<Exception> e)
    {
        Logger.Error(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"Connection failed: {e.Arg.Message}");

        BeginOfflineTimer();
    }

    private void Client_ClientConnected(object? sender, EventArgs e)
    {
        StopOfflineTimer();
        Notify(ConnectionChanged);

        _client?.Send(MultisyncRxTools.PowerQueryCommand);
        _client?.Send(MultisyncRxTools.InputQueryCommand);
    }

    private void Notify(EventHandler<GenericSingleEventArgs<string>>? handler)
    {
        handler?.Invoke(this, new GenericSingleEventArgs<string>(Id));
    }

    private void Notify(EventHandler<GenericDualEventArgs<string, uint>>? handler)
    {
        handler?.Invoke(this, new GenericDualEventArgs<string, uint>(Id, 1));
    }

    private void UpdateInputHdmi1()
    {
        Logger.Debug(LogServiceTypes.Hardware, LogDeviceTypes.Display, Id, "UpdateInputHdmi1()");
        _currentVideoSource = 1;
        Notify(VideoRouteChanged);
    }

    private void UpdateInputHdmi2()
    {
        Logger.Debug(LogServiceTypes.Hardware, LogDeviceTypes.Display, Id, "UpdateInputHdmi2()");
        _currentVideoSource = 2;
        Notify(VideoRouteChanged);
    }

    private void UpdateInputDisplayPort()
    {
        Logger.Debug(LogServiceTypes.Hardware, LogDeviceTypes.Display, Id, "UpdateInputDisplayPort()");

        if (_currentVideoSource == 3) return;
        _currentVideoSource = 3;
        Notify(VideoRouteChanged);
    }
}
