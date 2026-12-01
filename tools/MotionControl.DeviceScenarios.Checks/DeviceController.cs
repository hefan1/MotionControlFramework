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
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.TaskEngine.Device.Actions;
using Newtonsoft.Json.Linq;

namespace MotionControl.DeviceScenarios.Checks
{
    /// <summary>复用正式软件控制器；这里仅模拟外部机构和物料传感器，不接收Host任务步骤。</summary>
    internal sealed class DeviceController
    {
        internal readonly string Root, Exe, Session;
        internal readonly int Port;
        internal readonly ScenarioDefinition Scenario;
        internal readonly Process Process;
        private readonly bool _ownsController;
        // 同一连接按请求/响应整帧串行使用，模型轮询和检查线程不能互相读走响应。
        private readonly object _connectionGate = new object();
        private TcpClient _client;
        private StreamWriter _writer;
        private StreamReader _reader;
        private int _connectionsOpened;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly Dictionary<string, bool> _materials = new Dictionary<string, bool>();
        private readonly HashSet<string> _positions = new HashSet<string>();
        private Task _plant;
        private bool _pushDelivered, _gripLoaded;
        private long _transfers, _toolSamples;
        private bool _toolActive;
        private readonly List<JObject> _toolEdges = new List<JObject>();

        internal DeviceController(string root, string exe, bool attach = false, DeviceActionRegistry actions = null)
        {
            DeviceProject.Check(root, actions); Root = root; Scenario = DeviceProject.Read(root);
            Exe = Path.GetFullPath(exe);
            if (!File.Exists(Exe) || Path.GetFileName(Exe) != "MotionControl.VirtualController.exe"
                || Exe.IndexOf(Path.DirectorySeparatorChar + "Release" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) < 0)
                throw new ArgumentException("请指定本轮Release正式软件控制器exe。");
            Port = (int)new MachineConfigurationStore(root).LoadJson<JObject>(DeviceProject.MachineId, "Parameters/ControllerBackend.json")["port"];
            Session = ProjectSession(root);
            if (attach)
            {
                try
                {
                    var ping = Raw(new JObject { ["command"] = "ping" });
                    if ((string)ping["controllerType"] != "MotionControl.VirtualController" || (int?)ping["protocolVersion"] != 2
                        || (string)ping["projectSession"] != Session || !((int?)ping["processId"] > 0))
                        throw new InvalidOperationException("不能附加：控制器身份或工程会话不匹配。");
                    Process = System.Diagnostics.Process.GetProcessById((int)ping["processId"]);
                    if (Process.HasExited || !string.Equals(Path.GetFullPath(Process.MainModule.FileName), Exe, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("不能附加：控制器实际进程路径不匹配。");
                    _ownsController = false;
                    return;
                }
                catch { DisposeTransport(); throw; }
            }
            var probe = new TcpListener(IPAddress.Loopback, Port);
            try { probe.Start(); } finally { probe.Stop(); }
            Process = System.Diagnostics.Process.Start(new ProcessStartInfo(Exe, Port + " --project-session " + Session) {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden });
            _ownsController = true;
        }

        /// <summary>只从既有传感器恢复外部模型，不重新配置机构、不修改物料、轴或输出。</summary>
        internal void ResumeExistingModel()
        {
            foreach (var output in Scenario.Outputs)
            {
                if (Scenario.Key == "path")
                {
                    var feedback = Raw(new JObject { ["command"] = "readFeedback", ["inputChannel"] = output.Value });
                    if ((int?)feedback["feedbackState"]?["outputChannel"] != output.Value)
                        throw new InvalidOperationException("不能附加：反馈规则与原工程不一致。");
                }
                else
                {
                    var actuator = Raw(new JObject { ["command"] = "readActuator", ["outputChannel"] = output.Value })["actuatorState"];
                    if ((int?)actuator["clampInputChannel"] != output.Value || (int?)actuator["releaseInputChannel"] != output.Value + 1)
                        throw new InvalidOperationException("不能附加：机构反馈通道与原工程不一致。");
                }
            }
            if (Scenario.Key != "path")
            {
                foreach (string name in Scenario.Key == "gantry" ? new[] { "GripPart" } : new[] { "BufferPart", "SortPart" })
                {
                    var state = Raw(new JObject { ["command"] = "readMaterialSensors", ["name"] = name })["materialState"];
                    bool present = (bool)state["present"], empty = (bool)state["empty"];
                    if (present == empty || (int?)state["presentInputChannel"] != Scenario.Inputs[name + "Present"]
                        || (int?)state["emptyInputChannel"] != Scenario.Inputs[name + "Empty"])
                        throw new InvalidOperationException("不能附加：物料反馈未知、冲突或通道不符：" + name);
                    _materials.Add(name, present);
                }
                _gripLoaded = _materials[Scenario.Key == "gantry" ? "GripPart" : "SortPart"];
                _pushDelivered = Scenario.Key == "buffer" && Input(4) && _materials["BufferPart"];
            }
            else _toolActive = Output(4);
            _plant = Task.Run(PlantAsync);
        }

        internal async Task InitializeAsync()
        {
            await UntilAsync(() =>
            {
                if (Process.HasExited) throw new InvalidOperationException("控制器提前退出。");
                try
                {
                    var ping = Raw(new JObject { ["command"] = "ping" });
                    return (string)ping["controllerType"] == "MotionControl.VirtualController" && (int?)ping["protocolVersion"] == 2
                        && (int?)ping["processId"] == Process.Id && (string)ping["projectSession"] == Session;
                }
                catch (SocketException) { return false; }
                catch (IOException) { return false; }
            }, 5000, "控制器身份或工程会话未确认。");
            for (int i = 0; i < Scenario.Axes.Length; i++) Raw(new JObject { ["command"] = "configureAxisSensors", ["axis"] = i,
                ["originInputChannel"] = 100 + i * 3, ["negativeInputChannel"] = 101 + i * 3, ["positiveInputChannel"] = 102 + i * 3,
                ["originPosition"] = 0, ["originHalfWidth"] = 0.05, ["negativeLimit"] = -21, ["positiveLimit"] = 101 });
            if (Scenario.Key == "path")
                foreach (int channel in new[] { 4, 8 }) Raw(new JObject { ["command"] = "configureFeedback", ["outputChannel"] = channel,
                    ["inputChannel"] = channel, ["delayMs"] = 100, ["activeHigh"] = true });
            else
            {
                foreach (var output in Scenario.Outputs) Raw(new JObject { ["command"] = "configureActuator", ["outputChannel"] = output.Value,
                    ["clampInputChannel"] = output.Value, ["releaseInputChannel"] = output.Value + 1, ["delayMs"] = 80 });
                foreach (string name in Scenario.Key == "gantry" ? new[] { "GripPart" } : new[] { "BufferPart", "SortPart" })
                {
                    Raw(new JObject { ["command"] = "configureMaterialSensors", ["name"] = name,
                        ["presentInputChannel"] = Scenario.Inputs[name + "Present"], ["emptyInputChannel"] = Scenario.Inputs[name + "Empty"] });
                    _materials.Add(name, false); SetMaterial(name, false);
                }
            }
            SetInput(0, false); SetInput(1, false); SetInput(2, true);
            _plant = Task.Run(PlantAsync);
        }

        private async Task PlantAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                var axes = Enumerable.Range(0, Scenario.Axes.Length).Select(Axis).ToArray();
                for (int i = 0; i < axes.Length; i++) if ((bool)axes[i]["homed"])
                    _positions.Add(Scenario.Axes[i] + ":" + Math.Round((double)axes[i]["position"], 1));
                bool At(int axis, double value) => (bool)axes[axis]["homed"] && !(bool)axes[axis]["moving"]
                    && Math.Abs((double)axes[axis]["position"] - value) < 0.05;
                if (Scenario.Key == "gantry")
                {
                    if ((bool)axes[0]["moving"] && Math.Abs((double)axes[1]["position"]) > 0.05)
                        throw new InvalidOperationException("设备模型检测到Gantry_Z未让位而Gantry_X运动。");
                    if (!_gripLoaded && At(0, 0) && At(1, 10) && Input(4) && !Input(5) && Input(1))
                    { _gripLoaded = true; SetMaterial("GripPart", true); }
                    if (_gripLoaded && At(0, 20) && At(1, 10) && Input(5) && !Input(4))
                    {
                        _gripLoaded = false;
                        _transfers++;
                        SetMaterial("GripPart", false);
                        File.WriteAllText(Path.Combine(Root, "DeviceModelProgress.json"),
                            new JObject { ["transfers"] = _transfers, ["observedAtUtc"] = DateTimeOffset.UtcNow }.ToString());
                    }
                }
                else if (Scenario.Key == "buffer")
                {
                    bool pusher = Input(4) && !Input(5);
                    if (!_pushDelivered && pusher && At(0, 20) && !_materials["BufferPart"])
                    { _pushDelivered = true; SetMaterial("BufferPart", true); }
                    if (!pusher) _pushDelivered = false;
                    if (!_gripLoaded && _materials["BufferPart"] && At(0, 0) && At(1, 0) && Input(8) && !Input(9))
                    { _gripLoaded = true; SetMaterial("BufferPart", false); SetMaterial("SortPart", true); }
                    if (_gripLoaded && At(1, 40) && Input(9) && !Input(8) && Input(2))
                    { _gripLoaded = false; _transfers++; SetMaterial("SortPart", false); }
                }
                else
                {
                    if (((bool)axes[0]["moving"] || (bool)axes[1]["moving"]) && Math.Abs((double)axes[2]["position"]) > 0.05)
                        throw new InvalidOperationException("设备模型检测到Process_Z未让位而工作台运动。");
                    bool active = Output(4);
                    if (active) Interlocked.Increment(ref _toolSamples);
                    if (active != _toolActive)
                    {
                        lock (_toolEdges) _toolEdges.Add(new JObject { ["active"] = active, ["sampledAtUtc"] = DateTimeOffset.UtcNow,
                            ["x"] = (double)axes[0]["position"], ["y"] = (double)axes[1]["position"], ["z"] = (double)axes[2]["position"] });
                        _toolActive = active;
                    }
                }
                await Task.Delay(20, _stop.Token).ConfigureAwait(false);
            }
        }

