using System;
using System.Collections.Generic;
using System.Globalization;
using System.Management;
using System.Text.RegularExpressions;

namespace ShuffleManager.Native
{
    /// <summary>Reads the USB product ids of connected Apple devices via WMI (to tell shuffle generations apart).</summary>
    internal static class UsbInfo
    {
        public static List<int> AppleProductIds()
        {
            var list = new List<int>();
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT DeviceID FROM Win32_PnPEntity WHERE DeviceID LIKE 'USB\\\\VID_05AC&PID_%'"))
                {
                    foreach (ManagementObject o in s.Get())
                    {
                        var id = o["DeviceID"] as string ?? "";
                        var m = Regex.Match(id, @"PID_([0-9A-F]{4})", RegexOptions.IgnoreCase);
                        if (m.Success)
                        {
                            int pid = int.Parse(m.Groups[1].Value, NumberStyles.HexNumber);
                            if (!list.Contains(pid)) list.Add(pid);
                        }
                    }
                }
            }
            catch (Exception) { }
            return list;
        }
    }
}
