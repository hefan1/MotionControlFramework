using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MotionControl.EquipmentProjects;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Host.Wpf;
using MotionControl.Host.Wpf.Configuration;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>在未显示窗口中检查新工程入口与错误输入，不创建工程、不启动控制器。</summary>
    internal static class EquipmentProjectCreationUiChecks
    {
        /// <summary>检查入口能力、按需详情、未完成输入和取消行为；正式窗口仍由桌面验收覆盖。</summary>
        internal static void Run()
        {
            string destination = Path.Combine(Path.GetTempPath(), "NewEquipmentUi-" + Guid.NewGuid().ToString("N"));
            CheckPageEntries(destination);
            CheckDialogValidation(destination);
            CheckCancellation(destination);
            CheckSaveSnapshotResult(destination);
            EquipmentProjectConnectionFailureChecks.Run();
            Assert(!Directory.Exists(destination) && !File.Exists(destination), "离线创建界面检查意外写入目标工程。");
        }

        /// <summary>保存只报告 Host 回调的实际结果；失败覆盖旧成功提示，并且未接入时不提供入口。</summary>
        private static void CheckSaveSnapshotResult(string destination)
        {
            var service = new MachineProjectPackageService(new MachineConfigurationStore(destination), "Machine01",
                new[] { "ConfiguredTaskMachine" }, new[] { "Virtual" });
            var page = new EquipmentProjectView(service, applying => null, () => Task.FromResult<IDisposable>(null), () => { });
            var save = (Button)page.FindName("SaveProjectButton");
            Assert(save.Visibility == Visibility.Collapsed && !save.IsEnabled, "没有 Host 保存回调时仍提供保存入口。");
            int saves = 0;
            string savedPath = Path.Combine(destination, "设备配置快照.mcpkg.json");
            Func<Task<string>> succeed = () => { saves++; return Task.FromResult(savedPath); };
            Invoke(page, "SetProjectSaveHandler", succeed);
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            string status = ((TextBlock)page.FindName("StatusText")).Text;
            Assert(saves == 1 && save.IsEnabled && status.Contains("快照已保存") && status.Contains(savedPath),
                "保存回调成功后未显示实际快照路径或未恢复入口。");
            Func<Task<string>> fail = () => Task.FromException<string>(new IOException("测试快照写入失败"));
            Invoke(page, "SetProjectSaveHandler", fail);
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            status = ((TextBlock)page.FindName("StatusText")).Text;
            Assert(status.Contains("测试快照写入失败") && !status.Contains("快照已保存") && save.IsEnabled,
                "保存失败仍显示旧成功结果，或错误后入口无法重试。");
            Invoke(page, "SetProjectSaveHandler", (object)null);
            Assert(save.Visibility == Visibility.Collapsed && !save.IsEnabled && !Directory.Exists(destination),
                "撤销保存能力后入口仍可用，或页面自行写入工程。");
        }

        /// <summary>只有 Host 提供打开能力才显示入口；忙碌或要求重启时禁止再次创建和打开。</summary>
        private static void CheckPageEntries(string destination)
        {
            var service = new MachineProjectPackageService(new MachineConfigurationStore(destination), "Machine01",
                new[] { "ConfiguredTaskMachine" }, new[] { "Virtual" });
            int operations = 0;
            var page = new EquipmentProjectView(service, applying => null,
                () => { operations++; return Task.FromResult<IDisposable>(null); }, () => operations++);
            var create = (Button)page.FindName("NewProjectButton");
            var open = (Button)page.FindName("OpenProjectButton");
            var advanced = (Expander)page.FindName("AdvancedProjectExpander");
            Assert(create.Visibility == Visibility.Collapsed && open.Visibility == Visibility.Collapsed,
                "未接入 Host 打开能力时显示了不可执行的新建或打开入口。");
            Assert(advanced != null && !advanced.IsExpanded, "工程高级详情未保持默认收起。");
            Assert(((FrameworkElement)page.FindName("CreatedProjectPanel")).Visibility == Visibility.Collapsed,
                "尚未创建工程就显示了成功结果。");
            Action<string> handler = file => { throw new InvalidOperationException("当前设备会话仍待安全断开"); };
            bool missingValidatorRejected = false;
            try { Invoke(page, "SetProjectOpenHandler", handler, null); }
            catch (TargetInvocationException error) when (error.InnerException is ArgumentNullException argument && argument.ParamName == "validateDestination")
            { missingValidatorRejected = true; }
            Assert(missingValidatorRejected && create.Visibility == Visibility.Collapsed && open.Visibility == Visibility.Collapsed,
                "缺少 Host 目录校验时仍注册了新建工程入口。");
            Action<string> validateDestination = root => { };
            Invoke(page, "SetProjectOpenHandler", handler, validateDestination);
            Assert(create.Visibility == Visibility.Visible && open.Visibility == Visibility.Visible && create.IsEnabled && open.IsEnabled,
                "接入 Host 能力后，新建或打开入口未启用。");
            foreach (Size size in new[] { new Size(850, 600), new Size(1280, 800) })
            {
                page.Measure(size); page.Arrange(new Rect(new Point(), size)); page.UpdateLayout();
                Assert(create.ActualWidth > 0 && open.ActualWidth > 0, "工程主入口在窄窗口不可见。");
            }
            ((Button)page.FindName("ConnectControllerButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(((TextBlock)page.FindName("StatusText")).Text.Contains("未接入控制器操作") && operations == 0,
                "未注册控制器能力时点击连接没有说明限制，或伪造连接成功。");
            Invoke(page, "OpenProjectFile", Path.Combine(destination, MachineProjectCreationService.ProjectFileName));
            Assert(((TextBlock)page.FindName("StatusText")).Text.Contains("安全断开") && operations == 0,
                "Host 拒绝打开时未显示原因，或页面自行取得控制权。");
            foreach (string field in new[] { "_busy", "_restartRequired" })
            {
                typeof(EquipmentProjectView).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(page, true);
                Invoke(page, "UpdateButtons");
                Assert(!create.IsEnabled && !open.IsEnabled && !((Button)page.FindName("OpenCreatedProjectButton")).IsEnabled,
                    "忙碌或待重启时仍可新建、打开工程。");
                typeof(EquipmentProjectView).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(page, false);
            }
            Invoke(page, "SetProjectOpenHandler", null, null);
            Assert(create.Visibility == Visibility.Collapsed && open.Visibility == Visibility.Collapsed,
                "移除 Host 打开能力后仍保留操作入口。");
            Assert(operations == 0 && !Directory.Exists(destination), "工程入口状态检查改变了会话或文件。");
        }

        /// <summary>错误字段与路径在确认时就地拒绝，不关闭窗口，也不把错误输入落盘。</summary>
        private static void CheckDialogValidation(string destination)
        {
            int destinationChecks = 0;
            Action<string> validator = root => { destinationChecks++; throw new InvalidOperationException("测试拒绝当前工程子目录"); };
            Window dialog = CreateDialog("zh-CN", validator);
            bool closed = false;
            dialog.Closed += (sender, e) => closed = true;
            try
            {
                CheckInvalid(dialog, destination, "NameBox", " ", "名称", () => closed);
                CheckInvalid(dialog, destination, "NameBox", new string('设', 81), "80", () => closed);
                CheckInvalid(dialog, destination, "NameBox", "设备\u0001", "字符", () => closed);
                CheckInvalid(dialog, destination, "CapacityBox", "30", "容量", () => closed);
                CheckInvalid(dialog, destination, "UsedBox", "65", "64", () => closed);
                CheckInvalid(dialog, destination, "InputBox", "-1", "0", () => closed);
                CheckInvalid(dialog, destination, "OutputBox", "not-a-number", "整数", () => closed);
                CheckInvalid(dialog, destination, "StationBox", "129", "128", () => closed);
                CheckInvalid(dialog, destination, "PortBox", "65536", "65535", () => closed);
                CheckInvalid(dialog, destination, "DirectoryBox", "relative-project", "目录", () => closed);
                CheckInvalid(dialog, destination, "DirectoryBox", "C:relative-project", "目录", () => closed);
                CheckInvalid(dialog, destination, "DirectoryBox", Path.GetTempPath(), "存在", () => closed);
                CheckInvalid(dialog, destination, "DirectoryBox", Path.Combine(destination, "missing-parent", "new-project"), "父目录", () => closed);
                ResetInputs(dialog, destination);
                ((Button)dialog.FindName("CreateButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(destinationChecks == 1 && ((TextBlock)dialog.FindName("ErrorText")).Text.Contains("测试拒绝当前工程子目录")
                    && dialog.DialogResult != true && !closed && !Directory.Exists(destination),
                    "目录冲突未在窗口关闭前调用 Host 校验并显示具体拒绝原因。");
                Assert(!dialog.IsVisible, "离线检查意外显示了创建窗口。");
            }
            finally { dialog.Close(); }
        }

        /// <summary>关闭未确认的新建窗口不生成设置、目录或调用 Host 路径校验。</summary>
        private static void CheckCancellation(string destination)
        {
            int checks = 0;
            Window dialog = CreateDialog("en-US", root => checks++);
            ResetInputs(dialog, destination);
            Assert(((Button)dialog.FindName("CancelButton")).IsCancel
                && ((Button)dialog.FindName("CreateButton")).Content.ToString().Contains("Create"),
                "新建对话框取消语义或英文入口丢失。");
            dialog.Close();
            PropertyInfo settings = dialog.GetType().GetProperty("Settings", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert(settings.GetValue(dialog) == null && checks == 0 && !Directory.Exists(destination),
                "取消创建后仍提交设置、校验目录或写入配置。");
        }

        /// <summary>通过真实 Host 内部窗口构造器建立未显示实例，注入无硬件副作用的目录检查。</summary>
        private static Window CreateDialog(string language, Action<string> validator)
        {
            Type type = typeof(MainWindow).Assembly.GetType("MotionControl.Host.Wpf.Configuration.NewEquipmentProjectDialog", true);
            return (Window)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic,
                null, new object[] { language, validator }, null);
        }

        /// <summary>恢复一组容量 32、使用 31 的有效编辑值，以便单独识别本次错误字段。</summary>
        private static void ResetInputs(Window dialog, string destination)
        {
            SetText(dialog, "NameBox", "离线测试设备"); SetText(dialog, "DirectoryBox", destination);
            SetText(dialog, "CapacityBox", "32"); SetText(dialog, "UsedBox", "31");
            SetText(dialog, "InputBox", "0"); SetText(dialog, "OutputBox", "0");
            SetText(dialog, "StationBox", "0"); SetText(dialog, "PortBox", "18520");
            ((TextBlock)dialog.FindName("ErrorText")).Text = string.Empty;
        }

        /// <summary>单次提交错误输入并确认显示的是字段错误，而不是未 ShowDialog 的 WPF 关闭异常。</summary>
        private static void CheckInvalid(Window dialog, string destination, string field, string value, string reason, Func<bool> isClosed)
        {
            ResetInputs(dialog, destination);
            SetText(dialog, field, value);
            ((Button)dialog.FindName("CreateButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            string error = ((TextBlock)dialog.FindName("ErrorText")).Text;
            Assert(error.Contains(reason) && !error.Contains("DialogResult") && !error.Contains("ShowDialog")
                && dialog.DialogResult != true && !isClosed() && !Directory.Exists(destination),
                "错误输入未在创建窗口内保留并明确拒绝：" + field + "，实际提示=" + error);
        }

        /// <summary>修改真实文本框，调用原有事件路径验证。</summary>
        private static void SetText(Window dialog, string name, string value)
        { ((TextBox)dialog.FindName(name)).Text = value; }

        /// <summary>调用正式页面的内部能力入口，不替换其实现。</summary>
        private static void Invoke(object target, string name, params object[] arguments)
        { target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(target, arguments); }

        /// <summary>保留可定位的检查失败原因。</summary>
        private static void Assert(bool condition, string message)
        { if (!condition) throw new InvalidOperationException(message); }
    }
}