        internal void CheckPlant()
        {
            if (Process.HasExited) throw new InvalidOperationException("独立软件控制器意外退出。");
            if (_plant != null && _plant.IsFaulted) _plant.GetAwaiter().GetResult();
        }
        internal void SetInput(int channel, bool value) => Raw(new JObject { ["command"] = "setInput", ["channel"] = channel, ["value"] = value });
        internal void SetFault(bool value) => Raw(Scenario.FeedbackFault
            ? new JObject { ["command"] = "setFeedbackFault", ["inputChannel"] = Scenario.FaultOutput, ["value"] = value }
            : new JObject { ["command"] = "setActuatorFault", ["outputChannel"] = Scenario.FaultOutput, ["value"] = value });
        private void SetMaterial(string name, bool present)
        {
            Raw(new JObject { ["command"] = "setMaterialSensorState", ["name"] = name, ["state"] = present ? "present" : "empty" });
            _materials[name] = present;
        }
        internal JObject Axis(int axis) => (JObject)Raw(new JObject { ["command"] = "readAxis", ["axis"] = axis })["axisState"];
        internal bool Input(int channel) => (bool)Raw(new JObject { ["command"] = "readInput", ["channel"] = channel })["value"];
        internal bool Output(int channel) => (bool)Raw(new JObject { ["command"] = "readOutput", ["channel"] = channel })["value"];

