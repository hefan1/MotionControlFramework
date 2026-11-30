using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MotionControl.Host.Wpf.Configuration;

namespace MotionControl.Host.Wpf
{
    /// <summary>设备工程页面的导航及导入后重启保护。</summary>
    public partial class MainWindow
    {
        /// <summary>当前单机工程配置页面，按需创建以便复用组合根的配置服务。</summary>
        private UserControl _equipmentProjectPage;
        /// <summary>导入后当前进程的设备配置已过期，只允许正常关闭。</summary>
        private bool _equipmentProjectRestartRequired;

        /// <summary>启动、暂停、停止或复位命令尚在执行时不能应用工程。</summary>
        internal bool HasMachineCommandInProgress { get { return _isMachineCommandRunning || _isResetting; } }

        /// <summary>新建工程重开后从设备工程开始配置，不保留上一进程的返回入口。</summary>
        internal void ShowEquipmentProject()
        {
            ClearOperationReturnTarget();
            NavigateToRelatedPage("设备工程", "Settings");
        }

        /// <summary>在同一设备配置入口中复用工程及映射页面。</summary>
        private bool TryShowEquipmentConfigurationPage()
        {
            if (!IsCurrentPageInSection("Settings")
                || !string.Equals(_currentPageResourceKey, "设备配置", StringComparison.Ordinal)) return false;
            if (_equipmentProjectPage == null && Application.Current is App app)
            {
                try
                {
                    _equipmentProjectPage = app.CreateEquipmentProjectPage();
                    _equipmentProjectPage.Unloaded += EquipmentProjectPage_Unloaded;
                    _equipmentConfigurationWorkspace.SetProjectPage(_equipmentProjectPage);
                }
                catch (Exception error)
                {
                    MessageBox.Show("设备工程页面初始化失败，未改变设备配置。\n" + error.Message,
                        "设备工程", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            ManualDebugContent.Content = _equipmentConfigurationWorkspace;
            ManualDebugContent.Visibility = Visibility.Visible;
            PagePlaceholder.Visibility = Visibility.Collapsed;
            EquipmentConfigurationPageChanged();
            return true;
        }

        /// <summary>切换配置项时仅更新页面说明，实际数据仍由各原页面提供。</summary>
        private void EquipmentConfigurationPageChanged()
        {
            if (!string.Equals(_currentPageResourceKey, "设备配置", StringComparison.Ordinal)) return;
            string selected = _equipmentConfigurationWorkspace.SelectedPage;
            string description = selected == "轴映射配置" ? "轴映射页面说明"
                : selected == "IO映射" ? "IO映射页面说明"
                : selected == "安全联锁" ? "安全联锁页面说明" : "设备工程页面说明";
            PageDescription.SetResourceReference(TextBlock.TextProperty, description);
        }

        /// <summary>在设备工程页显示当前已读取的设备身份，不推断反馈状态或工艺。</summary>
        internal void UpdateEquipmentProjectHeader(EquipmentProjectView source, string equipmentName, string equipmentId)
        {
            if (!ReferenceEquals(_equipmentProjectPage, source)
                || !IsCurrentPageInSection("Settings")
                || !string.Equals(_currentPageResourceKey, "设备配置", StringComparison.Ordinal)
                || _equipmentConfigurationWorkspace.SelectedPage != "设备工程") return;

            string[] parts = { equipmentName, equipmentId };
            string context = string.Join(" · ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));
            if (string.IsNullOrEmpty(context))
                PageDescription.SetResourceReference(TextBlock.TextProperty, "设备工程页面说明");
            else
                PageDescription.Text = context;
            PageTitle.SetResourceReference(ToolTipProperty, "设备工程页面说明");
        }

        /// <summary>离开设备工程页后清除该页面专用说明，避免影响其他页面标题。</summary>
        private void EquipmentProjectPage_Unloaded(object sender, RoutedEventArgs e)
        {
            PageTitle.ClearValue(ToolTipProperty);
        }

        /// <summary>工程应用后禁止旧配置页面和整机命令，保留窗口正常关闭入口。</summary>
        internal void RequireRestartForEquipmentProject()
        {
            if (_equipmentProjectRestartRequired) return;
            _equipmentProjectRestartRequired = true;
            PrimaryNavigation.IsEnabled = false;
            SidebarNavigation.IsEnabled = false;
            _equipmentConfigurationWorkspace.SetNavigationBusy(true);
            OperationReturnButton.IsEnabled = false;
            FinishPanelConfirmation(false, false);
            SetPanelConfirmationFocus(false);
        }

        /// <summary>导出期间阻止切换配置页面，顶部的停止按钮继续可用。</summary>
        internal void SetEquipmentProjectNavigationBusy(bool busy)
        {
            PrimaryNavigation.IsEnabled = !busy && !_equipmentProjectRestartRequired;
            SidebarNavigation.IsEnabled = !busy && !_equipmentProjectRestartRequired;
            _equipmentConfigurationWorkspace.SetNavigationBusy(busy || _equipmentProjectRestartRequired);
            OperationReturnButton.IsEnabled = !busy && !_equipmentProjectRestartRequired;
        }
    }
}
