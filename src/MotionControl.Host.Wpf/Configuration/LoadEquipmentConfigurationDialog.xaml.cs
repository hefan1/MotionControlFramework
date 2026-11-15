using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using MotionControl.EquipmentProjects;

namespace MotionControl.Host.Wpf.Configuration
{
    /// <summary>选择、检查并确认待载入的设备包；只保留通过检查的候选快照。</summary>
    internal partial class LoadEquipmentConfigurationDialog : UserControl
    {
        /// <summary>当前弹层语言。</summary>
        private readonly bool _english;
        /// <summary>按当前设备核对候选的 Host 页面回调。</summary>
        private readonly Func<string, Task<MachineProjectPreview>> _check;
        /// <summary>用相同的工程包和资格规则检查粘贴内容。</summary>
        private readonly Func<string, Task<MachineProjectPreview>> _checkText;
        /// <summary>从通过检查的候选生成只读设备规模。</summary>
        private readonly Func<MachineProjectPreview, string> _summarize;
        /// <summary>人员已经选择的本机文件路径；只在检查时读取内容。</summary>
        private string _filePath;
        /// <summary>确认时返回真，取消或切页时返回假。</summary>
        private readonly TaskCompletionSource<bool> _completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>页面等待的确认或取消结果。</summary>
        internal Task<bool> Completion => _completion.Task;
        /// <summary>只读的已检查候选；仅当人员确认后才使用。</summary>
        internal MachineProjectPreview Preview { get; private set; }

        /// <summary>创建与原型一致的选择、检查、确认步骤。</summary>
        internal LoadEquipmentConfigurationDialog(bool english, Func<string, Task<MachineProjectPreview>> check,
            Func<string, Task<MachineProjectPreview>> checkText,
            Func<MachineProjectPreview, string> summarize)
        {
            InitializeComponent();
            _english = english;
            _check = check;
            _checkText = checkText;
            _summarize = summarize;
            Heading.Text = T("载入配置到新建设备", "Load configuration into the new equipment");
            HintText.Text = T("选择与当前设备标识相同的 JSON 配置。检查后可预览轴、IO、工位和任务数量。",
                "Choose a JSON configuration with the same equipment ID. Check it to preview the axis, IO, station and task counts.");
            FileLabel.Text = T("本机设备配置文件", "Local equipment configuration file");
            ChooseFileButton.Content = T("选择文件", "Choose file");
            SelectedFileText.Text = T("未选择任何文件", "No file chosen");
            StatusText.Text = T("尚未选择文件。", "No file selected.");
            PasteConfigExpander.Header = T("粘贴设备配置", "Paste equipment configuration");
            ConfigTextLabel.Text = T("设备配置 JSON", "Equipment configuration JSON");
            CancelButton.Content = T("取消", "Cancel");
            CheckButton.Content = T("检查配置", "Check configuration");
            Loaded += (sender, e) => ChooseFileButton.Focus();
        }

        /// <summary>使用本机文件选择器，取消选择时保留先前选择。</summary>
        private void ChooseFile_Click(object sender, RoutedEventArgs e)
        {
            var picker = new OpenFileDialog
            {
                Filter = T("设备工程包|*.mcpkg.json|JSON 文件|*.json", "Equipment project|*.mcpkg.json|JSON files|*.json"),
                CheckFileExists = true
            };
            if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
            _filePath = picker.FileName;
            ConfigTextBox.Clear();
            SelectedFileText.Text = Path.GetFileName(_filePath);
            SelectedFileText.ToolTip = _filePath;
            ShowStatus(T("已选择文件，点击“检查配置”核对。", "File selected. Choose Check configuration to review it."), false);
        }

        /// <summary>预检阶段不写入文件；完成预检后让人员单独确认同一候选。</summary>
        private async void Check_Click(object sender, RoutedEventArgs e)
        {
            if (Completion.IsCompleted) return;
            if (Preview != null) { _completion.TrySetResult(true); return; }
            string pastedText = ConfigTextBox.Text;
            bool hasPastedText = !string.IsNullOrWhiteSpace(pastedText);
            if (!hasPastedText && string.IsNullOrEmpty(_filePath))
            {
                ShowStatus(T("配置检查未通过：配置内容为空。", "Configuration check failed: no content provided."), true);
                return;
            }
            ConfigTextBox.IsEnabled = ChooseFileButton.IsEnabled = CheckButton.IsEnabled = false;
            ShowStatus(T("正在检查配置…", "Checking configuration…"), false);
            try
            {
                MachineProjectPreview preview = hasPastedText ? await _checkText(pastedText) : await _check(_filePath);
                if (Completion.IsCompleted) return;
                HintText.Text = _summarize(preview);
                Preview = preview;
                Heading.Text = T("载入设备配置", "Load equipment configuration");
                FileSelectionPanel.Visibility = Visibility.Collapsed;
                CheckButton.Content = T("载入配置", "Load configuration");
            }
            catch (Exception error)
            {
                if (!Completion.IsCompleted)
                    ShowStatus(T("配置检查未通过：", "Configuration check failed: ") + error.Message, true);
            }
            finally
            {
                ConfigTextBox.IsEnabled = ChooseFileButton.IsEnabled = CheckButton.IsEnabled = true;
                if (!Completion.IsCompleted) CheckButton.Focus();
            }
        }

        /// <summary>拒绝原因保留在选文件页面，用户可换文件再查。</summary>
        private void ShowStatus(string message, bool error)
        {
            StatusText.Text = message;
            StatusText.Foreground = error ? Brushes.Firebrick : new SolidColorBrush(Color.FromRgb(64, 83, 106));
        }

        /// <summary>关闭弹层，作废未确认的候选。</summary>
        internal void Cancel() { _completion.TrySetResult(false); }

        /// <summary>响应取消按钮。</summary>
        private void Cancel_Click(object sender, RoutedEventArgs e) { Cancel(); }

        /// <summary>支持 Esc 取消，按钮仍按默认键盘方式操作。</summary>
        private void Dialog_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Cancel();
        }

        /// <summary>返回当前语言文案。</summary>
        private string T(string chinese, string english) { return _english ? english : chinese; }
    }
}
