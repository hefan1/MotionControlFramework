using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device.Actions;

namespace MotionControl.TaskEngine.Wpf.Editing
{
    /// <summary>设备具名动作的显式选择和参数编辑；执行能力仍以 Host 登记表为准。</summary>
    public partial class TaskEditorView
    {
        private void BuildDeviceAction()
        {
            var action = (DeviceActionNode)_selected;
            var descriptors = _actions?.Descriptors ?? new DeviceActionDescriptor[0];
            var ids = descriptors.Select(item => item.Id).ToList();
            if (!string.IsNullOrWhiteSpace(action.ActionId) && !ids.Contains(action.ActionId, StringComparer.OrdinalIgnoreCase))
                ids.Add(action.ActionId);
            var names = ids.Select(id =>
            {
                var descriptor = descriptors.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
                return descriptor == null ? "未登记 [" + id + "]" : descriptor.DisplayName + " [" + id + "]";
            }).ToArray();
            var choice = TaskEditingUi.Choices(this, ids.Cast<object>().ToArray(), names, action.ActionId);
            choice.SelectionChanged += DeviceActionChoiceChanged;
            AddField("Action", "设备动作", choice);

            if (_actions != null && _actions.TryGet(action.ActionId, out DeviceActionRegistration registration))
            {
                foreach (DeviceActionParameterDescriptor parameter in registration.Descriptor.Parameters)
                {
                    string value = null;
                    action.Parameters?.TryGetValue(parameter.Name, out value);
                    AddField("Param:" + parameter.Name, parameter.DisplayName + " (" + parameter.Name + ")", TaskEditingUi.Text(value));
                }
                string required = string.Join(", ", registration.Descriptor.RequiredResources);
                string capabilities = string.Join(", ", registration.Descriptor.RequiredCapabilities);
                Details.Children.Add(new TextBlock { Text = (_language == "en-US" ? "Resources: " : "所需资源：") + required
                    + "\n" + (_language == "en-US" ? "Capabilities: " : "所需能力：") + capabilities,
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
            }
            else
            {
                Details.Children.Add(new TextBlock { Text = _language == "en-US"
                    ? "This action is not registered for the current device; it cannot be saved or applied."
                    : "当前设备未登记此动作；保存或应用前须选择已登记动作。",
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
            }
        }

        /// <summary>更换动作时只保留相同参数名的原输入，立即刷新目标描述符的表单。</summary>
        private void DeviceActionChoiceChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_building || !(_selected is DeviceActionNode action)) return;
            string selected = ((ComboBox)sender).SelectedValue as string;
            if (selected == null || string.Equals(selected, action.ActionId, StringComparison.Ordinal)) return;
            var previous = new Dictionary<string, string>(action.Parameters ?? new Dictionary<string, string>(), StringComparer.Ordinal);
            foreach (var field in _fields)
                if (field.Key.StartsWith("Param:", StringComparison.Ordinal))
                    previous[field.Key.Substring(6)] = ((TextBox)field.Value).Text;
            action.ActionId = selected;
            if (_actions != null && _actions.TryGet(selected, out DeviceActionRegistration registration))
                action.Parameters = registration.Descriptor.Parameters.ToDictionary(item => item.Name,
                    item => previous.TryGetValue(item.Name, out string value) ? value : string.Empty, StringComparer.Ordinal);
            IsDirty = true;
            BuildDetails();
        }

        /// <summary>只把当前登记表声明的参数写回草稿，缺失参数由保存前校验报告。</summary>
        private void ReadDeviceAction()
        {
            var action = (DeviceActionNode)_selected;
            action.ActionId = ((ComboBox)_fields["Action"]).SelectedValue as string ?? string.Empty;
            if (_actions == null || !_actions.TryGet(action.ActionId, out DeviceActionRegistration registration)) return;
            action.Parameters = registration.Descriptor.Parameters.ToDictionary(item => item.Name,
                item => ((TextBox)_fields["Param:" + item.Name]).Text, StringComparer.Ordinal);
        }
    }
}
