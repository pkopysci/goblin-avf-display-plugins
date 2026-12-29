using System.Text.RegularExpressions;
using Crestron.SimplSharp;
using goblin_tools.GenericEventArgs;
using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;
using goblin_tools.SerialComs;
using GoblinHardware.BaseDevice;
using GoblinHardware.Communication;
using GoblinHardware.DisplayDevices;

namespace EpsonDisplays;

public class EpsonPowerLiteSerial : BaseDevice, IDisplayDevice, IVideoBlankDevice, IVideoFreezeDevice, ISerialDevice,
    ISupportsHoursUsed, IDisposable
{
    private const int TimerLength = 15000;
    private readonly Dictionary<string, Action<string>> _responseHandlers;
    private bool _disposed;
    private bool _pollEnabled;
    private ISerialPort? _serialPort;
    private CTimer? _rxTimer;
    private CTimer? _pollTimer;

    public EpsonPowerLiteSerial()
    {
        Manufacturer = "Epson";
        Model = "PowerLite Projector";
        _responseHandlers = new Dictionary<string, Action<string>>
        {
            { EpsonResponses.Power, HandlePowerResponse },
            { EpsonResponses.Blank, HandleBlankResponse },
            { EpsonResponses.Freeze, HandleFreezeResponse },
            { EpsonResponses.LampHours, HandleLampHoursResponse },
        };
    }

    ~EpsonPowerLiteSerial()
    {
        Dispose(false);
    }

    public event EventHandler<GenericSingleEventArgs<string>>? PowerChanged;
    public event EventHandler<GenericSingleEventArgs<string>>? VideoBlankChanged;
    public event EventHandler<GenericSingleEventArgs<string>>? VideoFreezeChanged;
    public event EventHandler<GenericSingleEventArgs<string>>? HoursUsedChanged;

    public bool SupportsFreeze => true;
    public bool EnableReconnect { get; set; } = true;
    public bool PowerState { get; private set; }
    public bool FreezeState { get; private set; }
    public bool BlankState { get; private set; }
    public uint HoursUsed { get; private set; }

    public override void Connect()
    {
        if (!IsInitialized)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                nameof(EpsonPowerLiteSerial),
                $"Connect() - call Initialize() first.");

            return;
        }

        _serialPort?.Enable();
        QueryState();
    }

    public override void Disconnect()
    {
        if (!IsInitialized)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                nameof(EpsonPowerLiteSerial),
                $"Disconnect() - call Initialize() first.");

            return;
        }

        _rxTimer?.Dispose();
        _rxTimer = null;
        StopPollTimer();
        _serialPort?.Disable();
    }

    public void VideoBlankOn()
    {
        if (!IsOnline || !PowerState) return;
        Send(EpsonCommands.BlankOn);
    }

    public void VideoBlankOff()
    {
        if (!IsOnline || !PowerState) return;
        Send(EpsonCommands.BlankOff);
    }

    public void FreezeOn()
    {
        if (!IsOnline || !PowerState) return;
        Send(EpsonCommands.FreezeOn);
    }

    public void FreezeOff()
    {
        if (!IsOnline || !PowerState) return;
        Send(EpsonCommands.FreezeOff);
    }

    public void PowerOn()
    {
        if (!IsOnline || PowerState) return;
        Send(EpsonCommands.PowerOn);
    }

    public void PowerOff()
    {
        if (!IsOnline || !PowerState) return;
        Send(EpsonCommands.PowerOff);
    }

    public void EnablePolling()
    {
        _pollEnabled = true;
        StartPollTimer();
    }

    public void DisablePolling()
    {
        _pollEnabled = false;
        StopPollTimer();
    }

    public void SetSerialControlPort(ISerialPort port)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            nameof(EpsonPowerLiteSerial),
            $"SetSerialControlPort() - {port.Id}");
        
        _serialPort = port;
    }

    public void Initialize(string host, int port, string label, string id)
    {
        IsInitialized = false;

        if (_serialPort == null)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                nameof(EpsonPowerLiteSerial),
                $"Initialize() - call SetSerialControlPort() first.");
            return;
        }

        Id = id;
        Label = label;
        SubscribeToClient();
        IsInitialized = true;
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    private void Dispose(bool disposing)
    {
        if (_disposed) return;
        if (disposing)
        {
            UnsubscribeFromClient();
            _serialPort?.Disable();
            _serialPort = null;
            _rxTimer?.Dispose();
            _rxTimer = null;
            _pollTimer?.Dispose();
            _pollTimer = null;
        }

        _disposed = true;
    }

    private void SubscribeToClient()
    {
        if (_serialPort == null) return;
        _serialPort.StringDataReceived += OnSerialDataReceived;
        _serialPort.EnableStatusChanged += OnSerialPortEnableChanged;
    }

    private void UnsubscribeFromClient()
    {
        if (_serialPort == null) return;
        _serialPort.StringDataReceived -= OnSerialDataReceived;
        _serialPort.EnableStatusChanged -= OnSerialPortEnableChanged;
    }

    private void OnSerialPortEnableChanged(object? sender, EventArgs _)
    {
        IsOnline = _serialPort?.IsEnabled ?? false;
        NotifyOnlineStatus();
    }

    private void OnSerialDataReceived(object? sender, GenericSingleEventArgs<string> rx)
    {
        _rxTimer?.Stop();
        _rxTimer?.Dispose();
        _rxTimer = null;

        if (!IsOnline)
        {
            IsOnline = true;
            NotifyOnlineStatus();
        }

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"Rx received: {rx.Arg}");

        var matchResult = Regex.Match(rx.Arg, EpsonResponses.ResponsePattern);
        if (!matchResult.Success)
        {
            if (rx.Arg != ":")
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"Unknown response received: {rx.Arg}");
            }

            return;
        }

        if (!_responseHandlers.TryGetValue(matchResult.Groups["command"].Value, out var response))
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"Unknown command: {matchResult.Groups["command"].Value}");
            return;
        }

        response.Invoke(matchResult.Groups["data"].Value);
    }

    private void QueryState()
    {
        Send(EpsonCommands.PowerQuery);
        // Send(EpsonCommands.LampHoursQuery);
        // Send(EpsonCommands.FreezeQuery);
        // Send(EpsonCommands.BlankQuery);
    }

    private void Send(string cmd)
    {
        if (_rxTimer is { Disposed: false })
        {
            _rxTimer.Dispose();
        }

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"Send() - {cmd}");

        _rxTimer = new CTimer(RxTimeoutHandler, TimerLength);
        _serialPort?.Send(cmd);
    }

    private void RxTimeoutHandler(object? _)
    {
        Logger.Error(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"No response from device.");

        IsOnline = false;
        NotifyOnlineStatus();
        _rxTimer?.Dispose();
        _rxTimer = null;
    }

    private void StartPollTimer()
    {
        if (_pollTimer == null)
        {
            _pollTimer = new CTimer(PollTimerHandler, TimerLength);
        }
        else
        {
            _pollTimer.Reset(TimerLength);
        }
    }

    private void StopPollTimer()
    {
        if (_pollTimer == null) return;
        _pollTimer.Dispose();
        _pollTimer = null;
    }

    private void PollTimerHandler(object? _)
    {
        if (!_pollEnabled) return;
        QueryState();

        if (_pollTimer != null && !_disposed)
        {
            _pollTimer.Reset(TimerLength);
        }
    }

    private void HandlePowerResponse(string data)
    {
        try
        {
            var powerRx = ushort.Parse(data);
            Logger.Debug(LogServiceTypes.Hardware, LogDeviceTypes.Display, Id, $"HandlePowerResponse() - {powerRx}");
            PowerState = powerRx == 1;
            var handler = PowerChanged;
            handler?.Invoke(this, new GenericSingleEventArgs<string>(Id));
        }
        catch (Exception e)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"Failed to parse power response: {e.Message}");
        }
    }

    private void HandleBlankResponse(string data)
    {
        try
        {
            BlankState = bool.Parse(data);
            var handler = VideoBlankChanged;
            handler?.Invoke(this, new GenericSingleEventArgs<string>(Id));
        }
        catch (Exception e)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"Failed to parse blank response: {e.Message}");
        }
    }

    private void HandleFreezeResponse(string data)
    {
        try
        {
            FreezeState = bool.Parse(data);
            var handler = VideoFreezeChanged;
            handler?.Invoke(this, new GenericSingleEventArgs<string>(Id));
        }
        catch (Exception e)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"Failed to parse freeze response: {e.Message}");
        }
    }

    private void HandleLampHoursResponse(string data)
    {
        try
        {
            HoursUsed = uint.Parse(data);
            var handler = HoursUsedChanged;
            handler?.Invoke(this, new GenericSingleEventArgs<string>(Id));
        }
        catch (Exception e)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"Failed to parse lamp hours response: {e.Message}");
        }
    }
}