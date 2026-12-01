using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Adapter.MotionCard.Virtual;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Contracts.Preparation;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Safety;
using MotionControl.Framework.Runtime.Variables;
using MotionControl.Host.Wpf;
using MotionControl.TaskEngine.Device.Actions;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.MachineDevice;
using MotionControl.TaskEngine.Wpf.Simulation;
using Newtonsoft.Json.Linq;

namespace MotionControl.DeviceScenarios.Checks
{
    /// <summary>正式Host装载入口与实际Virtual适配器的设备级检查；窗口交互由父任务另行验收。</summary>
    internal static class DeviceExercise
    {
        internal static async Task RunAsync(string root, string exe, int cycles, DeviceActionRegistry actions = null)
        {
            DeviceProject.Check(root, actions);
            var controller = new DeviceController(root, exe, actions: actions);
            var scenario = controller.Scenario; var store = new MachineConfigurationStore(root);
            var axisDefinitions = store.LoadJson<JObject>(DeviceProject.MachineId, "HardwareConfig/AxisParameters.json")["axes"].ToObject<List<AxisHardwareDefinition>>();
            var io = store.LoadJson<JObject>(DeviceProject.MachineId, "HardwareConfig/IoMapping.json");
            var card = new VirtualMotionCard("Card01", axisDefinitions, io["digitalInputs"].ToObject<List<DigitalIoHardwareDefinition>>(),
                io["digitalOutputs"].ToObject<List<DigitalIoHardwareDefinition>>(), controller.Port,
                Path.Combine(root, DeviceProject.MachineId, "Runtime/ScenarioDiagnostics"), controller.Exe, controller.Session);
            var cards = new MotionCardGroup(new IMotionCard[] { card }); var alarms = new MachineAlarmService();
            var identity = new LocalIdentityService(Path.Combine(root, "TestIdentity")); identity.BeginLocalAdministratorSession();
            var runtime = new MachineRuntime(cards, alarms, new LogicalIoEmergencyStopStatus(card, "EmergencyStop"), controlInputIo: card);
            runtime.OperatorIdentity = identity;
            var panel = store.LoadJson<JObject>(DeviceProject.MachineId, "HardwareConfig/SafetyInterlock.json");
            runtime.ConfigurePanelMode((string)panel["modeSource"], (string)panel["startSource"]);
            TaskMonitorSession session = null; TaskMachineOperations operations = null; Exception failure = null;
            try
            {
                await controller.InitializeAsync(); await runtime.ConnectAsync(CancellationToken.None);
                // 与正式Host连接入口一致：逻辑急停监控不能代替当前卡租约的插补安全绑定。
                string emergencyName = ((string)panel["emergencyStopInputName"] ?? string.Empty).Trim();
                var emergencyInput = io["digitalInputs"].ToObject<List<DigitalIoHardwareDefinition>>()
                    .SingleOrDefault(input => string.Equals(input.Name, emergencyName, StringComparison.OrdinalIgnoreCase));
                Require((int?)panel["schemaVersion"] == 1 && emergencyName.Length > 0 && emergencyInput != null
                    && string.Equals(emergencyInput.ControllerId, card.ControllerId, StringComparison.OrdinalIgnoreCase),
                    "工程急停输入缺失、重名或不属于当前软件控制卡，不能绑定插补安全输入。");
                await card.BindCoordinatedEmergencyInputAsync(emergencyInput.Channel, emergencyInput.ActiveHigh, CancellationToken.None);
                foreach (IAxis axis in card.Axes) await axis.EnableServoAsync(CancellationToken.None);
                await runtime.SelectPanelModeAsync(PanelMode.Manual, identity.CurrentSession.Version, CancellationToken.None);
                var variableDocument = store.LoadJson<DeviceVariableConfigurationDocument>(DeviceProject.MachineId, "Parameters/DeviceVariables.json");
                variableDocument.Validate(); var variables = new DeviceVariableStore(variableDocument.Variables);
                var loader = typeof(MainWindow).Assembly.GetType("MotionControl.Host.Wpf.Tasks.HostTaskSessionLoader", true);
                session = Invoke<TaskMonitorSession>(loader, "Load", store, DeviceProject.MachineId, cards, card, variables, runtime,
                    runtime.ConnectionSessionId.Value, actions ?? new DeviceActionRegistry());
                runtime.ConfigurePreparations(Invoke<IReadOnlyList<IStationPreparation>>(loader, "LoadPreparations", store, DeviceProject.MachineId, session, actions));
                session.Publish(DeviceProject.MachineId);
                Require(!session.IsExample && session.TaskDevice is MachineTaskDevice, "正式装载退回了离线设备。");
                await Bounded(runtime.PrepareAsync("DeviceReady", CancellationToken.None), 30000);
                Require(session.Machine.GetSnapshot().Stations.All(station => station.CompletedCycles == 0), "准备阶段启动了生产。");
                await AssertStoppedAsync(card, true);
                Console.WriteLine("PASS: " + scenario.Name + " 正式装载、独立回零、待机反馈；生产仍未启动。");
                await runtime.SelectPanelModeAsync(PanelMode.Auto, identity.CurrentSession.Version, CancellationToken.None);
                operations = ((MachineTaskDevice)session.TaskDevice).CreateOperations(session.Machine);
                await Bounded(operations.ResetAsync(), 10000); controller.SetInput(1, true);
                await Bounded(operations.StartAsync(), 10000);
                long Completed() => session.Machine.GetSnapshot().Stations.Single(station => station.StationId == scenario.CompletedStation).CompletedCycles;
                bool Drained() => scenario.Outputs.Values.All(channel => !controller.Output(channel))
                    && Enumerable.Range(0, scenario.Axes.Length).All(index => {
                        var state = controller.Axis(index); return !(bool)state["moving"] && Math.Abs((double)state["velocity"]) < .001
                            && Math.Abs((double)state["position"]) < .05;
                    }) && (scenario.Key != "buffer" || controller.Input(7) && controller.Input(11));
                // 仅验收程序确认没有待提交的新路径；外部设备模型仍只看真实轴/IO产生反馈。
                bool PathWaitingForSource() => scenario.Key != "path" || session.Machine.GetSnapshot().Stations
                    .Single(station => station.StationId == scenario.CompletedStation).Run?.Nodes.Any(node =>
                        node.Name == "等待SourcePresent有效" && node.State == MotionControl.TaskEngine.Execution.TaskNodeState.Waiting) == true;
                await UntilHealthyAsync(controller, session, () => Completed() >= cycles, 60000, "未完成指定循环。");
                JObject pathPause = null;
                if (scenario.Key == "path")
                {
                    // 完成的轨迹不重放；暂停放在真实检测等待，不能中断路径后假装可续跑。
                    controller.SetInput(1, false);
                    await UntilHealthyAsync(controller, session, () => Drained() && !controller.Input(8) && PathWaitingForSource(), 10000, "路径本轮未排空到检测关闭的待机位。");
                    controller.SetFault(true); // 已读DI8=false后冻结独立检测反馈，建立稳定的实际等待。
                    controller.SetInput(1, true);
                    await UntilHealthyAsync(controller, session, () => {
                        var z = controller.Axis(2);
                        return !controller.Output(4) && controller.Output(8) && !controller.Input(8)
                            && !(bool)z["moving"] && Math.Abs((double)z["position"] - 5) < .05;
                    }, 15000, "路径没有进入加工完成后的实际检测等待。");
                }
                await Bounded(operations.PauseAsync(), 15000);
                Require(session.Machine.IsAutomaticPauseConfirmed, "暂停未确认。"); await AssertStoppedAsync(card, false);
                long paused = Completed(); await Task.Delay(250); Require(Completed() == paused, "暂停后仍增加完成周期。");
                long pathEdgesAtPause = scenario.Key == "path" ? (int)controller.ReadToolEvidence()["risingEdges"] : 0;
                if (scenario.Key == "path") { controller.SetInput(1, false); controller.SetFault(false); }
                await Bounded(operations.ResetAsync(), 10000); await Bounded(operations.StartAsync(), 10000);
                await UntilHealthyAsync(controller, session, () => Completed() > paused, 20000, "显式继续后没有新周期。");
                if (scenario.Key == "path")
                {
                    await UntilHealthyAsync(controller, session, () => Drained() && !controller.Input(8) && PathWaitingForSource(), 10000, "检测继续后没有返回待机。");
                    long resumedEdges = (int)controller.ReadToolEvidence()["risingEdges"];
                    Require(resumedEdges == pathEdgesAtPause, "检测等待继续时重放了已完成路径或加工输出。");
                    pathPause = new JObject { ["phase"] = "InspectionWait", ["toolRisingEdgesBefore"] = pathEdgesAtPause,
                        ["toolRisingEdgesAfter"] = resumedEdges, ["interruptedPathResumeSupported"] = false };
                    controller.SetInput(1, true);
                }
                Console.WriteLine("PASS: 实际生产完成至少" + cycles + "周期，" + (scenario.Key == "path"
                    ? "检测等待暂停停稳、保步继续且加工输出未重放；未验收轨迹中断续跑。" : "暂停停稳、保步并显式继续。"));

                JObject backpressure = null;
                if (scenario.Key == "buffer")
                {
                    controller.SetInput(2, false);
                    long InfeedCompleted() => session.Machine.GetSnapshot().Stations.Single(station => station.StationId == "Infeed").CompletedCycles;
                    bool At(int axis, double position) { var state = controller.Axis(axis); return !(bool)state["moving"] && Math.Abs((double)state["position"] - position) < 0.05; }
                    await UntilHealthyAsync(controller, session, () => controller.Input(6) && controller.Input(10)
                        && !controller.Input(7) && !controller.Input(11) && controller.Input(5) && controller.Input(8)
                        && At(0, 0) && At(1, 10) && InfeedCompleted() >= Completed() + 2, 12000,
                        "出口堵塞后没有同时保留分拣夹爪和缓存中的两个产品。");
                    long blocked = Completed(), upstreamBlocked = InfeedCompleted(); await Task.Delay(400);
                    Require(Completed() == blocked && InfeedCompleted() == upstreamBlocked && controller.Input(6) && controller.Input(10)
                        && At(0, 0) && At(1, 10), "出口堵塞时上下游仍继续完成或丢失了任一物料反馈。");
                    backpressure = new JObject { ["infeedCycles"] = upstreamBlocked, ["sortCycles"] = blocked,
                        ["bufferPresent"] = true, ["sortPartPresent"] = true, ["stableObservationMs"] = 400 };
                    controller.SetInput(2, true);
                    await UntilHealthyAsync(controller, session, () => Completed() > blocked && InfeedCompleted() > upstreamBlocked,
                        15000, "出口恢复后上下游没有逐级继续交接。");
                    Console.WriteLine("PASS: 出口堵塞保留分拣及缓存两个产品，两站停等，条件恢复后逐级继续。");
                }

                controller.SetFault(true);
                await DeviceController.UntilAsync(() => { controller.CheckPlant(); return session.Machine.GetSnapshot().State == TaskMachineState.Faulted; },
                    15000, "动作反馈故障没有产生停机报警。");
                Require(alarms.Alarms.Any(alarm => alarm.Definition.Code == "SCENARIO_FEEDBACK_TIMEOUT"), "动作故障没有进入实际报警服务。");
                await AssertStoppedAsync(card, false);
                long completedAtFault = Completed();
                controller.SetFault(false);
                await Bounded(operations.ResetAsync(), 10000); await Bounded(operations.StartAsync(), 10000);
                await UntilHealthyAsync(controller, session, () => Completed() > completedAtFault, 20000, "故障修复后未完成原工步或继续生产。");
                Console.WriteLine("PASS: 独立反馈超时、停机报警、停稳及同会话修复续跑。");

                // 先撤去来料，完成在途产品并回到下一次等待，再请求暂停和正常退出。
                controller.SetInput(1, false);
                await UntilHealthyAsync(controller, session, () => Drained() && PathWaitingForSource(), 10000, "在途产品未清空或机构未返回待机。");
                await Bounded(operations.PauseAsync(), 15000); await AssertStoppedAsync(card, false);
                JObject toolEvidence = null;
                if (scenario.Key == "path")
                {
                    toolEvidence = controller.ReadToolEvidence();
                    Require((long)toolEvidence["activeSamples"] > 0 && (int)toolEvidence["risingEdges"] > 0
                        && (int)toolEvidence["fallingEdges"] > 0 && !controller.Output(4), "实际加工输出读回缺少开/关边沿证据。");
                    Console.WriteLine("PASS: 加工输出实际开关读回及20ms位置近邻采样；非精确同步测量。");
                }
                File.WriteAllText(Path.Combine(root, "DeviceScenarioResult.json"), new JObject { ["scenario"] = scenario.Key,
                    ["completedCycles"] = Completed(), ["requestedCycles"] = cycles, ["pauseVerified"] = true,
                    ["feedbackAlarmRecovered"] = true, ["backpressureVerified"] = scenario.Key == "buffer",
                    ["publishedSessionId"] = session.PublishedMetadata.SessionId.ToString(), ["backpressure"] = backpressure,
                    ["pathPause"] = pathPause, ["toolFeedback"] = toolEvidence }.ToString());
            }
            catch (Exception error) { failure = error; }
            finally
            {
                try
                {
                    if (session != null)
                    {
                        await runtime.BeginShutdownAsync(CancellationToken.None);
                        if (operations != null) await Bounded(operations.AbortAsync(), 15000);
                        else await Bounded(session.Machine.AbortAsync(), 15000);
                        // 沿用正式Host：仅有Blocked资源时保留交接，正常空闲会话走常规关闭。
                        bool preserveBlocked = session.TaskDevice.ReadResources()
                            .Any(resource => resource.State == MotionControl.TaskEngine.Resources.TaskResourceState.Blocked);
                        await Bounded(preserveBlocked ? session.Machine.CloseForShutdownAsync() : session.Machine.CloseAsync(), 15000);
                    }
                    if (card.IsConnected) { await AssertStoppedAsync(card, false); await runtime.DisconnectAsync(CancellationToken.None); }
                    await controller.CloseConfirmedAsync();
                }
                catch (Exception cleanup)
                {
                    File.WriteAllText(Path.Combine(root, "DeviceScenarioUnconfirmed.json"), new JObject {
                        ["processId"] = controller.Process.Id, ["reason"] = cleanup.ToString(), ["originalError"] = failure?.ToString() }.ToString());
                    failure = failure == null ? cleanup : new AggregateException("验收及收尾均有失败，保留原始原因和控制器。", failure, cleanup);
                }
                finally
                {
                    var modelCleanup = controller.StopModelTransport();
                    if (modelCleanup != null) failure = failure == null ? modelCleanup
                        : new AggregateException("验收与设备模型收尾均失败。", failure, modelCleanup);
                }
            }
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
            Console.WriteLine("PASS: " + scenario.Name + " 全部样例轴、输出及本轮控制器已确认收尾。");
        }

