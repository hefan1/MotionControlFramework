using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.Framework.Runtime.Variables;

namespace MotionControl.Framework.Wpf.Variables
{
    /// <summary>右栏与既有窗口共用的变量定义表单；只校验输入，保存由所属页面负责。</summary>
    public partial class DeviceVariableDefinitionEditor : UserControl
    {
        /// <summary>最近一次通过单条定义校验的输入；不表示文件或内存已经保存。</summary>
        public DeviceVariableDefinition VariableDefinition { get; private set; }
        /// <summary>输入已通过单条校验，请求调用方执行完整定义检查和保存。</summary>
        public event EventHandler SaveRequested;
        /// <summary>人员取消表单，不写入配置或当前值。</summary>
        public event EventHandler CancelRequested;

        /// <summary>创建不预选数据类型的空表单。</summary>
        public DeviceVariableDefinitionEditor()
        {
            InitializeComponent();
        }

        /// <summary>载入定义或清空新增表单；既有稳定名称只读，其余字段沿用原值。</summary>
        public void SetDefinition(DeviceVariableDefinition definition)
        {
            VariableDefinition = null;
            NameTextBox.Text = definition?.Name ?? string.Empty;
            NameTextBox.IsReadOnly = definition != null;
            InitialValueTextBox.Text = definition?.InitialValue ?? string.Empty;
            DescriptionTextBox.Text = definition?.Description ?? string.Empty;
            AllowOperatorWriteComboBox.SelectedIndex = definition?.AllowOperatorWrite == true ? 1 : 0;
            DisplayNameTextBox.Text = definition?.DisplayName ?? string.Empty;
            EngineeringUnitTextBox.Text = definition?.EngineeringUnit ?? string.Empty;
            DimensionTextBox.Text = definition?.Dimension ?? string.Empty;
            MinimumValueTextBox.Text = definition?.MinimumValue?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            MaximumValueTextBox.Text = definition?.MaximumValue?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            DecimalPlacesTextBox.Text = definition?.DecimalPlaces?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            SourceIdTextBox.Text = definition?.SourceId ?? string.Empty;
            SourceDescriptionTextBox.Text = definition?.SourceDescription ?? string.Empty;
            DataTypeComboBox.SelectedIndex = 0;
            foreach (ComboBoxItem item in DataTypeComboBox.Items)
                if (definition != null && string.Equals(item.Tag as string, definition.DataType, StringComparison.OrdinalIgnoreCase))
                    DataTypeComboBox.SelectedItem = item;
            MetadataExpander.IsExpanded = false;
            ErrorText.Text = string.Empty;
        }

        /// <summary>根据最新操作许可更新保存按钮；取消与已输入内容始终保留。</summary>
        public void SetSaveAllowed(bool allowed)
        {
            SaveDefinitionButton.IsEnabled = allowed;
        }

        /// <summary>仅供独立编辑窗口保留 Enter 保存和 Escape 取消；内联表单不注册主窗口默认按钮。</summary>
        internal void UseWindowKeyboardShortcuts()
        {
            SaveDefinitionButton.IsDefault = true;
            CancelDefinitionButton.IsCancel = true;
        }

        /// <summary>进入新增表单时把键盘焦点放到稳定名称，不打开其他窗口。</summary>
        public void FocusName()
        {
            NameTextBox.Focus();
        }

        /// <summary>把完整定义、文件或内存保存失败原因留在当前表单。</summary>
        public void ShowError(string message)
        {
            ErrorText.Text = message ?? string.Empty;
        }

        /// <summary>沿用原输入解析和单条定义校验，通过后交由页面保存，不把初值写成运行当前值。</summary>
        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            if (!SaveDefinitionButton.IsEnabled) return;
            var selectedType = DataTypeComboBox.SelectedItem as ComboBoxItem;
            if (string.IsNullOrEmpty(selectedType?.Tag as string))
            {
                ErrorText.Text = FindResource("变量请选择类型").ToString();
                return;
            }
            var definition = new DeviceVariableDefinition
            {
                Name = NameTextBox.Text?.Trim() ?? string.Empty,
                DataType = selectedType.Tag as string,
                InitialValue = string.IsNullOrEmpty(InitialValueTextBox.Text) ? null
                    : string.Equals(selectedType.Tag as string, "String", StringComparison.OrdinalIgnoreCase)
                        ? InitialValueTextBox.Text : InitialValueTextBox.Text.Trim(),
                Description = DescriptionTextBox.Text?.Trim() ?? string.Empty,
                AllowOperatorWrite = AllowOperatorWriteComboBox.SelectedIndex == 1
            };
            try
            {
                definition.DisplayName = DisplayNameTextBox.Text;
                definition.EngineeringUnit = EngineeringUnitTextBox.Text;
                definition.Dimension = DimensionTextBox.Text;
                definition.MinimumValue = ReadOptionalNumber(MinimumValueTextBox, "数值下限");
                definition.MaximumValue = ReadOptionalNumber(MaximumValueTextBox, "数值上限");
                definition.DecimalPlaces = ReadOptionalPrecision();
                definition.SourceId = SourceIdTextBox.Text;
                definition.SourceDescription = SourceDescriptionTextBox.Text;
                VariableDefinition = DeviceVariableStore.ValidateDefinitions(new[] { definition })[0];
                ErrorText.Text = string.Empty;
            }
            catch (Exception error)
            {
                ErrorText.Text = error.Message;
                return;
            }
            SaveRequested?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>取消交由容器处理，表单自身不关闭主窗口。</summary>
        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            CancelRequested?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>空文本保留未定义，非空值必须是有限数，不把输入错误改成零。</summary>
        private static double? ReadOptionalNumber(TextBox input, string field)
        {
            if (string.IsNullOrWhiteSpace(input.Text)) return null;
            if (!double.TryParse(input.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                || double.IsNaN(value) || double.IsInfinity(value))
                throw new InvalidOperationException(field + "必须是有限数，或留空表示未定义。");
            return value;
        }

        /// <summary>读取可选显示精度；合法范围仍由统一定义检查器验证。</summary>
        private int? ReadOptionalPrecision()
        {
            if (string.IsNullOrWhiteSpace(DecimalPlacesTextBox.Text)) return null;
            if (!int.TryParse(DecimalPlacesTextBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
                throw new InvalidOperationException("显示小数位必须是 0 到 15 的整数，或留空表示未定义。");
            return value;
        }
    }
}
