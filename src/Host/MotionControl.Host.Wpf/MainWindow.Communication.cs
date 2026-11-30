using System.Windows.Controls;

namespace MotionControl.Host.Wpf
{
    public partial class MainWindow
    {
        private UserControl _communicationConfigurationPage;

        /// <summary>接入本机通讯工程参数页；页面自身不连接任何外部设备。</summary>
        internal void SetCommunicationConfigurationPage(UserControl page)
        {
            _communicationConfigurationPage = page;
            if (_currentPageResourceKey == "通讯配置") UpdatePageContent();
        }
    }
}
