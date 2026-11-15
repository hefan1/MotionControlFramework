using System;
using System.Threading.Tasks;
using System.Windows;

namespace MotionControl.Host.Wpf.Configuration
{
    /// <summary>设备工程内的控制器候选配置，复用工程预检、差异显示和实际应用门禁。</summary>
    public partial class EquipmentProjectView
    {
        /// <summary>当前 Host 提供真实支持项和已保存的当前设定。</summary>
        private Func<EquipmentControllerConfigurationDialog> _controllerDialogFactory;

        /// <summary>由正式 Host 注册控制器设置入口，未组合此能力时不显示按钮。</summary>
        internal void SetControllerDialogFactory(Func<EquipmentControllerConfigurationDialog> factory)
        {
            _controllerDialogFactory = factory;
            ControllerButton.Visibility = factory == null ? Visibility.Collapsed : Visibility.Visible;
            UpdateButtons();
        }

        /// <summary>获取人员明确选择的后端和卡型，在后台预检后显示候选配置。</summary>
        private async void Controller_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _restartRequired || _controllerDialogFactory == null) return;
            try
            {
                var dialog = _controllerDialogFactory();
                dialog.Owner = Window.GetWindow(this);
                if (dialog.ShowDialog() != true) return;
                var selection = dialog.Selection;
                int? port = dialog.SoftwarePort;
                string connectionFile = dialog.ConnectionFile;
                _preview = null;
                _busy = true;
                UpdateButtons();
                DetailsTabs.SelectedItem = PreviewTab;
                PreviewSummary.Text = T("正在检查控制器配置…", "Checking controller configuration…");
                _preview = await Task.Run(() => _service.PreviewControllerChange(selection, port, connectionFile));
                RenderPreview();
                ShowStatus(T("控制器配置已预检。请核对差异，应用前需安全断开控制器。",
                    "Controller configuration validated. Review the differences and safely disconnect before applying."), false);
            }
            catch (Exception error)
            {
                if (_busy) PreviewSummary.Text = T("未取得有效的控制器预览。", "No valid controller preview.");
                ShowStatus(T("控制器配置检查失败：", "Controller configuration validation failed: ") + error.Message, true);
            }
            finally
            {
                _busy = false;
                UpdateButtons();
            }
        }
    }
}
