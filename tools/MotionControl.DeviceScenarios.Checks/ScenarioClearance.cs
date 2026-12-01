using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Adapter.MotionCard.Virtual;
using MotionControl.Framework.Contracts.Clearance;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Safety;
using Newtonsoft.Json.Linq;

namespace MotionControl.DeviceScenarios.Checks
{
    /// <summary>仅处置样例已明确采样的中断现场；复用正式受控清料，不恢复旧任务或生产计数。</summary>
    internal static class ScenarioClearance
    {
        internal static async Task RunAsync(string root, string exe, int expectedPid, string expectedScenario)
        {
            var controller = new DeviceController(root, exe, true);
            if ((expectedScenario != "buffer" && expectedScenario != "path") || controller.Scenario.Key != expectedScenario || controller.Process.Id != expectedPid)
                throw new InvalidOperationException("清料只允许明确指定的原样例控制器。");
            bool path = expectedScenario == "path";
            var profile = path ? PathProfile() : BufferProfile();
            string evidence = Path.Combine(root, "IndependentClearance-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
            Directory.CreateDirectory(evidence);
            var retained = RetainedEvidence(root);
            var store = new MachineConfigurationStore(root);
            var definitions = store.LoadJson<JObject>(DeviceProject.MachineId, "HardwareConfig/AxisParameters.json")["axes"].ToObject<List<AxisHardwareDefinition>>();
            var io = store.LoadJson<JObject>(DeviceProject.MachineId, "HardwareConfig/IoMapping.json");
            var card = new VirtualMotionCard("Card01", definitions, io["digitalInputs"].ToObject<List<DigitalIoHardwareDefinition>>(),
                io["digitalOutputs"].ToObject<List<DigitalIoHardwareDefinition>>(), controller.Port,
                Path.Combine(evidence, "Diagnostics"), controller.Exe, controller.Session);
            var cards = new MotionCardGroup(new IMotionCard[] { card });
            var identity = new LocalIdentityService(Path.Combine(evidence, "Identity")); identity.BeginLocalAdministratorSession();
            var runtime = new MachineRuntime(cards, new MachineAlarmService(), new LogicalIoEmergencyStopStatus(card, "EmergencyStop"), controlInputIo: card);
            runtime.OperatorIdentity = identity;
            runtime.ConfigurePanelMode("screen", "both");
            runtime.ConfigureControlledClearanceProfiles(new[] { profile });
            runtime.SetClearanceRecordCallbacks(
                () => Write(evidence, "Started.json", Snapshot(controller)),
                () => Write(evidence, "ActionsObserved.json", Snapshot(controller)),
                text => File.WriteAllText(Path.Combine(evidence, "Inspection.txt"), text),
                () => Write(evidence, "Settled.json", Snapshot(controller)));
            bool success = false;
            try
            {
                Write(evidence, "Initial.json", Snapshot(controller));
                RequireInitial(controller);
                controller.ResumeExistingModel(); // 不配置控制器；只根据既有物料双反馈恢复外部机构模型。
                await runtime.ConnectAsync(CancellationToken.None);
                await runtime.SelectPanelModeAsync(PanelMode.Manual, identity.CurrentSession.Version, CancellationToken.None);
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40)))
                {
                    await runtime.StartControlledClearanceAsync(profile.Id, runtime.ConnectionSessionId,
                        identity.CurrentSession.Version, runtime.CaptureProductionStartGeneration(), timeout.Token);
                    await runtime.ClearanceCompletion;
                    if (!runtime.IsControlledClearanceCompletionReviewRequired)
                        throw new InvalidOperationException("清料动作未到达正式完成核查状态：" + runtime.StateReason);
                    await runtime.ConfirmCompletedControlledClearanceAsync(path ? "独立路径收尾：三轴原位0停稳，通过正式清料关闭加工输出并等待独立反馈；旧异常和资源记录保留。"
                        : "独立缓存清料：原有缓存产品经实际夹取与出口释放，旧异常和资源记录保留。",
                        runtime.ConnectionSessionId, identity.CurrentSession.Version, runtime.CaptureProductionStartGeneration(), timeout.Token);
                }
                RequireFinal(controller);
                await runtime.BeginShutdownAsync(CancellationToken.None);
                await runtime.VerifyShutdownOutputsAsync(controller.Scenario.Outputs.Keys, CancellationToken.None);
                await runtime.DisconnectAsync(CancellationToken.None);
                RequireFinal(controller);
                RequireRetained(root, retained);
                Write(evidence, "FinalBeforeClose.json", Snapshot(controller));
                var stopped = controller.StopModelTransport();
                if (stopped != null) throw stopped;
                // 控制器是旧会话所有，最后重新核对实际 PID/路径并由本次明确授权的清料处置关闭。
                using (var process = Process.GetProcessById(expectedPid))
                {
                    if (process.HasExited || !string.Equals(Path.GetFullPath(process.MainModule.FileName), controller.Exe, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("清料收尾前原控制器进程身份变化。");
                    process.Kill();
                    if (!process.WaitForExit(5000)) throw new IOException("原控制器未按时退出。");
                }
                success = true;
                Write(evidence, "Result.json", new JObject { ["processId"] = expectedPid, ["controllerClosed"] = true,
                    ["oldEvidenceUnchanged"] = true, ["productionStarted"] = false,
                    ["scope"] = "独立样例清料处置；不代表旧任务资源恢复已验收。" });
                Console.WriteLine("PASS: " + (path ? "路径原位受控关闭加工输出" : "原缓存产品经实际夹取与出口释放")
                    + "，正式Runtime清料核查/轴停稳/输出关闭，旧控制器已关闭；原证据不变。 " + evidence);
            }
            catch (Exception error)
            {
                Exception stopError = null;
                try { await runtime.StopControlledClearanceAsync(); } catch (Exception failure) { stopError = failure; }
                JObject state;
                try { state = Snapshot(controller); } catch (Exception read) { state = new JObject { ["readError"] = read.ToString() }; }
                Write(evidence, "Unconfirmed.json", new JObject { ["error"] = error.ToString(), ["stopError"] = stopError?.ToString(), ["state"] = state });
                throw;
            }
            finally
            {
                var cleanup = controller.StopModelTransport();
                if (cleanup != null && success) throw cleanup;
            }
        }

