using System;
using System.Globalization;
using System.Linq;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;

namespace FeverLauncherClient.Services
{
    /// <summary>
    /// The launcher web gateway and the downloader identify a machine by its MAC
    /// address (e.g. FC:34:97:C4:87:4D). The physical NIC address is stable across
    /// launches; a random locally administered address is used as a fallback.
    /// </summary>
    public static class DeviceIdentity
    {
        private static readonly object Gate = new object();
        private static string _deviceId;
        private static string _uniMac;

        public static string DeviceId
        {
            get
            {
                lock (Gate)
                {
                    if (string.IsNullOrEmpty(_deviceId))
                    {
                        _deviceId = ReadMacAddress() ?? GenerateFallbackMac();
                    }

                    return _deviceId;
                }
            }
        }

        /// <summary>
        /// The 32 hex digit device fingerprint the Mpay SDK sends as "uni-mac":
        /// the MD5 of the MAC address without separators, upper case. It is also
        /// used as the prefix of the transid / uni_transaction_id of the Mpay
        /// ticket request.
        /// </summary>
        public static string UniMac
        {
            get
            {
                lock (Gate)
                {
                    if (string.IsNullOrEmpty(_uniMac))
                    {
                        string mac = DeviceId.Replace(":", string.Empty).ToUpperInvariant();
                        using (MD5 md5 = MD5.Create())
                        {
                            _uniMac = BitConverter
                                .ToString(md5.ComputeHash(Encoding.UTF8.GetBytes(mac)))
                                .Replace("-", string.Empty)
                                .ToUpperInvariant();
                        }
                    }

                    return _uniMac;
                }
            }
        }

        private static string ReadMacAddress()
        {
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.NetworkInterfaceType != NetworkInterfaceType.Ethernet
                        && nic.NetworkInterfaceType != NetworkInterfaceType.GigabitEthernet
                        && nic.NetworkInterfaceType != NetworkInterfaceType.Wireless80211)
                    {
                        continue;
                    }

                    if (nic.OperationalStatus != OperationalStatus.Up)
                    {
                        continue;
                    }

                    byte[] address = nic.GetPhysicalAddress().GetAddressBytes();
                    if (address.Length != 6)
                    {
                        continue;
                    }

                    return string.Join(
                        ":",
                        address.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)).ToArray());
                }
            }
            catch
            {
                // Fall through to the random value.
            }

            return null;
        }

        private static string GenerateFallbackMac()
        {
            var bytes = new byte[6];
            using (RandomNumberGenerator random = RandomNumberGenerator.Create())
            {
                random.GetBytes(bytes);
            }

            // Locally administered, unicast address.
            bytes[0] = (byte)((bytes[0] | 0x02) & 0xFE);
            return string.Join(":", bytes.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)).ToArray());
        }
    }
}
