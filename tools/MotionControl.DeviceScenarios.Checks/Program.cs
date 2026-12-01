using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using MotionControl.GantryActions;
using MotionControl.TaskEngine.Device.Actions;

namespace MotionControl.DeviceScenarios.Checks
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                if (args.Length == 4 && args[0] == "create" && int.TryParse(args[3], out int port))
                    DeviceProject.Create(ScenarioDefinition.Create(args[1]), args[2], port);
                else if (args.Length == 3 && args[0] == "create-gantry-action" && int.TryParse(args[2], out int actionPort))
                    GantryActionProject.Create(args[1], actionPort);
                else if (args.Length == 2 && args[0] == "check") DeviceProject.Check(args[1]);
                else if (args.Length == 3 && args[0] == "serve") DeviceController.Serve(args[1], args[2]);
                else if (args.Length == 3 && args[0] == "serve-gantry-action")
                    DeviceController.Serve(args[1], args[2], actions: GantryActionRegistry());
                else if (args.Length == 3 && args[0] == "recover-gantry-action")
                    GantryActionRecovery.Run(args[1], args[2], GantryActionRegistry());
                else if (args.Length == 3 && args[0] == "attach") DeviceController.Serve(args[1], args[2], true);
                else if (args.Length == 3 && args[0] == "verify-transport") DeviceController.VerifyTransport(args[1], args[2]);
                else if (args.Length == 4 && args[0] == "recover-buffer")
                    ScenarioClearance.RunAsync(args[1], args[2], int.Parse(args[3]), "buffer").GetAwaiter().GetResult();
                else if (args.Length == 4 && args[0] == "recover-path")
                    ScenarioClearance.RunAsync(args[1], args[2], int.Parse(args[3]), "path").GetAwaiter().GetResult();
                else if ((args.Length == 3 || args.Length == 4) && args[0] == "exercise")
                {
                    int cycles = args.Length == 4 ? int.Parse(args[3]) : 5;
                    if (cycles < 2 || cycles > 200) throw new ArgumentOutOfRangeException("cycles", "循环数为2至200。");
                    DeviceExercise.RunAsync(args[1], args[2], cycles).GetAwaiter().GetResult();
                }
                else if ((args.Length == 3 || args.Length == 4) && args[0] == "exercise-gantry-action")
                {
                    int cycles = args.Length == 4 ? int.Parse(args[3]) : 5;
                    if (cycles < 2 || cycles > 200) throw new ArgumentOutOfRangeException("cycles", "循环数为2至200。");
                    DeviceExercise.RunAsync(args[1], args[2], cycles, GantryActionRegistry()).GetAwaiter().GetResult();
                }
                else throw new ArgumentException("create <gantry|buffer|path> <new-root> <port> | create-gantry-action <new-root> <port> | check <root> | serve|attach <root> <Release-controller-exe> | exercise <root> <Release-controller-exe> [cycles]");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }

        internal static DeviceActionRegistry GantryActionRegistry()
        {
            var actions = new DeviceActionRegistry();
            GantryGripActions.Register(actions);
            return actions;
        }
    }

    /// <summary>只接受既有 artifacts/device-scenarios 下的直接子目录，拒绝用户AppData和目录链接。</summary>
    internal static class ScenarioPaths
    {
        internal static void Require(string root, bool existing)
        {
            string configured = Environment.GetEnvironmentVariable("MOTIONCONTROL_SCENARIOS_ROOT");
            if (!Absolute(root) || !Absolute(configured)) throw new ArgumentException("请设置绝对本地工程路径和 MOTIONCONTROL_SCENARIOS_ROOT。");
            string full = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar), boundary = Path.GetFullPath(configured).TrimEnd(Path.DirectorySeparatorChar);
            if (Path.GetFileName(boundary) != "device-scenarios" || Path.GetFileName(Path.GetDirectoryName(boundary)) != "artifacts"
                || !string.Equals(Path.GetDirectoryName(full), boundary, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("独立工程只能是 artifacts/device-scenarios 的直接子目录。");
            foreach (string special in new[] { Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) })
                if (!string.IsNullOrEmpty(special) && boundary.StartsWith(special.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("测试工程不能位于应用数据目录。");
            if (!Directory.Exists(boundary)) throw new DirectoryNotFoundException(boundary);
            for (DirectoryInfo at = new DirectoryInfo(existing ? full : boundary); at != null; at = at.Parent)
                if ((at.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("工程路径不能包含目录链接。");
            if (existing && !Directory.Exists(full)) throw new DirectoryNotFoundException(full);
            if (!existing && (Directory.Exists(full) || File.Exists(full))) throw new IOException("目标已存在，保留原工程：" + full);
        }
        private static bool Absolute(string path) => !string.IsNullOrWhiteSpace(path) && path == path.Trim()
            && path.Length > 3 && char.IsLetter(path[0]) && path[1] == ':' && (path[2] == '\\' || path[2] == '/');
    }
}
