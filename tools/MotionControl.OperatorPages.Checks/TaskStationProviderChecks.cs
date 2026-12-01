using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Controls;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Host.Wpf;
using MotionControl.Host.Wpf.Operation;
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
            var session = TaskMonitorExample.Create();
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
        private static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException(message); }
    }
}
