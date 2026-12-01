using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MotionControl.EquipmentProjects.Communications;
using MotionControl.Communications;

namespace MotionControl.EquipmentProjects.Wpf.Communications
{
    /// <summary>通讯配置和联机操作页面；协议执行由独立通讯运行时负责。</summary>
    public partial class CommunicationConfigurationView : UserControl
    {
        private readonly ICommunicationConfigurationWorkspace _workspace;
        private MachineCommunicationConfiguration _draft;
        private CommunicationConnectionConfiguration _selectedConnection;
        private CommunicationTemplateConfiguration _selectedTemplate;
        private bool _loadingFields;
        private bool _dirty;
        private bool _saving;

        public bool HasUnsavedChanges => _dirty;

        /// <summary>退出时要求明确放弃未保存的通讯参数；退出失败仍保留当前草稿。</summary>
        public bool ConfirmClose()
        {
            if (_saving)
            {
                MessageBox.Show("通讯配置正在保存，请等待结果后关闭。", "通讯配置",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }
            return !_dirty || MessageBox.Show("通讯配置有未保存的修改，放弃修改并关闭软件吗？",
                "通讯配置未保存", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) == MessageBoxResult.Yes;
        }

        public CommunicationConfigurationView(ICommunicationConfigurationWorkspace workspace)
            : this(workspace, null) { }

        public CommunicationConfigurationView(ICommunicationConfigurationWorkspace workspace, CommunicationRuntime runtime)
        {
            _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
            _communicationRuntime = runtime;
            InitializeComponent();
            InitializeRuntimeFeedback();
            foreach (TextBox field in new[] { NameBox, HostBox, PortBox, PortNameBox, BaudRateBox,
                DataBitsBox, ParityBox, StopBitsBox, UnitIdBox, CustomTypeBox, EndpointBox,
                DescriptionBox, RequestBox, ResponseBox, TimeoutBox })
                field.TextChanged += (_, __) => MarkDirty();
            foreach (ComboBox field in new[] { LocalPeerBox, TemplateConnectionBox, TextEncodingBox, TextTerminatorBox })
                field.SelectionChanged += (_, __) => { if (!_loadingFields) { MarkDirty(); ShowTransportFields(); } };
            RoleBox.SelectionChanged += (_, __) =>
            {
                if (_loadingFields || _selectedConnection == null) return;
                MarkDirty();
                RefreshPeerChoices();
                ShowTransportFields();
            };
        }

        private void View_Loaded(object sender, RoutedEventArgs e)
        {
            RefreshAccess();
            if (_draft == null) ReadWorkspace();
        }

        private string RefreshAccess()
        {
            string issue;
            try { issue = _workspace.GetEditBlockReason(); }
            catch (Exception error) { issue = "工程权限或设备状态无法确认：" + error.Message; }
            if (_draft == null && string.IsNullOrWhiteSpace(issue)) issue = "设备通讯配置尚未读取。";
            bool editable = string.IsNullOrWhiteSpace(issue) && !_saving;
            foreach (Button button in _addConnectionButtons) button.IsEnabled = editable;
            AddTemplateButton.IsEnabled = editable && GetSelectedTemplateOwner() != null;
            AddTemplateButton.Visibility = GetSelectedTemplateOwner() == null
                ? Visibility.Collapsed : Visibility.Visible;
            DeleteButton.IsEnabled = editable && (_selectedConnection != null || _selectedTemplate != null);
            SaveButton.IsEnabled = editable;
            DirtyText.Text = _saving ? "正在保存配置" : _dirty ? "有未保存修改" : "配置对象与报文模板";
            EditorFields.IsEnabled = editable;
            DiscardButton.IsEnabled = !_saving;
            CommunicationTreePanel.IsEnabled = !_saving;
            SaveButton.ToolTip = editable ? "重新校验并保存工程参数" : issue;
            if (_saving) StatusText.Text = "通讯配置正在保存，请等待结果。";
            else if (!editable) StatusText.Text = issue;
            RefreshRuntimeFeedback();
            return issue;
        }

        private void ReadWorkspace()
        {
            _configurationReadVersion++;
            _communicationRuntime?.InvalidateAll("已重新读取通讯配置，请按当前参数重新连接。");
            _feedbackConnectionId = null;
            RuntimeResultText.Text = string.Empty;
            try
            {
                _draft = _workspace.Load() ?? throw new InvalidOperationException("配置工作区没有返回设备通讯资料。");
                _selectedConnection = _draft.Connections.FirstOrDefault();
                _selectedTemplate = null;
                _dirty = false;
                RefreshLists();
                ShowEditor();
                ErrorText.Visibility = Visibility.Collapsed;
                StatusText.Text = "当前配置版本 R" + _draft.Revision + "；连接 " + _draft.Connections.Count
                    + " 项，模板 " + _draft.Templates.Count + " 项。请按需独立连接。";
                RefreshAccess();
            }
            catch (Exception error)
            {
                _draft = null;
                _selectedConnection = null;
                _selectedTemplate = null;
                RefreshLists();
                ShowEditor();
                StatusText.Text = "设备通讯配置未读取；文件未被重置。";
                ShowError("读取设备通讯配置失败：" + error.Message);
                RefreshAccess();
            }
        }

        private void ShowEditor()
        {
            _loadingFields = true;
            try
            {
                bool connection = _selectedConnection != null;
                bool template = _selectedTemplate != null;
                EmptySelectionText.Visibility = connection || template ? Visibility.Collapsed : Visibility.Visible;
                EditorFields.Visibility = connection || template ? Visibility.Visible : Visibility.Collapsed;
                ConnectionFields.Visibility = connection ? Visibility.Visible : Visibility.Collapsed;
                TemplateFields.Visibility = template ? Visibility.Visible : Visibility.Collapsed;
                TransportField.Visibility = connection ? Visibility.Visible : Visibility.Collapsed;
                TemplateConnectionField.Visibility = template ? Visibility.Visible : Visibility.Collapsed;
                ConnectionSectionHeading.Visibility = connection ? Visibility.Visible : Visibility.Collapsed;
                TemplateSectionHeading.Visibility = template ? Visibility.Visible : Visibility.Collapsed;
                DeleteButton.IsEnabled = connection || template;
                if (connection)
                {
                    var item = _selectedConnection;
                    EditorHeading.Text = item.Name;
                    EditorSubtitleText.Text = TransportName(item.Transport);
                    IdBox.Text = "ID: " + item.Id;
                    DeleteButton.Content = "删除连接";
                    NameBox.Text = item.Name;
                    SelectTag(TransportBox, item.Transport);
                    HostBox.Text = item.Host ?? string.Empty;
                    PortBox.Text = Number(item.Port);
                    PortNameBox.Text = item.PortName ?? string.Empty;
                    BaudRateBox.Text = Number(item.BaudRate);
                    DataBitsBox.Text = Number(item.DataBits);
                    ParityBox.Text = item.Parity ?? string.Empty;
                    StopBitsBox.Text = Number(item.StopBits);
                    SelectTag(RoleBox, item.Role);
                    UnitIdBox.Text = Number(item.UnitId);
                    CustomTypeBox.Text = item.CustomType ?? string.Empty;
                    EndpointBox.Text = item.Endpoint ?? string.Empty;
                    DescriptionBox.Text = item.Description ?? string.Empty;
                    TimeoutBox.Text = item.TimeoutMilliseconds.ToString();
                    SelectTag(TextEncodingBox, item.TextEncoding);
                    SelectTag(TextTerminatorBox, item.TextTerminator == "\n" ? "lf" : item.TextTerminator == "\r" ? "cr" : "crlf");
                    PopulatePeerChoices(item);
                    ConnectionCapabilityText.Text = CommunicationRuntime.GetUnsupportedReason(item)
                        ?? (item.Transport == "modbus-tcp" || item.Transport == "modbus-rtu"
                            ? "支持标准 Modbus 客户端读取和写入，功能码 1、2、3、4、5、6、15、16。"
                            : "按终止符收发完整文本报文；连接、断开和实际反馈见下方联机区。");
                }
                if (template)
                {
                    var item = _selectedTemplate;
                    EditorHeading.Text = item.Name;
                    EditorSubtitleText.Text = "报文模板";
                    IdBox.Text = "ID: " + item.Id;
                    DeleteButton.Content = "删除模板";
                    NameBox.Text = item.Name;
                    PopulateTemplateConnections(item.ConnectionId);
                    RequestBox.Text = item.Request ?? string.Empty;
                    ResponseBox.Text = item.Response ?? string.Empty;
                }
                ShowTransportFields();
            }
            finally { _loadingFields = false; }
            RefreshAccess();
        }

        private void PopulatePeerChoices(CommunicationConnectionConfiguration item, string transport = null,
            string selectedOverride = null)
        {
            string selected = selectedOverride ?? item.LocalPeerId;
            transport = transport ?? item.Transport;
            LocalPeerBox.Items.Clear();
            LocalPeerBox.Items.Add(new ComboBoxItem { Content = "外部软件或设备", Tag = "" });
            foreach (var peer in _draft.Connections.Where(peer => peer.Id != item.Id
                && (transport == "tcp-client" && peer.Transport == "tcp-server"
                    || (transport == "modbus-tcp" || transport == "modbus-rtu")
                        && peer.Transport == transport && peer.Role == "server")))
                LocalPeerBox.Items.Add(new ComboBoxItem { Content = peer.Name + " [" + peer.Id + "]", Tag = peer.Id });
            if (!string.IsNullOrWhiteSpace(selected)
                && !LocalPeerBox.Items.Cast<ComboBoxItem>().Any(choice => string.Equals(choice.Tag as string,
                    selected, StringComparison.OrdinalIgnoreCase)))
                LocalPeerBox.Items.Add(new ComboBoxItem { Content = "待核对 · " + selected, Tag = selected });
            LocalPeerBox.SelectedValue = selected ?? "";
        }

        private void RefreshPeerChoices()
        {
            string selected = LocalPeerBox.SelectedValue as string;
            bool wasLoading = _loadingFields;
            _loadingFields = true;
            try { PopulatePeerChoices(_selectedConnection, (TransportBox.SelectedItem as ComboBoxItem)?.Tag as string, selected); }
            finally { _loadingFields = wasLoading; }
        }

        private void PopulateTemplateConnections(string selectedId)
        {
            TemplateConnectionBox.Items.Clear();
            TemplateConnectionBox.Items.Add(new ComboBoxItem { Content = "请选择连接", Tag = "" });
            foreach (var connection in _draft.Connections.Where(item => item.Transport != "modbus-tcp" && item.Transport != "modbus-rtu"))
                TemplateConnectionBox.Items.Add(new ComboBoxItem
                {
                    Content = connection.Name + " · " + connection.Transport + " [" + connection.Id + "]", Tag = connection.Id
                });
            if (!string.IsNullOrWhiteSpace(selectedId)
                && !TemplateConnectionBox.Items.Cast<ComboBoxItem>().Any(choice => string.Equals(choice.Tag as string,
                    selectedId, StringComparison.OrdinalIgnoreCase)))
                TemplateConnectionBox.Items.Add(new ComboBoxItem { Content = "待核对 · " + selectedId, Tag = selectedId });
            TemplateConnectionBox.SelectedValue = selectedId ?? "";
        }

        private static void SelectTag(ComboBox box, string value)
        {
            box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(item => string.Equals(item.Tag as string,
                value, StringComparison.Ordinal));
        }

        private static string Number(int? value) => value?.ToString() ?? string.Empty;

        private void Transport_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_loadingFields && _selectedConnection != null)
            {
                string transport = (TransportBox.SelectedItem as ComboBoxItem)?.Tag as string;
                if (transport == "modbus-tcp" || transport == "modbus-rtu")
                {
                    if (RoleBox.SelectedItem == null) SelectTag(RoleBox, "client");
                    if (string.IsNullOrWhiteSpace(UnitIdBox.Text)) UnitIdBox.Text = "1";
                }
                MarkDirty();
                RefreshPeerChoices();
            }
            ShowTransportFields();
        }

