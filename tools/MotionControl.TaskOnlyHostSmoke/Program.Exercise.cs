using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Adapter.MotionCard.Virtual;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Contracts.Preparation;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Safety;
using MotionControl.Framework.Runtime.Variables;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.MachineDevice;
using MotionControl.TaskEngine.MachineDevice.Preparation;
using Newtonsoft.Json.Linq;

namespace MotionControl.TaskOnlyHostSmoke
{
    internal static partial class Program
    {
        /// <summary>Runs the published task against the actual local controller and adapter, not an in-memory task device.</summary>
        private static async Task ExerciseAsync(string root, string controllerExe)
        {
            RequireSmokeRoot(root, true);
            Check(root);
            string exe = Path.GetFullPath(controllerExe);
            if (!File.Exists(exe) || !string.Equals(Path.GetFileName(exe), "MotionControl.VirtualController.exe", StringComparison.OrdinalIgnoreCase)
                || exe.IndexOf(Path.DirectorySeparatorChar + "Release" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) < 0)
                throw new ArgumentException("Specify the Release MotionControl.VirtualController.exe.");
            var store = new MachineConfigurationStore(root);
            int port = (int)store.LoadJson<JObject>(MachineId, "Parameters/ControllerBackend.json")["port"];
            string session = ProjectSession(root);
            await RunScenarioAsync(root, exe, port, session, false);
            await RunScenarioAsync(root, exe, port, session, true);
            Console.WriteLine("PASS: actual Virtual adapter + TaskMachineController preparation, cycle, pause/resume, alarm/recovery and stop.");
        }

        private static async Task RunScenarioAsync(string root, string exe, int port, string session, bool fault)
        {
            var probe = new TcpListener(IPAddress.Loopback, port);
            try { probe.Start(); }
            catch (SocketException error) { throw new InvalidOperationException("Smoke port already in use: " + port, error); }
            finally { probe.Stop(); }
            var start = new ProcessStartInfo(exe, port + " --project-session " + session)
            {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
            };
            using (Process controller = Process.Start(start))
            {
                try
                {
                    await WaitControllerAsync(controller, port, session);
                    RawCommand(port, new JObject { ["command"] = "configureFeedback", ["inputChannel"] = 2,
                        ["outputChannel"] = 0, ["delayMs"] = 80, ["activeHigh"] = true });
                    RawCommand(port, new JObject { ["command"] = "setInput", ["channel"] = 1, ["value"] = false });
                    if (fault) RawCommand(port, new JObject { ["command"] = "setFeedbackFault", ["inputChannel"] = 2, ["value"] = true });
                    await RunMachineAsync(root, exe, port, session, fault);
                }
                finally
                {
                    if (!controller.HasExited)
                    {
                        controller.Kill();
                        if (!controller.WaitForExit(5000) || !controller.HasExited)
                            throw new InvalidOperationException("Smoke controller did not exit after test; inspect PID " + controller.Id);
                    }
                    Console.WriteLine("[PASS] owned software controller exited: PID " + controller.Id);
                }
            }
        }

