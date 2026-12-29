using Crestron.SimplSharpPro;
using Crestron.SimplSharpPro.CrestronConnected;
using goblin_tools.GenericEventArgs;
using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;
using GoblinHardware;
using GoblinHardware.BaseDevice;
using GoblinHardware.DisplayDevices;

namespace CrestronConnectedDisplays;

public class CrestronConnectedDisplayTcp : BaseDevice, IDisplayDevice, ICrestronDevice
{
    private RoomViewConnectedDisplay? _display;
    private CrestronControlSystem? _controlSystem;
    
    public event EventHandler<GenericSingleEventArgs<string>>? PowerChanged;

    public bool EnableReconnect { get; set; }
    public bool PowerState => _display?.PowerOnFeedback.BoolValue ?? false;
    

    public void PowerOn()
    {
        if (!IsInitialized) return;
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            "PowerOn()");
        
        _display?.PowerOn();
    }

    public void PowerOff()
    {
        if (!IsInitialized) return;
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            "PowerOff()");
        
        _display?.PowerOff();
    }
    
    public void EnablePolling()
    {
    }

    public void DisablePolling()
    {
    }

    public void SetControlSystem(CrestronControlSystem controlSystem)
    {
        _controlSystem = controlSystem;
    }
    
    public void Initialize(string ipAddress, int port, string label, string id)
    {
        if (_controlSystem == null)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                id,
                "Call SetControlSystem() first (ICrestronDevice implementation).");
            return;
        }

        IsInitialized = false;
        if (_display is not null) DestroyDisplay();
        
        _display = new RoomViewConnectedDisplay((uint)port, _controlSystem);
        _display.OnlineStatusChange += OnDisplayConnectionChanged;
        _display.BaseEvent += OnDisplayBaseEvent;
        Label = label;
        Id = id;
        IsInitialized = true;
    }

    public override void Connect()
    {
        if (!IsInitialized || _display is null) return;
        
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            "Connect()");
        
        if (_display.Register() != eDeviceRegistrationUnRegistrationResponse.Success)
        {
            Logger.Error(LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"Connect() - failed to register device: {_display.RegistrationFailureReason}"
            );
        }
    }

    public override void Disconnect()
    {
        if (!IsInitialized) return;
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            "Disconnect()");
        DestroyDisplay();
    }

    private void DestroyDisplay()
    {
        if (_display is null) return;
        _display.UnRegister();
        _display.OnlineStatusChange -= OnDisplayConnectionChanged;
        _display.BaseEvent -= OnDisplayBaseEvent;
    }

    private void OnDisplayBaseEvent(GenericBase device, BaseEventArgs args)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"OnDisplayBaseEvent() - Type: {args.GetType()}, event Id: {args.EventId}");
        
        switch (args.EventId)
        {
            case 3: // power off feedback id
            case 2: // power on feedback id
                Logger.Debug(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    Id,
                    $"Power status changed. New state: " + PowerState);
                
                var temp = PowerChanged;
                temp?.Invoke(this, new GenericSingleEventArgs<string>(Id));
                break;
        }
    }

    private void OnDisplayConnectionChanged(GenericBase currentDevice, OnlineOfflineEventArgs args)
    {
        IsOnline = _display?.IsOnline ?? false;
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"Device connection status changed. new state: " + IsOnline);
        
        NotifyOnlineStatus();
    }
}