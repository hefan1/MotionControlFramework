using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MotionControl.EquipmentProjects.Communications;

namespace MotionControl.EquipmentProjects.Wpf.Communications
{
    public partial class CommunicationConfigurationView
    {
        private readonly Dictionary<string, bool> _collapsedGroups = new Dictionary<string, bool>(StringComparer.Ordinal);
        private readonly List<Button> _addConnectionButtons = new List<Button>();

        private static string TransportName(string transport)
        {
            switch (transport)
            {
                case "tcp-client": return "TCP 客户端";
                case "tcp-server": return "TCP 服务端";
                case "serial": return "串口";
                case "modbus-tcp": return "Modbus TCP";
                case "modbus-rtu": return "Modbus RTU";
                case "file-transfer": return "文件传输";
                case "custom": return "自定义扩展";
                case "simulation": return "本地测试";
                default: return "待核对类型 · " + (transport ?? "未指定");
            }
        }

        private CommunicationConnectionConfiguration GetSelectedTemplateOwner()
        {
            if (_draft == null) return null;
            string id = _selectedConnection?.Id ?? (_selectedTemplate == null ? null
                : TemplateConnectionBox.SelectedValue as string ?? _selectedTemplate.ConnectionId);
            var owner = _draft.Connections.FirstOrDefault(item => string.Equals(item.Id, id,
                StringComparison.OrdinalIgnoreCase));
            string transport = ReferenceEquals(owner, _selectedConnection)
                ? (TransportBox.SelectedItem as ComboBoxItem)?.Tag as string ?? owner?.Transport : owner?.Transport;
            return transport == "modbus-tcp" || transport == "modbus-rtu" ? null : owner;
        }

