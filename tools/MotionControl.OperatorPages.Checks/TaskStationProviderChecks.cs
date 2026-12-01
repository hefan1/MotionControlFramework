using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Contracts.IO;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Variables;
using MotionControl.Host.Wpf;
using MotionControl.Host.Wpf.Operation;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.MachineDevice;
using MotionControl.TaskEngine.Wpf.Monitoring;
using MotionControl.TaskEngine.Wpf.Simulation;
using MotionControl.TaskEngine.Wpf.Views;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>正式任务工位投影经过 Host 现有只读提供器进入总览；不恢复 C# 流程入口。</summary>
    internal static class TaskStationProviderChecks
    {
        internal static void Run()
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var card = new GuardCard { IsConnected = true };
            var runtime = new MachineRuntime(new MotionCardGroup(new[] { card }), new MachineAlarmService(),
                new GuardSafety(), controlOwner: MachineControlOwner.TaskEngine);
            runtime.ConnectAsync(CancellationToken.None).GetAwaiter().GetResult();
            var session = CreatePublishedSession(runtime);
            var monitor = new TaskMonitorView(session);
            var host = new MainWindow();
            Type type = typeof(MainWindow).Assembly.GetType("MotionControl.Host.Wpf.Tasks.TaskMonitorLauncher", true);
            object launcher = Activator.CreateInstance(type, flags, null,
                new object[] { new MotionControl.Framework.Runtime.Configuration.MachineConfigurationStore(
                    System.IO.Path.Combine(System.IO.Path.GetTempPath(), "task-provider-check")), "Machine01", host, new MotionControl.TaskEngine.Device.Actions.DeviceActionRegistry(), (Action)(() => { }), null }, null);
            try
            {
                type.GetField("_runtime", flags).SetValue(launcher, runtime);
                type.GetField("_motionCards", flags).SetValue(launcher, runtime.MotionCards);
                type.GetField("_session", flags).SetValue(launcher, session);
                type.GetField("_publishedPreparationVersion", flags).SetValue(launcher, runtime.PreparationConfigurationVersion);
                type.GetField("_monitor", flags).SetValue(launcher, monitor);
                var read = type.GetMethod("ReadStationOverview", flags);
                IReadOnlyList<StationOverviewData> Read() => (IReadOnlyList<StationOverviewData>)read.Invoke(launcher, null);
                var rows = Read();
                var actual = session.Machine.GetSnapshot();
                Require(rows != null && rows.Count == actual.Stations.Count + (actual.Initialization == null ? 0 : 1),
                    "Host 工位提供器没有读取当前 TaskMachineController 的全部工位。");
                Require(rows.All(row => !string.IsNullOrWhiteSpace(row.Id))
                    && rows.Select(row => row.Id).Distinct().Count() == rows.Count,
                    "任务工位投影缺少稳定身份或重复工位。");
                var snapshot = OperationSnapshot.Read(runtime, Read);
                Require(snapshot.Stations.Count == rows.Count && snapshot.StationReadError == null,
                    "总览没有使用正式任务提供器。");
                var failed = OperationSnapshot.Read(runtime, () => throw new InvalidOperationException("task-station-read-failed"));
                Require(failed.Stations.Count == 0 && failed.StationReadError?.Message == "task-station-read-failed",
                    "读取失败被当成无工位或残留旧工位。");
                type.GetField("_controllerConnectionLost", flags).SetValue(launcher, true);
                Require(Read() == null, "任务入口断连后仍发布旧工位。");
                type.GetField("_controllerConnectionLost", flags).SetValue(launcher, false);
                runtime.InvalidateConnectionSessionOnLoss();
                Require(Read() == null && card.Calls == 0, "运行时会话失效后仍发布旧工位，或只读采样访问了卡。");
            }
            finally { session.Machine.CloseAsync().GetAwaiter().GetResult(); host.Close(); }
        }

        /// <summary>无轴、IO 或运动步骤的真实绑定会话，保留初始化及多工位的投影覆盖。</summary>
        private static TaskMonitorSession CreatePublishedSession(MachineRuntime runtime)
        {
            var catalog = new TaskResourceCatalog(new TaskAxisInfo[0], new string[0], new string[0],
                new Dictionary<string, DeviceVariableType>(), new TaskTeachPoint[0]);
            var definitions = new[] { "initialize", "feed", "unload" }.Select(id => new TaskDefinition
            {
                TaskId = id, Name = id, Revision = 1,
                Root = new SequenceNode { Id = id + "-root", Name = "等待", Children = new List<TaskNode>
                { new DelayNode { Id = id + "-wait", Name = "等待", Milliseconds = 10 } } }
            }).ToArray();
            var machine = new TaskMachineConfiguration
            {
                MachineId = "Machine01", Name = "工位投影检查", Revision = 1, InitializationTaskId = "initialize",
                Stations = new List<StationTaskConfiguration>
                {
                    new StationTaskConfiguration { StationId = "feed", Name = "上料", TaskId = "feed", Mode = StationTaskMode.Once },
                    new StationTaskConfiguration { StationId = "unload", Name = "下料", TaskId = "unload", Mode = StationTaskMode.Once }
                }
            };
            var device = new MachineTaskDevice(catalog, runtime.MotionCards, new ReadOnlyIo(),
                new DeviceVariableStore(new DeviceVariableDefinition[0]), runtime, runtime.ConnectionSessionId.Value);
            var session = new TaskMonitorSession(machine, definitions, device, "工位投影的真实发布来源", false, runtime.AlarmService);
            session.Publish("Machine01");
            return session;
        }

        private sealed class ReadOnlyIo : ILogicalIo
        {
            public Task<bool> ReadInputAsync(string name, CancellationToken token) => throw new NotSupportedException();
            public Task<bool> ReadOutputAsync(string name, CancellationToken token) => throw new NotSupportedException();
            public Task WriteOutputAsync(string name, bool value, CancellationToken token) => throw new NotSupportedException();
        }

        private static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException(message); }
    }
}
