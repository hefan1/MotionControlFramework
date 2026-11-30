using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace MotionControl.Host.Wpf.Operation
{
    /// <summary>当前设备已保存运行事件的只读视图；不会查询或控制运动卡。</summary>
    public partial class RuntimeLogView : UserControl
    {
        private string _machineDirectory;
        private IReadOnlyList<RuntimeLogEntry> _entries = Array.Empty<RuntimeLogEntry>();
        private int _refreshVersion;

        public RuntimeLogView()
        {
            InitializeComponent();
        }

        /// <summary>Host 在设备工程确定后绑定当前设备目录；切换设备会使旧查询结果失效。</summary>
        public void SetMachineDirectory(string machineDirectory)
        {
            _machineDirectory = machineDirectory;
            _refreshVersion++;
            _entries = Array.Empty<RuntimeLogEntry>();
            ApplyFilter();
            if (IsLoaded) _ = RefreshAsync();
        }

        private void View_Loaded(object sender, RoutedEventArgs e)
        {
            _ = RefreshAsync();
        }

        private void Refresh_Click(object sender, RoutedEventArgs e)
        {
            _ = RefreshAsync();
        }

        private async Task RefreshAsync()
        {
            int version = ++_refreshVersion;
            if (string.IsNullOrWhiteSpace(_machineDirectory))
            {
                StatusText.Text = "尚未指定当前设备工程，无法读取运行日志。";
                ErrorText.Visibility = Visibility.Collapsed;
                return;
            }
            StatusText.Text = "正在读取当前设备已保存的运行事件…";
            ErrorText.Visibility = Visibility.Collapsed;
            RuntimeLogReadResult result;
            try
            {
                string directory = _machineDirectory;
                result = await Task.Run(() => RuntimeLogReader.Read(directory));
            }
            catch (Exception error)
            {
                if (version != _refreshVersion) return;
                _entries = Array.Empty<RuntimeLogEntry>();
                ApplyFilter();
                StatusText.Text = "运行日志读取失败，不能当作没有事件。";
                ErrorText.Text = error.Message;
                ErrorText.Visibility = Visibility.Visible;
                return;
            }
            if (version != _refreshVersion) return;
            _entries = result.Entries;
            ApplyFilter();
            StatusText.Text = result.Truncated
                ? "仅显示当前设备最近 1000 条已保存的整机状态和报警事件；部分旧文件或记录未读取。任务步骤尚未接入运行日志。"
                : "显示当前设备已保存的整机状态和报警事件；任务步骤尚未接入运行日志。";
            if (result.Errors.Count > 0)
            {
                ErrorText.Text = "部分日志读取失败，显示可能不完整：" + string.Join("；", result.Errors.Take(3))
                    + (result.Errors.Count > 3 ? "；另有 " + (result.Errors.Count - 3) + " 处错误。" : "");
                ErrorText.Visibility = Visibility.Visible;
            }
        }

        private void Filter_Changed(object sender, EventArgs e)
        {
            if (LogGrid == null || CountText == null) return;
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            if (LogGrid == null || LevelFilter == null || SearchBox == null) return;
            string level = (LevelFilter.SelectedItem as ComboBoxItem)?.Content as string;
            string search = SearchBox.Text?.Trim();
            var rows = _entries.Where(item => (string.IsNullOrEmpty(level) || level == "全部级别" || item.Level == level)
                && (string.IsNullOrEmpty(search) || item.Time.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0
                    || item.Level.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0
                    || item.Source.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0
                    || item.Content.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
            LogGrid.ItemsSource = rows;
            CountText.Text = "显示 " + rows.Count + " / " + _entries.Count;
            EmptyText.Text = _entries.Count == 0 ? "暂无已保存的运行事件" : "当前筛选无匹配事件";
            EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
