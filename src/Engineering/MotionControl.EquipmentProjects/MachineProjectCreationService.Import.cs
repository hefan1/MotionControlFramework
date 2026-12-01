using System;
using System.IO;
using System.Text;
using MotionControl.Framework.Runtime.Configuration;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MotionControl.EquipmentProjects
{
    public sealed partial class MachineProjectCreationService
    {
        /// <summary>检查正式工程包并发布为独立设备；失败时不覆盖已有工程或连接控制器。</summary>
        public MachineProjectCreationResult Import(string packagePath, string projectsDirectory,
            Func<MachineConfigurationStore, MachineProjectPackageService> createPackageService,
            Action<string> validateDestination)
        {
            if (createPackageService == null) throw new ArgumentNullException(nameof(createPackageService));
            if (validateDestination == null) throw new ArgumentNullException(nameof(validateDestination));
            string file = RequireAbsolutePath(packagePath, "工程包路径");
            if (!File.Exists(file)) throw new FileNotFoundException("找不到设备工程包。", file);
            if (new FileInfo(file).Length > 64 * 1024 * 1024) throw new InvalidDataException("工程包超过大小限制。");
            string text = File.ReadAllText(file, new UTF8Encoding(false, true));
            JObject package;
            try
            {
                using (var reader = new JsonTextReader(new StringReader(text)) { MaxDepth = 96, DateParseHandling = DateParseHandling.None })
                {
                    package = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                    if (reader.Read()) throw new InvalidDataException("工程包包含多余内容。");
                }
            }
            catch (JsonException error)
            { throw new InvalidDataException("设备工程包格式错误，请检查文件或重新导出。", error); }
            if (package["version"]?.Type != JTokenType.Integer || (int)package["version"] != 2)
                throw new InvalidDataException("只接纳 v2/task-only 工程包；v1 请归档后另建工程，不会自动迁移或删除。");
            EquipmentProjectIdentity identity = EquipmentProjectIdentity.Parse(package["project"] as JObject,
                (string)package["sourceMachineId"]);
            string equipmentId = identity.EquipmentId;
            string name = identity.Name;
            string parent = RequireAbsolutePath(projectsDirectory, "工程目录").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            RequirePlainDirectoryChain(parent);
            string target = Path.Combine(parent, equipmentId);
            validateDestination(target);
            RequireNewDirectory(target);
            string staged = Path.Combine(parent, ".i-" + Guid.NewGuid().ToString("N"));
            bool created = false;
            try
            {
                Create(staged, new MachineProjectCreationSettings { EquipmentId = equipmentId, MachineName = name });
                created = true;
                var service = createPackageService(new MachineConfigurationStore(staged));
                if (service == null) throw new InvalidOperationException("设备工程包检查服务不可用。");
                // 原始内容被严格校验并用于同标识首次载入，源文件之后变化不影响本次导入。
                MachineProjectPreview preview = service.PreviewInitialLoadText(text);
                service.ApplyInitialLoad(preview, () => true);
                ReadProjectRoot(Path.Combine(staged, ProjectFileName));
                validateDestination(target);
                RequirePlainDirectoryChain(parent);
                RequireNewDirectory(target);
                Directory.Move(staged, target);
                created = false;
                return new MachineProjectCreationResult(target, Path.Combine(target, DefaultMachineId),
                    Path.Combine(target, ProjectFileName), DefaultMachineId, name);
            }
            catch (Exception error)
            {
                if (created)
                {
                    try { RemoveImportedStage(parent, staged); }
                    catch (Exception cleanupError) { throw new AggregateException("导入失败，暂存工程未能清理：" + staged, error, cleanupError); }
                }
                throw;
            }
        }

        /// <summary>仅清理本次导入在工程父目录下创建的临时目录，不跟随链接。</summary>
        private static void RemoveImportedStage(string parent, string staged)
        {
            string full = Path.GetFullPath(staged);
            string name = Path.GetFileName(full);
            if (!string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(parent), StringComparison.OrdinalIgnoreCase)
                || !name.StartsWith(".i-", StringComparison.Ordinal)
                || !Guid.TryParseExact(name.Substring(3), "N", out _))
                throw new InvalidOperationException("导入暂存路径不在指定工程目录中。");
            RequirePlainDirectoryChain(full);
            RemovePlainDirectoryContents(full);
            Directory.Delete(full);
        }
    }
}
