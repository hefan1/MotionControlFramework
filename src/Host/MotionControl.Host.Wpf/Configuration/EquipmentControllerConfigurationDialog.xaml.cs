using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MotionControl.EquipmentProjects;
using MotionControl.Framework.Wpf.Configuration;

namespace MotionControl.Host.Wpf.Configuration
{
    /// <summary>录入候选控制器配置，实际预检和应用由工程服务负责。</summary>
    internal partial class EquipmentControllerConfigurationDialog : Window
    {
        /// <summary>当前 Host 的实际后端和卡型选项。</summary>
        private readonly IReadOnlyDictionary<string, IReadOnlyList<MotionCardSelectionOption>> _options;
        /// <summary>从当前工程文件得到的连接后端及端口。</summary>
        private readonly HostMotionCardBackendSettings _currentBackend;
        /// <summary>当前工程的单卡声明与轴容量。</summary>
        private readonly MotionCardSettingsDocument _currentCard;
        /// <summary>界面是否使用英文。</summary>
        private readonly bool _english;

        /// <summary>表示人员选择的候选单卡，确认后仍需要预检。</summary>
        internal MachineProjectCardSelection Selection { get; private set; }
        /// <summary>软件控制器的本机 TCP 端口，实卡情况下为空。</summary>
        internal int? SoftwarePort { get; private set; }
        /// <summary>按需提供的厂商连接文件，仅由工程服务在预检中读取。</summary>
        internal string ConnectionFile { get; private set; }

        /// <summary>使用现有配置初始化选择，轴容量与实际有名称的逻辑轴数单独显示。</summary>
        internal EquipmentControllerConfigurationDialog(string language,
            IReadOnlyDictionary<string, IReadOnlyList<MotionCardSelectionOption>> options,
            HostMotionCardBackendSettings currentBackend, MotionCardSettingsDocument currentCard, int mappedAxisCount)
        {
            _options = options;
            _currentBackend = currentBackend;
            _currentCard = currentCard;
            _english = string.Equals(language, "en-US", StringComparison.OrdinalIgnoreCase);
            InitializeComponent();
            Title = Text("控制器配置", "Controller configuration");
            SummaryText.Text = string.Format(Text("当前已映射 {0} 根逻辑轴。轴通道数是控制器容量，预检将核对现有轴和 IO 映射。",
                "{0} logical axes are currently mapped. Axis channels are controller capacity. Review checks the existing axis and I/O mappings."), mappedAxisCount);
            BackendLabel.Content = Text("控制器后端 / 品牌", "Controller backend / brand");
            AxisCountLabel.Content = Text("物理轴通道容量", "Physical axis channel capacity");
            PortLabel.Content = Text("软件控制器本机端口", "Software controller local port");
            CancelButton.Content = Text("取消", "Cancel");
            ReviewButton.Content = Text("检查并预览", "Validate and review");
            ChooseConnectionButton.Content = Text("选择连接配置", "Select connection file");
            PortBox.Text = _currentBackend.Port.ToString(CultureInfo.InvariantCulture);
            foreach (string backend in options.Keys)
                BackendBox.Items.Add(new ComboBoxItem { Content = BackendDisplayName(backend), Tag = backend });
            BackendBox.SelectedItem = BackendBox.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
                string.Equals(item.Tag as string, _currentBackend.Backend, StringComparison.OrdinalIgnoreCase));
            if (BackendBox.SelectedItem == null) BackendBox.SelectedIndex = 0;
        }

        /// <summary>从选择项读取后端 ID，不使用本地化文字做配置键。</summary>
        private string ChosenBackend => (BackendBox.SelectedItem as ComboBoxItem)?.Tag as string;

        /// <summary>返回 Host 明确提供的后端及卡型能力；工程页不从对话框控件猜配置。</summary>
        internal IReadOnlyDictionary<string, IReadOnlyList<MotionCardSelectionOption>> GetAvailableControllerOptions()
        { return _options; }

        /// <summary>返回工厂本次读取的已保存单卡快照，供连接前检查选择是否已经生效。</summary>
        internal MachineProjectCardSelection GetCurrentCardSelection()
        {
            if (_currentCard?.MotionCards == null || _currentCard.MotionCards.Count != 1 || _currentCard.MotionCards[0] == null)
                throw new InvalidOperationException(Text("当前工程没有有效的单卡配置。", "The current project does not contain a valid single-card configuration."));
            return new MachineProjectCardSelection(_currentBackend.Backend, _currentCard.MotionCardVendor,
                _currentCard.MotionCardType, _currentCard.MotionCards[0].AdapterType, _currentCard.AxisCount);
        }

