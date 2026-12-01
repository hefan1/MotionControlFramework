using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Adapter.MotionCard.Virtual;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Safety;
using MotionControl.Framework.Runtime.Variables;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.MachineDevice;

namespace MotionControl.CoordinatedPath.Checks
{
    internal static partial class ActualChecks
    {
        internal static int Run(string filter)
        {
            int failures = 0;
            var checks = new Dictionary<string, Func<Task>> {
                ["混合三段实际圆弧、相对坐标、停稳边界及输出"] = MixedPath,
                ["顺时针圆弧切向运动、组停止及旧停止隔离"] = ArcDirection,
                ["顶栏停止阻止后段及终点输出，保持必要输出"] = PanelStop,
                ["圆弧迟到派发在停止后不能启动"] = LateDispatch,
                ["后段几何无效在任何输出或运动前拒绝"] = InvalidGeometry,
                ["圆弧途中极值越限在前段运动前拒绝"] = TravelPreflight,
                ["轴反馈未知在任何输出或运动前拒绝"] = UnknownFeedback,
                ["运行中组反馈失败停组并阻止后段"] = MotionFeedbackFailure,
                ["组停止失败保留轴占用及报警核查"] = StopFailure,
                ["输出写后故障保留实际输出与核查"] = OutputFailure,
                ["配置版本过期与并发路径拒绝"] = Admission,
                ["带原点和硬限位传感器的真实圆弧及运行中限位停组"] = SensorBackedArc,
                ["起点输出在途时停止须等待写入结算并阻止运动"] = PendingOutputStop,
                ["圆弧运行中急停反馈有效必须停组并阻止终点输出"] = EmergencyArc,
                ["段边界报警或反馈未知必须在起点输出前拒绝"] = BoundaryOutputAdmission,
                ["同步前置读取等待不得持许可锁阻止顶栏停止"] = SynchronousReadDoesNotBlockStop,
                ["极端有限运动参数不得建立非数时序或伪造零时长完成"] = ControllerNumericBoundaryChecks.RunAsync,
                ["任务轨迹草稿新增应用后正式自动执行直线圆弧空移及DO"] = SavedTaskExecution,
                ["任务轨迹更新保留其他节点并拒绝草稿和来源旧修订"] = DraftRevisionProtection,
                ["任务轨迹严格JSON能力资源声明与引用投影"] = TaskPathContracts,
                ["任务轨迹保存起点不符时拒绝所有运动与DO"] = TaskPathStartMismatch,
                ["任务轨迹顶栏停止保留全部资源且不可自动重放"] = TaskPathPanelStop,
                ["任务轨迹报警中断保留全部资源且不可自动重放"] = TaskPathAlarmStop,
                ["任务轨迹终止等待在途DO与迟到圆弧派发结算"] = TaskPathAbortInFlight,
                ["任务轨迹暂停意图先于异步停轴回调阻止后段和DO"] = TaskPathPauseIntent,
                ["任务轨迹超时关联报警在停组后真实上报"] = TaskPathTimeoutAlarm
            };
            if (filter != null) checks = checks.Where(item => item.Key.Contains(filter)).ToDictionary(item => item.Key, item => item.Value);
            if (checks.Count == 0) { Console.Error.WriteLine("没有匹配的检查：" + filter); return 2; }
            foreach (var check in checks)
            {
                try { check.Value().GetAwaiter().GetResult(); Console.WriteLine("PASS " + check.Key); }
                catch (Exception error) { failures++; Console.Error.WriteLine("FAIL " + check.Key + "\n" + error); }
            }
            Console.WriteLine("实际软件控制器专项：" + checks.Count + " 项，失败 " + failures + " 项。");
            return failures == 0 ? 0 : 1;
        }

