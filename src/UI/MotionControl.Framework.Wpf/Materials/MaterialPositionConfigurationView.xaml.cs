using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MotionControl.Framework.Runtime.Materials;

namespace MotionControl.Framework.Wpf.Materials
{
    /// <summary>工程师维护位置绑定；校验、保存和现场观察都交给独立功能入口。</summary>
    public partial class MaterialPositionConfigurationView : UserControl
    {
        private readonly IMaterialPositionWorkspace _workspace;
        private readonly ObservableCollection<MaterialPositionDefinition> _positions =
            new ObservableCollection<MaterialPositionDefinition>();
        private MaterialPositionCatalog _catalog;
        private MaterialPositionDefinition _selected;
        private bool _loaded;
        private bool _updating;
        private bool _dirty;
        private int _revision;
        private bool _readingFeedback;
        private bool _saving;
        private int _feedbackVersion;

        public MaterialPositionConfigurationView(IMaterialPositionWorkspace workspace)
        {
            _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
            InitializeComponent();
            PositionsGrid.ItemsSource = _positions;
            UpdateButtons();
        }

        public bool HasUnsavedChanges => _dirty;

        /// <summary>关闭 Host 前确认未保存的绑定不会被误丢弃；关闭失败时页面草稿仍保留。</summary>
        public bool ConfirmClose()
        {
            if (_saving)
            {
                MessageBox.Show("物料位置配置正在保存，请等待结果后关闭。", "物料位置",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }
            return !_dirty || MessageBox.Show("物料位置有未保存的修改，放弃修改并关闭软件吗？",
                "物料位置未保存", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) == MessageBoxResult.Yes;
        }

        /// <summary>Host 离开此页前可调用；放弃后重读设备配置，防止返回页面显示旧草稿。</summary>
        public bool ConfirmCanLeave()
        {
            if (!_dirty) return true;
            if (MessageBox.Show("物料位置有未保存的修改，放弃这些修改吗？", "物料位置",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return false;
            return ReloadCore();
        }

        private void View_Loaded(object sender, RoutedEventArgs e)
        {
            if (!_loaded) ReloadCore();
            UpdateButtons();
        }

        private void View_Unloaded(object sender, RoutedEventArgs e) { _feedbackVersion++; }

        private void Reload_Click(object sender, RoutedEventArgs e)
        {
            if (_saving) return;
            if (_dirty && MessageBox.Show("重新读取将放弃未保存的修改，继续吗？", "物料位置",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            ReloadCore();
        }

        private bool ReloadCore()
        {
            try
            {
                MaterialPositionConfiguration configuration = _workspace.Load();
                MaterialPositionCatalog catalog = _workspace.GetCatalog();
                if (configuration == null || catalog == null)
                    throw new InvalidOperationException("设备占料位置或绑定目录未读取。");
                _updating = true;
                try
                {
                    _catalog = catalog;
                    _revision = configuration.Revision;
                    _positions.Clear();
                    foreach (MaterialPositionDefinition position in configuration.Positions)
                        _positions.Add(Copy(position));
                    _selected = null;
                    PositionsGrid.SelectedIndex = _positions.Count == 0 ? -1 : 0;
                    _selected = PositionsGrid.SelectedItem as MaterialPositionDefinition;
                    FillEditor();
                    _dirty = false;
                    _loaded = true;
                    _feedbackVersion++;
                    FeedbackText.Text = string.Empty;
                    StatusText.Text = _positions.Count == 0 ? "当前设备尚未配置占料位置。" : "已读取当前设备的位置配置。";
                }
                finally { _updating = false; }
                UpdateButtons();
                return true;
            }
            catch (Exception error)
            {
                StatusText.Text = "物料位置读取失败，当前列表不能当作空配置：" + error.Message;
                UpdateButtons();
                return false;
            }
        }

        private void PositionsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updating) return;
            ApplyEditorToSelected();
            _selected = PositionsGrid.SelectedItem as MaterialPositionDefinition;
            _updating = true;
            try { FillEditor(); RefreshRows(); }
            finally { _updating = false; }
            _feedbackVersion++;
            FeedbackText.Text = string.Empty;
            UpdateButtons();
        }

        private void Editor_Changed(object sender, RoutedEventArgs e)
        {
            if (_updating || _selected == null) return;
            _dirty = true;
            UpdateButtons();
        }

        private void Add_Click(object sender, RoutedEventArgs e)
        {
            if (!_workspace.CanConfigure || !_loaded) return;
            ApplyEditorToSelected();
            RefreshRows();
            var position = new MaterialPositionDefinition
            {
                Id = "Location_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Name = "新位置"
            };
            _positions.Add(position);
            _dirty = true;
            PositionsGrid.SelectedItem = position;
            StatusText.Text = "请填写所属工位、占料变量，并按设备接线选择无料输入。";
            UpdateButtons();
        }

        private void Delete_Click(object sender, RoutedEventArgs e)
        {
            if (!_workspace.CanConfigure || _selected == null) return;
            int index = _positions.IndexOf(_selected);
            _selected = null;
            _positions.RemoveAt(index);
            _dirty = true;
            PositionsGrid.SelectedIndex = _positions.Count == 0 ? -1 : Math.Min(index, _positions.Count - 1);
            UpdateButtons();
        }

        private async void Save_Click(object sender, RoutedEventArgs e)
        {
            if (!_loaded || _saving) return;
            ApplyEditorToSelected();
            RefreshRows();
            var configuration = new MaterialPositionConfiguration
            {
                Revision = _revision,
                Positions = _positions.Select(Copy).ToList()
            };
            try
            {
                _saving = true;
                UpdateButtons();
                await _workspace.SaveAsync(configuration);
                _revision++;
                _dirty = false;
                StatusText.Text = "物料位置已保存；运行时须重新读取实际反馈。";
            }
            catch (Exception error)
            {
                _dirty = true;
                StatusText.Text = "物料位置未保存，草稿保留：" + error.Message;
            }
            finally { _saving = false; }
            UpdateButtons();
        }

        private async void ReadFeedback_Click(object sender, RoutedEventArgs e)
        {
            if (_selected == null || _readingFeedback) return;
            MaterialPositionDefinition position = ReadEditorCopy(_selected);
            int version = ++_feedbackVersion;
            _readingFeedback = true;
            ReadFeedbackButton.IsEnabled = false;
            FeedbackText.Text = "正在读取占料变量和无料输入…";
            try
            {
                MaterialPositionObservation observation = await _workspace.ObserveAsync(position, CancellationToken.None);
                if (version != _feedbackVersion) return;
                switch (observation.Condition)
                {
                    case MaterialPositionCondition.Empty:
                        FeedbackText.Text = "本次反馈：无料。占料变量和输入一致。";
                        FeedbackText.Foreground = Brushes.DarkGreen;
                        break;
                    case MaterialPositionCondition.Occupied:
                        FeedbackText.Text = "本次反馈：有料。清料前请保留并核查机构状态。";
                        FeedbackText.Foreground = Brushes.DarkSlateGray;
                        break;
                    case MaterialPositionCondition.Conflict:
                        FeedbackText.Text = "本次反馈冲突：" + observation.Issue;
                        FeedbackText.Foreground = Brushes.DarkRed;
                        break;
                    default:
                        FeedbackText.Text = "本次状态未知：" + observation.Issue;
                        FeedbackText.Foreground = Brushes.DarkOrange;
                        break;
                }
            }
            catch (Exception error)
            {
                if (version == _feedbackVersion)
                {
                    FeedbackText.Text = "反馈读取失败，不能判定无料：" + error.Message;
                    FeedbackText.Foreground = Brushes.DarkRed;
                }
            }
            finally { _readingFeedback = false; UpdateButtons(); }
        }

        private void FillEditor()
        {
            string station = _selected?.StationId;
            string occupied = _selected?.OccupiedVariableName;
            string input = _selected?.EmptyInputName;
            NameBox.Text = _selected?.Name ?? string.Empty;
            SetChoices(StationBox, _catalog?.StationIds, station);
            SetChoices(OccupiedBox, _catalog?.Variables?
                .Where(item => item != null && string.Equals(item.DataType, "Boolean", StringComparison.OrdinalIgnoreCase))
                .Select(item => item.Name), occupied);
            SetChoices(EmptyInputBox, _catalog?.DigitalInputNames, input);
            EmptyExpectedBox.SelectedValue = _selected?.EmptyInputExpected.HasValue == true
                ? _selected.EmptyInputExpected.Value.ToString() : "";
        }

        private static void SetChoices(ComboBox box, IEnumerable<string> known, string selected)
        {
            var values = new List<string> { "" };
            values.AddRange((known ?? Array.Empty<string>()).Where(item => !string.IsNullOrWhiteSpace(item))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(item => item, StringComparer.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(selected)
                && !values.Contains(selected, StringComparer.OrdinalIgnoreCase)) values.Add(selected);
            box.ItemsSource = values;
            box.SelectedItem = values.FirstOrDefault(item => string.Equals(item, selected ?? "", StringComparison.OrdinalIgnoreCase)) ?? "";
        }

        private void ApplyEditorToSelected()
        {
            if (_selected == null) return;
            MaterialPositionDefinition edited = ReadEditorCopy(_selected);
            _selected.Name = edited.Name;
            _selected.StationId = edited.StationId;
            _selected.OccupiedVariableName = edited.OccupiedVariableName;
            _selected.EmptyInputName = edited.EmptyInputName;
            _selected.EmptyInputExpected = edited.EmptyInputExpected;
        }

        private void RefreshRows()
        {
            MaterialPositionDefinition selected = _selected;
            bool wasUpdating = _updating;
            _updating = true;
            try
            {
                PositionsGrid.Items.Refresh();
                PositionsGrid.SelectedItem = selected;
            }
            finally { _updating = wasUpdating; }
        }

        private MaterialPositionDefinition ReadEditorCopy(MaterialPositionDefinition original)
        {
            string input = EmptyInputBox.SelectedItem as string;
            bool expected;
            return new MaterialPositionDefinition
            {
                Id = original.Id,
                Name = NameBox.Text,
                StationId = StationBox.SelectedItem as string,
                OccupiedVariableName = OccupiedBox.SelectedItem as string,
                EmptyInputName = string.IsNullOrEmpty(input) ? null : input,
                EmptyInputExpected = bool.TryParse(EmptyExpectedBox.SelectedValue as string, out expected) ? expected : (bool?)null
            };
        }

        private static MaterialPositionDefinition Copy(MaterialPositionDefinition source)
        {
            return new MaterialPositionDefinition
            {
                Id = source.Id,
                Name = source.Name,
                StationId = source.StationId,
                OccupiedVariableName = source.OccupiedVariableName,
                EmptyInputName = source.EmptyInputName,
                EmptyInputExpected = source.EmptyInputExpected
            };
        }

        private void UpdateButtons()
        {
            if (AddButton == null) return;
            bool editable = _workspace.CanConfigure && _loaded && !_saving;
            AddButton.IsEnabled = editable && _positions.Count < 256;
            DeleteButton.IsEnabled = editable && _selected != null;
            SaveButton.IsEnabled = editable && _dirty;
            ReloadButton.IsEnabled = !_saving;
            NameBox.IsEnabled = StationBox.IsEnabled = OccupiedBox.IsEnabled = EmptyInputBox.IsEnabled
                = EmptyExpectedBox.IsEnabled = editable && _selected != null;
            ReadFeedbackButton.IsEnabled = _selected != null && !_readingFeedback && !_saving;
            DirtyText.Text = _dirty ? "有未保存的修改" : string.Empty;
        }
    }
}
