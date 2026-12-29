using Crestron.SimplSharp;
using Crestron.SimplSharp.CrestronSockets;
using goblin_tools.GenericEventArgs;
using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;
using goblin_tools.NetComs;
using GoblinHardware.BaseDevice;
using GoblinHardware.DisplayDevices;

namespace SunBriteDisplays;

public class Pro2Tcp : BaseDevice, IDisplayDevice, IDisposable
{

    private const int PollTime = 60000;      // 60 seconds
    private const int OfflineTimeout = 90000; // 90 seconds
    private bool _pollEnabled;

    private BasicTcpClient? _client;
    private CTimer? _pollTimer;
    private CTimer? _offlineTimer;
    private bool _disposed;

    public Pro2Tcp()
    {
        Manufacturer = "SunBrite";
        Model = "Pro 2 LED 4K";
    }

    ~Pro2Tcp()
    {
        Dispose(disposing: false);
    }

    public event EventHandler<GenericSingleEventArgs<string>>? PowerChanged;

    public bool EnableReconnect { get; set; } = true;

    public bool PowerState { get; private set; }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    public override void Connect()
    {
        if (!IsInitialized || IsOnline) return;
        _client?.Connect();
    }

    public override void Disconnect()
    {
        if (!IsInitialized || !(_client?.Connected ?? false)) return;
        _client?.Disconnect();
    }

    public void DisablePolling()
    {
        _pollEnabled = false;
        if (!IsInitialized || !(_client?.Connected ?? false)) return;

        _pollTimer?.Stop();
        _pollTimer?.Dispose();
        _pollTimer = null;
    }

    public void EnablePolling()
    {
        _pollEnabled = true;
        if (!IsInitialized || !(_client?.Connected ?? false)) return;

        _pollTimer ??= new CTimer(PollTimerCallback, PollTime);
    }

    public void Initialize(string ipAddress, int port, string label, string id)
    {
        IsInitialized = false;
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(ipAddress))
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                "Pro2Tcp",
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

            _client = new BasicTcpClient(ipAddress, port, 1024);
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

    public void PowerOff()
    {
        if (!IsInitialized || (_client?.Connected ?? false)) return;
        _client?.Send(Pro2Rs232Commands.PowerOff);
    }

    public void PowerOn()
    {
        // ISSUE: Sunbrite displays require WOL for power on. This will likely not work
        // as it is written.
        if (!IsInitialized || (_client?.Connected ?? false)) return;
        _client?.Send(Pro2Rs232Commands.PowerOn);
    }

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
        _client.RxReceived -= ClientStringReceived;
        _client.ClientConnected -= ClientConnected;
        _client.StatusChanged -= ClientStatusChanged;
        _client.ConnectionFailed -= ClientConnectionFailed;

    }

    private void SubscribeClient()
    {
        if (_client == null) return;
        _client.RxReceived += ClientStringReceived;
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

        try
        {
            IsOnline = true;
            NotifyOnlineStatus();

            if (_pollEnabled)
            {
                _pollTimer?.Stop();
                _pollTimer?.Dispose();
                _pollTimer ??= new CTimer(PollTimerCallback, PollTime);
            }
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
        NotifyOnlineStatus();
        if (!IsOnline && EnableReconnect)
        {
            _pollTimer?.Stop();
            _pollTimer?.Dispose();
            _pollTimer = null;
            _offlineTimer ??= new CTimer(OfflineTimerCallback, OfflineTimeout);
        }
    }

    private void ClientStringReceived(object? sender, GenericSingleEventArgs<string> args)
    {
        var response = args.Arg;

        Logger.Debug(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"ClientStringReceived() - response: {response}");

        if (response == Pro2Rs232Commands.Responses.PowerOn)
        {
            PowerState = true;
            PowerChanged?.Invoke(this, new GenericSingleEventArgs<string>(response));
        }
        else if (response == Pro2Rs232Commands.Responses.PowerOff)
        {
            PowerState = false;
            PowerChanged?.Invoke(this, new GenericSingleEventArgs<string>(response));
        }
    }

    private void ClientConnectionFailed(object? sender, GenericSingleEventArgs<SocketStatus> args)
    {
        _pollTimer?.Stop();
        _pollTimer?.Dispose();
        _pollTimer = null;

        IsOnline = false;
        NotifyOnlineStatus();

        Logger.Error(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"ClientConnectionFailed() - Connection failed with status: {args.Arg}");

        if (EnableReconnect)
        {
            _offlineTimer ??= new CTimer(OfflineTimerCallback, OfflineTimeout);
        }
    }

    private void PollTimerCallback(object? cbObj)
    {
        if (!_pollEnabled || !(_client?.Connected ?? false)) return;

        try
        {
            _client.Send(Pro2Rs232Commands.GetPowerStatus);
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
            NotifyOnlineStatus();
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
}
