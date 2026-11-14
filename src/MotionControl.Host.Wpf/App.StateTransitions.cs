using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using MotionControl.Framework.Runtime.Machine;
using Newtonsoft.Json;

namespace MotionControl.Host.Wpf
{
    public partial class App
    {
        /// <summary>状态日志按 Runtime 隔离，旧连接的诊断不会写入新连接的文件。</summary>
        private void AttachMachineStateLog(MachineRuntime runtime)
        {
            string directory = Path.Combine(_configurationStore.GetMachineDirectory(MachineId), "Runtime", "StateTransitions");
            string path = Path.Combine(directory, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N") + ".jsonl");
            runtime.StateTransitioned += (_, change) => AppendMachineStateLog(path, change);
        }

        /// <summary>Runtime 后台按提交顺序追加诊断，文件错误不会阻断控制。</summary>
        internal static void AppendMachineStateLog(string path, MachineStateTransition change)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var entry = new { change.Sequence, change.TimeUtc, From = change.From.ToString(), To = change.To.ToString(),
                    change.Reason, Error = change.Error?.ToString() };
                File.AppendAllText(path, JsonConvert.SerializeObject(entry) + Environment.NewLine, new UTF8Encoding(false));
            }
            catch (Exception error)
            {
                Trace.TraceError("整机状态日志写入失败 [" + path + "]：" + error);
            }
        }

        /// <summary>退出时短暂等待已登记的后台日志；控制动作已经完成收尾。</summary>
        private static void DrainMachineStateLog(MachineRuntime runtime)
        {
            if (runtime != null && !runtime.WaitForStateTransitionNotificationsAsync().Wait(TimeSpan.FromSeconds(2)))
                Trace.TraceWarning("整机状态日志仍在写入。");
        }
    }
}