        private static ControlledClearanceProfile BufferProfile()
        {
            var actions = new List<ControlledClearanceAction>();
            ClearanceInputCondition[] Inputs(params object[] pairs) => Enumerable.Range(0, pairs.Length / 2)
                .Select(i => new ClearanceInputCondition((string)pairs[i * 2], (bool)pairs[i * 2 + 1])).ToArray();
            ClearanceAxisCondition At(string name, double position) => new ClearanceAxisCondition(name, position - .04, position + .04);
            var safe = Inputs("EmergencyStop", false, "OutletClear", true);
            var pusherReleased = Inputs("PusherClosed", false, "PusherReleased", true);
            var sortReleased = Inputs("SortGripClosed", false, "SortGripReleased", true);
            var bufferLoaded = Inputs("BufferPartPresent", true, "BufferPartEmpty", false);
            var bufferEmpty = Inputs("BufferPartPresent", false, "BufferPartEmpty", true);
            var sortEmpty = Inputs("SortPartPresent", false, "SortPartEmpty", true);
            var sortLoaded = Inputs("SortPartPresent", true, "SortPartEmpty", false);
            var gripClosed = Inputs("SortGripClosed", true, "SortGripReleased", false);
            ClearanceInputCondition[] Join(params ClearanceInputCondition[][] groups) => groups.SelectMany(x => x).ToArray();
            var timeout = TimeSpan.FromSeconds(8);
            var outputOff = new[] { new ClearanceOutputCondition("Pusher", false), new ClearanceOutputCondition("SortGrip", false) };
            var holding = new[] { new ClearanceOutputCondition("Pusher", false), new ClearanceOutputCondition("SortGrip", true) };
            var conflict = new[] { new ClearanceInputConflict("SortGripClosed", "SortGripReleased"),
                new ClearanceInputConflict("BufferPartPresent", "BufferPartEmpty"), new ClearanceInputConflict("SortPartPresent", "SortPartEmpty") };
            actions.Add(new ClearanceSetOutput("缓存有料、分拣出口空夹时收回推杆", "Pusher", true, false,
                Join(safe, bufferLoaded, sortEmpty, sortReleased, Inputs("PusherClosed", true, "PusherReleased", false)),
                new[] { At("Infeed_X", 20), At("Sort_X", 40) }, pusherReleased, timeout,
                new[] { new ClearanceInputConflict("PusherClosed", "PusherReleased") }, Join(safe, bufferLoaded, sortEmpty, sortReleased),
                new[] { At("Infeed_X", 20), At("Sort_X", 40) }, new[] { new ClearanceOutputCondition("SortGrip", false) }));
            actions.Add(new ClearanceAbsoluteMove("推杆已收回，上料机构退出缓存区", "Infeed_X", 0, .05, new AxisMotionProfile(20, 100, 100),
                Join(safe, pusherReleased, bufferLoaded, sortEmpty, sortReleased), new[] { At("Infeed_X", 20), At("Sort_X", 40) }, timeout,
                Join(safe, pusherReleased, bufferLoaded, sortEmpty, sortReleased), new[] { At("Sort_X", 40) }, outputOff));
            actions.Add(new ClearanceAbsoluteMove("上料已退出，空夹进入缓存取料位", "Sort_X", 0, .05, new AxisMotionProfile(20, 100, 100),
                Join(safe, pusherReleased, bufferLoaded, sortEmpty, sortReleased), new[] { At("Infeed_X", 0), At("Sort_X", 40) }, timeout,
                Join(safe, pusherReleased, bufferLoaded, sortEmpty, sortReleased), new[] { At("Infeed_X", 0) }, outputOff));
            actions.Add(new ClearanceSetOutput("缓存取料并核对双区物料反馈", "SortGrip", false, true,
                Join(safe, pusherReleased, bufferLoaded, sortEmpty, sortReleased), new[] { At("Infeed_X", 0), At("Sort_X", 0) },
                Join(gripClosed, bufferEmpty, sortLoaded), timeout, conflict, Join(safe, pusherReleased),
                new[] { At("Infeed_X", 0), At("Sort_X", 0) }, new[] { new ClearanceOutputCondition("Pusher", false) }));
            foreach (var move in new[] { new { From = 0d, To = 10d }, new { From = 10d, To = 40d } })
                actions.Add(new ClearanceAbsoluteMove("持料移动至" + move.To, "Sort_X", move.To, .05, new AxisMotionProfile(20, 100, 100),
                    Join(safe, pusherReleased, gripClosed, bufferEmpty, sortLoaded), new[] { At("Infeed_X", 0), At("Sort_X", move.From) }, timeout,
                    Join(safe, pusherReleased, gripClosed, bufferEmpty, sortLoaded), new[] { At("Infeed_X", 0) }, holding));
            actions.Add(new ClearanceSetOutput("出口通畅且到位时释放原缓存产品", "SortGrip", true, false,
                Join(safe, pusherReleased, gripClosed, bufferEmpty, sortLoaded), new[] { At("Infeed_X", 0), At("Sort_X", 40) },
                Join(sortReleased, bufferEmpty, sortEmpty), timeout, conflict, Join(safe, pusherReleased, bufferEmpty),
                new[] { At("Infeed_X", 0), At("Sort_X", 40) }, new[] { new ClearanceOutputCondition("Pusher", false) }));
            actions.Add(new ClearanceAbsoluteMove("确认产品已释放，空夹返回待机", "Sort_X", 0, .05, new AxisMotionProfile(20, 100, 100),
                Join(safe, pusherReleased, sortReleased, bufferEmpty, sortEmpty), new[] { At("Infeed_X", 0), At("Sort_X", 40) }, timeout,
                Join(safe, pusherReleased, sortReleased, bufferEmpty, sortEmpty), new[] { At("Infeed_X", 0) }, outputOff));
            return new ControlledClearanceProfile("ClearInterruptedBuffer", new ControlledClearancePlan(actions),
                new ControlledClearanceRecovery(Join(safe, pusherReleased, sortReleased, bufferEmpty, sortEmpty),
                    new[] { At("Infeed_X", 0), At("Sort_X", 0) }, new[] { new ClearanceRecoveryOutput("Pusher", false), new ClearanceRecoveryOutput("SortGrip", false) }),
                new[] { new ClearanceAxisLimit("Infeed_X", -.1, 20.1, 20, 100, 100), new ClearanceAxisLimit("Sort_X", -.1, 40.1, 20, 100, 100) });
        }

