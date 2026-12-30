using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace ThicknessStation.Core.Serial
{
    /// <summary>
    /// 只枚举「当前真实存在」的串口，口径与设备管理器一致。
    /// .NET 自带的 SerialPort.GetPortNames() 读的是注册表 SERIALCOMM，卸载/拔掉的
    /// 虚拟串口经常残留在里面，界面会多出设备管理器里根本看不到的 COM 口。
    /// 这里改为让 SetupAPI 枚举「端口(COM 和 LPT)」设备类下的在位设备，并从友好名里取 COM 号。
    /// </summary>
    public static class SerialPortEnumerator
    {
        private const uint DIGCF_PRESENT = 0x00000002;
        private const uint SPDRP_FRIENDLYNAME = 0x0000000C;
        private static readonly IntPtr InvalidHandle = new IntPtr(-1);
        private static readonly Guid GuidDevClassPorts = new Guid("4D36E978-E325-11CE-BFC1-08002BE10318");
        // 友好名里的 COM 号：普通设备是 "(COM3)"，虚拟串口对是 "(COM1->COM2)"，取第一个出现的号即为本端口
        private static readonly Regex ComPattern = new Regex(@"COM\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA
        {
            public uint cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, string enumerator, IntPtr hwndParent, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr deviceInfoSet, uint memberIndex, ref SP_DEVINFO_DATA deviceInfoData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceRegistryProperty(IntPtr deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData,
            uint property, out uint propertyRegDataType, StringBuilder propertyBuffer, uint propertyBufferSize, out uint requiredSize);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

        /// <summary>
        /// 返回当前既在位、又能被系统真正打开使用的串口（如 COM3）。
        /// 两道过滤缺一不可：
        /// ① SetupAPI 枚举「端口(COM 和 LPT)」类下的在位设备，从友好名取 COM 号——设备拔掉后不会残留；
        /// ② 与世界交 SerialPort.GetPortNames()——设备插着但驱动没分配端口号时，SetupAPI 能看到设备、
        ///    系统却没这个端口，打开会报「端口不存在」，这种号必须剔掉，否则界面会列出打不开的口。
        /// 两者交集为空时退回系统端口清单（避免某些驱动不上报名导致列表被清空）。
        /// </summary>
        public static string[] GetPresentPorts()
        {
            var system = SerialPort.GetPortNames();
            var systemSet = new HashSet<string>(system, StringComparer.OrdinalIgnoreCase);
            var result = new List<string>();
            var guid = GuidDevClassPorts;
            IntPtr set = SetupDiGetClassDevs(ref guid, null, IntPtr.Zero, DIGCF_PRESENT);
            if (set == IntPtr.Zero || set == InvalidHandle)
            {
                return system;
            }

            try
            {
                uint index = 0;
                while (true)
                {
                    var data = new SP_DEVINFO_DATA();
                    data.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                    if (!SetupDiEnumDeviceInfo(set, index, ref data)) break;
                    index++;

                    var buffer = new StringBuilder(512);
                    uint type, needed;
                    if (!SetupDiGetDeviceRegistryProperty(set, ref data, SPDRP_FRIENDLYNAME, out type,
                            buffer, (uint)buffer.Capacity, out needed)) continue;

                    var match = ComPattern.Match(buffer.ToString());
                    if (!match.Success) continue;

                    string name = "COM" + match.Groups[1].Value;
                    if (systemSet.Contains(name) && !result.Contains(name)) result.Add(name);
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(set);
            }

            return result.Count > 0 ? result.ToArray() : system;
        }

        /// <summary>某端口号当前是否被系统分配（能被打的开）；给打开失败时的提示用。</summary>
        public static bool IsAllocated(string portName)
        {
            if (string.IsNullOrWhiteSpace(portName)) return false;
            foreach (var name in SerialPort.GetPortNames())
            {
                if (string.Equals(name, portName.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
    }
}