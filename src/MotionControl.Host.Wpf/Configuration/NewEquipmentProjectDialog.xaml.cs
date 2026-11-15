using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MotionControl.EquipmentProjects;

namespace MotionControl.Host.Wpf.Configuration
{
    /// <summary>采集新工程的规模与独立存储目录；本窗口不连接设备或写入配置。</summary>
    internal partial class NewEquipmentProjectDialog : UserControl
    {
        /// <summary>本次对话框使用的语言。</summary>
        private readonly bool _english;
        /// <summary>Host 提供当前工程隔离和启动参数限制；确认前调用，失败保留本窗口输入。</summary>
        private readonly Action<string> _validateDestination;
        /// <summary>本机设备工程的存放目录，使用设备标识定位各个独立工程。</summary>
        private readonly string _projectsDirectory;
        /// <summary>完成时由设备工程页移除弹层；未通过验证时保持等待。</summary>
        private readonly TaskCompletionSource<bool> _completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>确认返回真，取消或离开本页返回假。</summary>
        internal Task<bool> Completion => _completion.Task;
        /// <summary>人员确认的工程规模；只有确认成功后可读取。</summary>
        internal MachineProjectCreationSettings Settings { get; private set; }
        /// <summary>由确认的设备标识生成且不存在的配置根目录。</summary>
        internal string DestinationRoot { get; private set; }

        /// <summary>以通用软件控制器创建离线工程，默认规模只供编辑，不生成工艺动作。</summary>
        internal NewEquipmentProjectDialog(string language, Action<string> validateDestination, string projectsDirectory)
        {
            InitializeComponent();
            _english = string.Equals(language, "en-US", StringComparison.OrdinalIgnoreCase);
            _validateDestination = validateDestination;
            _projectsDirectory = projectsDirectory;
            Heading.Text = T("新建设备", "New equipment");
            HintText.Text = T("填写设备和通道数量，创建后进入设备配置。", "Enter the equipment and channel quantities to create the equipment.");
            IdLabel.Content = T("设备标识", "Equipment ID");
            NameLabel.Content = T("设备名称", "Equipment name");
            UsedLabel.Content = T("轴数", "Axes");
            InputLabel.Content = T("输入 DI 数", "Digital inputs");
            OutputLabel.Content = T("输出 DO 数", "Digital outputs");
            StationLabel.Content = T("工位数", "Stations");
            CancelButton.Content = T("取消", "Cancel");
            CreateButton.Content = T("确认", "Confirm");
            Loaded += (sender, e) => IdBox.Focus();
        }

        /// <summary>检查可编辑字段，完整工程校验仍由创建服务在写盘前执行。</summary>
        private void Create_Click(object sender, RoutedEventArgs e)
        {
            if (Completion.IsCompleted) return;
            try
            {
                string equipmentId = MachineProjectCreationService.ValidateEquipmentId(IdBox.Text);
                if (string.IsNullOrWhiteSpace(NameBox.Text)) throw new ArgumentException(T("请填写设备名称。", "Enter an equipment name."));
                string machineName = NameBox.Text.Trim();
                if (machineName.Length > 80 || machineName.Any(char.IsControl))
                    throw new ArgumentException(T("设备名称须为 1 至 80 个字符，不能包含换行或控制字符。", "The equipment name must contain 1 to 80 characters without line breaks or control characters."));
                int usedAxisCount = ReadCount(UsedBox, 0, MachineProjectCreationSettings.MaximumPhysicalAxisCount, UsedLabel);
                var settings = new MachineProjectCreationSettings
                {
                    EquipmentId = equipmentId,
                    MachineName = machineName,
                    // 软件控制器使用可选标准容量，逻辑轴数量始终取人员填写值。
                    PhysicalAxisCount = usedAxisCount > 32 ? 64 : 32,
                    UsedAxisCount = usedAxisCount,
                    DigitalInputCount = ReadCount(InputBox, 0, 512, InputLabel),
                    DigitalOutputCount = ReadCount(OutputBox, 0, 512, OutputLabel),
                    StationCount = ReadCount(StationBox, 1, 64, StationLabel)
                };
                string destinationRoot = Path.Combine(_projectsDirectory, equipmentId);
                if (Directory.Exists(destinationRoot) || File.Exists(destinationRoot))
                    throw new ArgumentException(T("设备标识已存在，请更换设备标识。", "This equipment ID already exists. Enter a different ID."));
                _validateDestination?.Invoke(destinationRoot);
                DestinationRoot = destinationRoot;
                Settings = settings;
                _completion.TrySetResult(true);
            }
            catch (Exception error)
            {
                ErrorText.Text = error.Message;
                ErrorText.Visibility = Visibility.Visible;
            }
        }

        /// <summary>关闭弹层，不生成工程设置。</summary>
        internal void Cancel() { _completion.TrySetResult(false); }

        /// <summary>响应取消按钮。</summary>
        private void Cancel_Click(object sender, RoutedEventArgs e) { Cancel(); }

        /// <summary>保留 Esc 取消和文本框回车确认，按钮仍按自身键盘行为触发。</summary>
        private void Dialog_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Cancel();
            }
            else if (e.Key == Key.Enter && e.OriginalSource is TextBox)
            {
                e.Handled = true;
                Create_Click(sender, e);
            }
        }

        /// <summary>读取整数并显示对应字段的有效范围，不用错误输入的默认值创建工程。</summary>
        private int ReadCount(TextBox box, int minimum, int maximum, Label label)
        {
            if (!int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value < minimum || value > maximum)
                throw new ArgumentException(label.Content + T("：请输入整数 ", ": enter an integer ") + minimum + "–" + maximum);
            return value;
        }

        /// <summary>返回当前对话框语言的文字。</summary>
        private string T(string chinese, string english) { return _english ? english : chinese; }
    }
}
