using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MotionControl.Framework.Runtime.Materials;

namespace MotionControl.Framework.Wpf.Materials
{
    /// <summary>单个占料位置的编辑对话框；保存与反馈通过所属页面的功能入口完成。</summary>
    public partial class MaterialPositionEditorWindow : Window
    {
        private readonly MaterialPositionDefinition _original;
        private readonly bool _isNew;
        private readonly Func<MaterialPositionDefinition, Task> _save;
        private readonly Func<Task> _delete;
        private readonly Func<MaterialPositionDefinition, CancellationToken, Task<MaterialPositionObservation>> _observe;
        private readonly CancellationTokenSource _feedbackCancellation = new CancellationTokenSource();
        private bool _saving;
        private bool _readingFeedback;

        public MaterialPositionEditorWindow(MaterialPositionDefinition position, bool isNew, MaterialPositionCatalog catalog,
            Func<MaterialPositionDefinition, Task> save, Func<Task> delete,
            Func<MaterialPositionDefinition, CancellationToken, Task<MaterialPositionObservation>> observe)
        {
            _original = position ?? throw new ArgumentNullException(nameof(position));
            _isNew = isNew;
            _save = save ?? throw new ArgumentNullException(nameof(save));
            _delete = delete;
            _observe = observe;
            InitializeComponent();
            Title = isNew ? "新增物料位置" : "编辑物料位置";
            NameBox.Text = position.Name ?? string.Empty;
            SetStationChoices(StationBox, catalog, position.StationId);
            SetChoices(OccupiedBox, catalog?.Variables?
                .Where(item => item != null && string.Equals(item.DataType, "Boolean", StringComparison.OrdinalIgnoreCase))
                .Select(item => item.Name), position.OccupiedVariableName);
            SetChoices(EmptyInputBox, catalog?.DigitalInputNames, position.EmptyInputName);
            EmptyExpectedBox.SelectedValue = position.EmptyInputExpected.HasValue
                ? position.EmptyInputExpected.Value.ToString() : "";
            EmptyInput_Changed(this, null);
            DeleteButton.Visibility = isNew ? Visibility.Collapsed : Visibility.Visible;
            ReadFeedbackButton.Visibility = isNew ? Visibility.Collapsed : Visibility.Visible;
        }

        private static void SetChoices(ComboBox box, IEnumerable<string> known, string selected)
        {
            var values = new List<string> { "" };
            values.AddRange((known ?? Enumerable.Empty<string>()).Where(item => !string.IsNullOrWhiteSpace(item))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(item => item, StringComparer.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(selected)
                && !values.Contains(selected, StringComparer.OrdinalIgnoreCase)) values.Add(selected);
            box.ItemsSource = values;
            box.SelectedItem = values.FirstOrDefault(item => string.Equals(item, selected ?? "", StringComparison.OrdinalIgnoreCase)) ?? "";
        }

        private static void SetStationChoices(ComboBox box, MaterialPositionCatalog catalog, string selected)
        {
            var ids = (catalog?.StationIds ?? Array.Empty<string>())
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!string.IsNullOrWhiteSpace(selected) && !ids.Contains(selected, StringComparer.OrdinalIgnoreCase))
                ids.Add(selected);
            var choices = new[] { new KeyValuePair<string, string>("", "请选择工位") }
                .Concat(ids.Select(id => new KeyValuePair<string, string>(id,
                    catalog?.StationNames != null && catalog.StationNames.TryGetValue(id, out string name)
                        ? name + " [" + id + "]" : id))).ToArray();
            box.DisplayMemberPath = "Value";
            box.SelectedValuePath = "Key";
            box.ItemsSource = choices;
            box.SelectedValue = selected ?? "";
        }

        private void EmptyInput_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (EmptyExpectedBox == null) return;
            bool hasInput = !string.IsNullOrWhiteSpace(EmptyInputBox.SelectedItem as string);
            EmptyExpectedBox.IsEnabled = hasInput && !_saving;
            if (!hasInput) EmptyExpectedBox.SelectedValue = "";
        }

        private MaterialPositionDefinition ReadPosition()
        {
            string input = EmptyInputBox.SelectedItem as string;
            bool expected;
            return new MaterialPositionDefinition
            {
                Id = _original.Id,
                Name = NameBox.Text,
                StationId = StationBox.SelectedValue as string,
                OccupiedVariableName = OccupiedBox.SelectedItem as string,
                EmptyInputName = string.IsNullOrWhiteSpace(input) ? null : input,
                EmptyInputExpected = string.IsNullOrWhiteSpace(input) ? (bool?)null
                    : bool.TryParse(EmptyExpectedBox.SelectedValue as string, out expected) ? expected : (bool?)null
            };
        }

        private async void Save_Click(object sender, RoutedEventArgs e)
        {
            if (_saving) return;
            try
            {
                SetSaving(true);
                ErrorText.Text = string.Empty;
                await _save(ReadPosition());
                SetSaving(false);
                DialogResult = true;
            }
            catch (Exception error)
            {
                ErrorText.Text = "位置未保存，输入已保留：" + error.Message;
            }
            finally { if (_saving) SetSaving(false); }
        }

        private async void Delete_Click(object sender, RoutedEventArgs e)
        {
            if (_saving || _delete == null) return;
            if (MessageBox.Show("删除“" + _original.Name + "”？该位置的绑定将从设备配置移除。",
                    "删除物料位置", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            try
            {
                SetSaving(true);
                ErrorText.Text = string.Empty;
                await _delete();
                SetSaving(false);
                DialogResult = true;
            }
            catch (Exception error)
            {
                ErrorText.Text = "位置未删除，当前配置保留：" + error.Message;
            }
            finally { if (_saving) SetSaving(false); }
        }

        private async void ReadFeedback_Click(object sender, RoutedEventArgs e)
        {
            if (_readingFeedback || _observe == null) return;
            _readingFeedback = true;
            ReadFeedbackButton.IsEnabled = false;
            FeedbackText.Text = "正在读取已保存绑定的反馈…";
            try
            {
                MaterialPositionObservation observation = await _observe(_original, _feedbackCancellation.Token);
                if (_feedbackCancellation.IsCancellationRequested) return;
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
            catch (OperationCanceledException) when (_feedbackCancellation.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (!_feedbackCancellation.IsCancellationRequested)
                {
                    FeedbackText.Text = "反馈读取失败，不能判定无料：" + error.Message;
                    FeedbackText.Foreground = Brushes.DarkRed;
                }
            }
            finally
            {
                _readingFeedback = false;
                if (!_feedbackCancellation.IsCancellationRequested) ReadFeedbackButton.IsEnabled = !_saving;
            }
        }

        private void SetSaving(bool saving)
        {
            _saving = saving;
            NameBox.IsEnabled = StationBox.IsEnabled = OccupiedBox.IsEnabled = EmptyInputBox.IsEnabled = !saving;
            EmptyExpectedBox.IsEnabled = !saving && !string.IsNullOrWhiteSpace(EmptyInputBox.SelectedItem as string);
            SaveButton.IsEnabled = DeleteButton.IsEnabled = !saving;
            ReadFeedbackButton.IsEnabled = !saving && !_readingFeedback;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) { if (!_saving) DialogResult = false; }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            if (_saving) { e.Cancel = true; return; }
            _feedbackCancellation.Cancel();
        }
    }
}
