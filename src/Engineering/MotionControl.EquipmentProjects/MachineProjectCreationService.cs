using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Runtime.Recovery;
using MotionControl.TaskEngine.Editing;
using MotionControl.TaskEngine.Machine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MotionControl.EquipmentProjects
{
    /// <summary>生成独立的空白设备工程，不复制样例或改变当前工程。</summary>
    public sealed partial class MachineProjectCreationService
    {
        /// <summary>当前 Host 的固定设备实例标识；不同工程通过配置根目录隔离。</summary>
        public const string DefaultMachineId = "Machine01";
        /// <summary>仅供打开工程的根目录入口文件，不属于运行配置。</summary>
        public const string ProjectFileName = "EquipmentProject.json";
        /// <summary>入口文件固定格式，防止把任意参数 JSON 当作工程打开。</summary>
        private const string ProjectFormat = EquipmentProjectIdentity.Format;
        /// <summary>新工程使用的逻辑控制卡编号，不继承当前设备标识。</summary>
        private const string ControllerId = "Card01";
        /// <summary>软件工程单卡声明使用的厂商标识。</summary>
        public const string SoftwareControllerVendorCode = "Virtual";
        /// <summary>软件工程单卡声明使用的型号标识。</summary>
        public const string SoftwareControllerCardType = "VirtualMotionCard";
        /// <summary>软件工程单卡声明使用的适配器标识。</summary>
        public const string SoftwareControllerAdapterType = "Virtual";

        /// <summary>创建到不存在的新目录；任务只有禁用工位草稿。</summary>
        public MachineProjectCreationResult Create(string destinationRoot, MachineProjectCreationSettings settings)
        {
            MachineProjectCreationSettings selected = CopyAndValidateSettings(settings);
            string root = RequireAbsolutePath(destinationRoot, "工程目录").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string parent = Path.GetDirectoryName(root);
            if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(Path.GetFileName(root)))
                throw new ArgumentException("工程目录必须是现有父目录下的独立新文件夹。", nameof(destinationRoot));
            RequirePlainDirectoryChain(parent);
            RequireNewDirectory(root);
            string temporary = Path.Combine(parent, ".EquipmentProject-create-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(temporary);
                var store = new MachineConfigurationStore(temporary);
                WriteHardwareConfiguration(store, selected);
                WriteEmptyParameters(store, selected);
                WriteStationDraft(store, selected);
                // 每个工程独立编号；Host 再绑定最终目录，防止复用其他项目的控制器会话。
                File.WriteAllText(Path.Combine(temporary, "ProjectSession.id"), Guid.NewGuid().ToString("N"), new UTF8Encoding(false));
                // 只为当前尚未发布的新软件工程建立首次报警交接基线；旧工程和旧会话绝不自动补写。
                string runtime = Path.Combine(store.GetMachineDirectory(DefaultMachineId), "Runtime");
                AlarmContinuityRecordFile.WriteNew(Path.Combine(runtime, AlarmContinuityRecordFile.CleanFileName),
                    AlarmContinuityRecordFile.CleanContent(DefaultMachineId));
                var marker = new JObject
                {
                    ["schemaVersion"] = 2, ["format"] = ProjectFormat,
                    ["machineId"] = DefaultMachineId, ["equipmentId"] = selected.EquipmentId,
                    ["name"] = selected.MachineName
                };
                marker["initialLoad"] = CreateInitialLoadEvidence(temporary, selected.EquipmentId, selected.MachineName);
                File.WriteAllText(Path.Combine(temporary, ProjectFileName), marker.ToString(Formatting.Indented), new UTF8Encoding(false));
                ReadProjectRoot(Path.Combine(temporary, ProjectFileName));
                // 同一父目录内整体发布；目标在此期间被其他操作创建时，移动失败且不覆盖任何文件。
                RequirePlainDirectoryChain(parent);
                RequireNewDirectory(root);
                Directory.Move(temporary, root);
                return new MachineProjectCreationResult(root, Path.Combine(root, DefaultMachineId),
                    Path.Combine(root, ProjectFileName), DefaultMachineId, selected.MachineName);
            }
            catch (Exception creationError)
            {
                try
                {
                    // 只清理本次唯一临时目录，绝不清理用户指定目标或既有工程。
                    if (Directory.Exists(temporary)) RemoveStagedDirectory(parent, temporary);
                }
                catch (Exception cleanupError)
                {
                    throw new AggregateException("创建工程失败，临时工程未能清理：" + temporary, creationError, cleanupError);
                }
                throw;
            }
        }

        /// <summary>严格读取 v2 工程入口，返回配置根目录，不启动设备。</summary>
        public static string ReadProjectRoot(string projectFilePath)
        {
            EquipmentProjectIdentity identity = ReadProjectIdentity(projectFilePath);
            string root = Path.GetDirectoryName(RequireAbsolutePath(projectFilePath, "工程入口"));
            string parameters = Path.Combine(root, identity.MachineId, "Parameters");
            RequirePlainDirectoryChain(parameters);
            JObject backend = ReadProjectDocument(Path.Combine(parameters, "ControllerBackend.json"));
            if (backend["backend"]?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)backend["backend"]))
                throw new InvalidDataException("设备工程缺少有效的控制器配置。");
            return root;
        }

        /// <summary>设备身份与名称只读取根入口，拒绝旧 Equipment.json 定义文件。</summary>
        public static EquipmentProjectIdentity ReadProjectIdentity(string projectFilePath)
        { return ReadProjectIdentity(projectFilePath, DefaultMachineId); }

        internal static EquipmentProjectIdentity ReadProjectIdentity(string projectFilePath, string expectedMachineId)
        {
            string markerPath = RequireAbsolutePath(projectFilePath, "工程入口");
            if (!string.Equals(Path.GetFileName(markerPath), ProjectFileName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择设备工程入口文件 " + ProjectFileName + "。");
            string root = Path.GetDirectoryName(markerPath);
            RequirePlainDirectoryChain(root);
            JObject marker = ReadProjectDocument(markerPath);
            EquipmentProjectIdentity identity = EquipmentProjectIdentity.Parse(marker, expectedMachineId);
            string legacy = Path.Combine(root, expectedMachineId, "Parameters", "Equipment.json");
            if (File.Exists(legacy)) throw new InvalidDataException("v2 工程不能包含旧 Parameters/Equipment.json，请归档旧配置后新建工程。");
            return identity;
        }

        /// <summary>按原型规则校验设备标识并去除首尾空白，同时拒绝 Windows 保留目录名；不访问文件或改变运行实例。</summary>
        public static string ValidateEquipmentId(string equipmentId)
        {
            string value = equipmentId?.Trim();
            if (string.IsNullOrEmpty(value) || !Regex.IsMatch(value, @"\A[A-Za-z][A-Za-z0-9_-]{0,31}\z", RegexOptions.CultureInvariant))
                throw new ArgumentException("设备标识须为 1 至 32 个字符，以英文字母开头，只含字母、数字、横线或下划线。", nameof(equipmentId));
            if (Regex.IsMatch(value, @"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                throw new ArgumentException("设备标识不能使用 Windows 保留名称：" + value + "。", nameof(equipmentId));
            return value;
        }

        /// <summary>冻结输入并逐项校验数量，不在验证失败时创建目录。</summary>
        private static MachineProjectCreationSettings CopyAndValidateSettings(MachineProjectCreationSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            var copy = new MachineProjectCreationSettings
            {
                EquipmentId = ValidateEquipmentId(settings.EquipmentId ?? DefaultMachineId),
                MachineName = settings.MachineName?.Trim(), PhysicalAxisCount = settings.PhysicalAxisCount,
                UsedAxisCount = settings.UsedAxisCount, DigitalInputCount = settings.DigitalInputCount,
                DigitalOutputCount = settings.DigitalOutputCount, StationCount = settings.StationCount,
                SoftwarePort = settings.SoftwarePort
            };
            if (string.IsNullOrWhiteSpace(copy.MachineName) || copy.MachineName.Length > 80 || copy.MachineName.Any(char.IsControl))
                throw new ArgumentException("设备名称须为 1 至 80 个字符，不能包含换行或控制字符。", nameof(settings));
            RequireRange(copy.PhysicalAxisCount, 1, MachineProjectCreationSettings.MaximumPhysicalAxisCount, "物理轴容量");
            RequireRange(copy.UsedAxisCount, 0, copy.PhysicalAxisCount, "使用轴数量");
            RequireRange(copy.DigitalInputCount, 0, MachineProjectCreationSettings.MaximumDigitalIoCount, "数字输入数量");
            RequireRange(copy.DigitalOutputCount, 0, MachineProjectCreationSettings.MaximumDigitalIoCount, "数字输出数量");
            RequireRange(copy.StationCount, 0, MachineProjectCreationSettings.MaximumStationCount, "工位数量");
            RequireRange(copy.SoftwarePort, 1, 65535, "软件控制器端口");
            return copy;
        }

        /// <summary>拒绝超出能力范围的值，不默默截断输入。</summary>
        private static void RequireRange(int value, int minimum, int maximum, string name)
        {
            if (value < minimum || value > maximum)
                throw new ArgumentOutOfRangeException(name, name + "必须为 " + minimum + " 至 " + maximum + "。");
        }

        /// <summary>写入容量及选定数量的待配置轴和 IO；不猜测工程单位、限位或急停接线。</summary>
        private static void WriteHardwareConfiguration(MachineConfigurationStore store, MachineProjectCreationSettings settings)
        {
            store.SaveJson(DefaultMachineId, "HardwareConfig/MotionCards.json", new JObject
            {
                ["schemaVersion"] = 1,
                ["motionCardVendor"] = SoftwareControllerVendorCode,
                ["motionCardType"] = SoftwareControllerCardType,
                ["axisCount"] = settings.PhysicalAxisCount,
                ["motionCards"] = new JArray(new JObject
                {
                    ["controllerId"] = ControllerId, ["adapterType"] = SoftwareControllerAdapterType,
                    ["connectionConfigurationFile"] = "HardwareConfig/VirtualConnection.json"
                })
            });
            store.SaveJson(DefaultMachineId, "HardwareConfig/VirtualConnection.json",
                new JObject { ["schemaVersion"] = 1, ["backend"] = "Virtual" });
            var axes = new JArray();
            for (int index = 0; index < settings.UsedAxisCount; index++)
                axes.Add(new JObject
                {
                    ["controllerId"] = ControllerId, ["name"] = "轴" + (index + 1).ToString(CultureInfo.InvariantCulture),
                    ["axisNumber"] = index, ["engineeringUnit"] = "", ["unitsPerEngineeringUnit"] = null,
                    ["minimumPosition"] = null, ["maximumPosition"] = null, ["softLimitEnabled"] = null,
                    ["manualSpeed"] = null, ["homeMode"] = null, ["homeSearchSpeed"] = null,
                    ["homeCreepSpeed"] = null, ["homeAcceleration"] = null, ["homeDeceleration"] = null
                });
            store.SaveJson(DefaultMachineId, "HardwareConfig/AxisParameters.json", new JObject { ["schemaVersion"] = 1, ["axes"] = axes });
            store.SaveJson(DefaultMachineId, "HardwareConfig/IoMapping.json", new JObject
            {
                ["schemaVersion"] = 1, ["digitalInputs"] = CreateIoRows(settings.DigitalInputCount, "DI"),
                ["digitalOutputs"] = CreateIoRows(settings.DigitalOutputCount, "DO")
            });
            store.SaveJson(DefaultMachineId, "HardwareConfig/SafetyInterlock.json",
                new JObject { ["schemaVersion"] = 1, ["emergencyStopInputName"] = "" });
        }

        /// <summary>按零起始通道生成通用 IO 名称；高有效仅为可编辑映射默认值，不生成输入反馈。</summary>
        private static JArray CreateIoRows(int count, string prefix)
        {
            var rows = new JArray();
            for (int channel = 0; channel < count; channel++)
                rows.Add(new JObject
                {
                    ["controllerId"] = ControllerId, ["name"] = prefix + (channel + 1).ToString(CultureInfo.InvariantCulture),
                    ["channel"] = channel, ["activeHigh"] = true
                });
            return rows;
        }

        /// <summary>显式创建空的通用参数文件，避免初次打开时注入默认样例参数。</summary>
        private static void WriteEmptyParameters(MachineConfigurationStore store, MachineProjectCreationSettings settings)
        {
            store.SaveJson(DefaultMachineId, "Parameters/ControllerBackend.json",
                new JObject { ["backend"] = "Virtual", ["port"] = settings.SoftwarePort });
            SaveEmptyCollection(store, "Parameters/DeviceVariables.json", "variables");
            SaveEmptyCollection(store, "Parameters/AlarmCatalog.json", "alarms");
            SaveEmptyCollection(store, "Parameters/ManualAxisPositions.json", "axes");
            SaveEmptyCollection(store, "Parameters/ManualAxisIoAssociations.json", "axes");
            SaveEmptyCollection(store, "Parameters/IoFeedbackAssociations.json", "associations");
        }

        /// <summary>保存版本明确的空集合，不包含运行值、任务正文或准备动作。</summary>
        private static void SaveEmptyCollection(MachineConfigurationStore store, string path, string collectionName)
        {
            store.SaveJson(DefaultMachineId, path, new JObject { ["schemaVersion"] = 1, [collectionName] = new JArray() });
        }

        /// <summary>只通过现有草稿 API 保存未绑定任务的禁用工位，不产生可运行任务清单。</summary>
        private static void WriteStationDraft(MachineConfigurationStore store, MachineProjectCreationSettings settings)
        {
            var workspace = new TaskWorkspaceStore(store);
            TaskWorkspaceDocument draft = workspace.Load(DefaultMachineId, false);
            for (int index = 0; index < settings.StationCount; index++)
                draft.Machine.Stations.Add(new StationTaskConfiguration
                {
                    StationId = "Station" + (index + 1).ToString(CultureInfo.InvariantCulture),
                    Name = "工位" + (index + 1).ToString(CultureInfo.InvariantCulture),
                    Enabled = false, TaskId = null, Mode = StationTaskMode.OnRequest, CycleIntervalMs = 20
                });
            workspace.SaveDraft(draft);
        }

        /// <summary>要求绝对路径，拒绝含首尾空白的路径，避免把工程落在隐式工作目录。</summary>
        private static string RequireAbsolutePath(string path, string description)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path) || path != path.Trim())
                throw new ArgumentException(description + "必须是有效的绝对路径。");
            string pathRoot = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(pathRoot) || !pathRoot.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                && !pathRoot.EndsWith(Path.AltDirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                throw new ArgumentException(description + "不能使用依赖当前驱动器目录的相对路径。");
            return Path.GetFullPath(path);
        }

        /// <summary>只有明确不存在才允许发布工程，已有空目录同样拒绝。</summary>
        private static void RequireNewDirectory(string path)
        {
            try { File.GetAttributes(path); }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            throw new IOException("工程目录已存在，请使用独立的新文件夹：" + path);
        }

        /// <summary>逐层确认工程目录是实际目录，拒绝目录联接和符号链接。</summary>
        private static void RequirePlainDirectoryChain(string path)
        {
            for (var directory = new DirectoryInfo(path); directory != null; directory = directory.Parent)
            {
                FileAttributes attributes = File.GetAttributes(directory.FullName);
                if ((attributes & FileAttributes.Directory) == 0 || (attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("工程配置目录不能是文件、目录联接或符号链接：" + directory.FullName);
            }
        }

        /// <summary>仅解析小型普通 JSON 配置，拒绝重复属性和尾随内容，不反序列化任意类型。</summary>
        private static JObject ReadProjectDocument(string path)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("设备工程缺少配置文件：" + path, path);
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new InvalidDataException("工程入口及配置必须是普通文件：" + path);
            if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException("工程入口或基础配置文件过大：" + path);
            using (var text = new StringReader(File.ReadAllText(path, new UTF8Encoding(false, true))))
            using (var reader = new JsonTextReader(text) { MaxDepth = 32, DateParseHandling = DateParseHandling.None })
            {
                JObject document = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                if (reader.Read()) throw new InvalidDataException("工程入口或基础配置包含多余内容：" + path);
                return document;
            }
        }

        /// <summary>清理前确认唯一暂存目录仍在指定父目录中，并拒绝任何链接后逐项删除。</summary>
        private static void RemoveStagedDirectory(string parent, string temporary)
        {
            string full = Path.GetFullPath(temporary);
            if (!string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(parent), StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(full).StartsWith(".EquipmentProject-create-", StringComparison.Ordinal))
                throw new InvalidOperationException("暂存工程路径不在预期父目录中，已拒绝清理。");
            RequirePlainDirectoryChain(full);
            RemovePlainDirectoryContents(full);
            Directory.Delete(full);
        }

        /// <summary>只删除暂存目录中的普通文件和目录；遇到外部插入的链接时保留现场并报错。</summary>
        private static void RemovePlainDirectoryContents(string directory)
        {
            foreach (string entry in Directory.GetFileSystemEntries(directory))
            {
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("暂存目录包含链接，已停止清理：" + entry);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    RemovePlainDirectoryContents(entry);
                    Directory.Delete(entry);
                }
                else File.Delete(entry);
            }
        }
    }
}
