using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MotionControl.EquipmentProjects;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.Host.Wpf;
using MotionControl.Host.Wpf.Configuration;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>在未显示窗口中检查新工程入口与错误输入，不创建工程、不启动控制器。</summary>
    internal static class EquipmentProjectCreationUiChecks
    {
        /// <summary>工程文件选择期间更换为同角色账号，原操作须拒绝且不请求切换工程。</summary>
        internal static void RunOpenProjectIdentity()
        {
            string root = Path.Combine(Path.GetTempPath(), "motion-open-project-auth-" + Guid.NewGuid().ToString("N"));
            var identity = new LocalIdentityService(Path.Combine(root, "users"));
            identity.Setup("test-admin", "test-password", "test-recovery");
            identity.Login("test-admin", "test-password");
            identity.CreateUser("engineer-a", "test-password", IdentityRole.Engineer);
            identity.CreateUser("engineer-b", "test-password", IdentityRole.Engineer);
            identity.Login("engineer-a", "test-password");
            long originalVersion = identity.CurrentSession.Version;
            var service = new MachineProjectPackageService(new MachineConfigurationStore(Path.Combine(root, "device")), "Machine01",
                new[] { "ConfiguredTaskMachine" }, new[] { "Virtual" });
            var page = new EquipmentProjectView(service, applying => null, () => Task.FromResult<IDisposable>(null), () => { })
            { OperatorIdentity = identity };
            int opened = 0;
            typeof(EquipmentProjectView).GetField("_openProject", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(page, new Action<string, bool>((path, showPage) => opened++));
            var open = typeof(EquipmentProjectView).GetMethod("OpenProjectFile", BindingFlags.Instance | BindingFlags.NonPublic);
            identity.Login("engineer-b", "test-password");
            open.Invoke(page, new object[] { "EquipmentProject.json", false, (long?)originalVersion });
            Assert(opened == 0, "工程师切换到另一位工程师后，旧请求仍打开了工程。");
            Assert(((TextBlock)page.FindName("StatusText")).Text.Contains("身份或权限已变化"), "拒绝旧请求时没有说明身份变化。");
            open.Invoke(page, new object[] { "EquipmentProject.json", false, (long?)identity.CurrentSession.Version });
            Assert(opened == 1, "当前工程师重新发起的请求未能进入打开入口。");
        }
        /// <summary>检查入口能力、按需详情、未完成输入和取消行为；正式窗口仍由桌面验收覆盖。</summary>
        internal static void Run()
        {
            string destination = Path.Combine(Path.GetTempPath(), "NewEquipmentUi-" + Guid.NewGuid().ToString("N").Substring(0, 12));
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
            page.OperatorIdentity = TestIdentity.Engineer();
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
            page.OperatorIdentity = TestIdentity.Engineer();
            var create = (Button)page.FindName("NewProjectButton");
            var open = (Button)page.FindName("OpenProjectButton");
            var advanced = (Expander)page.FindName("AdvancedProjectExpander");
            Assert(create.Visibility == Visibility.Collapsed && open.Visibility == Visibility.Collapsed,
                "未接入 Host 打开能力时显示了不可执行的新建或打开入口。");
            Assert(advanced != null && !advanced.IsExpanded, "工程高级详情未保持默认收起。");
            Assert(((FrameworkElement)page.FindName("CreatedProjectPanel")).Visibility == Visibility.Collapsed,
                "尚未创建工程就显示了成功结果。");
            Action<string, bool> handler = (file, showProjectPage) => { throw new InvalidOperationException("当前设备会话仍待安全断开"); };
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
            Invoke(page, "OpenProjectFile", Path.Combine(destination, MachineProjectCreationService.ProjectFileName), false, (long?)page.OperatorIdentity.CurrentSession.Version);
            Assert(((TextBlock)page.FindName("StatusText")).Text.Contains("安全断开") && operations == 0,
                "Host 拒绝打开时未显示原因，或页面自行取得控制权。");
            foreach (string field in new[] { "_busy", "_restartRequired" })
            {
                typeof(EquipmentProjectView).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(page, true);
                Invoke(page, "UpdateButtons");
                bool busy = field == "_busy";
                Assert(create.IsEnabled != busy && open.IsEnabled != busy
                    && ((Button)page.FindName("OpenCreatedProjectButton")).IsEnabled != busy,
                    "工程事务忙碌时须防重，待重启时入口须保持可点击。");
                create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(((TextBlock)page.FindName("StatusText")).Text.Contains(busy ? "正在处理" : "重新打开")
                    && operations == 0 && !Directory.Exists(destination),
                    "工程不可操作时未说明原因，或错误调用了打开服务/创建目录。");
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(((TextBlock)page.FindName("StatusText")).Text.Contains(busy ? "正在处理" : "重新打开")
                    && operations == 0 && !Directory.Exists(destination),
                    "工程不可操作时打开入口未说明原因，或错误调用了服务。");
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
            FrameworkElement dialog = CreateDialog("zh-CN", validator, Path.GetDirectoryName(destination));
            Func<bool> closed = () => ReadCompletion(dialog).IsCompleted;
            try
            {
                CheckInvalid(dialog, destination, "NameBox", " ", "名称", closed);
                CheckInvalid(dialog, destination, "NameBox", new string('设', 81), "80", closed);
                CheckInvalid(dialog, destination, "NameBox", "设备\u0001", "字符", closed);
                CheckInvalid(dialog, destination, "IdBox", "../other", "标识", closed);
                CheckInvalid(dialog, destination, "UsedBox", "65", "64", closed);
                CheckInvalid(dialog, destination, "InputBox", "-1", "0", closed);
                CheckInvalid(dialog, destination, "OutputBox", "not-a-number", "整数", closed);
                CheckInvalid(dialog, destination, "StationBox", "0", "1", closed);
                ResetInputs(dialog, destination);
                ((Button)dialog.FindName("CreateButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(destinationChecks == 1 && ((TextBlock)dialog.FindName("ErrorText")).Text.Contains("测试拒绝当前工程子目录")
                    && !closed() && !Directory.Exists(destination),
                    "目录冲突未在窗口关闭前调用 Host 校验并显示具体拒绝原因。");
            }
            finally { Invoke(dialog, "Cancel"); }
        }

        /// <summary>关闭未确认的新建窗口不生成设置、目录或调用 Host 路径校验。</summary>
        private static void CheckCancellation(string destination)
        {
            int checks = 0;
            FrameworkElement dialog = CreateDialog("en-US", root => checks++, Path.GetDirectoryName(destination));
            ResetInputs(dialog, destination);
            Assert(((Button)dialog.FindName("CreateButton")).Content.ToString() == "Confirm",
                "新建对话框取消语义或英文入口丢失。");
            ((Button)dialog.FindName("CancelButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PropertyInfo settings = dialog.GetType().GetProperty("Settings", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert(ReadCompletion(dialog).IsCompleted && !ReadCompletion(dialog).Result
                && settings.GetValue(dialog) == null && checks == 0 && !Directory.Exists(destination),
                "取消创建后仍提交设置、校验目录或写入配置。");
        }

        /// <summary>通过真实 Host 内部弹层构造器建立未显示实例，注入无硬件副作用的目录检查。</summary>
        private static FrameworkElement CreateDialog(string language, Action<string> validator, string projectsDirectory)
        {
            Type type = typeof(MainWindow).Assembly.GetType("MotionControl.Host.Wpf.Configuration.NewEquipmentProjectDialog", true);
            return (FrameworkElement)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic,
                null, new object[] { language, validator, projectsDirectory }, null);
        }

        /// <summary>恢复一组使用 31 轴的有效编辑值，以便单独识别本次错误字段。</summary>
        private static void ResetInputs(FrameworkElement dialog, string destination)
        {
            SetText(dialog, "NameBox", "离线测试设备");
            SetText(dialog, "IdBox", Path.GetFileName(destination));
            SetText(dialog, "UsedBox", "31");
            SetText(dialog, "InputBox", "0"); SetText(dialog, "OutputBox", "0");
            SetText(dialog, "StationBox", "1");
            ((TextBlock)dialog.FindName("ErrorText")).Text = string.Empty;
        }

        /// <summary>单次提交错误输入并确认显示字段错误，继续等待有效输入。</summary>
        private static void CheckInvalid(FrameworkElement dialog, string destination, string field, string value, string reason, Func<bool> isClosed)
        {
            ResetInputs(dialog, destination);
            SetText(dialog, field, value);
            ((Button)dialog.FindName("CreateButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            string error = ((TextBlock)dialog.FindName("ErrorText")).Text;
            Assert(error.Contains(reason) && !isClosed() && !Directory.Exists(destination),
                "错误输入未在创建窗口内保留并明确拒绝：" + field + "，实际提示=" + error);
        }

        /// <summary>修改真实文本框，调用原有事件路径验证。</summary>
        private static void SetText(FrameworkElement dialog, string name, string value)
        { ((TextBox)dialog.FindName(name)).Text = value; }

        /// <summary>读取弹层的真实确认或取消结果。</summary>
        private static Task<bool> ReadCompletion(FrameworkElement dialog)
        { return (Task<bool>)dialog.GetType().GetProperty("Completion", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(dialog); }

        /// <summary>调用正式页面的内部能力入口，不替换其实现。</summary>
        private static void Invoke(object target, string name, params object[] arguments)
        { target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(target, arguments); }

        /// <summary>保留可定位的检查失败原因。</summary>
        private static void Assert(bool condition, string message)
        { if (!condition) throw new InvalidOperationException(message); }
    }
}
