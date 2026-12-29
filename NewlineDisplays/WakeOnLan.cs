using Crestron.SimplSharp;
using Crestron.SimplSharp.CrestronSockets;
using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;

namespace NewlineDisplays;

internal class WakeOnLan
{
    public void SendWakeOnSubnet(byte[] mac, string broadcast)
    {
        try
        {
            SocketErrorCodes errCode;

            UDPServer WOL = new();
            errCode = WOL.EnableUDPServer(IPAddress.Any, 0, 9);
            if (errCode != SocketErrorCodes.SOCKET_OK)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    nameof(WakeOnLan),
                    $"{nameof(SendWakeOnSubnet)}() - error code returned when enabling UDP server: {errCode}"
                );
            }

            WOL.EthernetAdapterToBindTo = EthernetAdapterType.EthernetCSAdapter;
            SendWol(WOL, mac, broadcast);

        }
        catch (Exception ex)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                nameof(WakeOnLan),
                $"{nameof(SendWakeOnSubnet)}() - send failed: {ex}"
            );
        }
    }

        public void SendWakeOnLanPort(byte[] mac, string broadcast)
    {
        try
        {
            SocketErrorCodes errCode;

            UDPServer WOL = new();
            errCode = WOL.EnableUDPServer(IPAddress.Any, 0, 9);
            if (errCode != SocketErrorCodes.SOCKET_OK)
            {
                Logger.Error(
                    LogServiceTypes.Hardware,
                    LogDeviceTypes.Display,
                    nameof(WakeOnLan),
                    $"{nameof(SendWakeOnLanPort)}() - error code returned when enabling UDP server: {errCode}"
                );
            }

            WOL.EthernetAdapterToBindTo = EthernetAdapterType.EthernetLANAdapter;
            SendWol(WOL, mac, broadcast);
        }
        catch (Exception ex)
        {
            Logger.Error(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                nameof(WakeOnLan),
                $"{nameof(SendWakeOnLanPort)}() - send failed: {ex}"
            );
        }
    }


    private void SendWol(UDPServer server, byte[] mac, string broadcast)
    {
            byte[] packet = new byte[102]; // 17 * 6

            for (int i = 0; i < 6; i++)
            {
                packet[i] = 0xFF;
            }

            for (int i = 1; i <= 16; i++)
            {
                for (int j = 0; j < 6; j++)
                {
                    packet[i * 6 + j] = mac[j];
                }
            }

            for (int i = 0; i < 3; ++i)
            {
                var errCode = server.SendData(packet, packet.Length, broadcast, 9, false);

                if (errCode != SocketErrorCodes.SOCKET_OK)
                {
                    Logger.Error(
                        LogServiceTypes.Hardware,
                        LogDeviceTypes.Display,
                        nameof(WakeOnLan),
                        $"{nameof(SendWakeOnSubnet)}() - error code returned when sending data: {errCode}"
                    );
                }
            }

            string packetString = BitConverter.ToString(packet);
            Console.WriteLine(packetString);

            Logger.Debug(
                LogServiceTypes.Hardware,
                LogDeviceTypes.Display,
                nameof(WakeOnLan),
                $"{nameof(SendWakeOnSubnet)}() - Magic packet content: {packetString}"
            );

            server.DisableUDPServer();
            server.Dispose();
    }
}