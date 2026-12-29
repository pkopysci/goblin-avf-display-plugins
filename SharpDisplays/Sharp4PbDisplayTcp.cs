using System.Text;
using Crestron.SimplSharp;
using goblin_tools.GenericEventArgs;
using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;
using goblin_tools.NetComs;
using GoblinHardware.BaseDevice;
using GoblinHardware.DisplayDevices;

namespace SharpDisplays;

public class Sharp4PbDisplayTcp : BaseDevice, IDisplayDevice, IChannelControlDevice, IDisposable
{
    private const int OfflineTimeout = 60000;
    private const int PollTime = 60000;
    private const string Username = "admin";
    private const string Password = "admin";

    private static readonly Encoding StringEncoding = Encoding.GetEncoding("ISO-8859-1");

    private bool _disposed;
    private bool _offlineTimerActive;
    private bool _pollingEnabled;
    private Net8TcpClient? _client;
    private CTimer? _pollTimer;
    private CTimer? _offlineTimer;

    ~Sharp4PbDisplayTcp() => Dispose(false);

    public event EventHandler<GenericSingleEventArgs<string>>? PowerChanged;

    public bool PowerState { get; private set; }
    public bool EnableReconnect { get; set; }

    public void Initialize(string ipAddress, int port, string label, string id)
    {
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
        EnableReconnect = true;
        IsInitialized = true;
    }

    public override void Connect()
    {
        if (_client is { Connected: true }) return;
        if (!IsInitialized)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                nameof(Sharp4PbDisplayTcp),
                "Call Initialize() first.");
            return;
        }

        _client?.Connect();
    }

    public override void Disconnect()
    {
        _client?.Disconnect();
    }

    public void PowerOn()
    {
        if (!IsOnline || PowerState) return;
        PowerState = true;
        Send(Sharp4PbCommands.PowerOn);

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            nameof(Sharp4PbDisplayTcp),
            $"PowerOn() - Sending {Sharp4PbCommands.EnablePowerControl}");

        Send(Sharp4PbCommands.EnablePowerControl);

        var temp = PowerChanged;
        temp?.Invoke(this, new GenericSingleEventArgs<string>(Id));
    }

    public void PowerOff()
    {
        if (!IsOnline || !PowerState) return;
        PowerState = false;

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            nameof(Sharp4PbDisplayTcp),
            $"PowerOff() - Sending {Sharp4PbCommands.EnablePowerControl}");

        Send(Sharp4PbCommands.EnablePowerControl);

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            nameof(Sharp4PbDisplayTcp),
            $"Sending {Sharp4PbCommands.PowerOff}");
        Send(Sharp4PbCommands.PowerOff);

        var temp = PowerChanged;
        temp?.Invoke(this, new GenericSingleEventArgs<string>(Id));
    }

    public void ChannelUp()
    {
        if (!IsOnline) return;
        Send(Sharp4PbCommands.ChannelUp);
    }

    public void ChannelDown()
    {
        if (!IsOnline) return;
        Send(Sharp4PbCommands.ChannelDown);
    }

    public void EnablePolling()
    {
        if (!IsInitialized || !IsOnline) return;
        Send(Sharp4PbCommands.PowerQuery);
        _pollTimer ??= new CTimer(SendPollCommand, PollTime);
        _pollingEnabled = true;
    }

    public void DisablePolling()
    {
        if (_pollTimer != null)
        {
            _pollTimer.Dispose();
            _pollTimer = null;
        }

        _pollingEnabled = false;
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /******************************************************************
     * PRIVATE UTILITY METHODS
     *****************************************************************/
    private void Dispose(bool disposing)
    {
        if (_disposed) return;
        if (disposing)
        {
            _client?.Dispose();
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

                NotifyOnlineStatus();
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
        if (!IsOnline || !_pollingEnabled) return;
        Send(Sharp4PbCommands.PowerQuery);
        _pollTimer?.Reset(PollTime);
    }

    private void LogErrorResponse()
    {
        Logger.Error(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            "Error response received from device.");
    }

    private void Send(string data)
    {
        _client?.Send(StringEncoding.GetBytes(data));
    }

    private void Client_RxBytesReceived(object? sender, GenericSingleEventArgs<byte[]> e)
    {
        var rx = StringEncoding.GetString(e.Arg);

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"Client_RxBytesReceived() - {rx}");

        if (rx.Contains(Sharp4PbCommands.AckRx)) return;
        if (rx.Contains(Sharp4PbCommands.ErrorRx))
        {
            LogErrorResponse();
            return;
        }

        if (rx.Contains(Sharp4PbCommands.LoginRx))
        {
            Logger.Debug(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"Sending {Username}");

            Send($"{Username}\r");
            return;
        }

        if (rx.Contains(Sharp4PbCommands.LoginPasswordRx))
        {
            Logger.Debug(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"Sending {Password}");

            Send($"{Password}\r");
            return;
        }

        PowerState = rx.Contains('1');
        var temp = PowerChanged;
        temp?.Invoke(this, new GenericSingleEventArgs<string>(Id));
    }

    private void Client_StatusChanged(object? sender, EventArgs e)
    {
        if (_client is { Connected:  true })
        {
            StopOfflineTimer();
            IsOnline = true;
            NotifyOnlineStatus();
        }
        else
        {
            IsOnline = false;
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

        IsOnline = false;
        NotifyOnlineStatus();
        BeginOfflineTimer();
    }

    private void Client_ClientConnected(object? sender, EventArgs e)
    {
        StopOfflineTimer();
        IsOnline = true;
        NotifyOnlineStatus();
    }
}