        private static T Invoke<T>(Type type, string method, params object[] arguments)
        {
            try { return (T)type.GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, arguments); }
            catch (TargetInvocationException error) when (error.InnerException != null)
            { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
        }
        private static async Task AssertStoppedAsync(VirtualMotionCard card, bool homed)
        {
            foreach (IAxis axis in card.Axes)
            {
                var state = await axis.ReadStatusAsync(CancellationToken.None);
                Require(state.HasStoppedMotionFeedback() && (!homed || state.Homed), "轴未确认停止或回零：" + axis.Name);
            }
        }
        private static Task UntilHealthyAsync(DeviceController controller, TaskMonitorSession session, Func<bool> condition, int milliseconds, string reason)
            => DeviceController.UntilAsync(() => {
                controller.CheckPlant(); var snapshot = session.Machine.GetSnapshot();
                if (snapshot.State == TaskMachineState.Faulted) throw new InvalidOperationException("生产发生非预期故障："
                    + string.Join(Environment.NewLine, snapshot.Faults.Select(fault => fault.Source + ":" + (fault.Error?.ToString() ?? fault.Message)))
                    + Environment.NewLine + string.Join(Environment.NewLine, snapshot.Stations.Where(station => station.Run?.Error != null)
                        .Select(station => "工位 " + station.StationId + " / 运行 " + station.Run.RunId + Environment.NewLine + station.Run.Error)));
                return condition();
            }, milliseconds, reason);
        private static async Task Bounded(Task task, int milliseconds)
        {
            if (await Task.WhenAny(task, Task.Delay(milliseconds)) != task) throw new TimeoutException("设备操作未在期限内收尾。");
            await task;
        }
        private static void Require(bool value, string reason) { if (!value) throw new InvalidOperationException(reason); }
    }
}
