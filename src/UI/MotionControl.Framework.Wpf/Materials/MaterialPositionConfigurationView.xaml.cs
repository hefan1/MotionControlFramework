using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MotionControl.Framework.Runtime.Materials;

namespace MotionControl.Framework.Wpf.Materials
{
    /// <summary>设备占料位置列表；单项编辑在对话框完成，配置读写仍由 Host 工作区处理。</summary>
    public partial class MaterialPositionConfigurationView : UserControl
    {
        private readonly IMaterialPositionWorkspace _workspace;
        private readonly ObservableCollection<MaterialPositionDefinition> _positions =
            new ObservableCollection<MaterialPositionDefinition>();
        private readonly ObservableCollection<MaterialPositionDisplayRow> _rows =
            new ObservableCollection<MaterialPositionDisplayRow>();
        private MaterialPositionCatalog _catalog;
        private bool _loaded;
        private bool _editing;
        private bool _saving;
        private int _revision;

        public MaterialPositionConfigurationView(IMaterialPositionWorkspace workspace)
        {
            _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
            InitializeComponent();
            PositionsGrid.ItemsSource = _rows;
            UpdateButtons();
        }

        /// <summary>编辑弹窗打开时不允许 Host 忽略其中尚未提交的输入。</summary>
        public bool HasUnsavedChanges => _editing;

