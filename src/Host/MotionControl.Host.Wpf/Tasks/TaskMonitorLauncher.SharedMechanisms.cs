using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using MotionControl.TaskEngine.Device;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Wpf.Monitoring;

namespace MotionControl.Host.Wpf.Tasks
{
    internal sealed partial class TaskMonitorLauncher : ISharedMechanismOperatorActions
    {
        /// <summary>冻结配置来自当前已发布会话；设备读取离开 UI 线程，返回前再次核对同一连接和任务会话。</summary>
        internal async Task<IReadOnlyList<SharedMechanismDisplay>> ReadSharedMechanismsAsync()
        {
            var session = CurrentPublishedTaskSession;
            var runtime = _runtime;
            var connection = runtime?.ConnectionSessionId;
            if (session == null || runtime == null || !runtime.IsConnectionSessionCurrent(connection))
                throw new InvalidOperationException("请先连接控制器并读取设备流程；机构配置与反馈尚未确认。");
            var mechanisms = session.Machine.GetSharedMechanisms();
            var stations = session.Machine.GetOperatorActionStations();
            var preparations = runtime.PreparationStations;
            int alarmCount = runtime.AlarmService.Alarms.Count;
            var result = await Task.Run(() =>
            {
                var displays = new List<SharedMechanismDisplay>();
                foreach (var mechanism in mechanisms)
                {
                    var feedback = new List<SharedMechanismFeedbackDisplay>();
                    foreach (string name in mechanism.AxisNames)
                        feedback.Add(ReadMechanismValue(name, () =>
                        {
                            TaskAxisState state = session.TaskDevice.ReadAxis(name);
                            if (state == null || double.IsNaN(state.Position) || double.IsInfinity(state.Position))
                                throw new InvalidOperationException("轴位置未知");
                            string unit = session.TaskDevice.Catalog.Axes[name].EngineeringUnit ?? "单位未配置";
                            return state.Position.ToString("G10", CultureInfo.InvariantCulture) + " " + unit
                                + " · " + (state.IsBusy ? "运动中" : "空闲") + " · " + (state.Homed ? "已回零" : "未回零")
                                + " · " + (state.Enabled ? "已使能" : "未使能") + (string.IsNullOrWhiteSpace(state.Alarm) ? "" : " · 报警：" + state.Alarm);
                        }, "轴手动", name));
                    foreach (string name in mechanism.InputNames)
                        feedback.Add(ReadMechanismValue("输入 " + name, () => ReadMechanismBoolean(session.TaskDevice.ReadInput(name)), "IO监控", name));
                    foreach (string name in mechanism.OutputNames)
                        feedback.Add(ReadMechanismValue("输出 " + name, () => ReadMechanismBoolean(session.TaskDevice.ReadOutput(name)), "IO监控", name));
                    foreach (string id in mechanism.PreparationIds)
                    {
                        var item = preparations.SingleOrDefault(preparation => string.Equals(preparation.StationId, id, StringComparison.OrdinalIgnoreCase));
                        feedback.Add(new SharedMechanismFeedbackDisplay("准备 " + (item?.StationName ?? id),
                            item == null ? "准备引用或反馈未确认" : (item.IsPrepared ? "已准备" : "未准备") + " · " + item.Detail,
                            item != null, "设备准备", id));
                    }
                    foreach (var point in mechanism.TeachPoints)
                    {
                        var saved = session.TaskDevice.Catalog.TeachPoints.SingleOrDefault(item =>
                            string.Equals(item.AxisName, point.AxisName, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(item.PointId, point.PointId, StringComparison.OrdinalIgnoreCase));
                        feedback.Add(new SharedMechanismFeedbackDisplay("示教 " + point.AxisName + " / " + (saved?.Name ?? point.PointId),
                            saved?.Position?.ToString("G10", CultureInfo.InvariantCulture) ?? "示教值未知", saved?.Position.HasValue == true, "轴手动", point.AxisName));
                    }
                    foreach (string resource in mechanism.ResourceNames)
                        feedback.Add(ReadMechanismValue("资源 " + resource, () =>
                        {
                            var held = session.TaskDevice.ReadResources().Where(item => item.Resources.Contains(resource, StringComparer.OrdinalIgnoreCase)).ToList();
                            return held.Count == 0 ? "当前无占用记录" : string.Join("；", held.Select(item => item.TaskName + " / " + item.NodeName + " · " + item.State + " · " + item.Detail));
                        }));
                    feedback.Add(new SharedMechanismFeedbackDisplay("当前报警", alarmCount == 0 ? "当前服务无报警记录"
                        : alarmCount + " 条；机构归属请逐条核对", true, "当前报警"));
                    var actions = mechanism.Actions.Select(reference =>
                    {
                        var station = stations.Single(item => string.Equals(item.StationId, reference.StationId, StringComparison.OrdinalIgnoreCase));
                        var action = station.Actions.Single(item => string.Equals(item.ActionId, reference.ActionId, StringComparison.OrdinalIgnoreCase));
                        return new SharedMechanismActionDisplay(station.StationId, action.ActionId, station.Name + " · " + action.Name, station.Enabled);
                    }).ToArray();
                    displays.Add(new SharedMechanismDisplay(mechanism.Id, mechanism.Name, actions, feedback));
                }
                return (IReadOnlyList<SharedMechanismDisplay>)displays.AsReadOnly();
            }).ConfigureAwait(true);
            if (!ReferenceEquals(CurrentPublishedTaskSession, session) || !runtime.IsConnectionSessionCurrent(connection))
                throw new InvalidOperationException("机构反馈读取期间控制器或任务会话已变化，请重新读取。");
            return result;
        }

        private static string ReadMechanismBoolean(bool? value)
        { if (!value.HasValue) throw new InvalidOperationException("信号反馈未知"); return value.Value ? "ON / 有效" : "OFF / 无效"; }

        private static SharedMechanismFeedbackDisplay ReadMechanismValue(string name, Func<string> read, string page = null, string reference = null)
        {
            try { return new SharedMechanismFeedbackDisplay(name, read(), true, page, reference); }
            catch (Exception error) { return new SharedMechanismFeedbackDisplay(name, "读取未确认：" + error.Message, false, page, reference); }
        }

        Task<IReadOnlyList<SharedMechanismDisplay>> ISharedMechanismOperatorActions.ReadSharedMechanismsAsync() => ReadSharedMechanismsAsync();
        void ISharedMechanismOperatorActions.OpenSharedMechanismConfiguration(string id) => _host.ShowSharedMechanismConfiguration(id);
        void ISharedMechanismOperatorActions.OpenSharedMechanismFeedback(string page, string name) => _host.ShowSharedMechanismFeedback(page, name);
    }
}
