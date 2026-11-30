using System;
using System.Diagnostics;
using System.IO;
using MotionControl.EquipmentProjects;
using MotionControl.Host.Wpf;
using MotionControl.Host.Wpf.Recovery;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.TaskEngine.Editing;
using Newtonsoft.Json.Linq;

namespace MotionControl.HostIsolation.Checks
{
    /// <summary>检查测试配置目录的启动边界，不启动上位机或连接控制器。</summary>
    internal static class Program
    {
        /// <summary>验证默认配置、隔离路径以及错误参数不会误用现场目录。</summary>
        private static int Main()
        {
            string drive = Path.GetPathRoot(Environment.CurrentDirectory);
            string live = Path.Combine(drive, "HostIsolationChecks", "Production", "Configurations");
            string isolated = Path.Combine(drive, "HostIsolationChecks", "Isolated");
            try
            {
                Check(SimulationConfigurationRoot.Parse(new string[0], live) == null, "未指定时由 Host 选择启动工程");
                Check(SimulationConfigurationRoot.Parse(new[] { "--simulation-config-root", isolated }, live) == isolated, "接受独立绝对目录");
                Reject(new[] { "--simulation-config-root" }, live, "拒绝缺少目录");
                Reject(new[] { "--simulation-config-root", isolated, "--simulation-config-root", isolated }, live, "拒绝重复参数");
                Reject(new[] { "--simulation-config-root", "relative" }, live, "拒绝相对目录");
                Reject(new[] { "--simulation-config-root", drive }, live, "拒绝磁盘根目录");
                Reject(new[] { "--simulation-config-root", live }, live, "拒绝现场目录");
                Reject(new[] { "--simulation-config-root", Path.Combine(live, "Machine01") }, live, "拒绝现场子目录");
                Reject(new[] { "--simulation-config-root", Path.GetDirectoryName(live) }, live, "拒绝现场父目录");
                Reject(new[] { "--simulation-config-root", isolated, "--task-simulation" }, live, "拒绝与预览入口混用");
                CheckSavedDefaultProject(live);
                CheckLegacyDefaultPreference(live);
                CheckFirstLaunchSoftwareProject();
                CheckInvalidV2ProductionProjectDoesNotFallBack();
                CheckRecoveryEvidencePreserved();
                Console.WriteLine("隔离配置目录检查全部通过。");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }

        /// <summary>保存的默认项目只指向现存软件控制器配置，显式参数和独立预览保持优先。</summary>
        private static void CheckSavedDefaultProject(string live)
        {
            string root = Path.Combine(Path.GetTempPath(), "MotionControlDefaultProject-" + Guid.NewGuid().ToString("N"));
            string project = Path.Combine(root, "Project");
            string preference = Path.Combine(root, "default-project.txt");
            string backend = Path.Combine(project, "Machine01", "Parameters", "ControllerBackend.json");
            try
            {
                bool saved;
                Check(SimulationConfigurationRoot.Resolve(new string[0], live, preference, out saved) == null && !saved,
                    "没有保存默认工程时由 Host 选择启动工程");
                Directory.CreateDirectory(root);
                new MachineProjectCreationService().Create(project, new MachineProjectCreationSettings
                {
                    EquipmentId = "HostIsolationCheck", MachineName = "隔离配置检查", SoftwarePort = 19580
                });
                Check(MachineProjectCreationService.ReadProjectRoot(
                    Path.Combine(project, MachineProjectCreationService.ProjectFileName)) == project,
                    "保存的默认工程具有 v2 入口");
                File.WriteAllText(preference, project);
                string sessionFile = Path.Combine(project, "ProjectSession.id");
                string sessionId = File.ReadAllText(sessionFile);
                File.Delete(sessionFile);
                bool identityRejected = false;
                try { SimulationConfigurationRoot.Resolve(new string[0], live, preference, out saved); }
                catch (ArgumentException) { identityRejected = true; }
                Check(identityRejected, "默认项目缺少会话编号时拒绝启动");
                File.WriteAllText(sessionFile, sessionId);
                Check(SimulationConfigurationRoot.Resolve(new string[0], live, preference, out saved) == project && saved,
                    "无参数打开已保存的 v2 软件工程");
                string otherProject = Path.Combine(root, "OtherProject");
                Directory.CreateDirectory(otherProject);
                File.Copy(Path.Combine(project, "ProjectSession.id"), Path.Combine(otherProject, "ProjectSession.id"));
                Check(SimulationConfigurationRoot.ReadProjectSession(project) != SimulationConfigurationRoot.ReadProjectSession(otherProject),
                    "不同项目目录不共用软件控制器会话");
                Check(SimulationConfigurationRoot.Resolve(new[] { "--use-production-config" }, live, preference, out saved) == null && !saved,
                    "明确选择原设备配置时不加载仿真项目");
                Check(SimulationConfigurationRoot.Resolve(new[] { "--task-simulation" }, live, preference, out saved) == null && !saved,
                    "独立预览不受默认项目影响");
                string explicitRoot = Path.Combine(root, "Explicit");
                Check(SimulationConfigurationRoot.Resolve(new[] { "--simulation-config-root", explicitRoot }, live, preference, out saved) == explicitRoot && !saved,
                    "显式隔离目录优先于默认项目");
                string outside = Path.Combine(root, "OutsideRuntime");
                string junction = Path.Combine(project, "Machine01", "Runtime");
                Directory.CreateDirectory(outside);
                bool junctionCreated;
                using (var link = Process.Start(new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + junction + "\" \"" + outside + "\"")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }))
                {
                    string output = link.StandardOutput.ReadToEnd() + link.StandardError.ReadToEnd();
                    link.WaitForExit();
                    junctionCreated = link.ExitCode == 0;
                    if (!junctionCreated)
                        Console.WriteLine("跳过：当前测试环境不能创建目录联接；链接拒绝检查未执行。" + output.Trim());
                }
                if (junctionCreated)
                {
                    try
                    {
                        bool linkRejected = false;
                        try { SimulationConfigurationRoot.Resolve(new string[0], live, preference, out saved); }
                        catch (ArgumentException) { linkRejected = true; }
                        Check(linkRejected, "默认项目内部不能含目录联接");
                    }
                    finally { Directory.Delete(junction); }
                }
                File.WriteAllText(backend, "{\"backend\":\"ZMotion\",\"port\":19580}");
                bool rejected = false;
                try { SimulationConfigurationRoot.Resolve(new string[0], live, preference, out saved); }
                catch (ArgumentException) { rejected = true; }
                Check(rejected, "默认仿真项目不能连接非软件控制器");
                File.WriteAllText(preference, live);
                rejected = false;
                try { SimulationConfigurationRoot.Resolve(new string[0], live, preference, out saved); }
                catch (ArgumentException) { rejected = true; }
                Check(rejected, "默认项目不能指向原设备目录");
            }
            finally
            {
                string absolute = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
                string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
                if (Directory.Exists(absolute) && string.Equals(Path.GetDirectoryName(absolute), temp, StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(absolute).StartsWith("MotionControlDefaultProject-", StringComparison.Ordinal))
                    Directory.Delete(absolute, true);
            }
        }