        private static ControlledClearanceProfile PathProfile()
        {
            var axes = new[] { "Process_X", "Process_Y", "Process_Z" }.Select(name => new ClearanceAxisCondition(name, -.04, .04)).ToArray();
            var stable = new[] { new ClearanceInputCondition("EmergencyStop", false), new ClearanceInputCondition("OutletClear", true),
                new ClearanceInputCondition("InspectionComplete", false) };
            var action = new ClearanceSetOutput("三轴原位停稳，受控关闭加工输出", "Tool", true, false,
                stable.Concat(new[] { new ClearanceInputCondition("ToolActive", true) }), axes,
                new[] { new ClearanceInputCondition("ToolActive", false) }, TimeSpan.FromSeconds(8),
                maintainInputs: stable, maintainAxes: axes, maintainOutputs: new[] { new ClearanceOutputCondition("InspectionTrigger", false) });
            return new ControlledClearanceProfile("ClearInterruptedPath", new ControlledClearancePlan(new[] { action }),
                new ControlledClearanceRecovery(stable.Concat(new[] { new ClearanceInputCondition("ToolActive", false) }), axes,
                    new[] { new ClearanceRecoveryOutput("Tool", false), new ClearanceRecoveryOutput("InspectionTrigger", false) }),
                axes.Select(axis => new ClearanceAxisLimit(axis.Name, -.1, .1, 20, 100, 100)));
        }

