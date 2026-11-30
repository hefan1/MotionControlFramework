using System;
using MotionControl.Framework.Runtime.Identity;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace MotionControl.Host.Wpf.Configuration
{
    /// <summary>当前工程已保存或草稿中的规模，仅描述配置数量，不代表硬件已就绪。</summary>
    internal sealed class EquipmentProjectResources
    {
        /// <summary>配置的物理轴容量。</summary>
        internal int Capacity { get; set; }
        /// <summary>已命名的逻辑轴数量。</summary>
        internal int Axes { get; set; }
        /// <summary>配置的输入数量。</summary>
        internal int Inputs { get; set; }
        /// <summary>配置的输出数量。</summary>
        internal int Outputs { get; set; }
        /// <summary>工位草稿数量，包括尚未参与运行的工位。</summary>
        internal int Stations { get; set; }
    }

    public partial class EquipmentProjectView
    {
        /// <summary>Host 负责连接、断开与状态读取，页面不持有控制卡或运动端口。</summary>
        private Func<Task> _connectController, _disconnectController;
        /// <summary>读取真实连接状态。</summary>
        private Func<string> _readConnectionState;
        /// <summary>读取当前工程配置数量，不根据实际控制器容量假定全部轴启用。</summary>
        private Func<EquipmentProjectResources> _readResources;
        /// <summary>导航到已有轴映射页面。</summary>
        private Action _openAxisMapping;
        /// <summary>只在本页面可见时刷新连接文字。</summary>
        private DispatcherTimer _connectionTimer;

        /// <summary>注册真实 Host 操作与数据来源，显示连接卡片但不自动连接。</summary>
        internal void SetControllerOperations(Func<Task> connect, Func<Task> disconnect, Func<string> readState,
            Func<EquipmentProjectResources> readResources, Action openAxes)
        {
            _connectController = connect;
            _disconnectController = disconnect;
            _readConnectionState = readState;
            _readResources = readResources;
            _openAxisMapping = openAxes;
            if (_connectionTimer == null)
            {
                _connectionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _connectionTimer.Tick += ConnectionTimer_Tick;
                Loaded += ConnectionPage_Loaded;
                Unloaded += ConnectionPage_Unloaded;
            }
            RefreshConnectionText();
            RefreshResourceSummary();
            UpdateButtons();
        }

        /// <summary>进入页面读取最新已保存配置与草稿规模，然后开始只读连接轮询。</summary>
        private void ConnectionPage_Loaded(object sender, RoutedEventArgs e)
        { RefreshResourceSummary(); RefreshConnectionText(); _connectionTimer?.Start(); }

        /// <summary>离开页面停止轮询，不改变连接。</summary>
        private void ConnectionPage_Unloaded(object sender, RoutedEventArgs e) { _connectionTimer?.Stop(); }

        /// <summary>刷新当前状态文字，不发设备动作。</summary>
        private void ConnectionTimer_Tick(object sender, EventArgs e) { RefreshConnectionText(); }

        /// <summary>读取失败时明确显示未知，不保留上次连接成功。</summary>
        private void RefreshConnectionText()
        {
            try { ConnectionStateText.Text = _readConnectionState?.Invoke() ?? T("未读取连接状态", "Connection state not read"); }
            catch (Exception error) { ConnectionStateText.Text = T("连接状态未知：", "Connection state unknown: ") + error.Message; }
        }

        /// <summary>显示工程数量；读取失败不使用零冒充空工程。</summary>
        private void RefreshResourceSummary()
        {
            try
            {
                var resources = _readResources?.Invoke();
                CurrentSizeText.Text = resources == null ? T("未读取", "Not read") : resources.Axes + " / " + resources.Inputs + " / " + resources.Outputs + " / " + resources.Stations;
                CapacityText.Text = resources == null ? "—" : resources.Capacity.ToString();
                UsedAxesText.Text = resources == null ? "—" : resources.Axes.ToString();
            }
            catch (Exception error)
            {
                CurrentSizeText.Text = T("配置数量读取失败：", "Could not read configuration counts: ") + error.Message;
                CapacityText.Text = UsedAxesText.Text = "—";
            }
        }

        /// <summary>请求 Host 连接；点击时执行实时准入，不靠灰按钮替代判断。</summary>
        private async void ConnectController_Click(object sender, RoutedEventArgs e)
        {
            if (!CanBeginProjectAction()) return;
            if (_connectController == null) { await RunControllerOperationAsync(null, string.Empty); return; }
            try
            {
                if (!SelectedControllerMatchesCurrent(out MotionControl.EquipmentProjects.MachineProjectCardSelection selected))
                {
                    ShowStatus(T("所选控制器与当前工程配置不同，请先检查并应用配置；本次不会连接旧后端。",
                        "The selected controller differs from the saved configuration. Review and apply the change first; the previous backend will not be connected."), false);
                    await ConfigureControllerAsync(_selectedSoftwareController, selected);
                    return;
                }
                await RunControllerOperationAsync(_connectController, T("控制器连接已完成。", "Controller connection completed."));
            }
            catch (Exception error) { ShowStatus(error.Message, true); }
        }

        /// <summary>请求 Host 安全停止并断开，完成前不展示已断开。</summary>
        private async void DisconnectController_Click(object sender, RoutedEventArgs e)
        { await RunControllerOperationAsync(_disconnectController, T("控制器已安全断开。", "Controller disconnected safely."), true); }

        /// <summary>防重复点击并显示实际操作结果；设备门禁和错误上下文仍由 Host 提供。</summary>
        private async Task RunControllerOperationAsync(Func<Task> operation, string success, bool safeDisconnect = false)
        {
            if (!CanBeginProjectAction()) return;
            if (operation == null) { ShowStatus(T("当前未接入控制器操作。", "Controller operations are not available."), true); return; }
            _busy = true;
            UpdateButtons();
            try
            {
                // 断连先走 Host 安全停止路径，不能因页面权限刚被收回而阻断收尾。
                if (safeDisconnect) OperatorPermissionCheck.Capture(OperatorIdentity, IdentityPermission.Configure);
                else OperatorPermissionCheck.Capture(OperatorIdentity, IdentityPermission.Configure, "project");
                await operation();
                ShowStatus(success, false);
            }
            catch (Exception error) { ShowStatus(error.Message, true); }
            finally { _busy = false; RefreshConnectionText(); UpdateButtons(); }
        }

        /// <summary>打开现有轴映射页，导航本身不下发运动。</summary>
        private void AxisMapping_Click(object sender, RoutedEventArgs e)
        {
            if (!CanBeginProjectAction()) return;
            if (_openAxisMapping == null) { ShowStatus(T("轴映射页面尚未接入。", "The axis mapping page is unavailable."), true); return; }
            _openAxisMapping();
        }
    }
}
