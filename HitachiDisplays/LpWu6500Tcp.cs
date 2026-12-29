using Crestron.SimplSharp;
using goblin_tools.GenericEventArgs;
using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;
using goblin_tools.NetComs;
using GoblinHardware.BaseDevice;
using GoblinHardware.DisplayDevices;

namespace HitachiDisplays;

/// <summary>
/// Display control plugin using <see cref="Net8TcpClient"/> (a .NET 8
/// <see cref="System.Net.Sockets.TcpClient"/> wrapper) for the transport instead of the
/// Crestron-specific BasicTcpClient.
/// </summary>
public class LpWu6500Tcp : BaseDevice, IDisplayDevice, IDisposable
{
    private const int OfflineTimeout = 60000;
    private const int PollTime = 60000;
    private Net8TcpClient? _client;
    private CTimer? _pollTimer;
    private CTimer? _offlineTimer;
    private bool _pollingEnabled;
    private bool _disposed;
    private bool _offlineTimerActive;

    private readonly Queue<byte[]> _commandQueue = new();
    private readonly object _queueLock = new();
    private bool _waitingForResponse;
    private byte[]? _pendingCommand;

    public event EventHandler<GenericSingleEventArgs<string>>? PowerChanged;

    public bool EnableReconnect { get; set; }

    public bool PowerState { get; private set; }

    public LpWu6500Tcp()
    {
        Model = "LP-WU6500";
        Manufacturer = "Hitachi";
        EnableReconnect = true;
    }

