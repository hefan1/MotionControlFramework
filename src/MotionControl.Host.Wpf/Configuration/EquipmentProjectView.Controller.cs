using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MotionControl.EquipmentProjects;
using MotionControl.Framework.Wpf.Configuration;

namespace MotionControl.Host.Wpf.Configuration
{
    /// <summary>页面内选择控制器类型；有配置差异时仍走现有预检与安全应用流程。</summary>
    public partial class EquipmentProjectView
    {
        /// <summary>Host 提供真实能力及最新已保存配置。</summary>
        private Func<EquipmentControllerConfigurationDialog> _controllerDialogFactory;
        /// <summary>页面选择的软件模式，独立于实际连接。</summary>
        private bool _selectedSoftwareController = true;
        /// <summary>只在首次读取时初始化，后续状态刷新不覆盖人员选择。</summary>
        private bool _controllerChoiceInitialized;
        /// <summary>Host 登记的实际后端及卡型。</summary>
        private IReadOnlyDictionary<string, IReadOnlyList<MotionCardSelectionOption>> _controllerOptions;
        /// <summary>填充期间不把选择事件当成人员编辑。</summary>
        private bool _loadingControllerFields;
        /// <summary>当前选择的实物后端。</summary>
        private string _selectedHardwareBackend;
        /// <summary>当前选择的实物卡型；未选择时为空。</summary>
        private MotionCardSelectionOption _selectedHardwareCard;
        /// <summary>预期轴容量原文，错误输入留在页面等待修正。</summary>
        private string _selectedHardwareAxisCount = string.Empty;

        /// <summary>读取真实能力初始化字段；不打开窗口、不连接或保存配置。</summary>
        internal void SetControllerDialogFactory(Func<EquipmentControllerConfigurationDialog> factory)
        {
            _controllerDialogFactory = factory;
            ControllerButton.Visibility = Visibility.Collapsed;
            EquipmentControllerConfigurationDialog snapshot = null;
            try
            {
                if (factory != null)
                {
                    snapshot = factory();
                    _controllerOptions = snapshot.GetAvailableControllerOptions();
                    MachineProjectCardSelection current = snapshot.GetCurrentCardSelection();
                    if (!_controllerChoiceInitialized)
                    {
                        _selectedSoftwareController = string.IsNullOrWhiteSpace(current.Backend)
                            || string.Equals(current.Backend, "Virtual", StringComparison.OrdinalIgnoreCase);
                        _controllerChoiceInitialized = true;
                    }
                    FillHardwareVendors(current);
                }
            }
            catch (Exception error) { ShowStatus(T("控制器选项读取失败：", "Could not read controller options: ") + error.Message, true); }
            finally { snapshot?.Close(); }
            RefreshControllerChoices();
            UpdateButtons();
        }

        /// <summary>高级配置入口仍使用原有预检流程。</summary>
        private async void Controller_Click(object sender, RoutedEventArgs e) { await ConfigureControllerAsync(null); }

        /// <summary>切换软件字段，仅改变页面选择。</summary>
        private void SoftwareControllerChoice_Click(object sender, RoutedEventArgs e)
        {
            if (!CanBeginProjectAction()) return;
            _controllerChoiceInitialized = true; _selectedSoftwareController = true; RefreshControllerChoices();
            ShowStatus(T("已选择连接方式；当前会话状态不变。", "Connection mode selected; the current session is unchanged."), false);
        }

        /// <summary>切换实物字段，不弹窗、不切换连接或写配置。</summary>
        private void HardwareControllerChoice_Click(object sender, RoutedEventArgs e)
        {
            if (!CanBeginProjectAction()) return;
            _controllerChoiceInitialized = true; _selectedSoftwareController = false; RefreshControllerChoices();
            ShowStatus(T("已选择连接方式；当前会话状态不变。", "Connection mode selected; the current session is unchanged."), false);
        }

