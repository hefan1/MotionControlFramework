using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MotionControl.Host.Wpf.Operation
{
    /// <summary>正式 Host 已持久化的整机状态和报警事件；不从文件时间推断设备动作。</summary>
    internal sealed class RuntimeLogEntry
    {
        public DateTimeOffset TimeUtc { get; set; }
        public string Time { get { return TimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture); } }
        public string Level { get; set; }
        public string Source { get; set; }
        public string Content { get; set; }
    }

    internal sealed class RuntimeLogReadResult
    {
        public List<RuntimeLogEntry> Entries { get; } = new List<RuntimeLogEntry>();
        public List<string> Errors { get; } = new List<string>();
        public bool Truncated { get; set; }
    }

    /// <summary>只读查询设备运行目录；任务记录是业务记录，不冒充逐步执行日志。</summary>
    internal static class RuntimeLogReader
    {
        private const int MaximumEntries = 1000;
        private const int MaximumFilesPerSource = 100;
        private const long MaximumFileBytes = 16 * 1024 * 1024;

        internal static RuntimeLogReadResult Read(string machineDirectory)
        {
            if (string.IsNullOrWhiteSpace(machineDirectory)) throw new ArgumentException("设备目录为空。", nameof(machineDirectory));
            var result = new RuntimeLogReadResult();
            string runtime = Path.Combine(machineDirectory, "Runtime");
            ReadSource(Path.Combine(runtime, "StateTransitions"), ParseState, result);
            ReadSource(Path.Combine(runtime, "AlarmHistory"), ParseAlarm, result);
            var newest = result.Entries.OrderByDescending(item => item.TimeUtc).Take(MaximumEntries).ToList();
            result.Truncated |= newest.Count < result.Entries.Count;
            result.Entries.Clear();
            result.Entries.AddRange(newest);
            return result;
        }

        private static void ReadSource(string directory, Func<JObject, RuntimeLogEntry> parse, RuntimeLogReadResult result)
        {
            string[] files;
            try
            {
                files = Directory.GetFiles(directory, "*.jsonl", SearchOption.TopDirectoryOnly)
                    .OrderByDescending(Path.GetFileName, StringComparer.Ordinal).ToArray();
            }
            catch (DirectoryNotFoundException) { return; }
            catch (Exception error) { result.Errors.Add(directory + "：" + error.Message); return; }

            if (files.Length > MaximumFilesPerSource) result.Truncated = true;
            foreach (string file in files.Take(MaximumFilesPerSource))
            {
                try
                {
                    if (new FileInfo(file).Length > MaximumFileBytes)
                    {
                        result.Errors.Add(Path.GetFileName(file) + "：日志文件超过 16 MB，未读取。");
                        continue;
                    }
                    using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                    {
                        int lineNumber = 0;
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            lineNumber++;
                            if (string.IsNullOrWhiteSpace(line)) continue;
                            try
                            {
                                // 禁止 Json.NET 把缺少时区的时间自动解释成本机时间。
                                using (var json = new JsonTextReader(new StringReader(line)) { DateParseHandling = DateParseHandling.None })
                                    result.Entries.Add(parse(JObject.Load(json)));
                                if (result.Entries.Count > MaximumEntries + 200)
                                {
                                    result.Entries.Sort((left, right) => right.TimeUtc.CompareTo(left.TimeUtc));
                                    result.Entries.RemoveRange(MaximumEntries, result.Entries.Count - MaximumEntries);
                                    result.Truncated = true;
                                }
                            }
                            catch (Exception error)
                            {
                                result.Errors.Add(Path.GetFileName(file) + " 第 " + lineNumber + " 行：" + error.Message);
                            }
                        }
                    }
                }
                catch (Exception error) { result.Errors.Add(Path.GetFileName(file) + "：" + error.Message); }
            }
        }

        private static RuntimeLogEntry ParseState(JObject item)
        {
            string from = Required(item, "From");
            string to = Required(item, "To");
            string reason = (string)item["Reason"];
            string error = (string)item["Error"];
            return new RuntimeLogEntry {
                TimeUtc = UtcTime(item, "TimeUtc"),
                Level = to == "Alarmed" || !string.IsNullOrWhiteSpace(error) ? "错误"
                    : to == "Disconnected" || to == "ResetRequired" ? "警告" : "信息",
                Source = "整机状态",
                Content = StateName(from) + " → " + StateName(to)
                    + (string.IsNullOrWhiteSpace(reason) ? "" : "；" + reason)
                    + (string.IsNullOrWhiteSpace(error) || !string.IsNullOrWhiteSpace(reason) && reason.Contains(error) ? "" : "；" + error)
            };
        }

        private static RuntimeLogEntry ParseAlarm(JObject item)
        {
            string action = Required(item, "Action");
            string code = Required(item, "Code");
            string message = Required(item, "Message");
            string source = (string)item["Source"];
            string detail = (string)item["Detail"];
            bool active = action == "发生" || action == "条件再次成立";
            return new RuntimeLogEntry {
                TimeUtc = UtcTime(item, "TimeUtc"),
                Level = !active ? "信息" : (string)item["Kind"] == "停机" ? "错误" : "警告",
                Source = string.IsNullOrWhiteSpace(source) ? "设备报警" : source,
                Content = action + " · " + code + " · " + message
                    + (string.IsNullOrWhiteSpace(detail) ? "" : "；" + detail)
            };
        }

        private static string Required(JObject item, string name)
        {
            string value = (string)item[name];
            if (string.IsNullOrWhiteSpace(value)) throw new InvalidDataException("缺少 " + name + " 字段。");
            return value;
        }

        private static DateTimeOffset UtcTime(JObject item, string name)
        {
            string value = Required(item, name);
            DateTimeOffset parsed;
            if ((!value.EndsWith("Z", StringComparison.OrdinalIgnoreCase)
                    && !value.EndsWith("+00:00", StringComparison.Ordinal))
                || !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out parsed)
                || parsed.Offset != TimeSpan.Zero)
                throw new InvalidDataException(name + " 不是有效 UTC 时间。");
            return parsed;
        }

        private static string StateName(string state)
        {
            switch (state)
            {
                case "Disconnected": return "未连接";
                case "ResetRequired": return "待复位";
                case "Ready": return "就绪";
                case "Running": return "运行中";
                case "Pausing": return "暂停收尾中";
                case "Paused": return "已暂停";
                case "Alarmed": return "报警";
                case "Preparing": return "准备中";
                case "Stopped": return "已停止";
                default: return state;
            }
        }
    }
}
