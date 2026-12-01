using System;
using System.IO;
using MotionControl.EquipmentProjects.Preparation;
using MotionControl.Framework.Runtime.Configuration;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>当前工程清料只从任务配置装配；旧 C# 提供器检查保存在历史目录。</summary>
    internal static class HostClearanceCompositionChecks
    {
        internal static void Run()
        {
            string root = Path.Combine(Path.GetTempPath(), "operator-clearance-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new MachineConfigurationStore(root);
                if (TaskControlledClearanceLoader.Load(store, "Machine01").Count != 0)
                    throw new InvalidOperationException("未配置清料时创建了隐式动作。");
                string path = Path.Combine(store.GetMachineDirectory("Machine01"), TaskControlledClearanceLoader.ConfigurationPath);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, "{\"schemaVersion\":1,\"profiles\":[]}");
                if (TaskControlledClearanceLoader.Load(store, "Machine01").Count != 0)
                    throw new InvalidOperationException("空清料列表继承了其他工程动作。");
                foreach (string invalid in new[] { "{bad", "{\"schemaVersion\":2,\"profiles\":[]}", "{\"schemaVersion\":1,\"profiles\":[null]}" })
                {
                    File.WriteAllText(path, invalid);
                    bool rejected = false;
                    try { TaskControlledClearanceLoader.Load(store, "Machine01"); }
                    catch (Exception error) when (error is InvalidDataException || error is IOException || error is ArgumentException || error is Newtonsoft.Json.JsonException) { rejected = true; }
                    if (!rejected) throw new InvalidOperationException("损坏清料配置被当成无方案。");
                }
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }
    }
}
