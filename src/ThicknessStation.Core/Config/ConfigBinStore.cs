using System;
using System.IO;
using System.Text;
using System.Xml.Serialization;

namespace ThicknessStation.Core.Config
{
    /// <summary>
    /// 参数 bin 文件读写。文件结构（小端）：
    ///   magic "THKB" 4 字节 | 版本 int32 | 负载长度 int32 | 负载 CRC32 | UTF-8 XML 负载
    /// 读取时先校验 magic、长度与 CRC，任何一项不符都判为配置损坏：
    /// 保留原文件不覆盖，由界面提示并允许导入备份配置。
    /// </summary>
    public static class ConfigBinStore
    {
        public const int CurrentVersion = 1;

        private static readonly byte[] Magic = new byte[] { (byte)'T', (byte)'H', (byte)'K', (byte)'B' };

        public sealed class LoadResult
        {
            public ThicknessConfig Config { get; set; }
            public bool Ok { get; set; }
            /// <summary>读取失败原因（Ok = false 时给界面看）。</summary>
            public string Error { get; set; }
            public string Path { get; set; }
            /// <summary>文件不存在（首次运行），由调用方决定是否立即落盘。</summary>
            public bool Missing { get; set; }
        }

        public static LoadResult Load(string path)
        {
            var result = new LoadResult { Path = path };

            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                result.Missing = true;
                result.Error = "配置文件不存在：" + path;
                return result;
            }

            try
            {
                byte[] all = File.ReadAllBytes(path);
                if (all.Length < 16)
                {
                    result.Error = "配置文件长度不足，已判为损坏：" + path;
                    return result;
                }
                for (int i = 0; i < 4; i++)
                {
                    if (all[i] != Magic[i])
                    {
                        result.Error = "配置文件标识不符，已判为损坏：" + path;
                        return result;
                    }
                }

                int version = BitConverter.ToInt32(all, 4);
                int length = BitConverter.ToInt32(all, 8);
                uint crc = BitConverter.ToUInt32(all, 12);

                if (length < 0 || 16 + length > all.Length)
                {
                    result.Error = "配置文件长度字段与内容不符，已判为损坏：" + path;
                    return result;
                }

                var payload = new byte[length];
                Buffer.BlockCopy(all, 16, payload, 0, length);

                uint actual = Crc32.Compute(payload);
                if (actual != crc)
                {
                    result.Error = string.Format("配置文件校验失败（记录 {0:X8}，实际 {1:X8}），已判为损坏：{2}", crc, actual, path);
                    return result;
                }

                ThicknessConfig config;
                var serializer = new XmlSerializer(typeof(ThicknessConfig));
                using (var stream = new MemoryStream(payload))
                {
                    config = serializer.Deserialize(stream) as ThicknessConfig;
                }
                if (config == null)
                {
                    result.Error = "配置文件内容为空，已判为损坏：" + path;
                    return result;
                }

                config.EnsureDefaults();
                result.Config = config;
                result.Ok = true;
                return result;
            }
            catch (Exception ex)
            {
                result.Error = "读取配置文件失败：" + ex.Message;
                return result;
            }
        }

        /// <summary>整体覆盖写入；写临时文件再替换，避免写一半断电留下半截文件。</summary>
        public static bool Save(ThicknessConfig config, string path, out string error)
        {
            error = null;
            try
            {
                if (config == null) { error = "配置为空"; return false; }
                if (string.IsNullOrEmpty(path)) { error = "配置路径为空"; return false; }

                config.EnsureDefaults();

                byte[] payload;
                var serializer = new XmlSerializer(typeof(ThicknessConfig));
                using (var stream = new MemoryStream())
                {
                    serializer.Serialize(stream, config);
                    payload = stream.ToArray();
                }

                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

                using (var file = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
                using (var writer = new BinaryWriter(file))
                {
                    writer.Write(Magic);
                    writer.Write(CurrentVersion);
                    writer.Write(payload.Length);
                    writer.Write(Crc32.Compute(payload));
                    writer.Write(payload);
                    writer.Flush();
                    file.Flush(true);
                }

                if (File.Exists(path)) File.Delete(path);
                File.Move(path + ".tmp", path);
                return true;
            }
            catch (Exception ex)
            {
                error = "保存配置文件失败：" + ex.Message;
                return false;
            }
        }

        /// <summary>把配置同时写回源码树的 config 目录（开发期 Rebuild 不会覆盖掉刚存的参数）。</summary>
        public static void MirrorToSource(ThicknessConfig config)
        {
            try
            {
                string source = ConfigPaths.FindSourceConfigFile();
                if (string.IsNullOrEmpty(source)) return;
                if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(ConfigPaths.ConfigFile), StringComparison.OrdinalIgnoreCase)) return;
                string error;
                Save(config, source, out error);
            }
            catch
            {
                // 镜像失败只在开发期有影响，不打断保存
            }
        }

        public static ThicknessConfig CreateDefault()
        {
            var config = new ThicknessConfig();
            config.EnsureDefaults();
            return config;
        }
    }

    /// <summary>标准 CRC32（多项式 0xEDB88320），用于配置文件负载校验。</summary>
    public static class Crc32
    {
        private static readonly uint[] Table = BuildTable();

        private static uint[] BuildTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint crc = i;
                for (int j = 0; j < 8; j++)
                {
                    crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
                }
                table[i] = crc;
            }
            return table;
        }

        public static uint Compute(byte[] data)
        {
            if (data == null) return 0;
            uint crc = 0xFFFFFFFFu;
            foreach (byte b in data)
            {
                crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
            }
            return crc ^ 0xFFFFFFFFu;
        }
    }
}
