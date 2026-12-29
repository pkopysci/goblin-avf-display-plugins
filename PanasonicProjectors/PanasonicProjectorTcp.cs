using System.Text;
using Crestron.SimplSharp;
using goblin_tools.GenericEventArgs;
using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;
using goblin_tools.NetComs;
using GoblinHardware.DisplayDevices;

namespace PanasonicProjectors;

/// <summary>
/// <see cref="Net8TcpClient"/> only exchanges raw bytes, so
/// commands/responses are transcoded to/from strings here using the same ISO-8859-1 encoding
/// BasicTcpClient uses internally for its string overloads.
/// </summary>
public class PanasonicProjectorTcp : IDisplayDevice, IVideoFreezeDevice, IVideoBlankDevice, ISupportsHoursUsed, IDisposable
{
    private const int PollTime = 60000;

    private const int RxTimeout = 3000;

    private static readonly Encoding StringEncoding = Encoding.GetEncoding("ISO-8859-1");

    private readonly Queue<CommandData> _cmdQueue;
    private readonly Dictionary<CommandTypes, Action<string>> _rxHandlers;
    private bool _disposed;
    private bool _pollingEnabled;
    private uint _offlineAttemptCounter;
    private bool _isSending;
    private bool _enabled;
    private Net8TcpClient? _client;
    private CTimer? _pollTimer;
    private CTimer? _rxTimer;

    /// <summary>
    /// Instantiates a new instance of <see cref="PanasonicProjectorTcpNet8"/>. Call Initialize() to begin control.
    /// </summary>
    public PanasonicProjectorTcp()
    {
        _cmdQueue = new Queue<CommandData>();
        _rxHandlers = new Dictionary<CommandTypes, Action<string>>()
        {
            { CommandTypes.Power, HandlePowerRx },
            { CommandTypes.Blank, HandleBlankRx },
            { CommandTypes.Freeze, HandleFreezeRx },
            { CommandTypes.UseTime, HandleUseTimeRx },
            { CommandTypes.Input, HandleInputRx },
        };
    }

    ~PanasonicProjectorTcp()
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
    public uint HoursUsed { get; private set; }

    /// <inheritdoc/>
    public bool EnableReconnect
    {
        get => _client?.EnableReconnect ?? false;
        set
        {
            if (!IsInitialized || _client == null) return;
            _client.EnableReconnect = value;
        }
    }

    /// <inheritdoc/>
    public bool PowerState { get; private set; }

    /// <inheritdoc/>
    public string Id { get; private set; } = string.Empty;

    /// <inheritdoc/>
    public bool IsOnline => _client is { Connected: true };

    /// <inheritdoc/>
    public string Label { get; private set; } = string.Empty;

    /// <inheritdoc/>
    public string Manufacturer { get; set; } = "NEC";

    /// <inheritdoc/>
    public string Model { get; set; } = "Projector";

    /// <inheritdoc/>
    public bool BlankState { get; private set; }

    /// <inheritdoc/>
    public bool FreezeState { get; private set; }

    /// <inheritdoc/>
    public bool IsInitialized { get; private set; }

    /// <inheritdoc/>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc/>
    public void Connect()
    {
        if (_client == null || _client.Connected) return;
        _enabled = true;
        _client.Connect();
    }

    /// <inheritdoc/>
    public void Disconnect()
    {
        _enabled = false;
        _client?.Disconnect();

        if (_rxTimer != null)
        {
            _rxTimer.Dispose();
            _rxTimer = null;
            _isSending = false;
        }

        _cmdQueue.Clear();
    }

    /// <inheritdoc/>
    public void EnablePolling()
    {
        if (!_enabled)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                "EnablePolling() - control not enabled, cannot start polling.");