        /// <summary>证明设备实际产生过加工输出；轮询位置仅为近邻采样，不声称精确段边界同步。</summary>
        internal JObject ReadToolEvidence()
        {
            lock (_toolEdges) return new JObject { ["activeSamples"] = Interlocked.Read(ref _toolSamples),
                ["risingEdges"] = _toolEdges.Count(edge => (bool)edge["active"]),
                ["fallingEdges"] = _toolEdges.Count(edge => !(bool)edge["active"]),
                ["samplingPeriodMs"] = 20, ["transitions"] = new JArray(_toolEdges.Select(edge => edge.DeepClone())) };
        }

        /// <summary>只有全部轴停稳且样例输出已关闭才退出本轮控制器；否则保留进程和现场证据。</summary>
        internal async Task CloseConfirmedAsync()
        {
            CheckPlant();
            for (int i = 0; i < Scenario.Axes.Length; i++)
            {
                var state = Axis(i);
                if ((bool)state["moving"] || Math.Abs((double)state["velocity"]) > 0.001) throw new InvalidOperationException("轴尚未停稳，保留控制器PID=" + Process.Id);
            }
            if (Scenario.Outputs.Values.Any(Output)) throw new InvalidOperationException("输出仍有效，保留控制器PID=" + Process.Id);
            _stop.Cancel();
            if (_plant != null) try { await _plant; } catch (OperationCanceledException) { }
            File.WriteAllText(Path.Combine(Root, "DeviceModelEvidence.json"), new JObject { ["scenario"] = Scenario.Key,
                ["processId"] = Process.Id, ["settled"] = true, ["transfers"] = _transfers, ["toolActiveSamples"] = _toolSamples,
                ["observedPositions"] = new JArray(_positions.OrderBy(value => value)), ["toolFeedback"] = ReadToolEvidence() }.ToString());
            DisposeTransport();
            if (_ownsController) { Process.Kill(); if (!Process.WaitForExit(5000)) throw new IOException("本轮控制器未退出。"); }
            Process.Dispose(); _stop.Dispose();
        }

