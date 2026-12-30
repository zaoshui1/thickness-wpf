using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml.Serialization;

namespace ThicknessStation.Core.Config
{
    /// <summary>两路传感器的连接方式。</summary>
    public enum SensorLinkMode
    {
        /// <summary>两路各占一个串口（原方式）。</summary>
        TwoPorts = 0,
        /// <summary>两路共用同一个串口，靠各自的 ID 区分（手册 6.3.2：单通道并联，ID 最高 99，读指令写成 “02_MEASURE”）。</summary>
        OnePortShared = 1
    }

    /// <summary>
    /// 参数配置（对应需求文档表 8）。
    /// 一把配置文件里放全部可编辑参数：两路串口、测量参数、判定参数、文件与命名。
    /// 保存为带版本号与校验的 bin 文件（见 <see cref="ConfigBinStore"/>）。
    /// </summary>
    [XmlRoot("thickness")]
    public class ThicknessConfig
    {
        /// <summary>配置文件版本，结构变动时递增；读取时低版本自动补默认值。</summary>
        public int Version { get; set; }

        /// <summary>连接方式：两个串口 / 一个串口两个 ID。缺字段的旧文件按 TwoPorts 处理。</summary>
        public SensorLinkMode LinkMode { get; set; }

        public SensorConfig Sensor1 { get; set; }
        public SensorConfig Sensor2 { get; set; }
        public MeasureConfig Measure { get; set; }
        public JudgeConfig Judge { get; set; }
        public FileConfig Files { get; set; }
        public CommConfig Comm { get; set; }

        public ThicknessConfig()
        {
            Version = ConfigBinStore.CurrentVersion;
            LinkMode = SensorLinkMode.TwoPorts;
            Sensor1 = new SensorConfig { Index = 1, Port = "COM1", SlaveId = 1 };
            Sensor2 = new SensorConfig { Index = 2, Port = "COM2", SlaveId = 2 };
            Measure = new MeasureConfig();
            Judge = new JudgeConfig();
            Files = new FileConfig();
            Comm = new CommConfig();
        }

        /// <summary>读取旧文件或缺字段时把空对象补齐，保证界面拿到的一定是完整配置。</summary>
        public void EnsureDefaults()
        {
            if (Sensor1 == null) Sensor1 = new SensorConfig { Index = 1, Port = "COM1", SlaveId = 1 };
            if (Sensor2 == null) Sensor2 = new SensorConfig { Index = 2, Port = "COM2", SlaveId = 2 };
            if (Measure == null) Measure = new MeasureConfig();
            if (Judge == null) Judge = new JudgeConfig();
            if (Files == null) Files = new FileConfig();
            if (Comm == null) Comm = new CommConfig();
            Sensor1.Index = 1;
            Sensor2.Index = 2;
            if (LinkMode != SensorLinkMode.TwoPorts && LinkMode != SensorLinkMode.OnePortShared)
            {
                LinkMode = SensorLinkMode.TwoPorts;
            }
            Sensor1.EnsureDefaults();
            Sensor2.EnsureDefaults();
            if (LinkMode == SensorLinkMode.OnePortShared)
            {
                // 一个串口两个 ID：第二路跟着第一路的口走，波特率也一致，避免出现“同一个口两个波特率”
                Sensor2.Port = Sensor1.Port;
                Sensor2.BaudRate = Sensor1.BaudRate;
                Sensor2.DataBits = Sensor1.DataBits;
                Sensor2.Parity = Sensor1.Parity;
                Sensor2.StopBits = Sensor1.StopBits;
            }
            Measure.EnsureDefaults();
            Files.EnsureDefaults();
            Comm.EnsureDefaults();
            if (Version <= 0) Version = ConfigBinStore.CurrentVersion;
        }

        /// <summary>两路一致性问题（ID 重复、单串口模式 ID 越界）在保存前拦住，其余只提示不拦。</summary>
        public string Validate()
        {
            EnsureDefaults();
            bool shared = LinkMode == SensorLinkMode.OnePortShared;
            if (Sensor1.SlaveId == Sensor2.SlaveId)
            {
                return "两路传感器 ID 不能相同（当前都是 " + Sensor1.SlaveId + "）";
            }
            if (shared)
            {
                // 手册 6.3.2 注 *1：STJ 单通道并联使用时 ID 最高 99
                if (Sensor1.SlaveId < 1 || Sensor1.SlaveId > 99 || Sensor2.SlaveId < 1 || Sensor2.SlaveId > 99)
                {
                    return "一个串口两个 ID 时，ID 必须在 1 至 99 之间（手册 6.3.2：单通道并联 ID 最高 99）";
                }
                if (string.IsNullOrWhiteSpace(Sensor1.Port))
                {
                    return "一个串口两个 ID 时必须选择串口";
                }
            }
            else if (Sensor1.SlaveId < 1 || Sensor1.SlaveId > 254 || Sensor2.SlaveId < 1 || Sensor2.SlaveId > 254)
            {
                return "设备 ID 必须在 1 至 254 之间";
            }
            if (Measure.RangeMinMm >= Measure.RangeMaxMm)
            {
                return "量程下限必须小于量程上限";
            }
            if (Judge.LowerLimitMm > Judge.UpperLimitMm)
            {
                return "判断下限不能大于判断上限";
            }
            if (Measure.SyncWindowMs < 1 || Measure.SyncWindowMs > 500)
            {
                return "同步时间窗应在 1 至 500 ms 之间";
            }
            if (Measure.PollIntervalMs < 20)
            {
                return "轮询周期不能小于 20 ms";
            }
            return null;
        }

