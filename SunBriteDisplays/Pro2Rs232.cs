using Crestron.SimplSharp;
using goblin_tools.GenericEventArgs;
using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;
using goblin_tools.SerialComs;
using GoblinHardware.BaseDevice;
using GoblinHardware.Communication;
using GoblinHardware.DisplayDevices;

namespace SunBriteDisplays;

public class Pro2Rs232 : BaseDevice, IDisplayDevice, ISerialDevice, IDisposable
{
    private const int PollTime = 60000; // 60 seconds

    private bool _pollEnabled;
    private bool _disposed;
    private ISerialPort? _serialPort;
    private CTimer? _pollTimer;

    public Pro2Rs232()
    {
        Manufacturer = "SunBrite";
        Model = "Pro 2 LED 4K";
    }

    ~Pro2Rs232()
    {
        Dispose(false);
    }

    public event EventHandler<GenericSingleEventArgs<string>>? PowerChanged;

    public bool PowerState { get; private set; }
    public bool EnableReconnect { get; set; }


    public void SetSerialControlPort(ISerialPort port)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            nameof(Pro2Rs232),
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
                nameof(Pro2Rs232),
                "Initialize() - call SetSerialControlPort() first.");
            return;
        }

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            id,
            $"Initialize({label}, {id})");

        Id = id;
        Label = label;
        SubscribeToPort();
        IsInitialized = true;
    }

    public override void Connect()
    {
        if (!IsInitialized) return;
        _serialPort?.Enable();
    }

    public override void Disconnect()
    {
        if (!IsInitialized) return;
        StopPollTimer();
        _serialPort?.Disable();
    }

    public void EnablePolling()
    {
        _pollEnabled = true;
        if (!IsInitialized || !IsOnline) return;
        StartPollTimer();
    }

    public void DisablePolling()
    {
        _pollEnabled = false;
        StopPollTimer();
    }

    public void PowerOn()
    {
        if (!IsOnline || PowerState) return;
        Send(Pro2Rs232Commands.PowerOn);
    }

    public void PowerOff()
    {
        if (!IsOnline || !PowerState) return;
        Send(Pro2Rs232Commands.PowerOff);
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
            StopPollTimer();
            UnsubscribeFromPort();
            _serialPort?.Disable();
            _serialPort = null;
        }

        _disposed = true;
    }

    private void SubscribeToPort()
    {
        if (_serialPort == null) return;
        _serialPort.StringDataReceived += OnSerialDataReceived;
        _serialPort.EnableStatusChanged += OnSerialPortEnableChanged;
    }

    private void UnsubscribeFromPort()
    {
        if (_serialPort == null) return;
        _serialPort.StringDataReceived -= OnSerialDataReceived;
        _serialPort.EnableStatusChanged -= OnSerialPortEnableChanged;
    }

    private void OnSerialPortEnableChanged(object? sender, EventArgs _)
    {
        IsOnline = _serialPort?.IsEnabled ?? false;
        NotifyOnlineStatus();

        if (IsOnline && _pollEnabled)
        {
            StartPollTimer();
        }
        else
        {
            StopPollTimer();
        }
    }

    private void OnSerialDataReceived(object? sender, GenericSingleEventArgs<string> args)
    {
        var response = args.Arg;

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"OnSerialDataReceived() - response: {response}");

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
        else
        {
            Logger.Debug(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"OnSerialDataReceived() - Unhandled response: {response}");
        }
    }

    private void Send(string cmd)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"Send() - {cmd}");

        _serialPort?.Send(cmd);
    }

    private void StartPollTimer()
    {
        if (_pollTimer == null)
        {
            _pollTimer = new CTimer(PollTimerCallback, PollTime);
        }
        else
        {
            _pollTimer.Reset(PollTime);
        }
    }

    private void StopPollTimer()
    {
        if (_pollTimer == null) return;
        _pollTimer.Dispose();
        _pollTimer = null;
    }

    private void PollTimerCallback(object? _)
    {
        if (!_pollEnabled || !IsOnline) return;

        try
        {
            _serialPort?.Send(Pro2Rs232Commands.GetPowerStatus);

            if (_pollTimer != null && !_disposed)
            {
                _pollTimer.Reset(PollTime);
            }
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
}
