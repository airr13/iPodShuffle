using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace ShuffleManager.Native
{
    /// <summary>
    /// Safely ejects a USB drive: flush, lock, dismount, then ask Plug and Play to remove the device
    /// (the same thing the "Safely Remove Hardware" icon does).
    /// </summary>
    internal static class Ejector
    {
        /// <returns>null on success, otherwise a plain-language reason.</returns>
        public static string Eject(char driveLetter)
        {
            int deviceNumber = -1;
            using (var h = OpenVolume(driveLetter))
            {
                if (h.IsInvalid) return "Windows wouldn't let the app open the iPod drive (error " + Marshal.GetLastWin32Error() + ").";
                FlushFileBuffers(h);
                bool locked = false;
                for (int i = 0; i < 20 && !locked; i++)
                {
                    locked = DeviceIoControl(h, FSCTL_LOCK_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
                    if (!locked) Thread.Sleep(150);
                }
                if (!locked) return "Something is still using the iPod, such as an open file or an Explorer window showing it. Close it and press Eject again.";
                DeviceIoControl(h, FSCTL_DISMOUNT_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);

                var prevent = Marshal.AllocHGlobal(1);
                try
                {
                    Marshal.WriteByte(prevent, 0);
                    DeviceIoControl(h, IOCTL_STORAGE_MEDIA_REMOVAL, prevent, 1, IntPtr.Zero, 0, out _, IntPtr.Zero);
                }
                finally { Marshal.FreeHGlobal(prevent); }
                deviceNumber = GetDeviceNumber(h);
                DeviceIoControl(h, IOCTL_STORAGE_EJECT_MEDIA, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
            }

            if (deviceNumber < 0) return null; // dismounted and ejected media; good enough
            int devInst = FindDiskDevInst(deviceNumber);
            if (devInst == 0) return null;
            if (CM_Get_Parent(out int parent, devInst, 0) != 0) parent = devInst;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var veto = new StringBuilder(260);
                int r = CM_Request_Device_EjectW(parent, out int vetoType, veto, veto.Capacity, 0);
                if (r == 0 && vetoType == 0) return null;
                Thread.Sleep(500);
                if (attempt == 2) return "Windows refused to remove the iPod" + (veto.Length > 0 ? " (in use by " + veto + ")" : "") + ". The drive is unmounted, so it's safe to unplug.";
            }
            return null;
        }

        private static SafeFileHandle OpenVolume(char letter) =>
            CreateFile(@"\\.\" + letter + ":", GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);

        private static int GetDeviceNumber(SafeFileHandle h)
        {
            int size = Marshal.SizeOf(typeof(STORAGE_DEVICE_NUMBER));
            var buf = Marshal.AllocHGlobal(size);
            try
            {
                if (!DeviceIoControl(h, IOCTL_STORAGE_GET_DEVICE_NUMBER, IntPtr.Zero, 0, buf, size, out _, IntPtr.Zero)) return -1;
                var sdn = (STORAGE_DEVICE_NUMBER)Marshal.PtrToStructure(buf, typeof(STORAGE_DEVICE_NUMBER));
                return sdn.DeviceNumber;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        private static int FindDiskDevInst(int deviceNumber)
        {
            var guid = GUID_DEVINTERFACE_DISK;
            var set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == INVALID_HANDLE_VALUE) return 0;
            try
            {
                for (int i = 0; ; i++)
                {
                    var ifData = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA)) };
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref ifData)) break;
                    SetupDiGetDeviceInterfaceDetail(set, ref ifData, IntPtr.Zero, 0, out int needed, IntPtr.Zero);
                    if (needed <= 0) continue;
                    var detail = Marshal.AllocHGlobal(needed);
                    try
                    {
                        Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                        var devData = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA)) };
                        if (!SetupDiGetDeviceInterfaceDetail(set, ref ifData, detail, needed, out _, ref devData)) continue;
                        var path = Marshal.PtrToStringUni(detail + 4);
                        using (var h = CreateFile(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero))
                        {
                            if (h.IsInvalid) continue;
                            if (GetDeviceNumber(h) == deviceNumber) return devData.DevInst;
                        }
                    }
                    finally { Marshal.FreeHGlobal(detail); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return 0;
        }

        // ---- interop ----
        private const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3;
        private const uint FSCTL_LOCK_VOLUME = 0x00090018, FSCTL_DISMOUNT_VOLUME = 0x00090020;
        private const uint IOCTL_STORAGE_MEDIA_REMOVAL = 0x002D4804, IOCTL_STORAGE_EJECT_MEDIA = 0x002D4808, IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x002D1080;
        private const int DIGCF_PRESENT = 0x2, DIGCF_DEVICEINTERFACE = 0x10;
        private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);
        private static readonly Guid GUID_DEVINTERFACE_DISK = new Guid("53f56307-b6bf-11d0-94f2-00a0c91efb8b");

        [StructLayout(LayoutKind.Sequential)]
        private struct STORAGE_DEVICE_NUMBER { public int DeviceType; public int DeviceNumber; public int PartitionNumber; }

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public int DevInst; public IntPtr Reserved; }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inBuf, int inSize, IntPtr outBuf, int outSize, out int returned, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FlushFileBuffers(SafeFileHandle h);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr parent, int flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid guid, int index, ref SP_DEVICE_INTERFACE_DATA data);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int required, IntPtr devInfo);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int required, ref SP_DEVINFO_DATA devInfo);

        [DllImport("setupapi.dll")]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("cfgmgr32.dll")]
        private static extern int CM_Get_Parent(out int parent, int devInst, int flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Request_Device_EjectW(int devInst, out int vetoType, StringBuilder vetoName, int nameLength, int flags);
    }
}