        public ThicknessConfig Clone()
        {
            var clone = new ThicknessConfig
            {
                Version = Version,
                LinkMode = LinkMode,
                Sensor1 = Sensor1 == null ? new SensorConfig() : Sensor1.Clone(),
                Sensor2 = Sensor2 == null ? new SensorConfig() : Sensor2.Clone(),
                Measure = Measure == null ? new MeasureConfig() : Measure.Clone(),
                Judge = Judge == null ? new JudgeConfig() : Judge.Clone(),
                Files = Files == null ? new FileConfig() : Files.Clone(),
                Comm = Comm == null ? new CommConfig() : Comm.Clone()
            };
            return clone;
        }

        /// <summary>把相对目录解析到程序目录下（配置文件里只存相对路径，方便整目录拷贝部署）。</summary>
        public string ResolveReportDir()
        {
            return ResolveDir(Files == null ? null : Files.ReportDir, "report");
        }

        public string ResolveLogDir()
        {
            return ResolveDir(Files == null ? null : Files.LogDir, "logs");
        }

        private static string ResolveDir(string configured, string fallback)
        {
            string dir = string.IsNullOrWhiteSpace(configured) ? fallback : configured.Trim();
            if (Path.IsPathRooted(dir)) return dir;
            return Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, dir));
        }
    }

    public class SensorConfig
    {
        /// <summary>1 = 上传感器，2 = 下传感器。</summary>
        public int Index { get; set; }
        public string Port { get; set; }
        /// <summary>9600 / 19200 / 38400 / 115200 / 460800（与 STM2 寄存器 0x0011 的五档一致）。</summary>
        public int BaudRate { get; set; }
        /// <summary>固定 8，需求里不允许改。</summary>
        public int DataBits { get; set; }
        /// <summary>固定 None。</summary>
        public string Parity { get; set; }
        /// <summary>固定 One。</summary>
        public string StopBits { get; set; }
        /// <summary>传感器 ID 1~254（ASCII 指令集里只决定读取按哪个 ID 寻址），两路不能相同。</summary>
        public int SlaveId { get; set; }
        /// <summary>该路是否参与测量。</summary>
        public bool Enabled { get; set; }

        public SensorConfig()
        {
            Port = "COM1";
            BaudRate = 115200;
            DataBits = 8;
            Parity = "None";
            StopBits = "One";
            SlaveId = 1;
            Enabled = true;
        }

        public void EnsureDefaults()
        {
            if (string.IsNullOrWhiteSpace(Port)) Port = Index == 2 ? "COM2" : "COM1";
            if (BaudRate <= 0) BaudRate = 115200;
            DataBits = 8;
            if (string.IsNullOrWhiteSpace(Parity)) Parity = "None";
            if (string.IsNullOrWhiteSpace(StopBits)) StopBits = "One";
            if (SlaveId < 1 || SlaveId > 254) SlaveId = Index == 2 ? 2 : 1;
        }

        public SensorConfig Clone()
        {
            return (SensorConfig)MemberwiseClone();
        }

        public string DisplayName
        {
            get { return (Index == 2 ? "下传感器" : "上传感器") + "（STM2-" + Index + "）"; }
        }
    }

    public class MeasureConfig
    {
        /// <summary>基准间距 L（mm），标准量块标定后写入，厚度 T = L - A - B。</summary>
        public double BaseGapMm { get; set; }
        /// <summary>修正偏差（mm，可为负），加到换算厚度上。</summary>
        public double OffsetMm { get; set; }
        /// <summary>修正后是否参与判定；false 时判定用未修正厚度，显示与报表仍用修正后值。</summary>
        public bool OffsetInJudge { get; set; }
        /// <summary>轮询周期（ms）。</summary>
        public int PollIntervalMs { get; set; }
        /// <summary>两路读数允许的时间差（ms），超出整体重取。</summary>
        public int SyncWindowMs { get; set; }
        /// <summary>传感器量程（mm），用于读数合法性判断。</summary>
        public double RangeMinMm { get; set; }
        public double RangeMaxMm { get; set; }
        /// <summary>相邻两帧跳变阈值（量程百分比），超过按异常帧丢弃。</summary>
        public double MaxJumpPercent { get; set; }

        public MeasureConfig()
        {
            BaseGapMm = 0;
            OffsetMm = 0;
            OffsetInJudge = true;
            PollIntervalMs = 100;
            SyncWindowMs = 20;
            RangeMinMm = 0;
            RangeMaxMm = 100;
            MaxJumpPercent = 10;
        }

        public void EnsureDefaults()
        {
            if (PollIntervalMs <= 0) PollIntervalMs = 100;
            if (SyncWindowMs <= 0) SyncWindowMs = 20;
            if (RangeMaxMm <= RangeMinMm) { RangeMinMm = 0; RangeMaxMm = 100; }
            if (MaxJumpPercent <= 0 || MaxJumpPercent > 100) MaxJumpPercent = 10;
        }

        public MeasureConfig Clone()
        {
            return (MeasureConfig)MemberwiseClone();
        }

        /// <summary>基准间距还没标定时界面给出提示。</summary>
        [XmlIgnore]
        public bool Calibrated
        {
            get { return Math.Abs(BaseGapMm) > 1e-9; }
        }
    }

    public class JudgeConfig
    {
        public double UpperLimitMm { get; set; }
        public double LowerLimitMm { get; set; }

        public JudgeConfig()
        {
            UpperLimitMm = 0;
            LowerLimitMm = 0;
        }

        public JudgeConfig Clone()
        {
            return (JudgeConfig)MemberwiseClone();
        }
    }

    public class FileConfig
    {
        /// <summary>报表目录，相对路径以程序目录为基准。</summary>
        public string ReportDir { get; set; }
        /// <summary>日志目录。</summary>
        public string LogDir { get; set; }
        /// <summary>工件号前缀，可留空；自动编号为“前缀 + yyyyMMdd-当日序号”，序号每天从 0001 起。</summary>
        public string SnPrefix { get; set; }

        public FileConfig()
        {
            ReportDir = "report";
            LogDir = "logs";
            SnPrefix = string.Empty;
        }

        public void EnsureDefaults()
        {
            if (string.IsNullOrWhiteSpace(ReportDir)) ReportDir = "report";
            if (string.IsNullOrWhiteSpace(LogDir)) LogDir = "logs";
            if (SnPrefix == null) SnPrefix = string.Empty;
        }

        public FileConfig Clone()
        {
            return (FileConfig)MemberwiseClone();
        }
    }

    public class CommConfig
    {
        /// <summary>单帧应答超时（ms），需求为 200。</summary>
        public int TimeoutMs { get; set; }
        /// <summary>单帧重试次数，需求为 3。</summary>
        public int Retry { get; set; }
        /// <summary>断开后自动重连间隔（ms），需求为 1000。</summary>
        public int ReconnectIntervalMs { get; set; }
        /// <summary>
        /// 连续几轮读取都没有有效应答才把该路标为通信异常（默认 3）。只读不到就继续轮询，
        /// 一读通立刻恢复“已连接”；串口本身抛异常时不受此限，当场判断开并重连。
        /// </summary>
        public int BrokenAfterFailures { get; set; }

        public CommConfig()
        {
            TimeoutMs = 200;
            Retry = 3;
            ReconnectIntervalMs = 1000;
            BrokenAfterFailures = 3;
        }

        public void EnsureDefaults()
        {
            if (TimeoutMs < 50) TimeoutMs = 200;
            if (Retry < 1) Retry = 3;
            if (ReconnectIntervalMs < 200) ReconnectIntervalMs = 1000;
            if (BrokenAfterFailures < 1) BrokenAfterFailures = 3;
        }

        public CommConfig Clone()
        {
            return (CommConfig)MemberwiseClone();
        }
    }

    /// <summary>配置文件路径约定：程序目录下 config\thickness.bin。</summary>
    public static class ConfigPaths
    {
        public static string ConfigDirectory
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config"); }
        }

        public static string ConfigFile
        {
            get { return Path.Combine(ConfigDirectory, "thickness.bin"); }
        }

        public static string DatabaseFile
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "thickness.db"); }
        }

        /// <summary>
        /// 开发期从 bin\Debug 往上找到 .sln，返回源码树里的 config 目录，
        /// 让保存后的配置在 Rebuild 之后仍然保留；现场部署（找不到 .sln）返回 null。
        /// </summary>
        public static string FindSourceConfigFile()
        {
            try
            {
                DirectoryInfo dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
                for (int i = 0; i < 6 && dir != null; i++)
                {
                    if (File.Exists(Path.Combine(dir.FullName, "ThicknessStation.sln")))
                    {
                        return Path.Combine(dir.FullName, "config", "thickness.bin");
                    }
                    dir = dir.Parent;
                }
            }
            catch
            {
                // 找不到就只写 exe 同级那份
            }
            return null;
        }

        public static string FormatNumber(double value)
        {
            return value.ToString("0.####", CultureInfo.InvariantCulture);
        }
    }
}