        private void ShowTransportFields()
        {
            if (TransportBox == null || TcpFields == null) return;
            string transport = (TransportBox.SelectedItem as ComboBoxItem)?.Tag as string;
            bool modbus = transport == "modbus-tcp" || transport == "modbus-rtu";
            TcpFields.Visibility = transport == "tcp-client" || transport == "tcp-server" || transport == "modbus-tcp"
                ? Visibility.Visible : Visibility.Collapsed;
            SerialFields.Visibility = transport == "serial" || transport == "modbus-rtu"
                ? Visibility.Visible : Visibility.Collapsed;
            ModbusFields.Visibility = modbus ? Visibility.Visible : Visibility.Collapsed;
            TextEncodingField.Visibility = modbus ? Visibility.Collapsed : Visibility.Visible;
            TextTerminatorField.Visibility = modbus ? Visibility.Collapsed : Visibility.Visible;
            CustomFields.Visibility = transport == "custom" ? Visibility.Visible : Visibility.Collapsed;
            string role = (RoleBox.SelectedItem as ComboBoxItem)?.Tag as string;
            PeerFields.Visibility = transport == "tcp-client" || modbus && role == "client"
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private bool TryCaptureEditor()
        {
            if (_draft == null || _selectedConnection == null && _selectedTemplate == null) return true;
            // 查看或切换对象不应把未编辑的 null 参数变为空字符串。
            // 运行时按已保存快照复核；无修改时必须保留原连接，避免把界面格式化误报为工程变化。
            if (!_dirty) return true;
            try
            {
                if (_selectedConnection != null)
                {
                    string transport = (TransportBox.SelectedItem as ComboBoxItem)?.Tag as string;
                    int? port = transport == "tcp-client" || transport == "tcp-server" || transport == "modbus-tcp"
                        ? ParseNumber(PortBox, "端口") : _selectedConnection.Port;
                    bool serial = transport == "serial" || transport == "modbus-rtu";
                    int? baudRate = serial ? ParseNumber(BaudRateBox, "波特率") : _selectedConnection.BaudRate;
                    int? dataBits = serial ? ParseNumber(DataBitsBox, "数据位") : _selectedConnection.DataBits;
                    int? stopBits = serial ? ParseNumber(StopBitsBox, "停止位") : _selectedConnection.StopBits;
                    int? unitId = transport == "modbus-tcp" || transport == "modbus-rtu"
                        ? ParseNumber(UnitIdBox, "单元号") : _selectedConnection.UnitId;
                    var item = _selectedConnection;
                    item.Name = NameBox.Text;
                    item.Transport = transport;
                    item.Host = HostBox.Text;
                    item.Port = port;
                    item.PortName = PortNameBox.Text;
                    item.BaudRate = baudRate;
                    item.DataBits = dataBits;
                    item.Parity = ParityBox.Text;
                    item.StopBits = stopBits;
                    item.Role = (RoleBox.SelectedItem as ComboBoxItem)?.Tag as string;
                    item.UnitId = unitId;
                    item.CustomType = CustomTypeBox.Text;
                    item.LocalPeerId = LocalPeerBox.SelectedValue as string;
                    if (item.LocalPeerId == "") item.LocalPeerId = null;
                    item.Endpoint = EndpointBox.Text;
                    item.Description = DescriptionBox.Text;
                    item.TimeoutMilliseconds = ParseNumber(TimeoutBox, "超时") ?? 3000;
                    item.TextEncoding = TextEncodingBox.SelectedValue as string ?? "utf-8";
                    string terminator = TextTerminatorBox.SelectedValue as string;
                    item.TextTerminator = terminator == "lf" ? "\n" : terminator == "cr" ? "\r" : "\r\n";
                }
                else
                {
                    _selectedTemplate.Name = NameBox.Text;
                    _selectedTemplate.ConnectionId = TemplateConnectionBox.SelectedValue as string;
                    _selectedTemplate.Request = RequestBox.Text;
                    _selectedTemplate.Response = ResponseBox.Text;
                }
                RefreshLists();
                ErrorText.Visibility = Visibility.Collapsed;
                return true;
            }
            catch (Exception error) { ShowError(error.Message); return false; }
        }

        private static int? ParseNumber(TextBox field, string name)
        {
            if (string.IsNullOrWhiteSpace(field.Text)) return null;
            if (!int.TryParse(field.Text, out int value))
                throw new InvalidOperationException(name + "必须填写整数。");
            return value;
        }

        private void MarkDirty()
        {
            if (_loadingFields || _draft == null) return;
            _dirty = true;
            StatusText.Text = "通讯配置草稿已修改；保存后重新连接再收发。保存将关闭旧通讯会话。";
            RefreshAccess();
        }

        private bool RequireEdit()
        {
            if (_saving) { ShowError("配置正在保存，请等待收尾。"); return false; }
            if (_draft == null) { ShowError("设备通讯配置尚未读取。"); return false; }
            string issue = RefreshAccess();
            if (string.IsNullOrWhiteSpace(issue)) return true;
            ShowError(issue);
            return false;
        }

        private void AddConnection_Click(object sender, RoutedEventArgs e)
        {
            if (!RequireEdit() || !TryCaptureEditor()) return;
            string transport = (sender as Button)?.Tag as string ?? "tcp-client";
            var item = new CommunicationConnectionConfiguration
            {
                Id = "Connection_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Name = "新通讯连接", Transport = transport
            };
            if (transport == "tcp-client" || transport == "tcp-server" || transport == "modbus-tcp")
            { item.Host = "127.0.0.1"; item.Port = 9900; }
            if (transport == "serial" || transport == "modbus-rtu")
            { item.BaudRate = 9600; item.DataBits = 8; item.Parity = "none"; item.StopBits = 1; }
            if (transport == "modbus-tcp" || transport == "modbus-rtu")
            { item.Role = "client"; item.UnitId = 1; }
            _draft.Connections.Add(item);
            _selectedConnection = item;
            _selectedTemplate = null;
            _dirty = true;
            RefreshLists();
            ShowEditor();
            EditorScroll.ScrollToTop();
            StatusText.Text = "已新增" + TransportName(transport) + "连接草稿；请补充所需参数后检查并保存。";
        }

        private void AddTemplate_Click(object sender, RoutedEventArgs e)
        {
            if (!RequireEdit() || !TryCaptureEditor()) return;
            var owner = GetSelectedTemplateOwner();
            if (owner == null) { ShowError("请先配置一个非 Modbus 连接，再添加文本报文模板。"); return; }
            var item = new CommunicationTemplateConfiguration
            {
                Id = "Template_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Name = "新模板", ConnectionId = owner.Id
            };
            _draft.Templates.Add(item);
            _selectedConnection = null;
            _selectedTemplate = item;
            _dirty = true;
            RefreshLists();
            ShowEditor();
            EditorScroll.ScrollToTop();
            StatusText.Text = "已新增报文模板草稿；发送与回复内容由设备协议决定。";
        }

        private void Delete_Click(object sender, RoutedEventArgs e)
        {
            if (!RequireEdit()) return;
            if (_selectedConnection != null)
            {
                string id = _selectedConnection.Id;
                if (_draft.Templates.Any(item => string.Equals(item.ConnectionId, id, StringComparison.OrdinalIgnoreCase))
                    || _draft.Connections.Any(item => string.Equals(item.LocalPeerId, id, StringComparison.OrdinalIgnoreCase)))
                { ShowError("此连接仍被模板或本地对端引用，请先处理引用。"); return; }
                _draft.Connections.Remove(_selectedConnection);
                _selectedConnection = null;
            }
            else if (_selectedTemplate != null)
            {
                _draft.Templates.Remove(_selectedTemplate);
                _selectedTemplate = null;
            }
            else return;
            _selectedConnection = _draft.Connections.FirstOrDefault();
            _dirty = true;
            RefreshLists();
            ShowEditor();
            EditorScroll.ScrollToTop();
            StatusText.Text = "已从草稿移除，保存前不会修改设备工程。";
        }

        private void Validate_Click(object sender, RoutedEventArgs e)
        {
            if (!TryCaptureEditor() || _draft == null) return;
            var issues = MachineCommunicationConfigurationValidator.Validate(_draft);
            if (issues.Count > 0) ShowError(string.Join("\n", issues.Take(12)));
            else
            {
                ErrorText.Visibility = Visibility.Collapsed;
                StatusText.Text = "配置校验通过；支持范围及实际连接状态见联机区。";
            }
        }

        private async void Save_Click(object sender, RoutedEventArgs e)
        {
            if (_saving) return;
            if (!_dirty) { StatusText.Text = "当前没有需要保存的通讯修改。"; return; }
            if (!RequireEdit() || !TryCaptureEditor()) return;
            var issues = MachineCommunicationConfigurationValidator.Validate(_draft);
            if (issues.Count > 0) { ShowError(string.Join("\n", issues.Take(12))); return; }
            try
            {
                _saving = true;
                _communicationRuntime?.InvalidateAll("连接参数正在保存，请按新配置重新连接。");
                RefreshAccess();
                string selectedConnectionId = _selectedConnection?.Id;
                string selectedTemplateId = _selectedTemplate?.Id;
                _draft = await _workspace.SaveAsync(_draft)
                    ?? throw new InvalidOperationException("保存入口没有返回当前配置。");
                _selectedConnection = _draft.Connections.FirstOrDefault(item => item.Id == selectedConnectionId);
                _selectedTemplate = _draft.Templates.FirstOrDefault(item => item.Id == selectedTemplateId);
                _dirty = false;
                RefreshLists();
                ShowEditor();
                ErrorText.Visibility = Visibility.Collapsed;
                StatusText.Text = "通讯工程参数已保存为 R" + _draft.Revision + "；请按新参数重新连接。";
            }
            catch (Exception error) { ShowError("保存失败，草稿仍在页面：" + error.Message); }
            finally { _saving = false; RefreshAccess(); }
        }

        private void Discard_Click(object sender, RoutedEventArgs e)
        {
            if (_saving) return;
            ReadWorkspace();
            if (_draft != null) StatusText.Text = "已放弃当前设备未保存的通讯修改。";
        }

        private void ShowError(string message)
        {
            ErrorText.Text = message;
            ErrorText.Visibility = Visibility.Visible;
        }
    }
}
