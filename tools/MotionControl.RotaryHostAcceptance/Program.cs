using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace MotionControl.RotaryHostAcceptance
{
    /// <summary>十三轴正式适配器验收入口；设备模型与框架实现各自独立。</summary>
    internal static partial class Program
    {
        private const string MachineId = "Machine01";
        private const string CardId = "MotionCard01";
        private static readonly string[] AxisNames = { "Unload_X", "Load_X", "Press_Z", "Transfer_Y", "Camera_X", "Camera_Z",
            "Feeder_X", "Feeder_Z", "Buffer_X", "Buffer_Y", "Reject_Z", "Conveyor_R", "Weld_Z" };

        private static int Main(string[] args)
        {
            try
            {
                if (args.Length == 2 && args[0] == "model-check") ModelCheck(args[1]);
                else if (args.Length == 2 && args[0] == "guard-check") GuardCheck(args[1]);
                else if (args.Length == 1 && args[0] == "guard-unknown-release") GuardUnknownReleaseInMemory();
                else if (args.Length == 4 && args[0] == "create") CreateProject(args[1], int.Parse(args[2]), args[3]);
                else if (args.Length >= 3 && args[0] == "exercise") ExerciseAsync(args[1], args[2], args.Length > 3 ? int.Parse(args[3]) : 50).GetAwaiter().GetResult();
                else if (args.Length == 3 && args[0] == "exercise-handoff") ExerciseHandoffAsync(args[1], args[2]).GetAwaiter().GetResult();
                else if (args.Length == 3 && args[0] == "serve") Serve(args[1], args[2]);
                else if (args.Length == 3 && args[0] == "create-path") CreatePathProject(args[1], int.Parse(args[2]));
                else if (args.Length == 2 && args[0] == "seed-path") SeedPathProduction(args[1]);
                else if (args.Length == 3 && args[0] == "serve-path") ServePath(args[1], args[2]);
                else if (args.Length == 4 && args[0] == "input") SetInput(ProjectPort(args[1]), int.Parse(args[2]), bool.Parse(args[3]));
                else if (args.Length == 2 && args[0] == "status") Console.WriteLine(Raw(ProjectPort(args[1]), new JObject { ["command"] = "readRotaryProductionPlant" }));
                else throw new ArgumentException("用法：model-check <Release 控制器路径>");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }

        private static void ModelCheck(string controllerExe)
        {
            const int port = 19760;
            using (Process controller = StartController(controllerExe, port, new string('a', 64)))
            {
                try
                {
                    try { Raw(port, new JObject { ["command"] = "configureRotaryProductionPlant" }); }
                    catch (InvalidOperationException error)
                    {
                        Require(error.Message.Contains("缺少独立物料传感器"), "生产模型缺少可定位的前置条件检查：" + error.Message);
                        Console.WriteLine("PASS: 生产模型拒绝缺失的物料反馈。");
                        return;
                    }
                    throw new InvalidOperationException("缺少物料反馈时错误启用了生产模型。");
                }
                finally { if (!controller.HasExited) { controller.Kill(); controller.WaitForExit(5000); } }
            }
        }

        private static Process StartController(string exe, int port, string session)
        {
            exe = Path.GetFullPath(exe);
            Require(File.Exists(exe) && Path.GetFileName(exe) == "MotionControl.VirtualController.exe", "控制器路径错误。");
            var probe = new TcpListener(IPAddress.Loopback, port);
            try { probe.Start(); } finally { probe.Stop(); }
            var process = Process.Start(new ProcessStartInfo(exe, port + " --project-session " + session)
                { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden });
            for (int i = 0; i < 100; i++)
            {
                if (process.HasExited) throw new InvalidOperationException("控制器启动后退出。");
                try
                {
                    JObject ping = Raw(port, new JObject { ["command"] = "ping" });
                    if ((int)ping["processId"] == process.Id && (string)ping["projectSession"] == session) return process;
                    throw new InvalidOperationException("端口控制器身份不符。");
                }
                catch (SocketException) { Thread.Sleep(50); }
            }
            process.Kill(); process.Dispose(); throw new TimeoutException("控制器启动超时。");
        }

        private static JObject Raw(int port, JObject request)
        {
            using (var client = new TcpClient())
            {
                client.ReceiveTimeout = client.SendTimeout = 5000;
                client.Connect(IPAddress.Loopback, port);
                using (NetworkStream stream = client.GetStream())
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true })
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    writer.WriteLine(request.ToString(Newtonsoft.Json.Formatting.None));
                    string line = reader.ReadLine();
                    if (line == null) throw new IOException("控制器没有返回结果。");
                    JObject result = JObject.Parse(line);
                    if ((bool?)result["ok"] != true) throw new InvalidOperationException((string)result["error"]);
                    return result;
                }
            }
        }

        private static void Require(bool valid, string reason) { if (!valid) throw new InvalidOperationException(reason); }
    }
}
