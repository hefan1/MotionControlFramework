using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.Framework.Wpf.Configuration;
namespace MotionControl.OperatorPages.Checks
{
    /// <summary>安全绑定副本与行说明独立检查，不操作硬件。</summary>
    internal static class V14SafetyUnsavedChecks
    {
        /// <summary>覆盖修改/恢复、冲突、刷新不重置基准及成功保存与失败保留。</summary>
        internal static void Run()
        {
            string root = Path.Combine(Path.GetTempPath(), "SafetyUnsaved-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new MachineConfigurationStore(root);
                string secondHardware = Path.Combine(store.GetMachineDirectory("Machine02"), "HardwareConfig");
                Directory.CreateDirectory(secondHardware);
                string secondIo = Path.Combine(secondHardware, "IoMapping.json");
                string validIo = "{\"schemaVersion\":1,\"digitalInputs\":[{\"name\":\"StopA\",\"controllerId\":\"Card\",\"channel\":1},{\"name\":\"StopB\",\"controllerId\":\"Card\",\"channel\":2}],\"digitalOutputs\":[]}";
                File.WriteAllText(secondIo, validIo);
                var typedSnapshot = store.LoadJson<IoMappingConfigurationDocument>("Machine02", "HardwareConfig/IoMapping.json");
                var reliable = typeof(SafetyInterlockConfigurationView).GetMethod("HasReliableIoDisplaySource", BindingFlags.Static | BindingFlags.NonPublic);
                File.WriteAllText(secondIo, validIo + " \r\n ");
                if (!(bool)reliable.Invoke(null, new object[] { secondIo, typedSnapshot })) throw new InvalidOperationException("合法对象后的空白被误报异常");
                File.WriteAllText(secondIo, validIo + " {} ");
                if ((bool)reliable.Invoke(null, new object[] { secondIo, typedSnapshot })) throw new InvalidOperationException("第二个 JSON 对象被误认为可靠映射");
                File.WriteAllText(secondIo, validIo + " garbage");
                if ((bool)reliable.Invoke(null, new object[] { secondIo, typedSnapshot })) throw new InvalidOperationException("尾随损坏内容被误认为可靠映射");
                File.WriteAllText(secondIo, validIo.Replace("\"channel\":1", "\"channel\":3"));
                if ((bool)reliable.Invoke(null, new object[] { secondIo, typedSnapshot })) throw new InvalidOperationException("两次读取的物理通道不一致被误认为可靠映射");
                File.WriteAllText(secondIo, validIo);
                store.SaveJson("Machine02", "HardwareConfig/SafetyInterlock.json", new SafetyInterlockConfigurationDocument { EmergencyStopInputName = "StopA" });
                var sourceView = new SafetyInterlockConfigurationView(store, "Machine02");
                sourceView.EmergencyStopInputName = "StopB";
                string status = ((TextBlock)sourceView.FindName("ConfigurationStatusText")).Text;
                if (!status.Contains("编辑中") || !sourceView.EmergencyStopMappingSummary.Contains("已载入/已保存：StopA") || !sourceView.EmergencyStopMappingSummary.Contains("当前编辑（未保存）：StopB"))
                    throw new InvalidOperationException("急停草稿被误认为已保存来源：" + status + " / " + sourceView.EmergencyStopMappingSummary);
                sourceView.StartInputName = "StopA";
                File.WriteAllText(secondIo, "{\"schemaVersion\":1,\"digitalInputs\":[{\"name\":\"StopA\",\"controllerId\":\"Card\",\"channel\":1},{\"name\":\"StopB\",\"controllerId\":\"card\",\"channel\":1}],\"digitalOutputs\":[]}");
                sourceView.RefreshDigitalInputNames();
                status = ((TextBlock)sourceView.FindName("ConfigurationStatusText")).Text;
                if (!sourceView.StartMappingSummary.Contains("未知或存在重复映射") || !sourceView.EmergencyStopMappingSummary.Contains("未知或存在重复映射") || !status.Contains("未知或存在重复映射") || status.Contains("→"))
                    throw new InvalidOperationException("同一物理通道的不同逻辑名未标未知：" + status);
                File.WriteAllText(secondIo, "{}");
                sourceView.RefreshDigitalInputNames();
                if (sourceView.HasNoDigitalInputs || !sourceView.StartMappingSummary.Contains("映射读取失败"))
                    throw new InvalidOperationException("缺少 DI 数组的对象被误报为空列表");
                File.WriteAllText(secondIo, "{\"schemaVersion\":1,\"digitalInputs\":[{\"name\":\"StopA\",\"controllerId\":\"Card\"}],\"digitalOutputs\":[]}");
                sourceView.RefreshDigitalInputNames();
                if (sourceView.HasNoDigitalInputs || !sourceView.StartMappingSummary.Contains("映射读取失败") || sourceView.StartMappingSummary.Contains("DI0"))
                    throw new InvalidOperationException("缺少通道时被误报为 DI0");
                File.WriteAllText(secondIo, "{\"schemaVersion\":1,\"digitalInputs\":[{\"name\":\"StopA\",\"controllerId\":\"Card\",\"channel\":\"0\"}],\"digitalOutputs\":[]}");
                sourceView.RefreshDigitalInputNames();
                if (sourceView.HasNoDigitalInputs || !sourceView.StartMappingSummary.Contains("映射读取失败"))
                    throw new InvalidOperationException("字符串通道被误报为有效地址");
                string hardware = Path.Combine(store.GetMachineDirectory("Machine01"), "HardwareConfig");
                Directory.CreateDirectory(hardware);
                File.WriteAllText(Path.Combine(hardware, "IoMapping.json"), "{\"schemaVersion\":1,\"digitalInputs\":[{\"name\":\"Start\",\"controllerId\":\"Card\",\"channel\":1}],\"digitalOutputs\":[]}");
                var view = new SafetyInterlockConfigurationView(store, "Machine01");
                var identity = new LocalIdentityService(Path.Combine(root, "test-users"));
                identity.Setup("test-admin", "test-password", "test-recovery");
                identity.Login("test-admin", "test-password");
                view.OperatorIdentity = identity;
                if (view.HasUnsavedChanges) throw new InvalidOperationException("载入后误报修改");
                view.StartInputName = "Start"; view.PauseInputName = "start";
                if (!view.HasUnsavedChanges) throw new InvalidOperationException("与载入副本不同的修改未标出：" + view.UnsavedChangesSummary);
                if (!view.StartMappingSummary.Contains("当前编辑（未保存）") || !view.StartMappingSummary.Contains("已载入/已保存：未配置"))
                    throw new InvalidOperationException("草稿与载入基准未区分：" + view.StartMappingSummary);
                string conflictText = (string)view.FindResource("安全联锁本行冲突");
                if (!view.StartMappingSummary.StartsWith(conflictText, StringComparison.Ordinal)
                    || !view.PauseMappingSummary.StartsWith(conflictText, StringComparison.Ordinal))
                    throw new InvalidOperationException("大小写无关冲突未标出：" + view.StartMappingSummary + " / " + view.PauseMappingSummary);
                if (!view.StartMappingSummary.Contains("Card DI1")) throw new InvalidOperationException("隔离IoMapping未读出真实地址：" + view.StartMappingSummary);
                var validate = typeof(SafetyInterlockConfigurationView).GetMethod("TryValidateConfiguration", BindingFlags.Instance | BindingFlags.NonPublic);
                var validationArgs = new object[] { null };
                if ((bool)validate.Invoke(view, validationArgs)) throw new InvalidOperationException("显示冲突但原保存校验错误放行");
                view.RefreshDigitalInputNames();
                if (!view.HasUnsavedChanges) throw new InvalidOperationException("刷新列表清除了未保存基准");
                view.PauseInputName = string.Empty;
                view.SaveConfigurationAsync = (configuration, version) => Task.FromResult<string>(null);
                typeof(SafetyInterlockConfigurationView).GetMethod("SaveConfigurationButton_Click", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(view, new object[] { view, new RoutedEventArgs() });
                if (view.HasUnsavedChanges) throw new InvalidOperationException("成功保存没有接受实际副本");
                if (!view.StartMappingSummary.Contains("已载入/已保存：Start") || view.StartMappingSummary.Contains("当前编辑（未保存）"))
                    throw new InvalidOperationException("保存后未更新真实基准：" + view.StartMappingSummary);
                view.ResetInputName = "Start";
                view.StartInputName = string.Empty;
                view.SaveConfigurationAsync = (configuration, version) => { throw new IOException("save failed"); };
                typeof(SafetyInterlockConfigurationView).GetMethod("SaveConfigurationButton_Click", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(view, new object[] { view, new RoutedEventArgs() });
                if (!view.HasUnsavedChanges || view.ResetInputName != "Start") throw new InvalidOperationException("保存失败清除了修改或输入");
                if (!view.StartMappingSummary.Contains("已载入/已保存：Start") || !view.StartMappingSummary.Contains("当前编辑（未保存）：未配置"))
                    throw new InvalidOperationException("保存失败后未保留已保存基准：" + view.StartMappingSummary);
                File.WriteAllText(Path.Combine(hardware, "IoMapping.json"), "{bad json");
                view.RefreshDigitalInputNames();
                if (!view.StartMappingSummary.Contains("映射读取失败") || view.HasNoDigitalInputs)
                    throw new InvalidOperationException("读取失败被误报为空列表或有效映射");
                File.WriteAllText(Path.Combine(hardware, "IoMapping.json"), "{\"schemaVersion\":1,\"digitalInputs\":[],\"digitalOutputs\":[]}");
                view.RefreshDigitalInputNames();
                if (!view.HasNoDigitalInputs || !view.StartMappingSummary.Contains("引用未映射"))
                    throw new InvalidOperationException("缺失映射或空列表未提示：" + view.StartMappingSummary);
                File.WriteAllText(Path.Combine(hardware, "IoMapping.json"), "{\"schemaVersion\":1,\"digitalInputs\":[{\"name\":\"Start\",\"controllerId\":\"Card\",\"channel\":1},{\"name\":\"Start\",\"controllerId\":\"Card\",\"channel\":2}],\"digitalOutputs\":[]}");
                view.RefreshDigitalInputNames();
                if (view.HasNoDigitalInputs || !view.StartMappingSummary.Contains("未知或存在重复映射"))
                    throw new InvalidOperationException("重复地址未显示未知：" + view.StartMappingSummary);
                view.Resources["安全联锁有未保存修改"] = "Unsaved binding changes";
                view.RefreshLocalizedText();
                if (view.UnsavedChangesSummary != "Unsaved binding changes") throw new InvalidOperationException("语言刷新未更新修改说明");
                File.WriteAllText(Path.Combine(hardware, "SafetyInterlock.json"), "{bad json");
                typeof(SafetyInterlockConfigurationView).GetMethod("CancelChangesButton_Click", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(view, new object[] { view, new RoutedEventArgs() });
                view.RefreshDigitalInputNames();
                if (view.UnsavedChangesSummary != (string)view.FindResource("安全联锁修改基准未知") || view.StartMappingSummary.Contains("已载入/已保存："))
                    throw new InvalidOperationException("配置读取失败后刷新 DI 恢复了过期的保存基准");
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }
    }
}