            return;
        }

        _pollingEnabled = true;
        if (_pollTimer == null)
        {
            _pollTimer = new CTimer(SendPollCommand, PollTime);
        }
        else
        {
            _pollTimer.Reset(PollTime);
        }
    }

    /// <inheritdoc/>
    public void DisablePolling()
    {
        _pollingEnabled = false;
        if (_pollTimer != null)
        {
            _pollTimer.Dispose();
            _pollTimer = null;
        }
    }

    /// <inheritdoc/>
    public void Initialize(string ipAddress, int port, string label, string id)
    {
        if (_client != null)
        {
            Logger.Warn(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                "Initialize() - connection object already exists.");

            return;
        }

        IsInitialized = false;
        if (port <= 0)
        {
            throw new ArgumentException($"PanasonicProjectorTcpNet8.Initialize() - invalid port number: {port}");
        }

        Id = id;
        Label = label;

        if (_client != null)
        {
            _client.ClientConnected -= ClientConnectedHandler;
            _client.ConnectionFailed -= ClientConnectFailedHandler;
            _client.StatusChanged -= ClientStatusChangedHandler;
            _client.RxBytesReceived -= ClientBytesReceivedHandler;
            _client.Dispose();
        }

        _client = new Net8TcpClient(ipAddress, port, 2014);
        _client.ClientConnected += ClientConnectedHandler;
        _client.ConnectionFailed += ClientConnectFailedHandler;
        _client.StatusChanged += ClientStatusChangedHandler;
        _client.RxBytesReceived += ClientBytesReceivedHandler;
        _client.ReconnectTime = 4500;
        IsInitialized = true;
    }

    /// <inheritdoc/>
    public void PowerOff()
    {
        if (_enabled)
        {
            PowerState = false;
            _cmdQueue.Enqueue(new CommandData()
            {
                CommandString = "00POF\r",
                CommandType = CommandTypes.Power
            });

            TrySend();
        }
    }

    /// <inheritdoc/>
    public void PowerOn()
    {
        if (_enabled)
        {
            PowerState = true;
            _cmdQueue.Enqueue(new CommandData()
            {
                CommandString = "00PON\r",
                CommandType = CommandTypes.Power
            });

            TrySend();
        }
    }

    /// <inheritdoc/>
    public void FreezeOff()
    {
        if (_enabled && PowerState)
        {
            FreezeState = false;
            _cmdQueue.Enqueue(new CommandData()
            {
                CommandString = "OFZ:0\r",
                CommandType = CommandTypes.Freeze
            });

            TrySend();
        }
    }

    /// <inheritdoc/>
    public void FreezeOn()
    {
        if (_enabled && PowerState)
        {
            FreezeState = true;
            _cmdQueue.Enqueue(new CommandData()
            {
                CommandString = "OFZ:1\r",
                CommandType = CommandTypes.Freeze
            });

            TrySend();
        }
    }

    /// <inheritdoc/>
    public void VideoBlankOff()
    {
        if (_enabled && PowerState)
        {
            BlankState = false;
            _cmdQueue.Enqueue(new CommandData()
            {
                CommandString = "00OSH:0\r",
                CommandType = CommandTypes.Blank
            });

            TrySend();
        }
    }

    /// <inheritdoc/>
    public void VideoBlankOn()
    {
        if (_enabled && PowerState)
        {
            BlankState = true;
            _cmdQueue.Enqueue(new CommandData()
            {
                CommandString = "00OSH:1\r",
                CommandType = CommandTypes.Blank
            });

            TrySend();
        }
    }

    private void Dispose(bool disposing)
    {
        if (_disposed) return;
        if (disposing)
        {
            if (_client != null)
            {
                _client.ClientConnected -= ClientConnectedHandler;
                _client.ConnectionFailed -= ClientConnectFailedHandler;
                _client.StatusChanged -= ClientStatusChangedHandler;
                _client.RxBytesReceived -= ClientBytesReceivedHandler;
                _client.Dispose();
            }

            _pollTimer?.Dispose();
            _rxTimer?.Dispose();
        }

        _disposed = true;
    }

    private void SendPollCommand(object? callbackObject)
    {
        if (_enabled && _pollingEnabled)
        {
            _cmdQueue.Enqueue(new CommandData()
            {
                CommandString = "00QPW\r",
                CommandType = CommandTypes.Power
            });

            _cmdQueue.Enqueue(new CommandData()
            {
                CommandString = "00QSH\r",
                CommandType = CommandTypes.Blank
            });

            _cmdQueue.Enqueue(new CommandData()
            {
                CommandString = "00QFZ\r",
                CommandType = CommandTypes.Freeze
            });

            _cmdQueue.Enqueue(new CommandData()
            {
                CommandString = "00Q$L\r",
                CommandType = CommandTypes.UseTime
            });

            TrySend();
            if (_enabled && _pollingEnabled)
            {
                _pollTimer?.Reset(PollTime);
            }
        }
    }

    private void RxTimeoutHandler(object? callbackObject)
    {
        Logger.Error(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"No response to command {_cmdQueue.Dequeue().CommandType}. Removing from queue.");

        _isSending = false;
        TrySend();
    }

    private void ClientConnectedHandler(object? sender, EventArgs e)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            nameof(ClientConnectedHandler));

        Notify(ConnectionChanged);
        _offlineAttemptCounter = 0;
        TrySend();
    }

    private void ClientConnectFailedHandler(object? sender, GenericSingleEventArgs<Exception> e)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            nameof(ClientConnectFailedHandler));

        if (!_enabled)
        {
            _isSending = false;
            _offlineAttemptCounter = 0;
            _rxTimer?.Stop();
            Notify(ConnectionChanged);
        }
        else
        {
            _offlineAttemptCounter++;
            TrySend();
        }
    }

    private void ClientStatusChangedHandler(object? sender, EventArgs e)
    {
        Logger.Debug(LogServiceTypes.Hardware, LogDeviceTypes.Display, Id, $"{nameof(ClientStatusChangedHandler)}() - {IsOnline}");
        if (!IsOnline)
        {
            _rxTimer?.Dispose();

            if (!_enabled)
            {
                _isSending = false;
                _cmdQueue.Clear();
            }
        }

        Notify(ConnectionChanged);
    }

    private void TrySend()
    {
        if (!IsOnline) return;
        if (_isSending || _cmdQueue.Count <= 0) return;

        _isSending = true;
        var cmd = _cmdQueue.Peek();

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"TrySend() - sending {cmd.CommandString}");

        _client?.Send(StringEncoding.GetBytes(cmd.CommandString));

        if (_rxTimer == null)
        {
            _rxTimer = new CTimer(RxTimeoutHandler, RxTimeout);
        }
        else
        {
            _rxTimer.Reset(RxTimeout);
        }
    }

    private void ClientBytesReceivedHandler(object? sender, GenericSingleEventArgs<byte[]> e)
    {
        var rx = StringEncoding.GetString(e.Arg);

        Logger.Debug(LogServiceTypes.Hardware, LogDeviceTypes.Display, Id, $"{nameof(ClientBytesReceivedHandler)}() - {rx}");

        if (rx.Contains("NTCONTROL")) return;
        _rxTimer?.Stop();
        if (_cmdQueue.TryDequeue(out var cmd))
        {
            _rxHandlers[cmd.CommandType].Invoke(rx);
        }

        _isSending = false;
        TrySend();
    }

    private void HandlePowerRx(string rx)
    {
        if (!rx.Contains("PON") && !rx.Contains("POF") && !rx.Contains("ERR"))
        {
            try
            {
                var state = short.Parse(rx);
                PowerState = state > 0;
            }
            catch (FormatException ex)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"HandlePowerRx() - response {rx} is not parsable: {ex.Message}");
            }
            catch (OverflowException)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"HandlePowerRx() - response {rx} exceeds maximum parsable value");
            }
            catch (ArgumentException)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"HandlePowerRx() - response {rx} is not a number.");
            }
        }

        Notify(PowerChanged);
    }

    private void HandleBlankRx(string rx)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"HandleBlankRx({rx})");

        if (!rx.Contains("OSH") && !rx.Contains("ERR"))
        {
            try
            {
                BlankState = short.Parse(rx) > 0;
            }
            catch (FormatException ex)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"HandleBlankRx() - response {rx} is not parsable: {ex.Message}");
            }
            catch (OverflowException)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"HandleBlankRx() - response {rx} exceeds maximum parsable value");
            }
            catch (ArgumentException)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"HandleBlankRx() - response {rx} is not a number.");
            }
        }

        Notify(VideoBlankChanged);
    }

    private void HandleFreezeRx(string rx)
    {
        if (!rx.Contains("OFZ") && !rx.Contains("ERR"))
        {
            try
            {
                FreezeState = short.Parse(rx) > 0;
            }
            catch (FormatException ex)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"HandleFreezeRx() - response {rx} is not parsable: {ex.Message}");
            }
            catch (OverflowException)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"HandleFreezeRx() - response {rx} exceeds maximum parsable value");
            }
            catch (ArgumentException)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"HandleFreezeRx() - response {rx} is not a number.");
            }
        }

        Notify(VideoFreezeChanged);
    }

    private void HandleUseTimeRx(string rx)
    {
        if (!rx.Contains("ERR"))
        {
            try
            {
                HoursUsed = uint.Parse(rx);
            }
            catch (FormatException ex)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"HandleUseTimeRx() - response {rx} is not parsable: {ex.Message}");
            }
            catch (OverflowException)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"HandleUseTimeRx() - response {rx} exceeds maximum parsable value");
            }
            catch (ArgumentException)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"HandleUseTimeRx() - response {rx} is not a number.");
            }
        }

        Notify(HoursUsedChanged);
    }

    private static void HandleInputRx(string rx)
    {
    }

    private void Notify(EventHandler<GenericSingleEventArgs<string>>? handler)
    {
        handler?.Invoke(this, new GenericSingleEventArgs<string>(Id));
    }
}