        /// <summary>原型按协议分类、连接和所属模板分层；刷新时保留左侧滚动及展开状态。</summary>
        private void RefreshLists()
        {
            if (CommunicationTreePanel == null) return;
            double scroll = CommunicationTreeScroll.VerticalOffset;
            CommunicationTreePanel.Children.Clear();
            _addConnectionButtons.Clear();
            if (_draft == null) return;
            if (_draft.Connections.Count == 0 && _draft.Templates.Count == 0)
                CommunicationTreePanel.Children.Add(new TextBlock
                {
                    Text = "暂无通讯对象，请从分类新增连接。", Foreground = new SolidColorBrush(Color.FromRgb(131, 145, 163)),
                    FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(7, 5, 7, 9)
                });
            AddCategory(CommunicationTreePanel, "tcp", "TCP", 0, null, items =>
            {
                AddCategory(items, "tcp-server", "服务端", 1, "tcp-server", null);
                AddCategory(items, "tcp-client", "客户端", 1, "tcp-client", null);
            });
            AddCategory(CommunicationTreePanel, "serial", "串口", 0, "serial", null);
            AddCategory(CommunicationTreePanel, "modbus", "Modbus", 0, null, items =>
            {
                AddCategory(items, "modbus-tcp", "TCP", 1, "modbus-tcp", null);
                AddCategory(items, "modbus-rtu", "RTU", 1, "modbus-rtu", null);
            });
            AddCategory(CommunicationTreePanel, "file-transfer", "文件传输", 0, "file-transfer", null);
            AddCategory(CommunicationTreePanel, "custom", "自定义", 0, "custom", null);
            AddCategory(CommunicationTreePanel, "simulation", "本地测试", 0, "simulation", null);
            var known = new[] { "tcp-client", "tcp-server", "serial", "modbus-tcp", "modbus-rtu",
                "file-transfer", "custom", "simulation" };
            var unknown = _draft.Connections.Where(item => !known.Contains(item.Transport)).ToArray();
            var orphans = _draft.Templates.Where(item => !_draft.Connections.Any(connection =>
                string.Equals(connection.Id, item.ConnectionId, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (unknown.Length > 0 || orphans.Length > 0)
                AddCategory(CommunicationTreePanel, "other", "其他 / 待核对", 0, null, items =>
                {
                    foreach (var connection in unknown) AddConnectionRow(items, connection, 1);
                    foreach (var template in orphans) AddTemplateRow(items, template, 1);
                });
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                CommunicationTreeScroll.ScrollToVerticalOffset(scroll)));
        }

        private void AddCategory(StackPanel parent, string key, string title, int depth, string transport,
            Action<StackPanel> fill)
        {
            var section = new StackPanel();
            var header = new DockPanel { Margin = new Thickness(depth * 13, 0, 0, 0) };
            bool collapsed = _collapsedGroups.TryGetValue(key, out bool value) && value;
            var children = new StackPanel { Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible };
            var toggle = new Button
            {
                Content = (collapsed ? "▸  " : "▾  ") + title,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Foreground = new SolidColorBrush(Color.FromRgb(64, 82, 105)),
                FontWeight = FontWeights.SemiBold, FontSize = 13, Padding = new Thickness(5, 6, 5, 6)
            };
            AutomationProperties.SetName(toggle, (collapsed ? "展开" : "收起") + title);
            toggle.Click += (_, __) =>
            {
                bool next = children.Visibility == Visibility.Visible;
                _collapsedGroups[key] = next;
                children.Visibility = next ? Visibility.Collapsed : Visibility.Visible;
                toggle.Content = (next ? "▸  " : "▾  ") + title;
                AutomationProperties.SetName(toggle, (next ? "展开" : "收起") + title);
            };
            if (transport != null)
            {
                var add = new Button
                {
                    Content = "＋", Tag = transport, ToolTip = "新增连接 · " + TransportName(transport),
                    Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                    Foreground = new SolidColorBrush(Color.FromRgb(90, 124, 169)),
                    FontSize = 17, Width = 28, Height = 27, Padding = new Thickness(0)
                };
                AutomationProperties.SetName(add, "新增连接 · " + TransportName(transport));
                add.Click += AddConnection_Click;
                _addConnectionButtons.Add(add);
                DockPanel.SetDock(add, Dock.Right);
                header.Children.Add(add);
            }
            header.Children.Add(toggle);
            section.Children.Add(header);
            section.Children.Add(children);
            parent.Children.Add(section);
            if (fill != null) fill(children);
            if (transport == null) return;
            var connections = _draft.Connections.Where(item => item.Transport == transport).ToArray();
            if (connections.Length == 0)
                children.Children.Add(new TextBlock
                {
                    Text = "暂无连接", Foreground = new SolidColorBrush(Color.FromRgb(155, 168, 183)),
                    FontSize = 12, Margin = new Thickness((depth + 1) * 15 + 8, 3, 0, 7)
                });
            foreach (var connection in connections) AddConnectionRow(children, connection, depth + 1);
        }

        private void AddConnectionRow(StackPanel parent, CommunicationConnectionConfiguration item, int depth)
        {
            string address = !string.IsNullOrWhiteSpace(item.Host) ? item.Host + (item.Port.HasValue ? ":" + item.Port : "")
                : item.PortName ?? item.Endpoint ?? string.Empty;
            bool duplicate = _draft.Connections.Count(other => string.Equals(other.Name, item.Name,
                StringComparison.OrdinalIgnoreCase)) > 1;
            string detail = duplicate ? TransportName(item.Transport) + " · " + address + " · ID: " + item.Id : null;
            AddObjectRow(parent, item.Name, detail, "◇", depth, ReferenceEquals(item, _selectedConnection),
                () => SelectConnection(item), "连接 " + item.Name + "，" + TransportName(item.Transport) + "，" + address + "，ID " + item.Id);
            foreach (var template in _draft.Templates.Where(template => string.Equals(template.ConnectionId, item.Id,
                StringComparison.OrdinalIgnoreCase))) AddTemplateRow(parent, template, depth + 1);
        }

        private void AddTemplateRow(StackPanel parent, CommunicationTemplateConfiguration item, int depth)
        {
            bool duplicate = _draft.Templates.Count(other => string.Equals(other.Name, item.Name,
                StringComparison.OrdinalIgnoreCase)) > 1;
            AddObjectRow(parent, item.Name, duplicate ? "ID: " + item.Id : null, "▤", depth,
                ReferenceEquals(item, _selectedTemplate), () => SelectTemplate(item), "报文模板 " + item.Name + "，ID " + item.Id);
        }

        private void AddObjectRow(StackPanel parent, string name, string detail, string icon, int depth,
            bool selected, Action select, string accessibleName)
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(new TextBlock
            {
                Text = icon, Foreground = new SolidColorBrush(Color.FromRgb(115, 146, 189)),
                Width = 20, VerticalAlignment = VerticalAlignment.Center
            });
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(name) ? "未命名" : name,
                TextTrimming = TextTrimming.CharacterEllipsis, Width = 170, FontSize = 12 });
            if (!string.IsNullOrWhiteSpace(detail))
                text.Children.Add(new TextBlock { Text = detail, TextTrimming = TextTrimming.CharacterEllipsis,
                    Width = 170, FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(116, 134, 157)) });
            label.Children.Add(text);
            var button = new Button
            {
                Content = label, ToolTip = accessibleName, HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = selected ? new SolidColorBrush(Color.FromRgb(232, 241, 255)) : Brushes.Transparent,
                Foreground = selected ? new SolidColorBrush(Color.FromRgb(32, 92, 174))
                    : new SolidColorBrush(Color.FromRgb(52, 70, 92)),
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                BorderThickness = new Thickness(0), Padding = new Thickness(7, 8, 4, 8),
                Margin = new Thickness(depth * 13, 0, 1, 1)
            };
            AutomationProperties.SetName(button, accessibleName);
            button.Click += (_, __) => select();
            parent.Children.Add(button);
        }

        private void SelectConnection(CommunicationConnectionConfiguration item)
        {
            if (_saving || ReferenceEquals(_selectedConnection, item)) return;
            if (!TryCaptureEditor()) return;
            _selectedConnection = item;
            _selectedTemplate = null;
            RefreshLists();
            ShowEditor();
            EditorScroll.ScrollToTop();
        }

        private void SelectTemplate(CommunicationTemplateConfiguration item)
        {
            if (_saving || ReferenceEquals(_selectedTemplate, item)) return;
            if (!TryCaptureEditor()) return;
            _selectedTemplate = item;
            _selectedConnection = null;
            RefreshLists();
            ShowEditor();
            EditorScroll.ScrollToTop();
        }
    }
}