        /// <summary>旧软件工程偏好只改变新工程的选择，不改写旧配置或把未知格式当作 v1。</summary>
        private static void CheckLegacyDefaultPreference(string live)
        {
            string root = Path.Combine(Path.GetTempPath(), "MotionControlLegacyPref-" + Guid.NewGuid().ToString("N"));
            string oldProject = Path.Combine(root, "LegacySoftware");
            string preference = Path.Combine(root, "default-project.txt");
            string backend = Path.Combine(oldProject, "Machine01", "Parameters", "ControllerBackend.json");
            string session = Path.Combine(oldProject, "ProjectSession.id");
            string marker = Path.Combine(oldProject, MachineProjectCreationService.ProjectFileName);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(backend));
                string backendText = "{\"backend\":\"Virtual\",\"port\":19580}";
                string sessionText = Guid.NewGuid().ToString("N");
                File.WriteAllText(backend, backendText);
                File.WriteAllText(session, sessionText);
                File.WriteAllText(preference, oldProject);

                bool saved;
                Check(SimulationConfigurationRoot.Resolve(Array.Empty<string>(), live, preference, out saved) == null && !saved
                    && !File.Exists(marker) && File.ReadAllText(backend) == backendText && File.ReadAllText(session) == sessionText,
                    "无 v2 入口的旧默认工程原件保留并交给首次启动选择");
                string newProject = SimulationConfigurationRoot.ResolveFirstLaunchProject(Array.Empty<string>(), Path.Combine(root, "Configurations"));
                Check(newProject == Path.Combine(root, "SimulationProjects", "DefaultTaskProjectV2")
                    && MachineProjectCreationService.ReadProjectRoot(Path.Combine(newProject, MachineProjectCreationService.ProjectFileName)) == newProject
                    && File.ReadAllText(backend) == backendText && File.ReadAllText(session) == sessionText,
                    "旧偏好最终打开独立的新 v2 工程且不改写旧文件");

                string v1Text = "{\"schemaVersion\":1}";
                File.WriteAllText(marker, v1Text);
                Check(SimulationConfigurationRoot.Resolve(Array.Empty<string>(), live, preference, out saved) == null && !saved
                    && File.ReadAllText(marker) == v1Text, "显式 v1 入口仍保留并转向新工程");

