using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MotionControl.EquipmentProjects;

namespace MotionControl.Host.Wpf.Configuration
{
    /// <summary>采集新工程的规模与独立存储目录；本窗口不连接设备或写入配置。</summary>
    internal partial class NewEquipmentProjectDialog : Window
    {
        /// <summary>本次对话框使用的语言。</summary>
        private readonly bool _english;
        /// <summary>Host 提供当前工程隔离和启动参数限制；确认前调用，失败保留本窗口输入。</summary>
        private readonly Action<string> _validateDestination;
        /// <summary>人员确认的工程规模；只有确认成功后可读取。</summary>
        internal MachineProjectCreationSettings Settings { get; private set; }
        /// <summary>人员指定且不存在的配置根目录。</summary>
        internal string DestinationRoot { get; private set; }

        /// <summary>以通用软件控制器创建离线工程，默认规模只供编辑，不生成工艺动作。</summary>
        internal NewEquipmentProjectDialog(string language, Action<string> validateDestination = null)
        {
            InitializeComponent();
            _english = string.Equals(language, "en-US", StringComparison.OrdinalIgnoreCase);
            _validateDestination = validateDestination;
            Title = T("新建设备", "New equipment");
            HintText.Text = T("填写设备规模，创建独立工程。当前工程和现场记录保留。", "Create a separate project with the required equipment size. The current project and its records are retained.");
            NameLabel.Content = T("设备名称", "Equipment name");
            DirectoryLabel.Content = T("新工程目录", "New project directory");
            CapacityLabel.Content = T("控制器轴通道容量", "Controller axis capacity");
            UsedLabel.Content = T("设备使用轴数", "Axes used by equipment");
            InputLabel.Content = T("输入 DI 数", "Digital inputs");
            OutputLabel.Content = T("输出 DO 数", "Digital outputs");
            StationLabel.Content = T("工位数", "Stations");
            PortLabel.Content = T("软件控制器端口", "Software controller port");
            CancelButton.Content = T("取消", "Cancel");
            CreateButton.Content = T("创建设备工程", "Create equipment project");
            ControllerHint.Text = T("先创建软件控制器工程。轴参数、安全输入和工位任务由你配置，完成前不能运行；实物卡可在设备工程中另行配置。", "Start with a software controller project. Configure axis parameters, safety inputs and station tasks before running. Hardware controllers can be configured separately in Equipment Project.");
            DirectoryBox.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "Equipment-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
        }

        /// <summary>检查可编辑字段，完整工程校验仍由创建服务在写盘前执行。</summary>
        private void Create_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(NameBox.Text)) throw new ArgumentException(T("请填写设备名称。", "Enter an equipment name."));
                string machineName = NameBox.Text.Trim();
                if (machineName.Length > 80 || machineName.Any(char.IsControl))
                    throw new ArgumentException(T("设备名称须为 1 至 80 个字符，不能包含换行或控制字符。", "The equipment name must contain 1 to 80 characters without line breaks or control characters."));
                DestinationRoot = DirectoryBox.Text.Trim();
                Settings = new MachineProjectCreationSettings
                {
                    MachineName = machineName,
                    PhysicalAxisCount = ReadCount(CapacityBox, 1, 64, CapacityLabel),
                    UsedAxisCount = ReadCount(UsedBox, 0, 64, UsedLabel),
                    DigitalInputCount = ReadCount(InputBox, 0, 4096, InputLabel),
                    DigitalOutputCount = ReadCount(OutputBox, 0, 4096, OutputLabel),
                    StationCount = ReadCount(StationBox, 0, 128, StationLabel),
                    SoftwarePort = ReadCount(PortBox, 1, 65535, PortLabel)
                };
                if (Settings.UsedAxisCount > Settings.PhysicalAxisCount) throw new ArgumentException(T("设备使用轴数不能超过控制器容量。", "Used axes cannot exceed controller capacity."));
                if (DestinationRoot.Length < 3 || !char.IsLetter(DestinationRoot[0]) || DestinationRoot[1] != ':'
                    || DestinationRoot[2] != Path.DirectorySeparatorChar && DestinationRoot[2] != Path.AltDirectorySeparatorChar)
                    throw new ArgumentException(T("请填写新工程的本机绝对目录。", "Enter an absolute local directory for the new project."));
                DestinationRoot = Path.GetFullPath(DestinationRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (Directory.Exists(DestinationRoot) || File.Exists(DestinationRoot)) throw new ArgumentException(T("目录已存在，请指定新目录。", "The destination exists. Choose a new directory."));
                string parent = Path.GetDirectoryName(DestinationRoot);
                if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent))
                    throw new ArgumentException(T("新工程的父目录不存在，请选择已有目录下的新文件夹。", "The parent directory does not exist. Choose a new folder under an existing directory."));
                _validateDestination?.Invoke(DestinationRoot);
                DialogResult = true;
            }
            catch (Exception error) { ErrorText.Text = error.Message; }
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