        internal JObject Raw(JObject request)
        {
            lock (_connectionGate)
            {
                try
                {
                    if (_client == null)
                    {
                        _client = new TcpClient { ReceiveTimeout = 2000, SendTimeout = 2000, NoDelay = true };
                        _client.Connect(IPAddress.Loopback, Port);
                        _connectionsOpened++;
                        var stream = _client.GetStream();
                        _writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, true) { AutoFlush = true };
                        _reader = new StreamReader(stream, new UTF8Encoding(false), false, 1024, true);
                    }
                    _writer.WriteLine(request.ToString(Newtonsoft.Json.Formatting.None));
                    string response = _reader.ReadLine(); if (response == null) throw new IOException("控制器未返回响应。");
                    var result = JObject.Parse(response);
                    if ((bool?)result["ok"] != true) throw new InvalidOperationException("控制器拒绝" + request["command"] + "：" + result["error"]);
                    return result;
                }
                catch (Exception error) when (error is IOException || error is SocketException || error is Newtonsoft.Json.JsonException)
                {
                    // 失去响应不能证明命令未执行；关闭连接并原样报告，不在此重发命令。
                    try { DisposeTransport(); }
                    catch (Exception cleanup) { throw new AggregateException("控制器通信和连接释放均失败。", error, cleanup); }
                    throw;
                }
            }
        }

        internal void DisposeTransport()
        {
            lock (_connectionGate)
            {
                var writer = _writer; var reader = _reader; var client = _client;
                _writer = null; _reader = null; _client = null;
                try { writer?.Dispose(); }
                finally { try { reader?.Dispose(); } finally { client?.Dispose(); } }
            }
        }