                foreach (var invalid in new[]
                {
                    new { Name = "未知高版本", Text = "{\"schemaVersion\":3}" },
                    new { Name = "损坏入口", Text = "{partial" }
                })
                {
                    File.WriteAllText(marker, invalid.Text);
                    bool rejected = false;
                    try { SimulationConfigurationRoot.Resolve(Array.Empty<string>(), live, preference, out saved); }
                    catch (ArgumentException) { rejected = true; }
                    Check(rejected && File.ReadAllText(marker) == invalid.Text,
                        invalid.Name + "拒绝自动切换且保留原件");
                }
            }
            finally
            {
                string absolute = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
                string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
                if (Directory.Exists(absolute) && string.Equals(Path.GetDirectoryName(absolute), temp, StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(absolute).StartsWith("MotionControlLegacyPref-", StringComparison.Ordinal))
                    Directory.Delete(absolute, true);
            }
        }

        /// <summary>首次无参数启动仅建立软件工程，并原样保留未明确选卡的旧工程。</summary>
        private static void CheckFirstLaunchSoftwareProject()
        {
            string root = Path.Combine(Path.GetTempPath(), "MotionControlFirstLaunch-" + Guid.NewGuid().ToString("N"));
            string production = Path.Combine(root, "Configurations");
            var original = new MachineConfigurationStore(production);
            const string machine = "Machine01";
            const string cardPath = "HardwareConfig/MotionCards.json";
            const string backendPath = "Parameters/ControllerBackend.json";
            try
            {
                original.SaveJson(machine, cardPath, new JObject { ["motionCardVendor"] = "正运动" });
                original.SaveJson(machine, "Runtime/RecoverySnapshot.json", new JObject { ["step"] = "原工步" });
                Check(SimulationConfigurationRoot.ResolveFirstLaunchProject(new[] { "--use-production-config" }, production) == null,
                    "显式原工程保持离线入口，没有隐式切换软件工程");
                Check(SimulationConfigurationRoot.ResolveFirstLaunchProject(new[] { "--task-editing-preview" }, production) == null,
                    "离线预览不建立默认软件工程");

                string project = SimulationConfigurationRoot.ResolveFirstLaunchProject(Array.Empty<string>(), production);
                Check(project == Path.Combine(root, "SimulationProjects", "DefaultTaskProjectV2"), "无参数未选卡时创建独立 v2 软件工程");
                Check((int)JObject.Parse(File.ReadAllText(Path.Combine(project, MachineProjectCreationService.ProjectFileName)))["schemaVersion"] == 2,
                    "默认软件工程使用 v2 项目入口");
                string session = SimulationConfigurationRoot.ReadProjectSession(project);
                Check(SimulationConfigurationRoot.ResolveFirstLaunchProject(Array.Empty<string>(), production) == project
                    && SimulationConfigurationRoot.ReadProjectSession(project) == session, "后续启动复用工程和同一个会话编号");
                var store = new MachineConfigurationStore(project);
                JObject card = store.LoadJson<JObject>(machine, cardPath);
                Check((string)card["motionCardVendor"] == "Virtual" && (int)card["axisCount"] == 16
                    && (string)card["motionCards"][0]["adapterType"] == "Virtual", "软件工程的 16 个物理通道不声明厂商卡型");
                JObject io = store.LoadJson<JObject>(machine, "HardwareConfig/IoMapping.json");
                Check(!store.LoadJson<JObject>(machine, "HardwareConfig/AxisParameters.json")["axes"].HasValues
                    && !io["digitalInputs"].HasValues && !io["digitalOutputs"].HasValues, "没有自动创建轴或 IO 映射");
                var draft = new TaskWorkspaceStore(store).Load(machine);
                Check(draft.Tasks.Count == 0 && draft.Machine.Stations.Count == 1 && !draft.Machine.Stations[0].Enabled
                    && string.IsNullOrEmpty(draft.Machine.Stations[0].TaskId), "只有一个禁用且无任务的工位草稿");
                Check((string)original.LoadJson<JObject>(machine, cardPath)["motionCardVendor"] == "正运动"
                    && (string)original.LoadJson<JObject>(machine, "Runtime/RecoverySnapshot.json")["step"] == "原工步"
                    && Directory.GetFiles(production, "*", SearchOption.AllDirectories).Length == 2, "原工程配置与恢复文件未改变");

                original.SaveJson(machine, backendPath, new JObject { ["backend"] = "Leadshine" });
                Check(SimulationConfigurationRoot.ResolveFirstLaunchProject(Array.Empty<string>(), production) == project,
                    "旧工程明确选卡但没有 v2 入口时仍使用独立新工程");
                original.SaveJson<JObject>(machine, backendPath, new JObject());
                Check(SimulationConfigurationRoot.ResolveFirstLaunchProject(Array.Empty<string>(), production) == project,
                    "旧工程损坏的选卡文件不影响独立 v2 工程");
            }
            finally
            {
                string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
                if (Directory.Exists(root) && string.Equals(Path.GetDirectoryName(root), temp, StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(root).StartsWith("MotionControlFirstLaunch-", StringComparison.Ordinal))
                    Directory.Delete(root, true);
            }
        }

        /// <summary>发现正式 v2 工程后严格校验，不因其选卡文件缺失而改开软件工程。</summary>
        private static void CheckInvalidV2ProductionProjectDoesNotFallBack()
        {
            string root = Path.Combine(Path.GetTempPath(), "MotionControlV2Gate-" + Guid.NewGuid().ToString("N"));
            string production = Path.Combine(root, "Configurations");
            try
            {
                Directory.CreateDirectory(root);
                new MachineProjectCreationService().Create(production, new MachineProjectCreationSettings
                {
                    EquipmentId = "ProductionGate", MachineName = "正式工程入口检查"
                });
                string marker = Path.Combine(production, MachineProjectCreationService.ProjectFileName);
                string backend = Path.Combine(production, "Machine01", "Parameters", "ControllerBackend.json");
                string markerText = File.ReadAllText(marker);
                File.Delete(backend);
                bool rejected = false;
                try { SimulationConfigurationRoot.ResolveFirstLaunchProject(Array.Empty<string>(), production); }
                catch (FileNotFoundException) { rejected = true; }
                Check(rejected && File.ReadAllText(marker) == markerText && !File.Exists(backend)
                    && !Directory.Exists(Path.Combine(root, "SimulationProjects")),
                    "正式 v2 工程缺少控制器配置时拒绝回退并保留原件");
            }
            finally
            {
                string absolute = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
                string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
                if (Directory.Exists(absolute) && string.Equals(Path.GetDirectoryName(absolute), temp, StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(absolute).StartsWith("MotionControlV2Gate-", StringComparison.Ordinal))
                    Directory.Delete(absolute, true);
            }
        }

        /// <summary>v2 保存不得覆盖旧会话或不可验证的恢复证据。</summary>
        private static void CheckRecoveryEvidencePreserved()
        {
            string root = Path.Combine(Path.GetTempPath(), "MotionControlRecoveryEvidence-" + Guid.NewGuid().ToString("N"));
            const string machine = "Machine01";
            string file = Path.Combine(root, machine, "Runtime", "RecoverySnapshot.json");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                var store = new MachineRecoveryStore(new MachineConfigurationStore(root), machine);
                store.Save(new MachineRecoveryDocument());
                Check((int)JObject.Parse(File.ReadAllText(file))["schemaVersion"] == 2,
                    "新恢复文件保存为 v2");

                foreach (var caseData in new[]
                {
                    new { Name = "v1 旧会话", Text = "{\"schemaVersion\":1,\"canResume\":true}" },
                    new { Name = "v2 含旧工位步骤", Text = "{\"schemaVersion\":2,\"canResume\":false,\"stationFlows\":[]}" },
                    new { Name = "v2 声称可续跑", Text = "{\"schemaVersion\":2,\"canResume\":true}" },
                    new { Name = "无法解析的恢复证据", Text = "{partial" }
                })
                {
                    File.WriteAllText(file, caseData.Text);
                    bool rejected = false;
                    try { store.Save(new MachineRecoveryDocument()); }
                    catch (InvalidDataException) { rejected = true; }
                    Check(rejected && File.ReadAllText(file) == caseData.Text,
                        caseData.Name + "拒绝覆盖并保留原件");
                }
            }
            finally
            {
                string absolute = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
                string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
                if (Directory.Exists(absolute) && string.Equals(Path.GetDirectoryName(absolute), temp, StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(absolute).StartsWith("MotionControlRecoveryEvidence-", StringComparison.Ordinal))
                    Directory.Delete(absolute, true);
            }
        }

        /// <summary>断言不满足时报告具体检查名称。</summary>
        private static void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException("检查失败：" + name);
            Console.WriteLine("通过：" + name);
        }

        /// <summary>确认无效目录被拒绝，而不是静默回退到现场目录。</summary>
        private static void Reject(string[] args, string productionRoot, string name)
        {
            try
            {
                SimulationConfigurationRoot.Parse(args, productionRoot);
            }
            catch (ArgumentException)
            {
                Console.WriteLine("通过：" + name);
                return;
            }
            throw new InvalidOperationException("检查失败：" + name);
        }
    }
}