        private static async Task RunMachineAsync(string root, string exe, int port, string session, bool fault)
        {
            var store = new MachineConfigurationStore(root);
            var axisDefinition = new AxisHardwareDefinition
            {
                ControllerId = "Card01", Name = Axis, AxisNumber = 0, EngineeringUnit = "mm",
                MinimumPosition = -5, MaximumPosition = 100, SoftLimitEnabled = true,
                ManualSpeed = 20, PositionTolerance = 0.05
            };
            var inputs = new[]
            {
                Input(Emergency, 0), Input(PartPresent, 1), Input(ClampClosed, 2)
            };
            var card = new VirtualMotionCard("Card01", new[] { axisDefinition }, inputs,
                new[] { Input(Clamp, 0) }, port,
                Path.Combine(root, MachineId, "Runtime", "SmokeDiagnostics"), exe, session);
            var cards = new MotionCardGroup(new IMotionCard[] { card });
            var alarms = new MachineAlarmService();
            var runtime = new MachineRuntime(cards, alarms, new LogicalIoEmergencyStopStatus(card, Emergency));
            TaskMachineController machine = null;
            try
            {
                await runtime.ConnectAsync(CancellationToken.None);
                IAxis axis = cards.GetAxis(Axis);
                await axis.EnableServoAsync(CancellationToken.None);

                var catalog = new TaskResourceCatalogLoader(store).Load(MachineId);
                var variables = new DeviceVariableStore(new DeviceVariableDefinition[0]);
                var device = new MachineTaskDevice(catalog, cards, card, variables, runtime,
                    runtime.ConnectionSessionId.Value);
                var published = new MotionControl.TaskEngine.Editing.TaskWorkspaceStore(store).Load(MachineId, false);
                TaskDefinition[] definitions = published.Tasks.Select(item => item.Definition).ToArray();
                var configuration = new MotionControl.TaskEngine.Configuration.TaskMachineConfigurationStore(store)
                    .Load(MachineId, definitions, catalog);
                machine = new TaskMachineController(configuration, definitions, device, alarms);
                IReadOnlyList<IStationPreparation> preparations = TaskStationPreparationLoader.Load(store, MachineId,
                    machine, device, definitions.ToDictionary(item => item.TaskId, StringComparer.OrdinalIgnoreCase));
                Require(preparations.Count == 1, "Preparation not installed.");
                runtime.ConfigurePreparations(preparations);
                await Bounded(runtime.PrepareAsync("LoadReady", CancellationToken.None), 20000);
                Require(machine.GetSnapshot().Stations.Single().CompletedCycles == 0, "Preparation started production.");
                Require(device.ReadAxis(Axis).Homed, "Preparation did not home Load_X.");
                Console.WriteLine("[PASS] " + (fault ? "fault" : "normal") + " preparation: homed and parked without production.");

                var operations = device.CreateOperations(machine);
                await Bounded(operations.ResetAsync(), 10000);
                await Bounded(operations.StartAsync(), 10000);
                RawCommand(port, new JObject { ["command"] = "setInput", ["channel"] = 1, ["value"] = true });
                if (!fault)
                {
                    await UntilAsync(() => machine.GetSnapshot().Stations.Single().CompletedCycles >= 1, 15000, "No completed production cycle.");
                    await Bounded(operations.PauseAsync(), 15000);
                    Require(machine.IsAutomaticPauseConfirmed, "Pause did not settle task and axis.");
                    Require((await axis.ReadStatusAsync(CancellationToken.None)).HasStoppedMotionFeedback(), "Pause left axis moving.");
                    long completed = machine.GetSnapshot().Stations.Single().CompletedCycles;
                    await Bounded(operations.ResetAsync(), 10000);
                    await Bounded(operations.StartAsync(), 10000);
                    await UntilAsync(() => machine.GetSnapshot().Stations.Single().CompletedCycles > completed,
                        15000, "Resume did not continue production.");
                    Console.WriteLine("[PASS] actual cycle, controlled pause and explicit resume.");
                }
                else
                {
                    await UntilAsync(() => machine.GetSnapshot().State == TaskMachineState.Faulted,
                        12000, "Frozen clamp feedback did not fault task.");
                    Require(alarms.Alarms.Any(item => item.Definition.Code == AlarmCode),
                        "Clamp timeout did not reach shared alarm service.");
                    Require((await axis.ReadStatusAsync(CancellationToken.None)).HasStoppedMotionFeedback(),
                        "Fault left axis moving.");
                    RawCommand(port, new JObject { ["command"] = "setFeedbackFault", ["inputChannel"] = 2, ["value"] = false });
                    RawCommand(port, new JObject { ["command"] = "setInput", ["channel"] = 1, ["value"] = false });
                    await UntilAsync(() => card.ReadInputAsync(ClampClosed, CancellationToken.None).GetAwaiter().GetResult(),
                        5000, "Restored clamp input did not follow output.");
                    await Bounded(operations.ResetAsync(), 10000);
                    await Bounded(operations.StartAsync(), 10000);
                    await UntilAsync(() => machine.GetSnapshot().Stations.Single().CompletedCycles >= 1,
                        15000, "Alarm recovery did not finish held work step.");
                    Console.WriteLine("[PASS] clamp feedback timeout, stop alarm, condition repair and explicit resume.");
                }
                await Bounded(operations.AbortAsync(), 15000);
                Require(machine.GetSnapshot().State == TaskMachineState.Stopped, "Stop did not terminate task session.");
                await Bounded(machine.CloseAsync(), 15000);
                machine = null;
                await runtime.DisconnectAsync(CancellationToken.None);
            }
            finally
            {
                if (machine != null)
                {
                    try { await machine.AbortAsync(); await machine.CloseAsync(); }
                    catch (Exception error) { Console.Error.WriteLine("Smoke cleanup retained original session: " + error); }
                }
                if (card.IsConnected)
                {
                    try { await runtime.DisconnectAsync(CancellationToken.None); }
                    catch (Exception error) { Console.Error.WriteLine("Smoke disconnect not confirmed: " + error); }
                }
            }
        }