        internal Exception StopModelTransport()
        {
            // 收尾失败也应停止外部模型，保留控制器进程并不表示继续后台修改传感器。
            Exception failure = null;
            try
            {
                if (!_stop.IsCancellationRequested) _stop.Cancel();
                _plant?.GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (Exception error) { failure = error; }
            try { DisposeTransport(); }
            catch (Exception error) { failure = failure == null ? error : new AggregateException("设备模型和连接收尾均失败。", failure, error); }
            return failure;
        }

        /// <summary>只读压力回归：并发读取混合响应仍共用一条连接，不影响正在连接的Host。</summary>
        internal static void VerifyTransport(string root, string exe)
        {
            var controller = new DeviceController(root, exe, true);
            try
            {
                Parallel.For(0, 5000, new ParallelOptions { MaxDegreeOfParallelism = 4 }, index => {
                    JObject response;
                    if (index % 3 == 0)
                    {
                        response = controller.Raw(new JObject { ["command"] = "readAxis", ["axis"] = 0 });
                        if (response["axisState"] == null) throw new IOException("轴读取响应被其他线程取走。");
                    }
                    else if (index % 3 == 1)
                    {
                        response = controller.Raw(new JObject { ["command"] = "readInput", ["channel"] = 0 });
                        if (response["value"]?.Type != JTokenType.Boolean) throw new IOException("输入读取响应被其他线程取走。");
                    }
                    else
                    {
                        response = controller.Raw(new JObject { ["command"] = "ping" });
                        if ((int?)response["processId"] != controller.Process.Id || (string)response["projectSession"] != controller.Session)
                            throw new IOException("控制器身份响应混淆。");
                    }
                });
                if (controller._connectionsOpened != 1) throw new IOException("压力读取建立了多条TCP连接。");
                Console.WriteLine("PASS: 5000次四线程只读混合请求，始终复用1条TCP连接，响应未串线。");
            }
            finally { controller.DisposeTransport(); controller.Process.Dispose(); controller._stop.Dispose(); }
        }

        internal static async Task UntilAsync(Func<bool> condition, int milliseconds, string reason)
        {
            var timer = Stopwatch.StartNew();
            while (!condition()) { if (timer.ElapsedMilliseconds > milliseconds) throw new TimeoutException(reason); await Task.Delay(25); }
        }
        private static string ProjectSession(string root)
        {
            string id = File.ReadAllText(Path.Combine(root, "ProjectSession.id")).Trim();
            if (!Guid.TryParseExact(id, "N", out Guid value) || value == Guid.Empty) throw new InvalidDataException("工程会话标识无效。");
            using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(
                Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant() + "|" + id))).Replace("-", "").ToLowerInvariant();
        }

        internal static void Serve(string root, string exe, bool attach = false, DeviceActionRegistry actions = null)
        {
            string end = Path.Combine(root, "StopDeviceScenario.flag");
            if (File.Exists(end)) throw new IOException("本工程已有结束标记，请使用新的独立工程。");
            var controller = new DeviceController(root, exe, attach, actions);
            try
            {
                if (attach) controller.ResumeExistingModel();
                else
                {
                    controller.InitializeAsync().GetAwaiter().GetResult();
                    string lease = (string)controller.Raw(new JObject { ["command"] = "acquireLease" })["leaseId"];
                    for (int i = 0; i < controller.Scenario.Axes.Length; i++) controller.Raw(new JObject {
                        ["command"] = "servo", ["leaseId"] = lease, ["axis"] = i, ["value"] = true });
                    controller.Raw(new JObject { ["command"] = "releaseLease", ["leaseId"] = lease });
                    // 来料与出口传感器是独立设备条件，不下发任何Host运动命令。
                    controller.SetInput(1, true);
                }
                Console.WriteLine((attach ? "MODEL_ATTACHED" : "MODEL_READY") + " PID=" + controller.Process.Id + " PORT=" + controller.Port + " ROOT=" + root);
                while (!File.Exists(end)) { controller.CheckPlant(); Thread.Sleep(50); }
                controller.CloseConfirmedAsync().GetAwaiter().GetResult();
            }
            catch (Exception error)
            {
                string evidence = Path.Combine(root, "DeviceModelUnconfirmed.json");
                if (File.Exists(evidence)) evidence = Path.Combine(root, "DeviceModelUnconfirmed-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff") + ".json");
                File.WriteAllText(evidence, new JObject {
                    ["processId"] = controller.Process.Id, ["reason"] = error.ToString() }.ToString());
                throw;
            }
            finally
            {
                var cleanup = controller.StopModelTransport();
                if (cleanup != null) Console.Error.WriteLine("设备模型后台收尾失败：" + cleanup);
            }
        }
    }
}