        private static JObject Snapshot(DeviceController device) => new JObject { ["utc"] = DateTimeOffset.UtcNow,
            ["ping"] = device.Raw(new JObject { ["command"] = "ping" }), ["axes"] = new JArray(Enumerable.Range(0, device.Scenario.Axes.Length).Select(device.Axis)),
            ["outputs"] = new JObject { ["4"] = device.Output(4), ["8"] = device.Output(8) },
            ["inputs"] = new JObject(Enumerable.Range(0, 12).Select(channel => new JProperty(channel.ToString(), device.Input(channel)))),
            ["feedback"] = new JArray(new[] { 4, 8 }.Select(channel => device.Raw(device.Scenario.Key == "path"
                ? new JObject { ["command"] = "readFeedback", ["inputChannel"] = channel }
                : new JObject { ["command"] = "readActuator", ["outputChannel"] = channel }))) };
        private static void RequireInitial(DeviceController device)
        {
            if (device.Scenario.Key == "path")
            {
                for (int axis = 0; axis < 3; axis++) RequireAxis(device, axis, 0);
                RequireIo(device, new[] { 2, 4 }, new[] { 0, 8 });
                if (!device.Output(4) || device.Output(8)) throw new InvalidOperationException("路径原现场输出不是加工开启、检测关闭。");
                foreach (int channel in new[] { 4, 8 })
                    if ((bool)device.Raw(new JObject { ["command"] = "readFeedback", ["inputChannel"] = channel })["feedbackState"]["stuck"])
                        throw new InvalidOperationException("路径反馈仍处于故障注入状态。");
                return;
            }
            RequireAxis(device, 0, 20); RequireAxis(device, 1, 40);
            RequireIo(device, new[] { 1, 2, 4, 6, 9, 11 }, new[] { 0, 5, 7, 8, 10 });
            if (!device.Output(4) || device.Output(8)) throw new InvalidOperationException("原现场输出不是推杆伸出、分拣松开。");
            foreach (int channel in new[] { 4, 8 })
            {
                var actuator = device.Raw(new JObject { ["command"] = "readActuator", ["outputChannel"] = channel })["actuatorState"];
                if ((bool)actuator["stuck"] || (bool)actuator["conflict"] || (bool)actuator["pending"])
                    throw new InvalidOperationException("机构故障、冲突或反馈尚未稳定。");
            }
        }
        private static void RequireFinal(DeviceController device)
        {
            device.CheckPlant();
            for (int axis = 0; axis < device.Scenario.Axes.Length; axis++) RequireAxis(device, axis, 0);
            if (device.Scenario.Key == "path") RequireIo(device, new[] { 2 }, new[] { 0, 4, 8 });
            else RequireIo(device, new[] { 2, 5, 7, 9, 11 }, new[] { 0, 4, 6, 8, 10 });
            if (device.Output(4) || device.Output(8)) throw new InvalidOperationException("最终输出未全部关闭。");
            var ping = device.Raw(new JObject { ["command"] = "ping" });
            if ((int)ping["processId"] != device.Process.Id || (string)ping["projectSession"] != device.Session)
                throw new InvalidOperationException("最终控制器会话不匹配。");
        }
        private static void RequireAxis(DeviceController device, int index, double position)
        {
            var axis = device.Axis(index);
            if ((bool)axis["moving"] || Math.Abs((double)axis["velocity"]) > .001 || !(bool)axis["homed"]
                || (bool)axis["alarmActive"] || Math.Abs((double)axis["position"] - position) > .05)
                throw new InvalidOperationException("轴初态或停稳位置不满足：" + index);
        }
        private static void RequireIo(DeviceController device, int[] on, int[] off)
        {
            if (on.Any(channel => !device.Input(channel)) || off.Any(device.Input))
                throw new InvalidOperationException("设备反馈未满足固定清料现场条件。");
        }
        private static Dictionary<string, string> RetainedEvidence(string root)
        {
            string guards = Path.Combine(root, DeviceProject.MachineId, "Runtime", "ResourceGuards");
            return Directory.GetFiles(guards, "*", SearchOption.AllDirectories)
                .Concat(new[] { Path.Combine(root, "DeviceScenarioUnconfirmed.json") }).ToDictionary(path => path, Hash, StringComparer.OrdinalIgnoreCase);
        }
        private static void RequireRetained(string root, Dictionary<string, string> expected)
        {
            var actual = RetainedEvidence(root);
            if (actual.Count != expected.Count || expected.Any(pair => !actual.TryGetValue(pair.Key, out string hash) || hash != pair.Value))
                throw new InvalidOperationException("旧异常或资源记录发生变化，不能报告保留成功。");
        }
        private static string Hash(string path) { using (var hash = SHA256.Create()) return Convert.ToBase64String(hash.ComputeHash(File.ReadAllBytes(path))); }
        private static void Write(string folder, string name, JObject value) => File.WriteAllText(Path.Combine(folder, name), value.ToString());
    }
}