        /// <summary>按本页选择显示字段及高亮；实际连接仍由当前会话行报告。</summary>
        private void RefreshControllerChoices()
        {
            if (SoftwareControllerDetails == null || HardwareControllerFields == null) return;
            var selectedBackground = new SolidColorBrush(Color.FromRgb(237, 245, 255));
            var selectedBorder = new SolidColorBrush(Color.FromRgb(35, 117, 209));
            var normalBorder = new SolidColorBrush(Color.FromRgb(207, 218, 231));
            SoftwareControllerChoice.Background = _selectedSoftwareController ? selectedBackground : Brushes.White;
            SoftwareControllerChoice.BorderBrush = _selectedSoftwareController ? selectedBorder : normalBorder;
            SoftwareControllerChoice.BorderThickness = new Thickness(_selectedSoftwareController ? 3 : 1, 1, 1, 1);
            HardwareControllerChoice.Background = !_selectedSoftwareController ? selectedBackground : Brushes.White;
            HardwareControllerChoice.BorderBrush = !_selectedSoftwareController ? selectedBorder : normalBorder;
            HardwareControllerChoice.BorderThickness = new Thickness(!_selectedSoftwareController ? 3 : 1, 1, 1, 1);
            SoftwareControllerDetails.Visibility = _selectedSoftwareController ? Visibility.Visible : Visibility.Collapsed;
            HardwareControllerFields.Visibility = _selectedSoftwareController ? Visibility.Collapsed : Visibility.Visible;
            CurrentBackendLabel.Text = _selectedSoftwareController
                ? T("通过本机软件控制器配置并验证设备流程。", "Configure and validate the process with the local software controller.")
                : T("选择当前设备的厂商、卡型和预期轴通道数；连接前核对已保存配置及适配器能力。", "Select the vendor, card type and expected axis capacity. Saved configuration and adapter capabilities are verified before connecting.");
            ConnectControllerButton.Content = _selectedSoftwareController ? T("连接软件控制器", "Connect software controller") : T("连接实物控制器", "Connect hardware controller");
            SoftwareControllerChoice.ToolTip = HardwareControllerChoice.ToolTip = T("选择连接方式，不改变当前会话。", "Select a connection mode without changing the current session.");
            if (HardwareVendorBox.Items.Count > 0) ((ComboBoxItem)HardwareVendorBox.Items[0]).Content = T("请选择厂商", "Select vendor");
            if (HardwareCardTypeBox.Items.Count > 0) ((ComboBoxItem)HardwareCardTypeBox.Items[0]).Content = T("请选择类型", "Select type");
        }

        /// <summary>从已安装的实物后端填充厂商，不硬编码未安装选项。</summary>
        private void FillHardwareVendors(MachineProjectCardSelection current)
        {
            _loadingControllerFields = true;
            try
            {
                HardwareVendorBox.Items.Clear();
                HardwareVendorBox.Items.Add(new ComboBoxItem { Content = T("请选择厂商", "Select vendor") });
                foreach (var backend in _controllerOptions.Where(item => !string.Equals(item.Key, "Virtual", StringComparison.OrdinalIgnoreCase)))
                    foreach (string vendor in backend.Value.Select(card => card.VendorCode).Distinct(StringComparer.Ordinal))
                        HardwareVendorBox.Items.Add(new ComboBoxItem { Content = vendor + " · " + backend.Key,
                            Tag = new MachineProjectCardSelection(backend.Key, vendor, null, null, 0) });
                HardwareVendorBox.SelectedItem = HardwareVendorBox.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
                    item.Tag is MachineProjectCardSelection vendor && vendor.Backend == current.Backend && vendor.Vendor == current.Vendor)
                    ?? HardwareVendorBox.Items[0];
                FillHardwareCardTypes(current);
                _selectedHardwareAxisCount = _selectedHardwareCard == null ? string.Empty : current.AxisCount.ToString(CultureInfo.InvariantCulture);
                HardwareAxisCountBox.Text = _selectedHardwareAxisCount;
            }
            finally { _loadingControllerFields = false; }
        }

