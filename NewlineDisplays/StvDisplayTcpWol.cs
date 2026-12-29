using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;
using GoblinHardware.Communication;

namespace NewlineDisplays;

/// <summary>
/// built on <see cref="StvDisplayTcp"/>, so control-plane commands go over <see cref="goblin_tools.NetComs.Net8TcpClient"/> instead
/// of the Crestron-specific BasicTcpClient.
/// </summary>
public class StvDisplayTcpWol : StvDisplayTcp, IWakeOnLanDevice {

    private byte[] _macAddress = [];
    private string _broadcastAddress = string.Empty;

    private WakeOnLan _wol = new();

    public void SetWakeOnLanData(
        byte[] macAddress,
        string broadcastAddress = "255.255.255.255",
        uint broadcastPort = 9)
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"{nameof(SetWakeOnLanData)}()"
        );

        _macAddress = macAddress;
        _broadcastAddress = broadcastAddress;
    }

    protected override void RunPowerOnLogic()
    {
        Logger.Debug(
            LogServiceTypes.Hardware,
            LogDeviceTypes.Display,
            Id,
            $"{nameof(StvDisplayTcpWol)}.{nameof(RunPowerOnLogic)}()"
        );

        if (IsOnline)
        {
            base.RunPowerOnLogic();
            return;
        }

        if (_macAddress.Length < 0 || string.IsNullOrWhiteSpace(_broadcastAddress))
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                Id,
                $"{nameof(RunPowerOnLogic)}() - SetWakeOnLanData() has not been set."
            );

            return;
        }

        _wol.SendWakeOnLanPort(_macAddress, _broadcastAddress);
    }
}
