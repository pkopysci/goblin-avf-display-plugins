using System.Text;
using Crestron.SimplSharp;
using goblin_tools.GenericEventArgs;
using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;
using goblin_tools.NetComs;
using GoblinHardware.BaseDevice;
using GoblinHardware.DisplayDevices;

namespace SharpDisplays;

public class Sharp4TbDisplayTcp : BaseDevice, IDisplayDevice, IChannelControlDevice, IDisposable
{
    private const int OfflineTimeout = 120000;
    private const int PollTime = 30000;
    private const string Username = "admin";
    private const string Password = "admin";

    private static readonly Encoding StringEncoding = Encoding.GetEncoding("ISO-8859-1");

    private bool _disposed;
    private bool _offlineTimerActive;
    private bool _pollingEnabled;
    private Net8TcpClient? _client;
    private CTimer? _pollTimer;
    private CTimer? _offlineTimer;

    ~Sharp4TbDisplayTcp() => Dispose(false);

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
        _client.EnableReconnect = true;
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
                nameof(Sharp4TbDisplayTcp),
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
        Send(Sharp4TbCommands.PowerOn);

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            nameof(Sharp4TbDisplayTcp),
            $"PowerOn() - Sending {Sharp4TbCommands.EnablePowerControl}");

        Send(Sharp4TbCommands.EnablePowerControl);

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
            nameof(Sharp4TbDisplayTcp),
            $"PowerOff() - Sending {Sharp4TbCommands.EnablePowerControl}");

        Send(Sharp4TbCommands.EnablePowerControl);

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            nameof(Sharp4TbDisplayTcp),
            $"Sending {Sharp4TbCommands.PowerOff}");
        Send(Sharp4TbCommands.PowerOff);

        var temp = PowerChanged;
        temp?.Invoke(this, new GenericSingleEventArgs<string>(Id));
    }

    public void ChannelUp()
    {
        if (!IsOnline) return;
        Send(Sharp4TbCommands.ChannelUp);
    }

    public void ChannelDown()
    {
        if (!IsOnline) return;
        Send(Sharp4TbCommands.ChannelDown);
    }

    public void EnablePolling()
    {
        Logger.Debug(LogServiceTypes.Hardware, LogDeviceTypes.Display, Id, "EnablePolling()");

        if (!IsInitialized || !IsOnline) return;
        Send(Sharp4TbCommands.PowerQuery);
        _pollTimer ??= new CTimer(SendPollCommand, PollTime);
        _pollingEnabled = true;
    }

    public void DisablePolling()
    {
        Logger.Debug(LogServiceTypes.Hardware, LogDeviceTypes.Display, Id, "DisablePolling()");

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
        Logger.Debug(LogServiceTypes.Hardware, LogDeviceTypes.Display, Id, "BeginOfflineTimer()");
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
        Logger.Debug(LogServiceTypes.Hardware, LogDeviceTypes.Display, Id, "StopOfflineTimer()");
        _offlineTimer?.Stop();
        _offlineTimerActive = false;
    }

    private void SendPollCommand(object? callbackObj)
    {
        Logger.Debug(LogServiceTypes.Hardware, LogDeviceTypes.Display, Id,"SendPollCommand()");

        if (!IsOnline || !_pollingEnabled) return;
        Send(Sharp4TbCommands.PowerQuery);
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

        if (rx.Contains(Sharp4TbCommands.AckRx)) return;
        if (rx.Contains(Sharp4TbCommands.ErrorRx))
        {
            LogErrorResponse();
            return;
        }

        if (rx.Contains(Sharp4TbCommands.LoginRx))
        {
            Logger.Debug(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"Sending {Username}");

            Send($"{Username}\r");
            return;
        }

        if (rx.Contains(Sharp4TbCommands.LoginPasswordRx))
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