        private static async Task MixedPath()
        {
            using (var f = await Fixture.Create())
            {
                bool arc = false, preserved = false; int settled = 0;
                var progress = new ProgressSink(item => {
                    if (item.Message.StartsWith("本段到位", StringComparison.Ordinal)) { Check(f.Stopped().GetAwaiter().GetResult(), "段边界仍在运动"); settled++; }
                    if (item.Segment == 3 && item.Message.Contains("轴组插补中")) preserved = f.Card.ReadOutputAsync("Process", CancellationToken.None).GetAwaiter().GetResult();
                });
                Task run = f.Run(new[] {
                    Segment(CoordinatedPathSegmentKind.Linear, 2, 0, start: "Process"),
                    new CoordinatedPathSegment(CoordinatedPathSegmentKind.Arc, -2, 2, true, -2, 0, false),
                    new CoordinatedPathSegment(CoordinatedPathSegmentKind.Rapid, -1, -1, true, endOutput: new CoordinatedPathOutput("Done", true)) }, 3, progress: progress);
                while (!run.IsCompleted)
                {
                    var x = await f.X.ReadStatusAsync(CancellationToken.None); var y = await f.Y.ReadStatusAsync(CancellationToken.None);
                    if (x.Position > 0.6 && x.Position < 1.8 && y.Position > 0.6 && y.Position < 1.8 && x.Position + y.Position > 2.5)
                    { Check(Math.Abs(Math.Sqrt(x.Position * x.Position + y.Position * y.Position) - 2) < 0.06, "圆弧中间反馈偏离圆周"); arc = true; }
                    await Task.Delay(12);
                }
                await run; await f.Position(-1, 1);
                Check(arc && settled == 3 && preserved && await f.Output("Process") && await f.Output("Done"), "圆弧/每段停稳/空移保持/输出实写未全部确认：arc=" + arc + ", settled=" + settled + ", preserved=" + preserved);
                Check(!f.Machine.GetSnapshot().HasStarted && f.Runtime.State == MachineRunState.Ready, "路径误启动自动工位或未正常收尾");
            }
        }
        private static async Task ArcDirection()
        {
            using (var f = await Fixture.Create())
            {
                await f.Card.BeginLinearAbsolute(Id(), Targets(2, 0), Profile(4)).Completion;
                var old = f.Card.BeginArcAbsolute(Id(), Targets(0, -2), Targets(0, 0), true, Profile(1)); await old.DispatchCompletion;
                await Until(async () => (await f.Y.ReadStatusAsync(CancellationToken.None)).Position < -0.2);
                var x = await f.X.ReadStatusAsync(CancellationToken.None); var y = await f.Y.ReadStatusAsync(CancellationToken.None);
                Check(x.Position > 0 && y.Velocity < 0 && Math.Abs(x.Position * x.Position + y.Position * y.Position - 4) < 0.08, "圆弧方向或切向速度错误");
                await old.StopAsync(CancellationToken.None); await Reject(() => old.Completion); Check(await f.Stopped(), "圆弧停止未停稳");
                var next = f.Card.BeginLinearAbsolute(Id(), Targets(1, 1), Profile(3)); await next.DispatchCompletion;
                await old.StopAsync(CancellationToken.None); await next.Completion; await f.Position(1, 1);
            }
        }
        private static async Task PanelStop()
        {
            using (var f = await Fixture.Create())
            {
                Task run = f.Run(new[] { Segment(CoordinatedPathSegmentKind.Linear, 8, 4, "Process"), Segment(CoordinatedPathSegmentKind.Linear, 0, 0, end: "Done") }, 0.8);
                await f.Moving(); await f.Runtime.StopPanelAsync(CancellationToken.None); await Reject(() => run);
                Check(await f.Stopped() && !await f.Output("Done") && await f.Output("Process"), "停止后续段/输出保持不正确");
                await Reject(() => f.Run(new[] { Segment(CoordinatedPathSegmentKind.Linear, 0, 0) }));
            }
        }
        private static async Task LateDispatch()
        {
            using (var f = await Fixture.Create())
            {
                f.Fault("moveArc", "delayBefore", 600);
                Task run = f.Run(new[] { new CoordinatedPathSegment(CoordinatedPathSegmentKind.Arc, 2, 2, false, 0, 2, false), Segment(CoordinatedPathSegmentKind.Linear, 3, 3, end: "Done") });
                await Until(() => Task.FromResult(!f.Raw("{\"command\":\"readCommandFault\",\"targetCommand\":\"moveArc\",\"targetIndex\":0}").Contains("\"configured\":true")));
                await f.Runtime.StopPanelAsync(CancellationToken.None); await Reject(() => run); await f.Position(0, 0);
                Check(!await f.Output("Done"), "迟到派发推进了后段");
            }
        }
        private static async Task InvalidGeometry()
        {
            using (var f = await Fixture.Create())
            {
                await Reject(() => f.Run(new[] { Segment(CoordinatedPathSegmentKind.Linear, 1, 0, "Process"), new CoordinatedPathSegment(CoordinatedPathSegmentKind.Arc, 2, 2, false, 0, 0) }));
                await f.Position(0, 0); Check(!await f.Output("Process"), "无效后段被发现前已经写输出");
            }
        }
        private static async Task TravelPreflight()
        {
            using (var f = await Fixture.Create())
            {
                // 端点均在 +/-10 内，但逆时针大弧经过 x=12。
                await Reject(() => f.Run(new[] { Segment(CoordinatedPathSegmentKind.Linear, 8, 0, "Process"), new CoordinatedPathSegment(CoordinatedPathSegmentKind.Arc, 10, 2, false, 10, 0, false) }));
                await f.Position(0, 0); Check(!await f.Output("Process"), "途中越限预检前已经写输出");
            }
        }
        private static async Task UnknownFeedback()
        {
            using (var f = await Fixture.Create())
            {
                f.Fault("readAxis", "reject"); await Reject(() => f.Run(new[] { Segment(CoordinatedPathSegmentKind.Linear, 2, 2, "Process") }));
                await f.Position(0, 0); Check(!await f.Output("Process"), "反馈未知仍写起点输出");
            }
        }
        private static async Task MotionFeedbackFailure()
        {
            using (var f = await Fixture.Create())
            {
                Task run = f.Run(new[] { Segment(CoordinatedPathSegmentKind.Linear, 8, 4), Segment(CoordinatedPathSegmentKind.Linear, 0, 0, end: "Done") }, 1);
                await f.Moving(); f.Fault("readLinear", "reject"); await Reject(() => run);
                Check(await f.Stopped() && !await f.Output("Done"), "反馈失败未停组或推进后段");
            }
        }
        private static async Task StopFailure()
        {
            using (var f = await Fixture.Create()) using (var cancel = new CancellationTokenSource())
            {
                Task run = f.Run(new[] { Segment(CoordinatedPathSegmentKind.Linear, 8, 4) }, 1, cancel.Token);
                await f.Moving(); f.Fault("stopLinear", "reject"); cancel.Cancel(); await Reject(() => run);
                Check(await f.Stopped(), "二次停止后实际轴仍运动");
                await Reject(() => { f.Device.ReleaseMachine(f.Machine); return Task.CompletedTask; });
            }
        }
        private static async Task OutputFailure()
        {
            using (var f = await Fixture.Create())
            {
                f.Fault("writeOutput", "errorAfter"); await Reject(() => f.Run(new[] { Segment(CoordinatedPathSegmentKind.Linear, 2, 2, "Process") }));
                await f.Position(0, 0); Check(await f.Output("Process"), "没有覆盖写后故障的实际输出改变");
                await Reject(() => { f.Device.ReleaseMachine(f.Machine); return Task.CompletedTask; });
            }
        }
        private static async Task Admission()
        {
            using (var f = await Fixture.Create())
            { await Reject(() => f.Device.RunCoordinatedPathAsync(new CoordinatedPathRequest("Test", "X", "Y", new[] { Segment(CoordinatedPathSegmentKind.Linear, 2, 2) }, Profile(3), f.Runtime.SafetyObservationVersion - 1), f.Permission, CancellationToken.None)); await f.Position(0, 0); }
            using (var f = await Fixture.Create()) using (var cancel = new CancellationTokenSource())
            {
                Task run = f.Run(new[] { Segment(CoordinatedPathSegmentKind.Linear, 8, 4) }, 1, cancel.Token); await f.Moving();
                await Reject(() => f.Run(new[] { Segment(CoordinatedPathSegmentKind.Linear, 0, 0) })); cancel.Cancel(); await Reject(() => run); Check(await f.Stopped(), "并发拒绝后原路径取消未停稳");
            }
        }
        private static async Task SensorBackedArc()
        {
            using (var f = await Fixture.Create(true))
            {
                await f.Run(new[] { new CoordinatedPathSegment(CoordinatedPathSegmentKind.Arc, 2, 2, false, 0, 2, false) });
                await f.Position(2, 2);
                await f.Card.BeginLinearAbsolute(Id(), Targets(0, 0), Profile(4)).Completion;
                Task run = f.Run(new[] { new CoordinatedPathSegment(CoordinatedPathSegmentKind.Arc, 2, 2, false, 0, 2, false,
                    endOutput: new CoordinatedPathOutput("Done", true)) }, 0.8);
                await f.Moving();
                f.Raw("{\"command\":\"setAxisSensorFault\",\"axis\":0,\"sensor\":\"positive\",\"mode\":\"stuckOn\"}");
                await Reject(() => run);
                Check(await f.Stopped() && !await f.Output("Done"), "传感器限位触发后未停止整个圆弧组或执行了终点输出");
                var status = await f.X.ReadStatusAsync(CancellationToken.None);
                Check(status.PositiveLimitActive == true && status.AlarmActive && status.RequiresHomingAfterLimitAlarm, "限位触发未保留报警及重新回零要求");
            }
        }
        private static async Task PendingOutputStop()
        {
            using (var f = await Fixture.Create())
            {
                f.Fault("writeOutput", "delayBefore", 600);
                Task run = f.Run(new[] { Segment(CoordinatedPathSegmentKind.Linear, 2, 2, "Process", "Done") });
                await Until(() => Task.FromResult(!f.Raw("{\"command\":\"readCommandFault\",\"targetCommand\":\"writeOutput\",\"targetIndex\":0}").Contains("\"configured\":true")));
                await f.Runtime.StopPanelAsync(CancellationToken.None); await Reject(() => run);
                await f.Position(0, 0);
                Check(await f.Output("Process") && !await f.Output("Done"), "停止未等待在途起点输出，或仍执行后续运动/终点输出");
                await Reject(() => { f.Device.ReleaseMachine(f.Machine); return Task.CompletedTask; });
            }
        }
        private static async Task EmergencyArc()
        {
            using (var f = await Fixture.Create())
            {
                Task run = f.Run(new[] { new CoordinatedPathSegment(CoordinatedPathSegmentKind.Arc, 2, 2, false, 0, 2, false,
                    endOutput: new CoordinatedPathOutput("Done", true)) }, 0.8);
                await f.Moving(); f.Raw("{\"command\":\"setInput\",\"channel\":900,\"value\":true}");
                await Reject(() => run); Check(await f.Stopped() && !await f.Output("Done"), "急停反馈有效后圆弧未停稳或执行终点输出");
            }
        }
        private static async Task BoundaryOutputAdmission()
        {
            foreach (bool readFailure in new[] { false, true })
            using (var f = await Fixture.Create())
            {
                bool injected = false;
                var progress = new ProgressSink(item =>
                {
                    if (item.Segment != 1 || !item.Message.StartsWith("本段到位", StringComparison.Ordinal)) return;
                    if (readFailure) f.Fault("readAxis", "reject");
                    else f.Raw("{\"command\":\"setAxisAlarm\",\"axis\":0,\"value\":true}");
                    injected = true;
                });
                await Reject(() => f.Run(new[] { Segment(CoordinatedPathSegmentKind.Linear, 1, 0),
                    Segment(CoordinatedPathSegmentKind.Linear, 2, 2, "Process", "Done") }, progress: progress));
                Check(injected && !await f.Output("Process") && !await f.Output("Done"),
                    "段边界轴状态已无效，却先写入了下一段起点输出。读取失败=" + readFailure);
                await f.Position(1, 0);
            }
        }

