using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Configuration;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Wpf.Monitoring;
using MotionControl.TaskEngine.Wpf.Simulation;
using MotionControl.TaskEngine.Wpf.Views;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        int exit = 0;
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        dispatcher.BeginInvoke(new Action(async () =>
        {
            try { await CheckTargetAsync(); }
            catch (Exception error) { exit = 1; Console.WriteLine("FAIL: " + error); }
            finally { dispatcher.InvokeShutdown(); }
        }));
        Dispatcher.Run();
        return exit;
    }

    private static async Task CheckTargetAsync()
    {
        var alarms = new MachineAlarmService();
        var catalog = new TaskResourceCatalog(new TaskAxisInfo[0], new[] { "Clamp" }, new string[0],
            new Dictionary<string, DeviceVariableType>(), new TaskTeachPoint[0],
            alarmDefinitions: new[] { new TaskAlarmInfo("TIMEOUT", "夹具超时", MachineAlarmKind.StopMachine) });
        var device = new InputOnlyDevice(catalog);
        var sub = new TaskDefinition { TaskId = "Sub", Name = "同名子任务", Root = new SequenceNode { Id = "sub-root", Name = "子任务",
            Children = new List<TaskNode> { new WaitInputNode { Id = "wait", Name = "同名等待", InputName = "Clamp", Expected = true,
                TimeoutMs = 100, TimeoutAlarmCodes = new List<string> { "TIMEOUT" } } } } };
        var main = new TaskDefinition { TaskId = "Main", Name = "主任务", Root = new SequenceNode { Id = "main-root", Name = "主任务",
            Children = new List<TaskNode> { new CallTaskNode { Id = "first", Name = "第一次调用", TaskId = "Sub" },
                new CallTaskNode { Id = "second", Name = "第二次调用", TaskId = "Sub" } } } };
        var configuration = new TaskMachineConfiguration { MachineId = "Check", Name = "只读导航",
            Stations = new List<StationTaskConfiguration> { new StationTaskConfiguration { StationId = "station", Name = "工位", TaskId = "Main", Mode = StationTaskMode.Once } } };
        var session = new TaskMonitorSession(configuration, new[] { main, sub }, device, "只读报警步骤导航检查", false, alarms);
        try
        {
            session.Publish("Check");
            await session.Machine.ResetAsync();
            session.Machine.Start();
            DateTime deadline = DateTime.UtcNow.AddSeconds(3);
            while ((session.Machine.GetSnapshot().State != TaskMachineState.Faulted || !session.Machine.IsPauseSettlementConfirmed) && DateTime.UtcNow < deadline)
                await Task.Delay(10);
            var snapshot = session.Machine.GetSnapshot();
            var calls = snapshot.Stations.Single().Run.Nodes.Where(node => node.TaskId == "Sub" && node.NodeId == "wait").ToArray();
            Require(calls.Length == 2 && calls[0].ExecutionId != calls[1].ExecutionId && calls[1].State == TaskNodeState.Failed,
                "真实执行器没有生成两次同定义节点的独立调用。");
            Require(alarms.Alarms.Single().SourceConditionKey == "task-node:" + calls[1].ExecutionId, "报警未指向第二次实际调用。");
            bool current = true;
            var view = new TaskMonitorView(session); view.SetSessionValidityProvider(() => current);
            view.Refresh();
            var request = new TaskStepNavigationRequest(session.PublishedMetadata.SessionId, "station", "Sub", "wait", calls[1].ExecutionId);
            int reads = device.ReadCount;
            Require(view.FocusExecutedStep(request), "真实超时步骤不能精确定位到现有流程调试树。");
            var selected = (TaskStepRow)typeof(TaskMonitorView).GetField("_selected", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
            Require(selected.Snapshot.ExecutionId == calls[1].ExecutionId && selected.Parent.Parent.Node.Id == "second",
                "按同名/同节点定义选中了另一次子任务调用。");
            Require(!view.FocusExecutedStep(new TaskStepNavigationRequest(Guid.NewGuid(), "station", "Sub", "wait", calls[1].ExecutionId)),
                "旧发布会话仍能选择当前同名任务。");
            current = false;
            Require(!view.FocusExecutedStep(request), "目标页失效后仍接纳先前请求。");
            current = true;
            Require(!view.FocusExecutedStep(new TaskStepNavigationRequest(session.PublishedMetadata.SessionId, "station", "Sub", "wait", "old-execution")),
                "旧运行调用编号仍按同名定义被定位。");
            session.Library["Sub"].Root.Name = "显示库被替换";
            Require(!view.FocusExecutedStep(request), "显示定义不再等同执行定义时仍定位。");
            Require(device.ReadCount == reads && device.WriteCount == 0 && session.Machine.GetSnapshot().State == snapshot.State,
                "只读定位执行了设备读取/写入、复位或任务运行。");
            Console.WriteLine("PASS: 当前发布身份/TaskId/NodeId/ExecutionId 精确选择重复子任务调用；旧发布、旧运行、失效目标和替换定义均拒绝；导航只读");
        }
        finally { await session.Machine.CloseAsync(); }
    }
    private static void Require(bool condition, string reason) { if (!condition) throw new InvalidOperationException(reason); }
}
