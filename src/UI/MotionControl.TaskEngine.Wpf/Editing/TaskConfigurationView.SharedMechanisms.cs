using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MotionControl.Framework.Runtime.Identity;

namespace MotionControl.TaskEngine.Wpf.Editing
{
    public partial class TaskConfigurationView
    {
        private SharedMechanismConfigurationEditor _sharedMechanismEditor;

        private void BuildSharedMechanismEditor(Panel panel)
        {
            _sharedMechanismEditor = null;
            try
            {
                var preparations = _preparationStore.Load(_machineId);
                var names = preparations?.Stations?.Where(item => item != null).ToDictionary(item => item.Id, item => item.Name, StringComparer.OrdinalIgnoreCase)
                    ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                _sharedMechanismEditor = new SharedMechanismConfigurationEditor(_workspace.Machine, _catalog, names, ChangeSharedMechanism)
                { Margin = new Thickness(0, 18, 0, 0) };
                _sharedMechanismEditor.Changed += MarkDirty;
                panel.Children.Add(_sharedMechanismEditor);
            }
            catch (Exception error)
            {
                panel.Children.Add(new TextBlock { Text = "共用机构关联目录未确认：" + error.Message,
                    TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DarkRed });
            }
        }

        private bool ChangeSharedMechanism(Action change)
        {
            if (!TryCaptureConfigurationIdentity(out long version, "taskOperations") || !ReadSettings()) return false;
            try
            {
                OperatorPermissionCheck.Ensure(OperatorIdentity, version, IdentityPermission.Configure, "taskOperations");
                OperatorPermissionCheck.Ensure(OperatorIdentity, version, IdentityPermission.Configure, "taskStations");
                change(); MarkDirty(); return true;
            }
            catch (Exception error) { ShowError(error); return false; }
        }

        /// <summary>定位同一任务草稿中的共用机构编辑器；不保存、不更新运行文件，也不发设备动作。</summary>
        public bool FocusSharedMechanismConfiguration(string mechanismId = null)
        {
            string station = _workspace?.Machine?.Stations?.FirstOrDefault()?.StationId;
            if (station == null || !FocusStationConfiguration(station)) return false;
            _sharedMechanismEditor?.Select(mechanismId);
            _sharedMechanismEditor?.BringIntoView();
            return _sharedMechanismEditor != null;
        }
    }
}
