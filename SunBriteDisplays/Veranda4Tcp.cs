using Crestron.SimplSharp;
using goblin_tools.GenericEventArgs;
using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;
using goblin_tools.NetComs;
using GoblinHardware.Authentication;
using GoblinHardware.BaseDevice;
using GoblinHardware.Communication;
using GoblinHardware.DisplayDevices;
using SunBriteDisplays.Veranda4;

namespace SunBriteDisplays;

/// <summary>
/// Display control plugin for the SunBrite Veranda 4 series outdoor TV
/// (e.g. SB-V4-55-BL), controlled over its encrypted TCP "IP Control" protocol.
/// </summary>
/// <remarks>
/// The display cannot be powered on over IP control - the owner's manual states the display
/// does not support "Always Ready" and must be powered on using Wake-on-LAN instead.
/// <see cref="SetWakeOnLanData"/> must be called before <see cref="Initialize"/>.
/// </remarks>
public class Veranda4Tcp : BaseDevice, IDisplayDevice, IWakeOnLanDevice, IUserPasswordAuthDevice, IDisposable
{
    private const int PollTime = 60000;      // 60 seconds
    private const int OfflineTimeout = 90000; // 90 seconds
    private const int TcpBufferSize = 1024;
    private bool _pollEnabled;
    private ushort _offlineErrorCount;

    private Net8TcpClient? _client;
    private CTimer? _pollTimer;
    private CTimer? _offlineTimer;
    private bool _disposed;

    private Veranda4CryptoProvider? _crypto;

    private readonly Veranda4.WakeOnLan _wakeOnLan = new();
    private byte[] _macAddress = [];
    private string _broadcastAddress = "255.255.255.255";

    /// <summary>
    /// Initializes a new instance of the <see cref="Veranda4TcpNet8"/> class.
    /// </summary>
    public Veranda4Tcp()
    {
        Manufacturer = "SunBrite";
        Model = "Veranda 4";
    }

    /// <summary>Allows an object to try to free resources and perform other cleanup operations before it is reclaimed by garbage collection.</summary>
    ~Veranda4Tcp()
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
    /// Gets or sets the alphanumeric password shown on the display's IP Control Setting menu.
    /// Used to derive the AES-128 encryption key. Must be set before <see cref="Initialize"/>
    /// is called; changes made afterward do not take effect until the device is re-initialized.
    /// </summary>
    /// <remarks>
    /// Defaults to the password of the display used during development of this plugin. This
    /// value is expected to be set dynamically once each display's configured password is
    /// available from the AV Framework's device configuration.
    /// </remarks>
    public string EncryptionPassword { get; set; } = string.Empty;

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

        Logger.Debug(
           LogServiceTypes.Hardware,
           LogDeviceTypes.Display,
           Id,
           $"Creating polling timer..."
       );

        _pollTimer ??= new CTimer(PollTimerCallback, PollTime);
    }

    /// <inheritdoc/>
    public void SetUserAuthentication(string _, string password)
    {
        EncryptionPassword = password;
    }

    /// <inheritdoc/>
    /// <exception cref="ArgumentException">if EncryptionPassword is null or empty.</exception>
    public void Initialize(string ipAddress, int port, string label, string id)
    {
        IsInitialized = false;
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(ipAddress))
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                "Veranda4TcpNet8",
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
            _crypto = new Veranda4CryptoProvider(EncryptionPassword);

            if (_client != null)
            {
                UnsubscribeClient();
                _client.Disconnect();
                _client.Dispose();
            }

            _client = new Net8TcpClient(ipAddress, port, TcpBufferSize);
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
        if (!IsInitialized || _client == null || _crypto == null) return;

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"{nameof(PowerOff)}()"
        );

        try
        {
            DisablePolling();
            _client.Send(_crypto.EncryptCommand(Veranda4Commands.PowerOff));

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
    /// The display cannot be powered on over IP control, so this sends a Wake-on-LAN magic
    /// packet instead. It is sent on the control processor's LAN adapter rather than its
    /// control subnet adapter: the manual requires the display and the sending device to share
    /// the same subnet for Wake-on-LAN to work, and the display lives on the AV/LAN network,
    /// not on the isolated Crestron control subnet used for touch panels and other endpoints.
    /// </remarks>
    public void PowerOn()
    {
        if (!IsInitialized) return;
        if (_macAddress.Length != 6)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                "PowerOn() - no valid Wake-on-LAN MAC address has been set. Call SetWakeOnLanData() before Initialize().");

            return;
        }

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            "PowerOn() - sending Wake-on-LAN magic packet on control subnet.");

        _offlineErrorCount = 0;
        _wakeOnLan.SendWakeOnSubnet(_macAddress, _broadcastAddress);
        EnablePolling();

        PowerState = true;
        PowerChanged?.Invoke(this, new GenericSingleEventArgs<string>(Id));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The underlying Wake-on-LAN transport always sends on UDP port 9. Per the manual, the
    /// display accepts a magic packet on any port, so 'broadcastPort' is accepted for interface
    /// compliance but has no effect.
    /// </remarks>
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
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                "Veranda4TcpNet8",
                $"SetWakeOnLanData() - argument 'macAddress' must be 6 bytes. Actual length: {macAddress.Length}.");

            return;
        }

        _macAddress = macAddress;
        _broadcastAddress = broadcastAddress;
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

            _client!.Send(_crypto!.EncryptCommand(Veranda4Commands.GetPowerStatus));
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
        if (_crypto == null) return;

        try
        {
            var response = _crypto.DecryptResponse(args.Arg);

            Logger.Debug(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"ClientBytesReceived() - decrypted response: {response}");

            if (response.Contains(Veranda4Commands.Responses.PowerActive, StringComparison.OrdinalIgnoreCase))
            {
                PowerState = true;
                PowerChanged?.Invoke(this, new GenericSingleEventArgs<string>(Id));
            }
            else if (response.Contains(Veranda4Commands.Responses.PowerStandby, StringComparison.OrdinalIgnoreCase))
            {
                PowerState = false;
                PowerChanged?.Invoke(this, new GenericSingleEventArgs<string>(Id));
            }
        }
        catch (Exception ex)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"ClientBytesReceived() - failed to decrypt response: {ex.Message}");
        }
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
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"{nameof(PollTimerCallback)}()"
        );

        if (!_pollEnabled || !(_client?.Connected ?? false) || _crypto == null) return;

        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"Attempting to poll device..."
        );

        try
        {
            _client.Send(_crypto.EncryptCommand(Veranda4Commands.GetPowerStatus));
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
