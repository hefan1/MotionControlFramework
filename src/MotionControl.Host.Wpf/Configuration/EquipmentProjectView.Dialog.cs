using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace MotionControl.Host.Wpf.Configuration
{
    public partial class EquipmentProjectView
    {
        /// <summary>显示设备工程页内弹层；离开页面即取消将要执行的操作，关闭后恢复原入口焦点。</summary>
        private async Task<bool> ShowProjectDialogAsync(UserControl dialog, Task<bool> completion, Action cancel, Button focusOnClose)
        {
            ProjectDialogSlot.Content = dialog;
            ProjectDialogBackdrop.Visibility = Visibility.Visible;
            ProjectContent.IsEnabled = false;
            RoutedEventHandler cancelOnLeave = (ignored, args) => cancel();
            Unloaded += cancelOnLeave;
            try { return await completion; }
            finally
            {
                Unloaded -= cancelOnLeave;
                ProjectDialogBackdrop.Visibility = Visibility.Collapsed;
                ProjectDialogSlot.Content = null;
                ProjectContent.IsEnabled = true;
                if (IsVisible) focusOnClose.Focus();
            }
        }
    }
}
