using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Wpf.Configuration;
using MotionControl.Host.Wpf;
using MotionControl.Host.Wpf.Configuration;
using MotionControl.EquipmentProjects;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>设备工程页的只读初始状态及导入后重启界面检查。</summary>
    internal static class EquipmentProjectPageChecks
    {
        /// <summary>检查导入与保留文件的中英文预览、页面控件和重启门禁，不创建或连接控制器。</summary>
        internal static void Run()
        {
            string root = Path.Combine(Path.GetTempPath(), "MotionControlProjectUiCheck-" + Guid.NewGuid().ToString("N"));
            var service = new MachineProjectPackageService(new MachineConfigurationStore(root), "Machine01", new[] { "Demo" }, new[] { "Virtual" });
            int gateCalls = 0, restartCalls = 0;
            var page = new EquipmentProjectView(service, applying => null,
                () => { gateCalls++; return Task.FromResult<IDisposable>(null); }, () => restartCalls++);
            page.OperatorIdentity = TestIdentity.Engineer();
            Assert(((Button)page.FindName("ExportButton")).Content.ToString() == "导出设备配置", "导出入口未显示。");
            Assert(((Button)page.FindName("ImportButton")).Content.ToString() == "导入设备配置", "导入预览入口未显示。");
            Assert(((Button)page.FindName("BackupsButton")).Content.ToString() == "查看备份", "备份入口未显示。");
            var apply = (Button)page.FindName("ApplyButton");
            Assert(apply.IsEnabled, "没有预览时入口仍应可点击并说明原因。");
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(((TextBlock)page.FindName("StatusText")).Text.Contains("请先选择") && gateCalls == 0,
                "没有预览时未说明原因或错误进入工程应用门。");
            var restartField = typeof(EquipmentProjectView).GetField("_restartRequired", BindingFlags.Instance | BindingFlags.NonPublic);
            var updateButtons = typeof(EquipmentProjectView).GetMethod("UpdateButtons", BindingFlags.Instance | BindingFlags.NonPublic);
            restartField.SetValue(page, true); updateButtons.Invoke(page, null);
            Assert(apply.IsEnabled, "需要重启时操作入口应可点击。");
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(((TextBlock)page.FindName("StatusText")).Text.Contains("重新打开") && gateCalls == 0,
                "需要重启时未说明原因或错误进入工程应用门。");
            var busyField = typeof(EquipmentProjectView).GetField("_busy", BindingFlags.Instance | BindingFlags.NonPublic);
            busyField.SetValue(page, true); updateButtons.Invoke(page, null);
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(!apply.IsEnabled && gateCalls == 0 && ((TextBlock)page.FindName("StatusText")).Text.Contains("正在处理"),
                "在途工程事务没有防重复入口或缺少拒绝原因。");
            busyField.SetValue(page, false); restartField.SetValue(page, false); updateButtons.Invoke(page, null);
            Assert(((StackPanel)page.FindName("CandidateFilePanel")).Visibility == Visibility.Collapsed
                && !((Expander)page.FindName("FileContentsExpander")).IsExpanded,
                "未选工程时不应铺开文件内容；原始文件应按需展开。");
            var advanced = (Expander)page.FindName("AdvancedProjectExpander");
            Assert(advanced != null && !advanced.IsExpanded, "高级工程详情未保持默认收起。");
            advanced.IsExpanded = true;
            // 摘要重新进入页面时刷新；读取异常清除旧值，不能保留旧设备身份冒充成功。
            string definition = "设备定义一";
            bool readFailure = false;
            Func<(string, string, string, string)> contextProvider = () => readFailure
                ? throw new InvalidOperationException("设备定义读取失败")
                : ("Machine01", definition, "TaskEngine", "Virtual");
            typeof(EquipmentProjectView).GetMethod("SetCurrentContextProvider", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(page, new object[] { contextProvider });
            Assert(((TextBlock)page.FindName("CurrentNameText")).Text == "设备定义一"
                && ((TextBlock)page.FindName("CurrentBackendText")).Text == "软件控制器", "未显示真实提供的工程摘要。");
            definition = "设备定义二";
            var reload = typeof(EquipmentProjectView).GetMethod("HistoryPage_Loaded", BindingFlags.Instance | BindingFlags.NonPublic);
            reload.Invoke(page, new object[] { page, new RoutedEventArgs() });
            Assert(((TextBlock)page.FindName("CurrentNameText")).Text == "设备定义二", "再次进入工程页未更新摘要。");
            readFailure = true;
            reload.Invoke(page, new object[] { page, new RoutedEventArgs() });
            Assert(((TextBlock)page.FindName("CurrentNameText")).Text == "未提供"
                && ((TextBlock)page.FindName("CurrentContextNote")).Text.Contains("设备定义读取失败"), "摘要读取失败隐藏了错误或保留了旧身份。");
            readFailure = false;
            reload.Invoke(page, new object[] { page, new RoutedEventArgs() });
            var tabs = (TabControl)page.FindName("DetailsTabs");
            var history = (TabItem)page.FindName("ChangeHistoryTab");
            tabs.SelectedItem = history;
            Assert(((TextBlock)page.FindName("ChangeHistoryMessage")).Text.Contains("未接入配置变更记录服务")
                && !((Button)page.FindName("RefreshHistoryButton")).IsEnabled
                && !((Button)page.FindName("ExportHistoryButton")).IsEnabled,
                "没有持久记录服务时应说明未接入并禁用查询和导出。");
            tabs.SelectedItem = page.FindName("PreviewTab");
            Assert(((TextBlock)page.FindName("FooterText")).Text.Contains("恢复信息")
                && ((TextBlock)page.FindName("FooterText")).Text.Contains("重新打开"), "未说明证据保留和重启要求。");
            var preview = (MachineProjectPreview)Activator.CreateInstance(typeof(MachineProjectPreview), true);
            SetPreview(preview, "EquipmentName", "测试设备");
            SetPreview(preview, "ExecutionOwner", "TaskEngine");
            SetPreview(preview, "ControllerBackend", "Virtual");
            SetPreview(preview, "SourceMachineId", "Source01");
            SetPreview(preview, "TargetMachineId", "Machine01");
            SetPreview(preview, "Files", new List<string> { "HardwareConfig/AxisParameters.json" }.AsReadOnly());
            SetPreview(preview, "MergedFiles", new List<string> { "HardwareConfig/AxisParameters.json", "Parameters/AlarmCatalog.json" }.AsReadOnly());
            SetPreview(preview, "RetainedFiles", new List<string> { "Parameters/AlarmCatalog.json" }.AsReadOnly());
            SetPreview(preview, "Changes", new List<string> { "修改：轴参数" }.AsReadOnly());
            SetPreview(preview, "Warnings", new List<string> { "核对安全参数" }.AsReadOnly());
            SetPreview(preview, "Contents", new Dictionary<string, string> { ["HardwareConfig/AxisParameters.json"] = "新轴配置" });
            SetPreview(preview, "CurrentContents", new Dictionary<string, string> {
                ["HardwareConfig/AxisParameters.json"] = "旧轴配置", ["Parameters/AlarmCatalog.json"] = "保留的报警目录" });
            typeof(EquipmentProjectView).GetField("_preview", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(page, preview);
            typeof(EquipmentProjectView).GetMethod("RenderPreview", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(page, null);
            Assert(((StackPanel)page.FindName("CandidateFilePanel")).Visibility == Visibility.Visible
                && !((Expander)page.FindName("FileContentsExpander")).IsExpanded,
                "候选工程应显示摘要，并保持文件对照按需展开。");
            Assert(((TextBox)page.FindName("CurrentFileText")).Text == "旧轴配置"
                && ((TextBox)page.FindName("IncomingFileText")).Text == "新轴配置", "未展示当前及导入的具体配置内容。");
            Assert(((TextBlock)page.FindName("PreviewSummary")).Text.Contains("包的导出来源：Source01")
                && ((TextBlock)page.FindName("PreviewSummary")).Text.Contains("应用目标：Machine01"),
                "工程来源与本机应用目标没有分别显示。");
            var files = (ComboBox)page.FindName("PreviewFilePicker");
            Assert(files.Items.Cast<string>().SequenceEqual(new[] { "HardwareConfig/AxisParameters.json", "Parameters/AlarmCatalog.json" }),
                "工程预览没有保留合并后的完整文件清单。");
            files.SelectedItem = "Parameters/AlarmCatalog.json";
            Assert(((TextBox)page.FindName("CurrentFileText")).Text == "保留的报警目录"
                && ((TextBox)page.FindName("IncomingFileText")).Text.Contains("工程包未提供此文件；应用后保留左侧现有配置"),
                "保留文件被显示成工程包导入内容，或没有展示原配置。");
            string detail = "未登记参数：\n" + new string('参', 300) + "参数末尾.json";
            typeof(EquipmentProjectView).GetMethod("ShowStatus", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(page, new object[] { detail, true });
            Assert(((Expander)page.FindName("StatusDetails")).Visibility == Visibility.Visible
                && ((TextBox)page.FindName("StatusDetailsText")).Text.Contains("参数末尾.json"), "长错误没有显示完整文件列表。");
            var language = typeof(EquipmentProjectView).GetMethod("SetLanguage", BindingFlags.Instance | BindingFlags.NonPublic);
            language.Invoke(page, new object[] { "en-US" });
            Assert(((Button)page.FindName("ImportButton")).Content.ToString() == "Import equipment configuration", "英文入口未更新。");
            Assert(((TextBox)page.FindName("IncomingFileText")).Text.Contains("The package does not supply this file")
                && ((TextBox)page.FindName("CurrentFileText")).Text == "保留的报警目录", "保留文件说明未切换为英文或改变了原配置内容。");
            Assert(((TextBlock)page.FindName("ChangeHistoryMessage")).Text.Contains("not connected")
                && ((TabItem)page.FindName("ChangeHistoryTab")).Header.ToString() == "Configuration history",
                "配置历史的未接入说明未随语言切换。");
            page.Measure(new Size(850, 600)); page.Arrange(new Rect(0, 0, 850, 600)); page.UpdateLayout();
            Assert(((Button)page.FindName("ApplyButton")).ActualWidth > 0, "工程页面窄窗口布局不可见。");
            Assert(gateCalls == 0 && restartCalls == 0 && !Directory.Exists(root), "只读显示页面意外修改配置或取得控制权。");
            ValidateCardCompatibility(root);
            ValidateControllerConfigurationDialog(root);

            var window = new MainWindow();
            var method = typeof(MainWindow).GetMethod("RequireRestartForEquipmentProject", BindingFlags.Instance | BindingFlags.NonPublic);
            method.Invoke(window, null);
            Assert(!((StackPanel)window.FindName("PrimaryNavigation")).IsEnabled
                && !((StackPanel)window.FindName("SidebarNavigation")).IsEnabled
                && !((Button)window.FindName("MachineStartButton")).IsEnabled,
                "工程更新后仍允许通过旧内存配置操作设备。");
            window.Close();
        }

        /// <summary>条件不成立时抛出明确原因。</summary>
        private static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

        /// <summary>设置服务内部预览测试快照，不访问真实配置。</summary>
        private static void SetPreview(MachineProjectPreview preview, string name, object value)
        { typeof(MachineProjectPreview).GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).SetValue(preview, value); }

        /// <summary>使用 Host 的真实后端选项检查卡型、单卡约束与两种轴数规则；不连接控制卡。</summary>
        private static void ValidateCardCompatibility(string root)
        {
            var selection = (MachineProjectCardSelection)Activator.CreateInstance(typeof(MachineProjectCardSelection), true);
            SetCard(selection, "Backend", "Virtual"); SetCard(selection, "Vendor", "正运动");
            SetCard(selection, "CardType", "总线型"); SetCard(selection, "AdapterType", "ZMotion");
            SetCard(selection, "AxisCount", 13); SetCard(selection, "CardCount", 1);
            Type validator = typeof(MainWindow).Assembly.GetType("MotionControl.Host.Wpf.HostEquipmentProjectCardValidation", true);
            MethodInfo validate = validator.GetMethod("Validate", BindingFlags.Static | BindingFlags.NonPublic);
            var store = new MachineConfigurationStore(root);
            Func<string> check = () => (string)validate.Invoke(null, new object[] { selection, store, "Machine01" });
            Assert(check() == null, "软件控制器支持的 13 轴及正运动映射被拒绝。");
            SetCard(selection, "AdapterType", "Virtual"); Assert(check() != null, "软件后端被误认为硬件适配器。");
            SetCard(selection, "AdapterType", "ZMotion"); SetCard(selection, "AxisCount", 65);
            Assert(check() != null, "软件控制器不支持的轴数被放行。");
            SetCard(selection, "Backend", "ZMotion"); SetCard(selection, "AxisCount", 13);
            Assert(check() != null, "不在正运动卡型选项中的轴数被放行。");
            SetCard(selection, "AxisCount", 64); Assert(check() == null, "支持的正运动卡型被拒绝。");
            SetCard(selection, "CardCount", 2); Assert(check() != null, "多卡被单卡 Host 放行。");
            Assert(!Directory.Exists(root), "卡型兼容检查意外读取或创建设备配置目录。");
        }

        /// <summary>设置只读卡型选择测试快照。</summary>
        private static void SetCard(MachineProjectCardSelection selection, string name, object value)
        { typeof(MachineProjectCardSelection).GetProperty(name).SetValue(selection, value); }

        /// <summary>从 Host 的真实支持列表创建对话框，验证软件端口和厂商连接在各自模式呈现，不接控制器。</summary>
        private static void ValidateControllerConfigurationDialog(string root)
        {
            Assembly assembly = typeof(MainWindow).Assembly;
            Type validator = assembly.GetType("MotionControl.Host.Wpf.HostEquipmentProjectCardValidation", true);
            var getSource = validator.GetMethod("CreateCardOptionsSource", BindingFlags.Static | BindingFlags.NonPublic);
            var options = new[] { "Virtual", "ZMotion", "Leadshine", "GoogolGen" }.ToDictionary(
                backend => backend,
                backend => ((IMotionCardHostConnection)getSource.Invoke(null, new object[] {
                    backend, new MachineConfigurationStore(root), "Machine01" })).SupportedMotionCards);
            var card = new MotionCardSettingsDocument { MotionCardVendor = "正运动", MotionCardType = "总线型", AxisCount = 32 };
            card.MotionCards.Add(new MotionCardConnectionDefinition { ControllerId = "Card", AdapterType = "ZMotion",
                ConnectionConfigurationFile = "HardwareConfig/PreviousConnection.json" });
            Type settingsType = assembly.GetType("MotionControl.Host.Wpf.HostMotionCardBackendSettings", true);
            object backendSettings = Activator.CreateInstance(settingsType, true);
            settingsType.GetProperty("Backend").SetValue(backendSettings, "Virtual");
            settingsType.GetProperty("Port").SetValue(backendSettings, 18521);
            Type dialogType = assembly.GetType("MotionControl.Host.Wpf.Configuration.EquipmentControllerConfigurationDialog", true);
            var dialog = (Window)Activator.CreateInstance(dialogType, BindingFlags.Instance | BindingFlags.NonPublic,
                null, new[] { "zh-CN", (object)options, backendSettings, card, 8 }, null);
            try
            {
                var backend = (ComboBox)dialog.FindName("BackendBox");
                var port = (TextBox)dialog.FindName("PortBox");
                var cardBox = (ComboBox)dialog.FindName("CardBox");
                Assert(((ComboBoxItem)backend.SelectedItem).Tag.ToString() == "Virtual" && port.Text == "18521"
                    && ((StackPanel)dialog.FindName("PortPanel")).Visibility == Visibility.Visible
                    && ((StackPanel)dialog.FindName("ConnectionPanel")).Visibility == Visibility.Collapsed
                    && ((TextBlock)dialog.FindName("SummaryText")).Text.Contains("8 根逻辑轴")
                    && ((TextBox)dialog.FindName("SoftwareAxisCountBox")).Text == "32",
                    "软件模式未显示端口，或混淆实际映射轴数与通道容量。");
                backend.SelectedItem = backend.Items.OfType<ComboBoxItem>().Single(item => item.Tag.ToString() == "Leadshine");
                Assert(((MotionCardSelectionOption)((ComboBoxItem)cardBox.SelectedItem).Tag).VendorCode == "雷赛"
                    && ((ComboBox)dialog.FindName("AxisCountSelector")).Items.Contains(32)
                    && ((StackPanel)dialog.FindName("PortPanel")).Visibility == Visibility.Collapsed
                    && ((StackPanel)dialog.FindName("ConnectionPanel")).Visibility == Visibility.Visible
                    && ((TextBlock)dialog.FindName("ConnectionHint")).Text.Contains("对应厂商"),
                    "切换实体品牌没有切换卡型、可用通道和连接参数提示。");
                var review = (Button)dialog.FindName("ReviewButton");
                review.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(((TextBlock)dialog.FindName("ErrorText")).Text.Contains("请选择目标控制器"),
                    "跨厂商缺少连接配置时没有阻止提交预览。");
            }
            finally { dialog.Close(); }
            ValidateInlineControllerChoices(root, dialog, backendSettings);
            Assert(!Directory.Exists(root), "控制器对话框或能力读取意外创建了工程。");
        }

        /// <summary>双卡只切换本页字段；用已关闭的对话框快照提供能力，任何意外弹窗都会失败。</summary>
        private static void ValidateInlineControllerChoices(string root, Window snapshot, object backendSettings)
        {
            var service = new MachineProjectPackageService(new MachineConfigurationStore(root), "Machine01", new[] { "Demo" }, new[] { "Virtual" });
            var page = new EquipmentProjectView(service, applying => null, () => Task.FromResult<IDisposable>(null), () => { });
            page.OperatorIdentity = TestIdentity.Engineer();
            MethodInfo setFactory = typeof(EquipmentProjectView).GetMethod("SetControllerDialogFactory", BindingFlags.Instance | BindingFlags.NonPublic);
            Type factoryType = setFactory.GetParameters()[0].ParameterType;
            Delegate factory = System.Linq.Expressions.Expression.Lambda(factoryType,
                System.Linq.Expressions.Expression.Constant(snapshot, snapshot.GetType())).Compile();
            setFactory.Invoke(page, new object[] { factory });
            int connectCalls = 0;
            Func<Task> connect = () => { connectCalls++; return Task.CompletedTask; };
            typeof(EquipmentProjectView).GetField("_connectController", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(page, connect);
            var softwareFields = (FrameworkElement)page.FindName("SoftwareControllerDetails");
            var hardwareFields = (FrameworkElement)page.FindName("HardwareControllerFields");
            var hardware = (Button)page.FindName("HardwareControllerChoice");
            var software = (Button)page.FindName("SoftwareControllerChoice");
            var connectButton = (Button)page.FindName("ConnectControllerButton");
            hardware.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(hardwareFields.Visibility == Visibility.Visible && softwareFields.Visibility == Visibility.Collapsed
                && hardware.BorderThickness.Left == 3 && connectButton.Content.ToString() == "连接实物控制器" && connectCalls == 0,
                "选择实物卡片未切换本页字段，或错误连接、弹窗。");
            var vendors = (ComboBox)page.FindName("HardwareVendorBox");
            var cards = (ComboBox)page.FindName("HardwareCardTypeBox");
            Assert(vendors.Items.Count == 4 && cards.Items.Count == 1 && cards.SelectedIndex == 0,
                "厂商未来自三种已安装适配器，或未选择厂商就猜了卡型。");
            vendors.SelectedItem = vendors.Items.OfType<ComboBoxItem>().Single(item =>
                item.Tag is MachineProjectCardSelection selection && selection.Backend == "ZMotion");
            Assert(cards.Items.Count > 1 && cards.SelectedIndex == 0, "选厂商后没有提供真实卡型，或自动替人员选卡型。");
            cards.SelectedIndex = 1;
            var capacity = (TextBox)page.FindName("HardwareAxisCountBox"); capacity.Text = "32";
            MethodInfo matches = typeof(EquipmentProjectView).GetMethod("SelectedControllerMatchesCurrent", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert(!(bool)matches.Invoke(page, new object[] { null }), "实物候选被错误视为已保存的软件控制器配置。");
            backendSettings.GetType().GetProperty("Backend").SetValue(backendSettings, "ZMotion");
            Assert((bool)matches.Invoke(page, new object[] { null }), "与保存配置完全相同的实物选择被错误拒绝。");
            connectButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(connectCalls == 1, "保存配置匹配时未调用正式连接入口。");
            capacity.Text = "13";
            try { matches.Invoke(page, new object[] { null }); throw new InvalidOperationException("不支持的实物轴容量被放行。"); }
            catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException && error.InnerException.Message.Contains("支持范围")) { }
            software.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(softwareFields.Visibility == Visibility.Visible && hardwareFields.Visibility == Visibility.Collapsed
                && software.BorderThickness.Left == 3 && connectButton.Content.ToString() == "连接软件控制器" && connectCalls == 1,
                "切回软件模式未恢复只读三项，或切换时意外连接。");
            Assert(!(bool)matches.Invoke(page, new object[] { null }), "软件选择与当前实物配置不同却被放行。");
            backendSettings.GetType().GetProperty("Backend").SetValue(backendSettings, "Virtual");
            Assert((bool)matches.Invoke(page, new object[] { null }), "已保存的软件模式被错误视为配置差异。");
        }
    }
}
