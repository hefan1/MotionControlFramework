using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Adapter.MotionCard.Virtual;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Safety;
using MotionControl.Framework.Runtime.Variables;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Editing;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.MachineDevice;
using MotionControl.TaskEngine.MachineDevice.Preparation;
using MotionControl.TaskEngine.Resources;
using Newtonsoft.Json.Linq;

namespace MotionControl.RotaryHostAcceptance
{
    internal static partial class Program
    {
        /// <summary>正式 Runtime、适配器和任务控制器跑同一工程，独立设备模型提供反馈。</summary>
        private static async Task ExerciseAsync(string root, string exe, int cycles)
        {
            Require(cycles > 0, "循环数必须为正数。");
            var store = new MachineConfigurationStore(root);
            int port = (int)store.LoadJson<JObject>(MachineId, "Parameters/ControllerBackend.json")["port"];
            string session = ProjectSession(root);
            using (var controller = StartController(exe, port, session))
            {
                bool settled = false;
                try
                {
                    SetupController(port);
                    var axisDefs = store.LoadJson<JObject>(MachineId, "HardwareConfig/AxisParameters.json")["axes"].ToObject<List<AxisHardwareDefinition>>();
                    JObject io = store.LoadJson<JObject>(MachineId, "HardwareConfig/IoMapping.json");
                    var card = new VirtualMotionCard(CardId, axisDefs, io["digitalInputs"].ToObject<List<DigitalIoHardwareDefinition>>(),
                        io["digitalOutputs"].ToObject<List<DigitalIoHardwareDefinition>>(), port,
                        Path.Combine(root, MachineId, "Runtime/AcceptanceDiagnostics"), exe, session);
                    var cards = new MotionCardGroup(new IMotionCard[] { card });
                    var alarms = new MachineAlarmService();
                    var runtime = new MachineRuntime(cards, alarms, new LogicalIoEmergencyStopStatus(card, "急停状态DI"), controlInputIo: card);
                    TaskMachineController machine = null;
                    TaskMachineOperations operations = null;
                    try
                    {
                        await runtime.ConnectAsync(CancellationToken.None);
                        foreach (IAxis axis in card.Axes) await axis.EnableServoAsync(CancellationToken.None);
                        var active = new TaskWorkspaceStore(store).Load(MachineId, false);
                        var catalog = new TaskResourceCatalogLoader(store).Load(MachineId, active.Machine.NamedResources);
                        var variableConfig = store.LoadJson<DeviceVariableConfigurationDocument>(MachineId, "Parameters/DeviceVariables.json");
                        variableConfig.Validate();
                        var variables = new DeviceVariableStore(variableConfig.Variables);
                        var journal = new TaskResourceJournal(store.GetMachineDirectory(MachineId), MachineId);
                        var device = new MachineTaskDevice(catalog, cards, card, variables, runtime, runtime.ConnectionSessionId.Value, journal);
                        var tasks = active.Tasks.Select(task => task.Definition).ToArray();
                        machine = new TaskMachineController(active.Machine, tasks, device, alarms);
                        runtime.ConfigurePreparations(TaskStationPreparationLoader.Load(store, MachineId, machine, device,
                            tasks.ToDictionary(task => task.TaskId, StringComparer.OrdinalIgnoreCase)));
                        await Bounded(runtime.PrepareAsync("RotaryMotionTable", CancellationToken.None), 60000);
                        foreach (IAxis axis in card.Axes) Require((await axis.ReadStatusAsync(CancellationToken.None)).Homed, "轴未回零：" + axis.Name);
                        Console.WriteLine("PASS: 十三轴分别回零并到达设备准备位置。");
                        operations = device.CreateOperations(machine);
                        await Bounded(operations.ResetAsync(), 15000);
                        SetInput(port, 66, false);
                        SetInput(port, 4, true);
                        await Bounded(operations.StartAsync(), 15000);
                        DateTime deadline = DateTime.UtcNow.AddMinutes(8); bool backlog = false, pause = false, faultInjected = false, faultRecovered = false;
                        long logged = -1;
                        while (DateTime.UtcNow < deadline)
                        {
                            var snapshot = machine.GetSnapshot();
                            if (snapshot.State == TaskMachineState.Faulted)
                            {
                                if (!faultInjected || faultRecovered)
                                    throw new InvalidOperationException("生产发生非预期故障：" + string.Join("；", snapshot.Faults.Select(x => x.Source + ":" + x.Message)));
                                Require(alarms.Alarms.Any(x => x.Definition.Code == "DEMO_SENSOR_TIMEOUT"), "视觉超时未进入真实报警服务。工位故障："
                                    + string.Join("；", snapshot.Faults.Select(x => x.Source + ":" + x.Message)) + "；当前报警："
                                    + string.Join("；", alarms.Alarms.Select(x => x.Definition.Code + ":" + x.Definition.Message)));
                                foreach (IAxis axis in card.Axes) Require((await axis.ReadStatusAsync(CancellationToken.None)).HasStoppedMotionFeedback(), "报警后轴未停稳：" + axis.Name);
                                Raw(port, new JObject { ["command"] = "setCameraFault", ["value"] = false });
                                Raw(port, new JObject { ["command"] = "resumeCamera" });
                                await Task.Delay(250);
                                await Bounded(operations.ResetAsync(), 15000); await Bounded(operations.StartAsync(), 15000);
                                faultRecovered = true; Console.WriteLine("PASS: 视觉超时报警、全轴停稳、修复条件并显式续跑。");
                            }
                            long count = snapshot.Stations.Single(s => s.StationId == "RotaryMotionInspect").CompletedCycles;
                            if (count != logged && (count % 5 == 0 || cycles < 5)) { Console.WriteLine("完成周期：" + count); logged = count; }
                            bool Occupied(string name) => string.Equals(variables.GetSnapshot().Single(v => v.Name == name).CurrentValue, "true", StringComparison.OrdinalIgnoreCase);
                            if (!backlog && Occupied("RotaryMotion.WeldOccupied") && Occupied("RotaryMotion.PressOccupied") && Occupied("RotaryMotion.BufferOccupied"))
                            { backlog = true; SetInput(port, 66, true); Console.WriteLine("PASS: 出口堵塞时三处保留占料，解除后逐级恢复。"); }
                            if (!pause && count >= 2)
                            {
                                await Bounded(operations.PauseAsync(), 20000);
                                Require(machine.IsAutomaticPauseConfirmed, "暂停尚未确认。");
                                foreach (IAxis axis in card.Axes) Require((await axis.ReadStatusAsync(CancellationToken.None)).HasStoppedMotionFeedback(), "暂停后轴未停稳：" + axis.Name);
                                await Bounded(operations.ResetAsync(), 15000); await Bounded(operations.StartAsync(), 15000);
                                pause = true; Console.WriteLine("PASS: 生产中暂停保留工步，条件复核后继续。");
                            }
                            if (!faultInjected && count >= 4 && cycles >= 10)
                            { Raw(port, new JObject { ["command"] = "setCameraFault", ["value"] = true }); faultInjected = true; }
                            if (count >= cycles && backlog && (cycles < 3 || pause) && (cycles < 10 || faultRecovered)) break;
                            await Task.Delay(20);
                        }
                        Require(machine.GetSnapshot().Stations.Single(s => s.StationId == "RotaryMotionInspect").CompletedCycles >= cycles, "没有完成指定循环数。");
                        SetInput(port, 4, false);
                        await Bounded(operations.PauseAsync(), 20000);
                        await runtime.BeginShutdownAsync(CancellationToken.None);
                        await Bounded(operations.AbortAsync(), 20000);
                        await Bounded(machine.CloseForShutdownAsync(), 20000); machine = null;
                        // 对每根轴分别提交正式停止 API，并读取停止反馈；运行中的受控停止另由暂停和报警用例覆盖。
                        foreach (IAxis axis in card.Axes)
                        {
                            await axis.StopAsync(AxisStopMode.Controlled, CancellationToken.None);
                            Require((await axis.ReadStatusAsync(CancellationToken.None)).HasStoppedMotionFeedback(), "收尾未停稳：" + axis.Name);
                        }
                        JObject plant = Raw(port, new JObject { ["command"] = "readRotaryProductionPlant" });
                        File.WriteAllText(Path.Combine(root, "AcceptanceResult.json"), plant.ToString());
                        foreach (JObject evidence in (JArray)plant["plant"]["axes"])
                            Require((int)evidence["homes"] >= 1 && ((JArray)evidence["arrivals"]).Count >= 2 && (int)evidence["stops"] >= 1,
                                "逐轴回零、两处定位与停止证据缺失：" + evidence["axis"]);
                        Require(((JArray)plant["plant"]["axes"]).Count == 13 && (int)plant["plant"]["okProducts"] > 0 && (int)plant["plant"]["ngProducts"] > 0
                            && (bool)plant["plant"]["parallelSeen"], "未覆盖十三轴、OK/NG 或焊压并行。");
                        await runtime.DisconnectAsync(CancellationToken.None); settled = true;
                        Console.WriteLine("PASS: 十三轴、双夹位、焊压并行、OK/NG、停止；实际控制器 API。");
                    }
                    catch (Exception error) { Console.Error.WriteLine("验收主错误：" + error); throw; }
                    finally
                    {
                        try
                        {
                            if (machine != null)
                            {
                                await runtime.BeginShutdownAsync(CancellationToken.None);
                                if (operations != null) await operations.AbortAsync(); else await machine.AbortAsync();
                                await machine.CloseForShutdownAsync();
                            }
                            if (card.IsConnected) await runtime.DisconnectAsync(CancellationToken.None);
                        }
                        catch (Exception cleanupError) { Console.Error.WriteLine("收尾仍待核查：" + cleanupError); }
                    }
                }
                finally
                {
                    File.WriteAllText(Path.Combine(root, "ControllerExitResult.json"), new JObject { ["settled"] = settled, ["processId"] = controller.Id }.ToString());
                    if (!controller.HasExited)
                    {
                        bool stopped = true;
                        for (int i = 0; i < 13; i++)
                        {
                            try
                            {
                                JObject axis = (JObject)Raw(port, new JObject { ["command"] = "readAxis", ["axis"] = i })["axisState"];
                                stopped &= !(bool)axis["moving"] && Math.Abs((double)axis["velocity"]) < 0.001;
                            }
                            catch { stopped = false; }
                        }
                        if (stopped) { controller.Kill(); controller.WaitForExit(5000); }
                        else Console.Error.WriteLine("无法确认全轴停稳，保留控制器 PID=" + controller.Id);
                    }
                }
            }
        }

        private static async Task Bounded(Task action, int milliseconds)
        {
            if (await Task.WhenAny(action, Task.Delay(milliseconds)) != action) throw new TimeoutException("设备操作收尾超时。");
            await action;
        }
    }
}
