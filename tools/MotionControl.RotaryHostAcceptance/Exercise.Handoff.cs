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
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.MachineDevice;
using MotionControl.TaskEngine.MachineDevice.Preparation;
using MotionControl.TaskEngine.Resources;
using Newtonsoft.Json.Linq;

namespace MotionControl.RotaryHostAcceptance
{
    internal static partial class Program
    {
        /// <summary>13 轴独立工程：在双夹持交接点核对停机、未知反馈拒绝和原工步恢复。</summary>
        private static async Task ExerciseHandoffAsync(string root, string exe)
        {
            root = Path.GetFullPath(root);
            Require(File.Exists(Path.Combine(root, "ProjectSession.id")) && !File.Exists(Path.Combine(root, "HandoffVerification.json")),
                "请先用 create 创建全新的 13 轴工程；旧验收和恢复记录不能覆盖。");
            var store = new MachineConfigurationStore(root);
            int port = (int)store.LoadJson<JObject>(MachineId, "Parameters/ControllerBackend.json")["port"];
            JObject io = store.LoadJson<JObject>(MachineId, "HardwareConfig/IoMapping.json");
            Require(io["digitalInputs"].Any(row => (string)row["name"] == "下料交接许可" && (int)row["channel"] == 89),
                "工程没有本轮独立下料交接许可 DI89，请重新创建工程。");
            string evidenceDir = Path.Combine(root, "HandoffEvidence");
            Directory.CreateDirectory(evidenceDir);
            using (var controller = StartController(exe, port, ProjectSession(root)))
            {
                MachineRuntime runtime = null;
                TaskMachineController machine = null;
                TaskMachineOperations operations = null;
                VirtualMotionCard card = null;
                MachineAlarmService alarms = null;
                bool phasePassed = false, stopped = false, disconnected = false, evidenceSaved = false;
                string failure = null, cleanupFailure = null;
                string closureDisposition = "停止或现场反馈仍待核查；未声明 clean。";
                int clampChannel = -1;
                try
                {
                    SetupController(port);
                    SetInput(port, 89, false);
                    var axisDefs = store.LoadJson<JObject>(MachineId, "HardwareConfig/AxisParameters.json")["axes"]
                        .ToObject<List<AxisHardwareDefinition>>();
                    card = new VirtualMotionCard(CardId, axisDefs,
                        io["digitalInputs"].ToObject<List<DigitalIoHardwareDefinition>>(),
                        io["digitalOutputs"].ToObject<List<DigitalIoHardwareDefinition>>(), port,
                        Path.Combine(root, MachineId, "Runtime/AcceptanceDiagnostics"), exe, ProjectSession(root));
                    var cards = new MotionCardGroup(new IMotionCard[] { card });
                    alarms = new MachineAlarmService();
                    runtime = new MachineRuntime(cards, alarms,
                        new LogicalIoEmergencyStopStatus(card, "急停状态DI"), controlInputIo: card);
                    await runtime.ConnectAsync(CancellationToken.None);
                    foreach (IAxis axis in card.Axes) await axis.EnableServoAsync(CancellationToken.None);
                    var active = new TaskWorkspaceStore(store).Load(MachineId, false);
                    var catalog = new TaskResourceCatalogLoader(store).Load(MachineId, active.Machine.NamedResources);
                    var variableConfig = store.LoadJson<DeviceVariableConfigurationDocument>(MachineId, "Parameters/DeviceVariables.json");
                    variableConfig.Validate();
                    var variables = new DeviceVariableStore(variableConfig.Variables);
                    var journal = new TaskResourceJournal(store.GetMachineDirectory(MachineId), MachineId);
                    var device = new MachineTaskDevice(catalog, cards, card, variables, runtime,
                        runtime.ConnectionSessionId.Value, journal);
                    var tasks = active.Tasks.Select(task => task.Definition).ToArray();
                    machine = new TaskMachineController(active.Machine, tasks, device, alarms);
                    runtime.ConfigurePreparations(TaskStationPreparationLoader.Load(store, MachineId, machine, device,
                        tasks.ToDictionary(task => task.TaskId, StringComparer.OrdinalIgnoreCase)));
                    await Bounded(runtime.PrepareAsync("RotaryMotionTable", CancellationToken.None), 60000);
                    Require(card.Axes.Count() == 13, "正式设备轴数不是 13。");
                    foreach (IAxis axis in card.Axes)
                        Require((await axis.ReadStatusAsync(CancellationToken.None)).Homed, "准备后轴未回零：" + axis.Name);
                    operations = device.CreateOperations(machine);
                    await Bounded(operations.ResetAsync(), 15000);
                    // 首件未到时，焊接、压合和检测工位应保持待命；空等本身不是设备故障。
                    SetInput(port, 4, false);
                    await Bounded(operations.StartAsync(), 15000);
                    await Task.Delay(12000);
                    TaskMachineSnapshot idle = machine.GetSnapshot();
                    Require(idle.Stations.Where(station => station.StationId == "RotaryMotionWeld"
                        || station.StationId == "RotaryMotionPress")
                        .All(station => station.State == StationTaskState.WaitingRequest),
                        "焊接和压合工位未保持请求待命。");
                    Require(!idle.Resources.Any(item => item.State == TaskResourceState.Held
                        && item.Resources.Contains("Zone:RotaryMotionWeld")),
                        "首件未到时，上料等待不应占用焊接加工区。");
                    Require(idle.State != TaskMachineState.Faulted
                        && runtime.State != MachineRunState.Alarmed,
                        "首件未到的正常空等被误判为设备故障："
                        + string.Join("；", idle.Faults.Select(item => item.Message)));
                    SetInput(port, 4, true);
                    await WaitHandoffAsync(() =>
                    {
                        var snapshot = machine.GetSnapshot();
                        var table = snapshot.Stations.Single(station => station.StationId == "RotaryMotionTable");
                        JObject plant = ReadHandoffPlant(port);
                        if (snapshot.State == TaskMachineState.Faulted)
                            throw new InvalidOperationException("进入交接前设备故障：" + string.Join("；", snapshot.Faults.Select(item => item.Message)));
                        return (string)plant["transfer"] == "Shared" && table.Run != null
                            && table.Run.Nodes.Any(node => node.Name == "等待下料交接许可" && node.State == TaskNodeState.Waiting);
                    }, 90000, "没有到达双夹持的下料交接许可等待点。");
                    clampChannel = ReadPressCarrierClamp(port);
                    Require(ReadOutput(port, clampChannel) && ReadOutput(port, 51), "共同夹持输出没有同时保持。");
                    Require(ReadMaterial(port, clampChannel == 41 ? "A夹位" : "B夹位") == "present"
                        && ReadMaterial(port, "下料位") == "present", "共同夹持物料反馈不真实。");
                    SaveHandoffEvidence(evidenceDir, "01-shared-before-pause", port, runtime, machine, alarms);
                    await Bounded(operations.PauseAsync(), 20000);
                    Require(machine.IsAutomaticPauseConfirmed, "停止没有确认全部轴和任务收尾。");
                    await RequireAllHandoffAxesStoppedAsync(card);
                    Require(ReadOutput(port, clampChannel) && ReadOutput(port, 51), "暂停错误释放了双夹具。");
                    JObject paused = SaveHandoffEvidence(evidenceDir, "02-paused-held", port, runtime, machine, alarms);
                    string carrier = clampChannel == 41 ? "A夹位" : "B夹位";
                    Raw(port, new JObject { ["command"] = "setMaterialSensorState", ["name"] = carrier, ["state"] = "unknown" });
                    Require(ReadMaterial(port, carrier) == "unknown", "物料未知状态未注入。");
                    SaveHandoffEvidence(evidenceDir, "03-unknown", port, runtime, machine, alarms);
                    await Bounded(operations.ResetAsync(), 15000);
                    SetInput(port, 89, true);
                    await Bounded(operations.StartAsync(), 15000);
                    await WaitHandoffAsync(() => machine.GetSnapshot().State == TaskMachineState.Faulted,
                        15000, "未知反馈未阻止松夹并锁存任务故障。");
                    await WaitHandoffAsync(() => runtime.State == MachineRunState.Alarmed,
                        15000, "任务故障后正式 Runtime 未同步到报警状态。");
                    TaskMachineSnapshot faulted = machine.GetSnapshot();
                    SaveHandoffEvidence(evidenceDir, "04-fault-held", port, runtime, machine, alarms);
                    Require(faulted.Faults.Any(item => item.Message.Contains("下发前复核") && item.Message.Contains(carrier + "有料")),
                        "任务故障没有指出原夹位物料反馈：" + string.Join("；", faulted.Faults.Select(item => item.Message)));
                    await RequireAllHandoffAxesStoppedAsync(card);
                    Require(ReadOutput(port, clampChannel) && ReadOutput(port, 51), "未知反馈后双夹持输出未保持。");
                    Require((string)ReadHandoffPlant(port)["transfer"] == "Shared", "未知反馈后交接占用丢失。");
                    Require(faulted.Resources.Any(item => item.State == TaskResourceState.Held
                        && item.Resources.Contains("Zone:RotaryMotionPress")), "交接故障未保留压合共享区域。");
                    SetInput(port, 4, false);
                    Raw(port, new JObject { ["command"] = "setMaterialSensorState", ["name"] = carrier, ["state"] = "present" });
                    Require(ReadMaterial(port, carrier) == "present", "原夹位反馈尚未恢复。");
                    SaveHandoffEvidence(evidenceDir, "05-feedback-restored", port, runtime, machine, alarms);
                    await Bounded(operations.ResetAsync(), 15000);
                    await Bounded(operations.StartAsync(), 15000);
                    await WaitHandoffAsync(() => (string)ReadHandoffPlant(port)["transfer"] == "Transit",
                        15000, "没有从原交接工步继续到在途阶段。");
                    JObject resumed = SaveHandoffEvidence(evidenceDir, "06-original-step-continued", port, runtime, machine, alarms);
                    Require(!ReadOutput(port, clampChannel) && ReadOutput(port, 51), "恢复时未按先承接再松开原夹位顺序执行。");
                    foreach (string counter in new[] { "picks", "welds", "presses", "rotations" })
                        Require((int)paused["plant"][counter] == (int)resumed["plant"][counter],
                            "恢复重做了前面的工艺动作：" + counter);
                    // 原夹位松开后，下料轴回撤是下一步；允许这一次新指令，但不能重做到承接位的运动。
                    Require(AxisMoves(resumed, 0) >= AxisMoves(paused, 0)
                        && AxisMoves(resumed, 0) <= AxisMoves(paused, 0) + 1,
                        "恢复重做了下料轴承接动作，或提前下发了多次回撤。");
                    SetInput(port, 4, true);
                    await WaitHandoffAsync(() =>
                    {
                        JObject current = ReadHandoffPlant(port);
                        return (int)current["rotations"] > (int)paused["plant"]["rotations"]
                            && (int)current["presses"] > (int)paused["plant"]["presses"]
                            && (int)current["picks"] > (int)paused["plant"]["picks"];
                    }, 60000, "交接恢复后下一件产品没有继续旋转、压合与取料。");
                    SaveHandoffEvidence(evidenceDir, "06-next-product-progress", port, runtime, machine, alarms);
                    phasePassed = true;
                    Console.WriteLine("PASS: 正式 Runtime/Virtual 13 轴 Shared 交接停机保料、未知反馈报警拒绝松夹、原步续跑和下一件产品推进。");
                }
                catch (Exception error)
                {
                    failure = error.ToString();
                    Console.Error.WriteLine("十三轴交接定点验收失败：" + failure);
                }
                finally
                {
                    try
                    {
                        if (machine != null && operations != null && machine.GetSnapshot().State == TaskMachineState.Running)
                            await Bounded(operations.PauseAsync(), 20000);
                        if (runtime != null && card != null && card.IsConnected)
                        {
                            await Bounded(runtime.BeginShutdownAsync(CancellationToken.None), 15000);
                            if (operations != null) await Bounded(operations.AbortAsync(), 20000);
                            else if (machine != null) await Bounded(machine.AbortAsync(), 20000);
                            await RequireAllHandoffAxesStoppedAsync(card);
                            stopped = true;
                            if (machine != null)
                            {
                                await Bounded(machine.CloseForShutdownAsync(), 20000);
                                SaveHandoffEvidence(evidenceDir, "07-shutdown-retained", port, runtime, machine, alarms);
                            }
                            await Bounded(runtime.DisconnectAsync(CancellationToken.None), 20000);
                            disconnected = true;
                        }
                    }
                    catch (Exception error)
                    {
                        cleanupFailure = error.ToString();
                        Console.Error.WriteLine("停止或退出交接未确认，保留设备模型进程：" + cleanupFailure);
                    }
                    try
                    {
                        JObject final = SaveHandoffEvidence(evidenceDir, "08-final-before-process-close", port, runtime, machine, alarms);
                        bool axesStopped = AllRawHandoffAxesStopped(port);
                        bool materialPresent = new[] { "A夹位", "B夹位", "缓存位", "下料位", "取料夹爪", "上料滑台" }
                            .Any(name => ReadMaterial(port, name) != "empty");
                        closureDisposition = materialPresent
                            ? "在制品及原恢复记录保留待核查；未声明 clean。"
                            : "物料反馈均为空，仍保留本轮故障与恢复证据；未声明 clean。";
                        final["closureDisposition"] = closureDisposition;
                        final["allAxesStopped"] = axesStopped;
                        File.WriteAllText(Path.Combine(evidenceDir, "08-final-before-process-close.json"), final.ToString());
                        evidenceSaved = true;
                        Require(stopped && axesStopped && disconnected, "轴停稳或正式设备断连未确认，不能结束模型进程。");
                    }
                    catch (Exception error)
                    {
                        cleanupFailure = (cleanupFailure == null ? "" : cleanupFailure + Environment.NewLine) + error;
                        Console.Error.WriteLine("收尾证据仍待核查，保留设备模型进程：" + error.Message);
                    }
                    if (stopped && disconnected && evidenceSaved && !controller.HasExited)
                    {
                        // 控制器没有远程关机命令。进程终止发生在轴停稳、正式断连和证据保存之后，不代表停机动作。
                        controller.Kill();
                        controller.WaitForExit(5000);
                    }
                    var result = new JObject { ["scenarioPassed"] = phasePassed, ["controllerProcessId"] = controller.Id,
                        ["stopped"] = stopped, ["disconnected"] = disconnected, ["evidenceSaved"] = evidenceSaved,
                        ["controllerExited"] = controller.HasExited, ["failure"] = failure, ["cleanupFailure"] = cleanupFailure,
                        ["closureDisposition"] = closureDisposition,
                        ["processTermination"] = controller.HasExited ? "确认停轴、断连和证据后结束测试进程" : "保持运行，待核查" };
                    File.WriteAllText(Path.Combine(root, "HandoffVerification.json"), result.ToString());
                }
                if (failure != null || cleanupFailure != null || !phasePassed || !stopped || !disconnected || !evidenceSaved || !controller.HasExited)
                    throw new InvalidOperationException("十三轴交接定点验收或安全收尾未通过；检查 HandoffEvidence 与 HandoffVerification.json。"
                        + (failure == null ? "" : " 原因：" + failure));
            }
        }