        /// <summary>把工程页选择的品牌、卡型及容量带入现有预检对话框，不保存配置或连接设备。</summary>
        internal void SelectControllerSelection(MachineProjectCardSelection selection)
        {
            if (selection == null) throw new ArgumentNullException(nameof(selection));
            var backend = BackendBox.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
                string.Equals(item.Tag as string, selection.Backend, StringComparison.OrdinalIgnoreCase));
            if (backend == null) throw new InvalidOperationException(Text("所选控制器后端未接入。", "The selected controller backend is unavailable."));
            BackendBox.SelectedItem = backend;
            var card = CardBox.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
            {
                var option = (MotionCardSelectionOption)item.Tag;
                return option.VendorCode == selection.Vendor && option.CardTypeCode == selection.CardType && option.AdapterType == selection.AdapterType;
            });
            if (card == null) throw new InvalidOperationException(Text("所选厂商或卡型不在当前 Host 能力中。", "The selected vendor or card type is unsupported by this host."));
            CardBox.SelectedItem = card;
            if (selection.Backend == "Virtual") SoftwareAxisCountBox.Text = selection.AxisCount.ToString(CultureInfo.InvariantCulture);
            else
            {
                var option = (MotionCardSelectionOption)card.Tag;
                if (option.SupportedAxisCounts == null || !option.SupportedAxisCounts.Contains(selection.AxisCount))
                    throw new InvalidOperationException(Text("所选轴通道数不属于该卡型支持范围。", "The selected axis capacity is not supported by this card."));
                AxisCountSelector.SelectedItem = selection.AxisCount;
            }
        }

        /// <summary>从工程页卡片进入对应类型的候选设置；只改对话框选项，不连接控制器。</summary>
        internal void SelectControllerKind(bool software)
        {
            if ((ChosenBackend == "Virtual") == software) return;
            var item = BackendBox.Items.OfType<ComboBoxItem>().FirstOrDefault(option =>
                (string.Equals(option.Tag as string, "Virtual", StringComparison.OrdinalIgnoreCase)) == software);
            if (item == null) throw new InvalidOperationException(Text("当前程序未接入所选类型的控制器。", "The selected controller type is unavailable in this host."));
            BackendBox.SelectedItem = item;
        }

        /// <summary>根据当前后端筛选真实卡型及适用参数；旧文件不会带到其他后端。</summary>
        private void Backend_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            string backend = ChosenBackend;
            if (backend == null) return;
            bool software = backend == "Virtual";
            CardLabel.Content = software ? Text("复用的卡型映射", "Existing card mapping")
                : Text("厂商卡型", "Vendor card type");
            PortPanel.Visibility = software ? Visibility.Visible : Visibility.Collapsed;
            ConnectionPanel.Visibility = software ? Visibility.Collapsed : Visibility.Visible;
            SoftwareAxisCountBox.Visibility = software ? Visibility.Visible : Visibility.Collapsed;
            AxisCountSelector.Visibility = software ? Visibility.Collapsed : Visibility.Visible;
            AxisCountLabel.Target = software ? (UIElement)SoftwareAxisCountBox : AxisCountSelector;
            ConnectionFile = null;
            CardBox.Items.Clear();
            foreach (MotionCardSelectionOption card in _options[backend])
                CardBox.Items.Add(new ComboBoxItem {
                    Content = ResourceText(card.VendorDisplayResourceKey, card.VendorCode) + " · "
                        + ResourceText(card.CardTypeDisplayResourceKey, card.CardTypeCode),
                    Tag = card
                });
            CardBox.SelectedItem = CardBox.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
            {
                var card = (MotionCardSelectionOption)item.Tag;
                return IsCurrentCard(card);
            });
            if (CardBox.SelectedItem == null) CardBox.SelectedIndex = 0;
            ErrorText.Text = string.Empty;
        }

        /// <summary>只列出厂商实际接入的轴容量，软件控制器接受 1 到 64。</summary>
        private void Card_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var card = (CardBox.SelectedItem as ComboBoxItem)?.Tag as MotionCardSelectionOption;
            if (card == null) return;
            ConnectionFile = null;
            AxisCountSelector.ItemsSource = card.SupportedAxisCounts;
            AxisCountSelector.SelectedItem = card.SupportedAxisCounts.Contains(_currentCard.AxisCount)
                ? _currentCard.AxisCount : card.DefaultAxisCount;
            SoftwareAxisCountBox.Text = (_currentCard.AxisCount >= 1 && _currentCard.AxisCount <= 64
                ? _currentCard.AxisCount : card.DefaultAxisCount).ToString(CultureInfo.InvariantCulture);
            ConnectionPathText.Text = Text("尚未选择新的连接文件", "No replacement connection file selected");
            ConnectionHint.Text = RequiresConnectionFile(card)
                ? Text("更换硬件后端或卡型时，请提供对应厂商、设备地址和实际轴/IO 通道的连接配置 JSON。",
                    "For a different hardware backend or card type, specify the connection JSON for the vendor, address and actual axis/I/O channels.")
                : Text("沿用现有连接文件。需要更改时可选择对应的厂商连接配置 JSON。",
                    "The existing connection file will be used unless you select a replacement vendor connection JSON.");
        }

        /// <summary>根据现有控制器标识检查卡型，缺少单卡定义时不会假定兼容。</summary>
        private bool IsCurrentCard(MotionCardSelectionOption card) =>
            card.VendorCode == _currentCard.MotionCardVendor && card.CardTypeCode == _currentCard.MotionCardType
            && _currentCard.MotionCards?.Count == 1 && card.AdapterType == _currentCard.MotionCards[0]?.AdapterType;

        /// <summary>换硬件后端或厂商时需要显式选择已核对的连接文件。</summary>
        private bool RequiresConnectionFile(MotionCardSelectionOption card) => ChosenBackend != "Virtual"
            && (!IsCurrentCard(card) || !string.Equals(ChosenBackend, _currentBackend.Backend, StringComparison.OrdinalIgnoreCase));

        /// <summary>选择连接文件只保存该路径；预检会读取并验证文件内容。</summary>
        private void ChooseConnection_Click(object sender, RoutedEventArgs e)
        {
            var picker = new OpenFileDialog { Filter = Text("连接配置 JSON|*.json", "Connection configuration JSON|*.json") };
            if (picker.ShowDialog(this) != true) return;
            ConnectionFile = picker.FileName;
            ConnectionPathText.Text = Path.GetFileName(ConnectionFile);
            ConnectionPathText.ToolTip = ConnectionFile;
            ErrorText.Text = string.Empty;
        }

        /// <summary>检查基本录入并返回候选；应用仍使用工程页的独占许可与重启保护。</summary>
        private void Review_Click(object sender, RoutedEventArgs e)
        {
            var card = (CardBox.SelectedItem as ComboBoxItem)?.Tag as MotionCardSelectionOption;
            if (card == null)
            {
                ErrorText.Text = Text("请选择已支持的卡型。", "Select a supported card type.");
                return;
            }
            int axisCount;
            if (ChosenBackend == "Virtual")
            {
                if (!int.TryParse(SoftwareAxisCountBox.Text, out axisCount) || axisCount < 1 || axisCount > 64
                    || !int.TryParse(PortBox.Text, out int port) || port < 1 || port > 65535)
                {
                    ErrorText.Text = Text("轴通道数须为 1 到 64，本机端口须为 1 到 65535。",
                        "Axis channels must be between 1 and 64 and the local port between 1 and 65535.");
                    return;
                }
                SoftwarePort = port;
            }
            else
            {
                if (!(AxisCountSelector.SelectedItem is int value))
                {
                    ErrorText.Text = Text("请选择卡型支持的轴通道容量。", "Select an axis channel capacity supported by the card.");
                    return;
                }
                axisCount = value;
            }
            if (RequiresConnectionFile(card) && string.IsNullOrWhiteSpace(ConnectionFile))
            {
                ErrorText.Text = Text("请选择目标控制器的连接配置 JSON。", "Select the target controller's connection JSON.");
                return;
            }
            Selection = new MachineProjectCardSelection(ChosenBackend, card.VendorCode, card.CardTypeCode, card.AdapterType, axisCount);
            DialogResult = true;
        }

        /// <summary>使用已知 Host 后端名称标识软件控制器和厂商。</summary>
        private string BackendDisplayName(string backend)
        {
            switch (backend)
            {
                case "Virtual": return Text("软件控制器", "Software controller");
                case "ZMotion": return Text("正运动网口", "ZMotion Ethernet");
                case "Leadshine": return Text("雷赛 LTDMC", "Leadshine LTDMC");
                case "GoogolGen": return Text("固高 GEN", "Googol GEN");
                default: return backend;
            }
        }

        /// <summary>复用 Host 已定义的厂商及卡型翻译，资源缺失时显示配置名称。</summary>
        private string ResourceText(string key, string fallback) => key == null ? fallback : TryFindResource(key) as string ?? fallback;

        /// <summary>对话框使用创建时的 Host 语言。</summary>
        private string Text(string chinese, string english) => _english ? english : chinese;
    }
}