        /// <summary>厂商变化时清除旧卡型归属，不自动猜测新的卡型。</summary>
        private void HardwareVendor_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loadingControllerFields) return;
            _loadingControllerFields = true;
            try { FillHardwareCardTypes(null); }
            finally { _loadingControllerFields = false; }
        }

        /// <summary>填充厂商实际支持的卡型；只有加载已保存硬件配置时自动匹配。</summary>
        private void FillHardwareCardTypes(MachineProjectCardSelection current)
        {
            var vendor = (HardwareVendorBox.SelectedItem as ComboBoxItem)?.Tag as MachineProjectCardSelection;
            _selectedHardwareBackend = vendor?.Backend; _selectedHardwareCard = null;
            HardwareCardTypeBox.Items.Clear();
            HardwareCardTypeBox.Items.Add(new ComboBoxItem { Content = T("请选择类型", "Select type") });
            if (vendor != null && _controllerOptions.TryGetValue(vendor.Backend, out IReadOnlyList<MotionCardSelectionOption> options))
                foreach (MotionCardSelectionOption card in options.Where(item => item.VendorCode == vendor.Vendor))
                    HardwareCardTypeBox.Items.Add(new ComboBoxItem { Content = card.CardTypeCode, Tag = card });
            HardwareCardTypeBox.SelectedItem = HardwareCardTypeBox.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
                item.Tag is MotionCardSelectionOption card && current != null && card.CardTypeCode == current.CardType && card.AdapterType == current.AdapterType)
                ?? HardwareCardTypeBox.Items[0];
            _selectedHardwareCard = (HardwareCardTypeBox.SelectedItem as ComboBoxItem)?.Tag as MotionCardSelectionOption;
        }

        /// <summary>保存页面选择的卡型，不修改已生效的控制器。</summary>
        private void HardwareCardType_SelectionChanged(object sender, SelectionChangedEventArgs e)
        { if (!_loadingControllerFields) _selectedHardwareCard = (HardwareCardTypeBox.SelectedItem as ComboBoxItem)?.Tag as MotionCardSelectionOption; }

        /// <summary>保留容量编辑原文，不默默纠正错误输入。</summary>
        private void HardwareAxisCount_TextChanged(object sender, TextChangedEventArgs e)
        { if (!_loadingControllerFields) _selectedHardwareAxisCount = HardwareAxisCountBox.Text; }

        /// <summary>严格检查实物字段是否属于实际卡型能力，再建立候选快照。</summary>
        private MachineProjectCardSelection ReadHardwareControllerSelection()
        {
            if (_selectedHardwareBackend == null || _selectedHardwareCard == null)
                throw new InvalidOperationException(T("请选择控制卡厂商和卡型。", "Select the controller vendor and card type."));
            if (!int.TryParse(_selectedHardwareAxisCount, NumberStyles.Integer, CultureInfo.InvariantCulture, out int count)
                || _selectedHardwareCard.SupportedAxisCounts == null || !_selectedHardwareCard.SupportedAxisCounts.Contains(count))
                throw new InvalidOperationException(T("预期轴通道数不在该卡型支持范围内。支持：", "The expected axis capacity is unsupported. Supported: ")
                    + string.Join(" / ", _selectedHardwareCard.SupportedAxisCounts ?? new int[0]));
            return new MachineProjectCardSelection(_selectedHardwareBackend, _selectedHardwareCard.VendorCode,
                _selectedHardwareCard.CardTypeCode, _selectedHardwareCard.AdapterType, count);
        }

        /// <summary>连接前检查选择与最新保存配置是否一致；差异不能通过连接旧后端来掩盖。</summary>
        private bool SelectedControllerMatchesCurrent(out MachineProjectCardSelection selected)
        {
            selected = _selectedSoftwareController ? null : ReadHardwareControllerSelection();
            if (_controllerDialogFactory == null) throw new InvalidOperationException(T("当前未接入控制器配置检查。", "Controller configuration validation is unavailable."));
            EquipmentControllerConfigurationDialog snapshot = null;
            try
            {
                snapshot = _controllerDialogFactory();
                MachineProjectCardSelection current = snapshot.GetCurrentCardSelection();
                if (_selectedSoftwareController) return string.Equals(current.Backend, "Virtual", StringComparison.OrdinalIgnoreCase);
                return current.Backend == selected.Backend && current.Vendor == selected.Vendor
                    && current.CardType == selected.CardType && current.AdapterType == selected.AdapterType && current.AxisCount == selected.AxisCount;
            }
            finally { snapshot?.Close(); }
        }

        /// <summary>补齐连接文件后预检候选；应用仍使用原工程独占门及重启保护。</summary>
        private async Task ConfigureControllerAsync(bool? software, MachineProjectCardSelection selected = null)
        {
            if (!CanBeginProjectAction()) return;
            if (_controllerDialogFactory == null) { ShowStatus(T("控制器配置入口尚未接入。", "Controller configuration is unavailable."), true); return; }
            EquipmentControllerConfigurationDialog dialog = null;
            try
            {
                dialog = _controllerDialogFactory();
                if (selected != null) dialog.SelectControllerSelection(selected);
                else if (software.HasValue) dialog.SelectControllerKind(software.Value);
                dialog.Owner = Window.GetWindow(this);
                if (dialog.ShowDialog() != true) return;
                var selection = dialog.Selection; int? port = dialog.SoftwarePort; string connectionFile = dialog.ConnectionFile;
                _preview = null; _busy = true; UpdateButtons(); DetailsTabs.SelectedItem = PreviewTab;
                PreviewSummary.Text = T("正在检查控制器配置…", "Checking controller configuration…");
                _preview = await Task.Run(() => _service.PreviewControllerChange(selection, port, connectionFile));
                RenderPreview(); AdvancedProjectExpander.Visibility = Visibility.Visible; AdvancedProjectExpander.IsExpanded = true;
                ShowStatus(T("当前选择尚未生效。请核对并应用已预检的控制器配置，再重新打开工程；本次没有连接旧控制器。",
                    "The selection is not active. Review and apply the validated configuration, then reopen the project. The previous controller was not connected."), false);
            }
            catch (Exception error)
            {
                if (_busy) PreviewSummary.Text = T("未取得有效的控制器预览。", "No valid controller preview.");
                ShowStatus(T("控制器配置检查失败：", "Controller configuration validation failed: ") + error.Message, true);
            }
            finally { dialog?.Close(); _busy = false; UpdateButtons(); }
        }
    }
}
