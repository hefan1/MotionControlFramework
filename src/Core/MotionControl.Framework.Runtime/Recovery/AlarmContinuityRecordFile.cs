using System;
using System.IO;
using System.Text;

namespace MotionControl.Framework.Runtime.Recovery
{
    /// <summary>报警交接记录的磁盘格式和独占写入；只由新建工程或会话交接入口调用。</summary>
    public static class AlarmContinuityRecordFile
    {
        public const string CleanFileName = "AlarmContinuity.clean";
        public const string PendingFileName = "AlarmContinuity.pending";

        /// <summary>安全结束记录绑定设备实例，不包含会话编号。</summary>
        public static string CleanContent(string machineId)
        {
            if (string.IsNullOrWhiteSpace(machineId) || machineId.IndexOf('|') >= 0)
                throw new ArgumentException("设备实例标识无效。", nameof(machineId));
            return "MC-ALARM-CONTINUITY|1|" + machineId;
        }

        /// <summary>只接受内容完整且属于当前设备实例的安全结束记录。</summary>
        public static bool IsValidClean(string path, string machineId)
        {
            string expected = CleanContent(machineId);
            if (new FileInfo(path).Length > Encoding.UTF8.GetByteCount(expected) + 3) return false;
            return string.Equals(File.ReadAllText(path, Encoding.UTF8), expected, StringComparison.Ordinal);
        }

        /// <summary>仅在调用方证明目标路径是新记录后使用；文件已存在时绝不覆盖，落盘失败则上抛。</summary>
        public static void WriteNew(string path, string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            {
                byte[] bytes = Encoding.UTF8.GetBytes(content);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
        }
    }
}
