using System.Windows;
using System.Windows.Controls;

namespace MotionControl.Host.Wpf.Operation
{
    /// <summary>在一个入口承载原有轴和 IO 监控，不创建连接或改变设备操作。</summary>
    public partial class AxisIoMonitorView : UserControl
    {
        public AxisIoMonitorView()
        {
            InitializeComponent();
            SetAxisPage(null);
            SetIoPage(null);
        }

        /// <summary>连接变化时替换对应页面，保留另一页及当前页签。</summary>
        public void SetAxisPage(UserControl page) { AxisTab.Content = (object)page ?? CreateUnavailableText(); }
        public void SetIoPage(UserControl page) { IoTab.Content = (object)page ?? CreateUnavailableText(); }
        public void SelectAxis() { AxisIoTabs.SelectedIndex = 0; }
        public void SelectIo() { AxisIoTabs.SelectedIndex = 1; }

        private static TextBlock CreateUnavailableText()
        {
            var text = new TextBlock { Margin = new Thickness(18), TextWrapping = TextWrapping.Wrap };
            text.SetResourceReference(TextBlock.TextProperty, "关联页面尚未就绪");
            return text;
        }
    }
}
