using System;
using System.Windows;
using System.Windows.Controls;

namespace MotionControl.Host.Wpf.Operation
{
    /// <summary>集中已有设备配置页面，不复制页面或改变各自的保存门禁。</summary>
    public partial class EquipmentConfigurationWorkspace : UserControl
    {
        private bool _navigationBusy;
        /// <summary>通知 Host 切换配置说明，不改变设备配置。</summary>
        public event Action SelectedPageChanged;

        /// <summary>建立页签；未注入页面时明确显示未就绪。</summary>
        public EquipmentConfigurationWorkspace()
        {
            InitializeComponent();
            SetProjectPage(null);
            SetAxisPage(null);
            SetIoPage(null);
            SetInterlockPage(null);
        }

        /// <summary>返回现有导航使用的页面标识，供关联返回定位。</summary>
        public string SelectedPage
        {
            get
            {
                if (ConfigurationTabs.SelectedItem == AxisTab) return "轴映射配置";
                if (ConfigurationTabs.SelectedItem == IoTab) return "IO映射";
                if (ConfigurationTabs.SelectedItem == InterlockTab) return "安全联锁";
                return "设备工程";
            }
        }

        /// <summary>接入当前工程页面；空值显示未就绪。</summary>
        public void SetProjectPage(UserControl page) { ProjectTab.Content = (object)page ?? Unavailable(); }
        /// <summary>接入当前控制器的轴映射页面。</summary>
        public void SetAxisPage(UserControl page) { AxisTab.Content = (object)page ?? Unavailable(); }
        /// <summary>接入当前控制器的 IO 映射页面。</summary>
        public void SetIoPage(UserControl page) { IoTab.Content = (object)page ?? Unavailable(); }
        /// <summary>接入当前设备的联锁配置页面。</summary>
        public void SetInterlockPage(UserControl page) { InterlockTab.Content = (object)page ?? Unavailable(); }

        /// <summary>工程事务期间保持当前页可见，禁止切换到其他配置页。</summary>
        public void SetNavigationBusy(bool busy)
        {
            _navigationBusy = busy;
            ProjectTab.IsEnabled = !busy || ConfigurationTabs.SelectedItem == ProjectTab;
            AxisTab.IsEnabled = !busy || ConfigurationTabs.SelectedItem == AxisTab;
            IoTab.IsEnabled = !busy || ConfigurationTabs.SelectedItem == IoTab;
            InterlockTab.IsEnabled = !busy || ConfigurationTabs.SelectedItem == InterlockTab;
        }

        /// <summary>保留旧关联入口对应的目标页面。</summary>
        public void SelectPage(string page)
        {
            if (_navigationBusy && SelectedPage != page) return;
            ConfigurationTabs.SelectedIndex = page == "轴映射配置" ? 1 : page == "IO映射" ? 2 : page == "安全联锁" ? 3 : 0;
        }

        private void ConfigurationTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ReferenceEquals(e.Source, ConfigurationTabs)) SelectedPageChanged?.Invoke();
        }

        private static TextBlock Unavailable()
        {
            var text = new TextBlock { Margin = new Thickness(18), TextWrapping = TextWrapping.Wrap };
            text.SetResourceReference(TextBlock.TextProperty, "关联页面尚未就绪");
            return text;
        }
    }
}