        private static DigitalIoHardwareDefinition Input(string name, int channel)
            => new DigitalIoHardwareDefinition { ControllerId = "Card01", Name = name, Channel = channel, ActiveHigh = true };

        private static string ProjectSession(string root)
        {
            string id = File.ReadAllText(Path.Combine(root, "ProjectSession.id"), Encoding.UTF8).Trim();
            if (!Guid.TryParseExact(id, "N", out Guid sessionId) || sessionId == Guid.Empty)
                throw new InvalidOperationException("Project session is invalid.");
            string key = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .ToUpperInvariant() + "|" + id;
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(key))).Replace("-", "").ToLowerInvariant();
        }

        private static async Task WaitControllerAsync(Process process, int port, string session)
        {
            JObject ping = null;
            await UntilAsync(() =>
            {
                if (process.HasExited) throw new InvalidOperationException("Software controller exited before startup.");
                try { ping = RawCommand(port, new JObject { ["command"] = "ping" }); return true; }
                catch (SocketException) { return false; }
                catch (IOException) { return false; }
            }, 5000, "Software controller did not start.");
            Require((string)ping["controllerType"] == "MotionControl.VirtualController"
                && (int?)ping["protocolVersion"] == 2 && (int?)ping["processId"] == process.Id
                && (string)ping["projectSession"] == session,
                "Software controller identity/session mismatch.");
        }

        private static JObject RawCommand(int port, JObject request)
        {
            using (var client = new TcpClient())
            {
                client.ReceiveTimeout = 3000;
                client.SendTimeout = 3000;
                client.Connect(IPAddress.Loopback, port);
                using (NetworkStream stream = client.GetStream())
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, true) { AutoFlush = true })
                using (var reader = new StreamReader(stream, new UTF8Encoding(false), false, 1024, true))
                {
                    writer.WriteLine(request.ToString(Newtonsoft.Json.Formatting.None));
                    string response = reader.ReadLine();
                    if (response == null) throw new IOException("Software controller returned no response.");
                    JObject result = JObject.Parse(response);
                    if ((bool?)result["ok"] != true)
                        throw new InvalidOperationException("Software controller rejected " + (string)request["command"]
                            + ": " + (string)result["error"]);
                    return result;
                }
            }
        }

        private static async Task UntilAsync(Func<bool> condition, int timeoutMs, string error)
        {
            var watch = Stopwatch.StartNew();
            while (!condition())
            {
                if (watch.ElapsedMilliseconds >= timeoutMs) throw new InvalidOperationException(error);
                await Task.Delay(50);
            }
        }

        private static async Task Bounded(Task task, int timeoutMs)
        {
            Task completed = await Task.WhenAny(task, Task.Delay(timeoutMs));
            if (completed != task) throw new TimeoutException("Smoke action did not settle within " + timeoutMs + " ms.");
            await task;
        }

        private static void Require(bool condition, string error)
        {
            if (!condition) throw new InvalidOperationException(error);
        }
    }
}
