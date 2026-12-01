using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MotionControl.TaskEngine.Wpf.Monitoring
{
    /// <summary>共用机构分组、关联反馈与任务按钮；本控件没有设备写入或另一个执行状态机。</summary>
    internal sealed class SharedMechanismActionsPanel : UserControl
    {
        private readonly ISharedMechanismOperatorActions _source;
        private readonly Func<string, string, Task> _run;
        private readonly ComboBox _selection = new ComboBox { MinHeight = 32 };
        private readonly StackPanel _details = new StackPanel();
        private readonly TextBlock _notice = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 0, 7) };
        private IReadOnlyList<SharedMechanismDisplay> _mechanisms = new SharedMechanismDisplay[0];
        private StationOperatorActionPageState _state;
        private bool _sampling, _updating, _busy;
        private string _selectedId;
        private string _selectionSignature, _renderSignature;

        internal SharedMechanismActionsPanel(ISharedMechanismOperatorActions source, Func<string, string, Task> run)
        {
            _source = source; _run = run;
            var body = new StackPanel();
            body.Children.Add(new TextBlock { Text = "共用机构动作", FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
            _selection.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "选择共用机构");
            _selection.SelectionChanged += (_, __) =>
            { if (!_updating) { _selectedId = ((_selection.SelectedItem as ComboBoxItem)?.Tag as SharedMechanismDisplay)?.Id; Render(); } };
            body.Children.Add(_selection); body.Children.Add(_notice); body.Children.Add(_details); Content = body;
        }

        internal void Refresh(StationOperatorActionPageState state, bool busy)
        {
            _state = state; _busy = busy; Render();
            if (!_sampling) ReadAsync();
        }

        private async void ReadAsync()
        {
            _sampling = true;
            try
            {
                _mechanisms = await _source.ReadSharedMechanismsAsync();
                _notice.Text = _mechanisms.Count == 0 ? "当前已应用流程没有共用机构；可点“配置共用机构”建立关联。" : "反馈只用于查看；执行前仍检查当前任务、权限、准备与互锁。";
                _notice.Foreground = Brushes.SlateGray;
            }
            catch (Exception error)
            {
                _mechanisms = new SharedMechanismDisplay[0];
                _notice.Text = "共用机构反馈未确认：" + error.Message; _notice.Foreground = Brushes.DarkRed;
            }
            finally
            {
                _sampling = false; _updating = true;
                string selectionSignature = string.Join("|", _mechanisms.Select(item => item.Id + ":" + item.Name));
                if (_selectionSignature != selectionSignature)
                {
                    _selectionSignature = selectionSignature;
                    var choices = _mechanisms.Select(item => new ComboBoxItem { Content = item.Name, Tag = item }).ToArray();
                    _selection.ItemsSource = choices;
                    _selection.SelectedItem = choices.FirstOrDefault(item => ((SharedMechanismDisplay)item.Tag).Id == _selectedId) ?? choices.FirstOrDefault();
                    _selectedId = ((_selection.SelectedItem as ComboBoxItem)?.Tag as SharedMechanismDisplay)?.Id;
                }
                _updating = false; Render();
            }
        }

        private void Render()
        {
            var selected = _mechanisms.FirstOrDefault(item => item.Id == _selectedId);
            string signature = selected == null || _state == null ? "empty" : selected.Id + "|" + _state.CanStart + "|" + _busy
                + "|" + _state.BlockReason + "|" + _state.Operation?.Status + "|" + _state.Operation?.Detail + "|" + _state.Operation?.IsActive
                + string.Join(";", selected.Actions.Select(action => action.StationId + action.ActionId + action.Name + action.Enabled))
                + string.Join(";", selected.Feedback.Select(feedback => feedback.Name + feedback.Value + feedback.Known));
            if (_renderSignature == signature) return;
            _renderSignature = signature;
            _details.Children.Clear();
            if (selected == null || _state == null) return;
            var buttons = new WrapPanel();
            bool active = _state.Operation?.IsActive == true;
            foreach (var action in selected.Actions)
            {
                var button = new Button { Content = action.Name, Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 8),
                    IsEnabled = _state.CanStart && action.Enabled && !_busy && !active };
                button.ToolTip = button.IsEnabled ? "执行此机构已绑定的独立任务" : !action.Enabled ? "动作所属工位已停用。" : _busy || active ? "操作正在执行或停止收尾，请等待反馈。" : _state.BlockReason;
                button.Click += async (_, __) => await _run(action.StationId, action.ActionId);
                buttons.Children.Add(button);
            }
            _details.Children.Add(buttons);
            if (selected.Actions.Count == 0) _details.Children.Add(new TextBlock { Text = "尚未关联工位操作；请在配置中选择已有按钮。", Foreground = Brushes.SlateGray });
            if (_state.Operation != null && selected.Actions.Any(action => action.StationId == _state.Operation.StationId && action.ActionId == _state.Operation.ActionId))
                _details.Children.Add(new TextBlock { Text = _state.Operation.Status + " · " + _state.Operation.Detail,
                    TextWrapping = TextWrapping.Wrap, Foreground = _state.Operation.ReviewRequired ? Brushes.DarkRed : Brushes.SlateGray, Margin = new Thickness(0, 6, 0, 8) });
            foreach (var feedback in selected.Feedback)
            {
                var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
                if (feedback.Page != null)
                {
                    var open = new Button { Content = feedback.Page == "设备准备" ? "打开准备" : "查看", Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(8, 0, 0, 0) };
                    open.Click += (_, __) => _source.OpenSharedMechanismFeedback(feedback.Page, feedback.Reference);
                    DockPanel.SetDock(open, Dock.Right); row.Children.Add(open);
                }
                row.Children.Add(new TextBlock { Text = feedback.Name + "：" + feedback.Value, TextWrapping = TextWrapping.Wrap,
                    Foreground = feedback.Known ? Brushes.DarkSlateGray : Brushes.DarkRed, VerticalAlignment = VerticalAlignment.Center });
                _details.Children.Add(row);
            }
        }
    }
}
