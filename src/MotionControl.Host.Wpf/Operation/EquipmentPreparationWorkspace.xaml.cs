using System;
using System.Windows;
using System.Windows.Controls;

namespace MotionControl.Host.Wpf.Operation
{
    /// <summary>同一入口查看准备状态和编辑准备配置，页面均复用原有实例。</summary>
    public partial class EquipmentPreparationWorkspace : UserControl
    {
        private Action _showConfiguration;

        public EquipmentPreparationWorkspace(UserControl runPage)
        {
            InitializeComponent();
            RunTab.Content = runPage;
            SetConfiguration(null, null);
        }

        /// <summary>由任务配置工作区提供同一个准备编辑器和重新核对来源的入口。</summary>
        public void SetConfiguration(UserControl editor, Action showConfiguration)
        {
            _showConfiguration = showConfiguration;
            if (editor == null)
            {
                var message = new TextBlock { Margin = new Thickness(18), TextWrapping = TextWrapping.Wrap };
                message.SetResourceReference(TextBlock.TextProperty, "关联页面尚未就绪");
                ConfigurationTab.Content = message;
            }
            else ConfigurationTab.Content = editor;
            if (PreparationWorkspaceTabs.SelectedIndex == 1) _showConfiguration?.Invoke();
        }

        public void ShowRun() { PreparationWorkspaceTabs.SelectedIndex = 0; }
        public void ShowConfiguration() { PreparationWorkspaceTabs.SelectedIndex = 1; }

        private void WorkspaceLoaded(object sender, RoutedEventArgs e)
        {
            if (PreparationWorkspaceTabs.SelectedIndex == 1) _showConfiguration?.Invoke();
        }

        private void TabChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ReferenceEquals(e.Source, PreparationWorkspaceTabs) && PreparationWorkspaceTabs.SelectedIndex == 1)
                _showConfiguration?.Invoke();
        }
    }
}