        private static JObject ReadHandoffPlant(int port) => (JObject)Raw(port,
            new JObject { ["command"] = "readRotaryProductionPlant" })["plant"];
        private static bool ReadOutput(int port, int channel) => (bool)Raw(port,
            new JObject { ["command"] = "readOutput", ["channel"] = channel })["value"];
        private static string ReadMaterial(int port, string name)
        {
            JObject value = (JObject)Raw(port,
                new JObject { ["command"] = "readMaterialSensors", ["name"] = name })["materialState"];
            bool present = (bool)value["present"], empty = (bool)value["empty"];
            return present == empty ? (present ? "conflict" : "unknown") : present ? "present" : "empty";
        }
        private static int ReadPressCarrierClamp(int port)
        {
            double position = (double)Raw(port, new JObject { ["command"] = "readAxis", ["axis"] = 11 })["axisState"]["position"];
            Require(Math.Abs(Math.Abs(position) - 90) <= 0.01, "共同夹持时转台不在加工位置。");
            return position > 0 ? 41 : 42;
        }
        private static int AxisMoves(JObject evidence, int axis)
        {
            var item = ((JArray)evidence["plant"]["axes"]).OfType<JObject>().Single(value => (int)value["axis"] == axis);
            return (int)item["moves"];
        }
        private static async Task WaitHandoffAsync(Func<bool> condition, int timeoutMs, string reason)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (condition()) return;
                await Task.Delay(50).ConfigureAwait(false);
            }
            throw new TimeoutException(reason);
        }
        private static async Task RequireAllHandoffAxesStoppedAsync(VirtualMotionCard card)
        {
            foreach (IAxis axis in card.Axes)
                Require((await axis.ReadStatusAsync(CancellationToken.None)).HasStoppedMotionFeedback(), "轴未确认停稳：" + axis.Name);
        }
        private static bool AllRawHandoffAxesStopped(int port)
        {
            for (int i = 0; i < 13; i++)
            {
                JObject state = (JObject)Raw(port, new JObject { ["command"] = "readAxis", ["axis"] = i })["axisState"];
                if ((bool)state["moving"] || Math.Abs((double)state["velocity"]) > 0.001) return false;
            }
            return true;
        }
        private static JObject SaveHandoffEvidence(string directory, string name, int port,
            MachineRuntime runtime, TaskMachineController machine, MachineAlarmService alarms)
        {
            TaskMachineSnapshot snapshot = machine?.GetSnapshot();
            string runtimeDirectory = Path.Combine(Path.GetDirectoryName(directory), MachineId, "Runtime");
            var result = new JObject {
                ["capturedAtUtc"] = DateTime.UtcNow.ToString("O"), ["runtimeState"] = runtime?.State.ToString(),
                ["machineState"] = snapshot?.State.ToString(), ["plant"] = ReadHandoffPlant(port),
                ["outputs"] = new JObject(new[] { 40, 41, 42, 49, 51 }.Select(channel =>
                    new JProperty("DO" + channel, ReadOutput(port, channel)))),
                ["material"] = new JObject(new[] { "A夹位", "B夹位", "缓存位", "下料位", "取料夹爪", "上料滑台" }
                    .Select(position => new JProperty(position, ReadMaterial(port, position)))),
                ["axes"] = new JArray(Enumerable.Range(0, 13).Select(axis => new JObject {
                    ["axis"] = axis,
                    ["state"] = Raw(port, new JObject { ["command"] = "readAxis", ["axis"] = axis })["axisState"] })),
                ["resources"] = new JArray(snapshot?.Resources.Select(item => new JObject {
                    ["requestId"] = item.RequestId, ["state"] = item.State.ToString(),
                    ["node"] = item.NodeName, ["resources"] = new JArray(item.Resources) }) ?? Enumerable.Empty<JObject>()),
                ["faults"] = new JArray(snapshot?.Faults.Select(item => new JObject {
                    ["source"] = item.Source, ["message"] = item.Message }) ?? Enumerable.Empty<JObject>()),
                ["alarms"] = new JArray(alarms?.Alarms.Select(item => new JObject {
                    ["code"] = item.Definition.Code, ["message"] = item.Definition.Message }) ?? Enumerable.Empty<JObject>()),
                ["stations"] = new JArray(snapshot?.Stations.Select(item => new JObject {
                    ["station"] = item.StationId, ["state"] = item.State.ToString(), ["cycles"] = item.CompletedCycles,
                    ["detail"] = item.Detail,
                    ["activeNodes"] = new JArray(item.Run?.Nodes.Where(node => node.State == TaskNodeState.Waiting
                        || node.State == TaskNodeState.Failed || node.State == TaskNodeState.Running)
                        .Select(node => new JObject { ["nodeId"] = node.NodeId, ["name"] = node.Name,
                            ["state"] = node.State.ToString(), ["detail"] = node.Detail }) ?? Enumerable.Empty<JObject>())
                }) ?? Enumerable.Empty<JObject>()),
                ["recoveryFiles"] = new JArray(Directory.Exists(runtimeDirectory)
                    ? Directory.GetFiles(runtimeDirectory, "*", SearchOption.AllDirectories)
                        .OrderBy(path => path).Select(path => new JObject {
                            ["path"] = path.Substring(runtimeDirectory.Length + 1),
                            ["bytes"] = new FileInfo(path).Length })
                    : Enumerable.Empty<JObject>())
            };
            File.WriteAllText(Path.Combine(directory, name + ".json"), result.ToString());
            return result;
        }
    }
}