        public bool ConfirmClose()
        {
            if (!_editing && !_saving) return true;
            MessageBox.Show("请先完成或取消物料位置编辑，再关闭软件。", "物料位置",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }

        public bool ConfirmCanLeave()
        {
            if (!_editing && !_saving) return true;
            StatusText.Text = "请先完成或取消物料位置编辑。";
            return false;
        }

        private void View_Loaded(object sender, RoutedEventArgs e)
        {
            if (!_loaded) ReloadCore();
            UpdateButtons();
        }

        private void Reload_Click(object sender, RoutedEventArgs e) { if (!_editing && !_saving) ReloadCore(); }

        /// <summary>读取失败时保留旧列表作为参考但禁用编辑，不把未知配置显示为空配置。</summary>
        private bool ReloadCore()
        {
            try
            {
                MaterialPositionConfiguration configuration = _workspace.Load();
                MaterialPositionCatalog catalog = _workspace.GetCatalog();
                if (configuration == null || catalog == null)
                    throw new InvalidOperationException("设备占料位置或绑定目录未读取。");

                _catalog = catalog;
                _revision = configuration.Revision;
                _positions.Clear();
                _rows.Clear();
                foreach (MaterialPositionDefinition position in configuration.Positions)
                {
                    var saved = Copy(position);
                    _positions.Add(saved);
                    _rows.Add(new MaterialPositionDisplayRow(saved, catalog.StationNames));
                }
                _loaded = true;
                StatusText.Foreground = Brushes.SlateGray;
                StatusText.Text = _positions.Count == 0 ? "当前设备尚未配置占料位置。" : "已读取当前设备的位置配置。";
                UpdateButtons();
                return true;
            }
            catch (Exception error)
            {
                _loaded = false;
                StatusText.Foreground = Brushes.DarkRed;
                StatusText.Text = "物料位置读取失败；当前列表仅供参考，不能当作空配置：" + error.Message;
                UpdateButtons();
                return false;
            }
        }

        private void Add_Click(object sender, RoutedEventArgs e)
        {
            if (!CanEdit() || _positions.Count >= 256) return;
            OpenEditor(new MaterialPositionDefinition
            {
                Id = "Location_" + Guid.NewGuid().ToString("N").Substring(0, 8)
            }, true);
        }

        private void Edit_Click(object sender, RoutedEventArgs e)
        {
            if (!CanEdit()) return;
            MaterialPositionDefinition selected = ((sender as Button)?.Tag as MaterialPositionDisplayRow)?.Definition;
            if (selected == null || !_positions.Contains(selected))
            {
                StatusText.Text = "位置已变化，请重新读取后选择。";
                return;
            }
            OpenEditor(selected, false);
        }

        private void OpenEditor(MaterialPositionDefinition position, bool isNew)
        {
            try
            {
                var dialog = new MaterialPositionEditorWindow(Copy(position), isNew, _catalog,
                    edited => SavePositionAsync(position, edited, isNew),
                    isNew ? (Func<Task>)null : () => DeletePositionAsync(position),
                    (saved, token) => _workspace.ObserveAsync(saved, token))
                {
                    Owner = Window.GetWindow(this)
                };
                _editing = true;
                UpdateButtons();
                bool? updated = dialog.ShowDialog();
                _editing = false;
                if (updated == true && ReloadCore())
                {
                    StatusText.Foreground = Brushes.DarkGreen;
                    StatusText.Text = "物料位置配置已保存；运行状态须重新读取实际反馈。";
                }
            }
            catch (Exception error)
            {
                StatusText.Foreground = Brushes.DarkRed;
                StatusText.Text = "物料位置编辑未完成：" + error.Message;
            }
            finally { _editing = false; UpdateButtons(); }
        }

        private async Task SavePositionAsync(MaterialPositionDefinition original, MaterialPositionDefinition edited, bool isNew)
        {
            if (!_loaded || !_workspace.CanConfigure) throw new InvalidOperationException("当前设备状态不允许修改位置配置。");
            var configuration = CurrentConfiguration();
            if (isNew) configuration.Positions.Add(Copy(edited));
            else
            {
                int index = FindPositionIndex(configuration, original.Id);
                configuration.Positions[index] = Copy(edited);
            }
            await SaveConfigurationAsync(configuration);
        }

        private async Task DeletePositionAsync(MaterialPositionDefinition original)
        {
            if (!_loaded || !_workspace.CanConfigure) throw new InvalidOperationException("当前设备状态不允许修改位置配置。");
            var configuration = CurrentConfiguration();
            configuration.Positions.RemoveAt(FindPositionIndex(configuration, original.Id));
            await SaveConfigurationAsync(configuration);
        }

        private MaterialPositionConfiguration CurrentConfiguration()
        {
            return new MaterialPositionConfiguration
            {
                Revision = _revision,
                Positions = _positions.Select(Copy).ToList()
            };
        }

        private static int FindPositionIndex(MaterialPositionConfiguration configuration, string id)
        {
            int index = configuration.Positions.FindIndex(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            if (index < 0) throw new InvalidOperationException("位置已变化，请重新读取后选择。");
            return index;
        }

        private async Task SaveConfigurationAsync(MaterialPositionConfiguration configuration)
        {
            _saving = true;
            UpdateButtons();
            try { await _workspace.SaveAsync(configuration); }
            finally { _saving = false; UpdateButtons(); }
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

        private bool CanEdit() => _workspace.CanConfigure && _loaded && !_saving && !_editing;

        private sealed class MaterialPositionDisplayRow
        {
            public MaterialPositionDisplayRow(MaterialPositionDefinition definition,
                IReadOnlyDictionary<string, string> stationNames)
            {
                Definition = definition;
                StationName = definition.StationId != null && stationNames != null
                    && stationNames.TryGetValue(definition.StationId, out string name)
                    ? name : definition.StationId;
            }

            public MaterialPositionDefinition Definition { get; }
            public string Name => Definition.Name;
            public string StationName { get; }
            public string OccupiedVariableName => Definition.OccupiedVariableName;
        }

        private void UpdateButtons()
        {
            if (AddButton == null) return;
            bool editable = CanEdit();
            AddButton.IsEnabled = editable && _positions.Count < 256;
            AddButton.ToolTip = _positions.Count >= 256 ? "每台设备最多配置 256 个占料位置。"
                : !editable ? "当前角色或设备状态不允许修改位置配置；请先确认权限和设备是否正在运行。" : null;
            PositionsGrid.Tag = editable;
            ReloadButton.IsEnabled = !_saving && !_editing;
            PositionsGrid.Visibility = _positions.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            EmptyText.Visibility = _positions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            EmptyText.Text = _loaded ? "尚未配置物料位置。" : "位置配置尚未读取，不能判定为空。";
        }
    }
}