        private static async Task SynchronousReadDoesNotBlockStop()
        {
            using (var f = await Fixture.Create(blockingRead: true))
            {
                f.BlockingFeedback.Arm();
                Task run = f.Run(new[] { Segment(CoordinatedPathSegmentKind.Linear, 2, 2) });
                await f.BlockingFeedback.Entered;
                Task stopping = Task.Run(() => f.Runtime.StopPanelAsync(CancellationToken.None));
                bool stopIssued;
                try { stopIssued = await Task.WhenAny(f.BlockingFeedback.StopIssued, Task.Delay(1500)) == f.BlockingFeedback.StopIssued; }
                finally { f.BlockingFeedback.Release(); }
                await stopping; await Reject(() => run);
                Check(stopIssued, "同步反馈等待持有许可锁，顶栏停止无法立即登记并发出硬件停止。");
                await f.Position(0, 0);
            }
        }
        private static CoordinatedPathSegment Segment(CoordinatedPathSegmentKind kind, double x, double y, string start = null, string end = null) => new CoordinatedPathSegment(kind, x, y, startOutput: start == null ? null : new CoordinatedPathOutput(start, true), endOutput: end == null ? null : new CoordinatedPathOutput(end, true));
        private static CoordinatedAxisTarget[] Targets(double x, double y) => new[] { new CoordinatedAxisTarget("X", x), new CoordinatedAxisTarget("Y", y) };
        private static AxisMotionProfile Profile(double speed) => new AxisMotionProfile(speed, 20, 20);
        private static string Id() => Guid.NewGuid().ToString("N");
        private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        private static async Task Reject(Func<Task> execute) { try { await execute(); } catch (Exception) { return; } throw new InvalidOperationException("预期拒绝或失败，却返回了成功。"); }
        private static async Task Until(Func<Task<bool>> condition) { var clock = Stopwatch.StartNew(); while (!await condition()) { if (clock.ElapsedMilliseconds > 6000) throw new TimeoutException("等待实际控制器条件超时。"); await Task.Delay(10); } }
        private sealed class ProgressSink : IProgress<CoordinatedPathProgress>
        { private readonly Action<CoordinatedPathProgress> _action; public ProgressSink(Action<CoordinatedPathProgress> action) { _action = action; } public void Report(CoordinatedPathProgress value) => _action(value); }

