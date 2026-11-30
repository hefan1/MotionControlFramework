using System;
using System.Windows;
using MotionControl.Framework.Contracts.Variables;

namespace MotionControl.Framework.Wpf.Variables
{
    /// <summary>保留既有变量编辑窗口入口；与右栏新增共用同一输入表单和定义校验。</summary>
    public partial class DeviceVariableEditDialog : Window
    {
        /// <summary>通过输入校验后的定义，仍由调用页面检查完整集合并保存。</summary>
        public DeviceVariableDefinition VariableDefinition { get; private set; }

        /// <summary>创建兼容的变量定义窗口，不读取配置或写入运行值。</summary>
        public DeviceVariableEditDialog()
        {
            InitializeComponent();
            DefinitionEditor.UseWindowKeyboardShortcuts();
        }

        /// <summary>载入既有变量，稳定名称保持只读。</summary>
        public DeviceVariableEditDialog(DeviceVariableDefinition definition)
            : this()
        {
            DefinitionEditor.SetDefinition(definition ?? throw new ArgumentNullException(nameof(definition)));
        }

        /// <summary>返回已校验的输入；窗口关闭不表示文件已经保存。</summary>
        private void DefinitionEditor_SaveRequested(object sender, EventArgs e)
        {
            VariableDefinition = DefinitionEditor.VariableDefinition;
            DialogResult = true;
        }

        /// <summary>人员取消编辑，不改变变量定义或当前值。</summary>
        private void DefinitionEditor_CancelRequested(object sender, EventArgs e)
        {
            DialogResult = false;
        }
    }
}