    ~LpWu6500Tcp()
    {
        Dispose(false);
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    public void Initialize(string ipAddress, int port, string label, string id)
    {
        IsInitialized = false;
        try
        {
            if (_client != null)
            {
                _client.Disconnect();
                UnsubscribeClient();
                ClearQueueAndResetState();
                _client.Dispose();
            }

            Id = id;
            Label = label;
            _client = new Net8TcpClient(ipAddress, port);
            SubscribeClient();
            IsInitialized = true;
        }
        catch (Exception e)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                id,
                $"{nameof(Initialize)}() - failed to initialize device: {e.Message}");
        }
    }

    public void EnablePolling()
    {
        if (!CheckIfInitialized(nameof(EnablePolling))) return;

        _pollingEnabled = true;
        if (_client?.Connected ?? false)
            StartPollTimer();
    }

    public void DisablePolling()
    {
        if (!CheckIfInitialized(nameof(DisablePolling))) return;

        _pollingEnabled = false;
        StopPollTimer();
    }

    public void PowerOn()
    {
        if (!CheckIfInitialized(nameof(PowerOn))) return;
        if (!(_client?.Connected ?? false))
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"{nameof(PowerOn)}() - client is not connected.");
            return;
        }

        SendCommand(HitachiCommands.Power.SetOn);
    }

    public void PowerOff()
    {
        if (!CheckIfInitialized(nameof(PowerOff))) return;
        if (!(_client?.Connected ?? false))
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"{nameof(PowerOff)}() - client is not connected.");
            return;
        }

        SendCommand(HitachiCommands.Power.SetOff);
    }

    public override void Connect()
    {
        if (!CheckIfInitialized(nameof(Connect))) return;
        _client?.Connect();
    }

    public override void Disconnect()
    {
        if (!CheckIfInitialized(nameof(Disconnect))) return;
        _client?.Disconnect();
    }

    /// <summary>
    /// Sends <paramref name="command"/> immediately if no response is pending,
    /// otherwise enqueues it for dispatch once the current exchange completes.
    /// </summary>
    private void SendCommand(byte[] command)
    {
        lock (_queueLock)
        {
            if (_waitingForResponse)
            {
                _commandQueue.Enqueue(command);
                return;
            }

            DispatchCommand(command);
        }
    }

    /// <summary>
    /// Transmits <paramref name="command"/> over the TCP client.
    /// Must be called inside <see cref="_queueLock"/>.
    /// </summary>
    private void DispatchCommand(byte[] command)
    {
        try
        {
            _pendingCommand = command;
            _waitingForResponse = true;
            _client!.Send(command);
        }
        catch (Exception e)
        {
            _pendingCommand = null;
            _waitingForResponse = false;
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"{nameof(DispatchCommand)}() - send failed: {e.Message}");
        }
    }

    /// <summary>
    /// Dequeues and dispatches the next pending command, if any.
    /// Must be called inside <see cref="_queueLock"/>.
    /// </summary>
    private void DispatchNext()
    {
        if (_waitingForResponse || _commandQueue.Count == 0) return;
        DispatchCommand(_commandQueue.Dequeue());
    }

    /// <summary>Clears the command queue and resets the waiting-for-response state.</summary>
    private void ClearQueueAndResetState()
    {
        lock (_queueLock)
        {
            _commandQueue.Clear();
            _waitingForResponse = false;
            _pendingCommand = null;
        }
    }

    private void ProcessResponse(byte[] response)
    {
        byte[]? pending;
        lock (_queueLock)
        {
            pending = _pendingCommand;
            _pendingCommand = null;
            _waitingForResponse = false;
        }

        try
        {
            if (HitachiCommands.Responses.IsAck(response))
            {
                Logger.Debug(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    "ACK received.");
            }
            else if (HitachiCommands.Responses.IsNak(response))
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    "NAK received — command rejected by device.");
            }
            else if (HitachiCommands.Responses.IsError(response))
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    "Error reply received — undefined command or data sent to device.");
            }
            else if (HitachiCommands.Responses.IsData(response))
            {
                HandleDataResponse(pending, response);
            }
            else
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"Unrecognized response: [{BitConverter.ToString(response)}]");
            }
        }
        catch (Exception e)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"{nameof(ProcessResponse)}() - exception while processing response: {e.Message}");
        }
        finally
        {
            lock (_queueLock)
                DispatchNext();
        }
    }

    private void HandleDataResponse(byte[]? pending, byte[] response)
    {
        if (pending == null) return;

        if (pending.SequenceEqual(HitachiCommands.Power.Get))
        {
            var status = HitachiCommands.Power.ParseGetResponse(response);
            if (status == null)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"{nameof(HandleDataResponse)}() - unrecognized power status value in response.");
                return;
            }

            var newPowerState = status.Value == HitachiCommands.Power.Status.On;
            if (newPowerState == PowerState) return;

            PowerState = newPowerState;
            PowerChanged?.Invoke(this, new GenericSingleEventArgs<string>(Id));
        }
    }

    private void StartPollTimer()
    {
        StopPollTimer();
        _pollTimer = new CTimer(_ =>
        {
            try
            {
                if (_pollingEnabled && (_client?.Connected ?? false))
                    SendCommand(HitachiCommands.Power.Get);
            }
            catch (Exception e)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"Poll timer callback - exception: {e.Message}");
            }
        }, null, PollTime, PollTime);
    }

    private void StopPollTimer()
    {
        _pollTimer?.Stop();
        _pollTimer?.Dispose();
        _pollTimer = null;
    }

    private void BeginOfflineTimer()
    {
        if (_offlineTimerActive) return;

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

                NotifyOnlineStatus();
            }, OfflineTimeout);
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
        _offlineTimer?.Dispose();
        _offlineTimer = null;
        _offlineTimerActive = false;
    }


    private void SubscribeClient()
    {
        if (_client == null) return;
        _client.RxBytesReceived  += Client_RxBytesReceived;
        _client.StatusChanged    += Client_StatusChanged;
        _client.ConnectionFailed += Client_ConnectionFailed;
        _client.ClientConnected  += Client_ClientConnected;
    }

    private void UnsubscribeClient()
    {
        if (_client == null) return;
        _client.RxBytesReceived  -= Client_RxBytesReceived;
        _client.StatusChanged    -= Client_StatusChanged;
        _client.ConnectionFailed -= Client_ConnectionFailed;
        _client.ClientConnected  -= Client_ClientConnected;
    }

    private void Client_RxBytesReceived(object? sender, GenericSingleEventArgs<byte[]> e)
    {
        try
        {
            ProcessResponse(e.Arg);
        }
        catch (Exception ex)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"{nameof(Client_RxBytesReceived)}() - exception: {ex.Message}");
        }
    }

    private void Client_StatusChanged(object? sender, EventArgs e)
    {
        IsOnline = _client?.Connected ?? false;
        if (IsOnline)
        {
            StopOfflineTimer();
        }
        else
        {
            ClearQueueAndResetState();
            StopPollTimer();
            BeginOfflineTimer();
        }

        NotifyOnlineStatus();
    }

    private void Client_ConnectionFailed(object? sender, GenericSingleEventArgs<Exception> e)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"connection failed - {e.Arg.Message}");

        IsOnline = false;
        ClearQueueAndResetState();
        StopPollTimer();
        BeginOfflineTimer();

        if (!EnableReconnect) return;

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            "attempting reconnect...");
    }

    private void Client_ClientConnected(object? sender, EventArgs e)
    {
        IsOnline = true;
        StopOfflineTimer();
        NotifyOnlineStatus();

        if (_pollingEnabled)
            StartPollTimer();
    }

    private void Dispose(bool disposing)
    {
        if (_disposed) return;
        if (disposing)
        {
            StopPollTimer();
            _offlineTimerActive = false;
            StopOfflineTimer();
            ClearQueueAndResetState();

            UnsubscribeClient();
            _client?.Disconnect();
            _client?.Dispose();
            _client = null;
        }

        _disposed = true;
    }

    private bool CheckIfInitialized(string methodName)
    {
        if (IsInitialized) return true;
        Logger.Error(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"{methodName}() - Not yet initialized.");

        return false;
    }
}