        private sealed class Fixture : IDisposable
        {
            internal VirtualMotionCard Card; internal MachineRuntime Runtime; internal MachineTaskDevice Device;
            internal TaskMachineController Machine; internal IAxis X, Y; internal long Permission;
            internal BlockingFeedbackCard BlockingFeedback;
            private Process _process; private int _port;
            internal static async Task<Fixture> Create(bool sensors = false, bool blockingRead = false, TaskDefinition task = null, IEnumerable<TaskAlarmInfo> alarms = null)
            {
                var f = new Fixture();
                try
                {
                var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); f._port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
                string exe = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "../../../../MotionControl.VirtualController/bin/Release/net48/MotionControl.VirtualController.exe"));
                f._process = Process.Start(new ProcessStartInfo(exe, f._port.ToString()) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardOutput = true, RedirectStandardError = true });
                await Until(() => { try { return Task.FromResult(f.Raw("{\"command\":\"ping\"}").Contains("\"ok\":true")); } catch (SocketException) { return Task.FromResult(false); } });
                if (sensors) for (int axis = 0; axis < 2; axis++)
                    f.Raw("{\"command\":\"configureAxisSensors\",\"axis\":" + axis + ",\"originInputChannel\":" + (100 + axis * 3)
                        + ",\"negativeInputChannel\":" + (101 + axis * 3) + ",\"positiveInputChannel\":" + (102 + axis * 3)
                        + ",\"originPosition\":0,\"originHalfWidth\":0.1,\"negativeLimit\":-9,\"positiveLimit\":9}");
                string directory = Path.Combine(Path.GetTempPath(), "MotionControl.CoordinatedPath.Checks-" + Id());
                f.Card = new VirtualMotionCard("Test", new[] {
                    new AxisHardwareDefinition { Name = "X", ControllerId = "Test", AxisNumber = 0, PositionTolerance = 0.01, SoftLimitEnabled = true, MinimumPosition = -10, MaximumPosition = 10 },
                    new AxisHardwareDefinition { Name = "Y", ControllerId = "Test", AxisNumber = 1, PositionTolerance = 0.01, SoftLimitEnabled = true, MinimumPosition = -10, MaximumPosition = 10 } },
                    new[] { new DigitalIoHardwareDefinition { Name = "Emergency", ControllerId = "Test", Channel = 900, ActiveHigh = true } },
                    new[] { new DigitalIoHardwareDefinition { Name = "Process", ControllerId = "Test", Channel = 0, ActiveHigh = true }, new DigitalIoHardwareDefinition { Name = "Done", ControllerId = "Test", Channel = 1, ActiveHigh = true } }, f._port, directory);
                f.BlockingFeedback = blockingRead ? new BlockingFeedbackCard(f.Card) : null;
                var cards = new MotionCardGroup(new IMotionCard[] { (IMotionCard)f.BlockingFeedback ?? f.Card });
                f.Runtime = new MachineRuntime(cards, new MachineAlarmService(), new LogicalIoEmergencyStopStatus(f.Card, "Emergency"));
                var identity = new LocalIdentityService(Path.Combine(directory, "identity")); identity.Setup("check", "check-password", "check-recovery"); identity.Login("check", "check-password");
                f.Runtime.OperatorIdentity = identity; f.Permission = f.Runtime.CaptureOperatorPermission(IdentityPermission.Run);
                await f.Runtime.ConnectAsync(CancellationToken.None); await f.Card.BindCoordinatedEmergencyInputAsync(900, true, CancellationToken.None);
                f.X = cards.GetAxis("X"); f.Y = cards.GetAxis("Y"); await f.X.EnableServoAsync(CancellationToken.None); await f.Y.EnableServoAsync(CancellationToken.None);
                await f.X.HomeAsync(CancellationToken.None); await f.Y.HomeAsync(CancellationToken.None);
                var catalog = new TaskResourceCatalog(new[] { new TaskAxisInfo("X", "Test", "mm", -10, 10, 0.01), new TaskAxisInfo("Y", "Test", "mm", -10, 10, 0.01) }, new[] { "Emergency" }, new[] { "Process", "Done" }, new Dictionary<string, DeviceVariableType>(), new TaskTeachPoint[0], alarmCodes: alarms?.Select(item => item.Code), alarmDefinitions: alarms);
                f.Device = new MachineTaskDevice(catalog, cards, f.Card, new DeviceVariableStore(new DeviceVariableDefinition[0]), f.Runtime, f.Runtime.ConnectionSessionId.Value, supportsCoordinatedMotion: true);
                var automatic = task ?? new TaskDefinition { TaskId = "idle", Name = "自动工位", Root = new SequenceNode { Id = "root", Name = "自动流程", Children = new List<TaskNode> { new DelayNode { Id = "wait", Name = "等待", Milliseconds = 1 } } } };
                f.Machine = new TaskMachineController(new TaskMachineConfiguration { MachineId = "path-check", Name = "路径检查", Stations = new List<StationTaskConfiguration> { new StationTaskConfiguration { StationId = "S1", Name = "工位", TaskId = automatic.TaskId, Enabled = true, Mode = StationTaskMode.Once } } }, new[] { automatic }, f.Device, f.Runtime.AlarmService);
                await f.Device.CreateOperations(f.Machine).ResetAsync(); return f;
                }
                catch (Exception error)
                {
                    try { f.Dispose(); }
                    catch (Exception cleanupError) { throw new AggregateException("检查初始化失败且停稳收尾未确认。", error, cleanupError); }
                    throw;
                }
            }
            internal Task Run(IEnumerable<CoordinatedPathSegment> segments, double speed = 4, CancellationToken token = default(CancellationToken), IProgress<CoordinatedPathProgress> progress = null) => Device.RunCoordinatedPathAsync(new CoordinatedPathRequest("Test", "X", "Y", segments, Profile(speed), Runtime.SafetyObservationVersion), Permission, token, progress);
            internal Task Moving() => Until(async () => (await X.ReadStatusAsync(CancellationToken.None)).Moving);
            internal Task<bool> Output(string name) => Card.ReadOutputAsync(name, CancellationToken.None);
            internal async Task<bool> Stopped() => (await X.ReadStatusAsync(CancellationToken.None)).HasStoppedMotionFeedback() && (await Y.ReadStatusAsync(CancellationToken.None)).HasStoppedMotionFeedback();
            internal async Task Position(double x, double y) { var a = await X.ReadStatusAsync(CancellationToken.None); var b = await Y.ReadStatusAsync(CancellationToken.None); Check(a.HasReachedPositionFeedback(x, 0.01) && b.HasReachedPositionFeedback(y, 0.01), "实际位置未到位停稳：" + a.Position + ", " + b.Position); }
            internal void Fault(string command, string mode, int delay = 0, int index = 0) => Raw("{\"command\":\"setCommandFault\",\"targetCommand\":\"" + command + "\",\"targetIndex\":" + index + ",\"mode\":\"" + mode + "\",\"delayMs\":" + delay + "}");
            internal string Raw(string request)
            {
                using (var client = new TcpClient()) { client.Connect(IPAddress.Loopback, _port); client.ReceiveTimeout = 3000; client.SendTimeout = 3000;
                    using (var stream = client.GetStream()) using (var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, true) { AutoFlush = true }) using (var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, true))
                    { writer.WriteLine(request); string result = reader.ReadLine(); if (result == null || !result.Contains("\"ok\":true")) throw new InvalidOperationException("控制器请求失败：" + result); return result; } }
            }
            public void Dispose()
            {
                if (Card != null && Card.IsConnected)
                {
                    foreach (var axis in Card.Axes) axis.StopAsync(AxisStopMode.Controlled, CancellationToken.None).GetAwaiter().GetResult();
                    foreach (var axis in Card.Axes) Check(axis.ReadStatusAsync(CancellationToken.None).GetAwaiter().GetResult().HasStoppedMotionFeedback(), "退出前无法确认停稳，保留控制器待核查");
                    Card.DisconnectAsync(CancellationToken.None).GetAwaiter().GetResult();
                }
                else if (X != null || Y != null)
                    throw new InvalidOperationException("检查的控制器连接已失效，保留端口 " + _port + " 的进程及日志核查停稳。");
                if (_process != null && !_process.HasExited) { _process.Kill(); _process.WaitForExit(); } _process?.Dispose();
            }
        }
    }
}
