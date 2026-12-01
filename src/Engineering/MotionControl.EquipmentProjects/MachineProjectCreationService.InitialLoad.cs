using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using MotionControl.Framework.Runtime.Recovery;

namespace MotionControl.EquipmentProjects
{
    public sealed partial class MachineProjectCreationService
    {
        /// <summary>仅新建服务记录原始配置及草稿；不为已有工程补证据或推断现场安全。</summary>
        private static JObject CreateInitialLoadEvidence(string root, string equipmentId, string name)
        {
            return new JObject
            {
                ["schemaVersion"] = 2,
                ["projectIdentityHash"] = HashProjectIdentity(equipmentId, name),
                ["projectSession"] = File.ReadAllText(Path.Combine(root, "ProjectSession.id")),
                ["files"] = ReadInitialConfigurationHashes(Path.Combine(root, DefaultMachineId))
            };
        }

        /// <summary>确认工程仍等于本服务创建的原始内容，返回显示设备标识；任何不确定情况拒绝。</summary>
        internal static string RequireInitialLoadEquipmentId(string root, Func<bool> isCurrentAlarmPendingOwned = null)
        {
            string markerPath = Path.Combine(root, ProjectFileName);
            ReadProjectRoot(markerPath);
            string equipmentId = ReadProjectIdentity(markerPath).EquipmentId;
            JObject marker = ReadProjectDocument(markerPath);
            JObject evidence = marker["initialLoad"] as JObject;
            if (evidence == null || evidence["schemaVersion"]?.Type != JTokenType.Integer || (int)evidence["schemaVersion"] != 2
                || evidence["equipmentId"] != null || !(evidence["files"] is JObject expected)
                || expected.Count == 0 || expected.Count > 512)
                throw new InvalidOperationException("当前工程缺少原始新建配置的载入资格证据。");
            string expectedIdentityHash = HashProjectIdentity(equipmentId, (string)marker["name"]);
            if (evidence["projectIdentityHash"]?.Type != JTokenType.String
                || !string.Equals((string)evidence["projectIdentityHash"], expectedIdentityHash, StringComparison.Ordinal))
                throw new InvalidOperationException("当前设备身份与原始新建工程不一致。");
            string machine = Path.Combine(root, DefaultMachineId);
            string sessionPath = Path.Combine(root, "ProjectSession.id");
            FileAttributes attributes = File.GetAttributes(sessionPath);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0
                || new FileInfo(sessionPath).Length > 128
                || evidence["projectSession"]?.Type != JTokenType.String
                || !Guid.TryParseExact((string)evidence["projectSession"], "N", out Guid session) || session == Guid.Empty
                || !string.Equals((string)evidence["projectSession"], File.ReadAllText(sessionPath), StringComparison.Ordinal))
                throw new InvalidOperationException("当前工程会话与原始新建工程不一致。");
            // Host 启动时会把原始 clean 变成本会话的 pending。只在本会话持有记录时
            // 将它按原始 clean 计算指纹；旧会话或无法确认的 pending 继续阻断载入。
            bool ownedPending = isCurrentAlarmPendingOwned?.Invoke() == true;
            JObject actual = ReadInitialConfigurationHashes(machine, ownedPending);
            if (ownedPending && isCurrentAlarmPendingOwned?.Invoke() != true)
                throw new InvalidOperationException("当前报警交接会话在核对期间发生变化，不能载入配置。");
            if (expected.Count != actual.Count || expected.Properties().Any(item => item.Value.Type != JTokenType.String
                || !string.Equals((string)item.Value, (string)actual[item.Name], StringComparison.Ordinal)))
                throw new InvalidOperationException("当前工程配置或草稿已改变，不能再载入到原始新建设备。");
            return equipmentId;
        }

        private static string HashProjectIdentity(string equipmentId, string name)
        {
            string text = new EquipmentProjectIdentity(DefaultMachineId, equipmentId, name).ToPackageDocument().ToString(Formatting.None);
            using (var hash = SHA256.Create()) return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(text)));
        }

        /// <summary>遍历普通配置文件并计算原字节指纹；空关窗快照不代表设备曾生产，也不提供运行许可。</summary>
        private static JObject ReadInitialConfigurationHashes(string machine, bool allowOwnedPending = false)
        {
            RequirePlainDirectoryChain(machine);
            var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
            ReadInitialConfigurationDirectory(machine, machine, files, allowOwnedPending);
            return JObject.FromObject(files);
        }

        /// <summary>逐层拒绝链接和未知状态文件，避免递归越过工程目录或遗漏新增配置。</summary>
        private static void ReadInitialConfigurationDirectory(string machine, string directory,
            IDictionary<string, string> files, bool allowOwnedPending)
        {
            foreach (string entry in Directory.GetFileSystemEntries(directory))
            {
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("首次载入工程包含链接：" + entry);
                string relative = entry.Substring(machine.Length + 1).Replace(Path.DirectorySeparatorChar, '/');
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    // 备份由工程包服务另行核验；完整回滚的历史副本不能永久取消原始工程的重试资格。
                    if (relative == "Backups") continue;
                    if (relative.StartsWith("Runtime/", StringComparison.Ordinal))
                        throw new InvalidOperationException("当前工程已有运行、恢复或应用记录，不能作为原始新建设备载入。");
                    ReadInitialConfigurationDirectory(machine, entry, files, allowOwnedPending);
                    continue;
                }
                if (relative.StartsWith("Runtime/", StringComparison.Ordinal))
                {
                    if (relative == "Runtime/RecoverySnapshot.json" && IsEmptyShutdownSnapshot(entry)) continue;
                    if (allowOwnedPending && relative == "Runtime/" + AlarmContinuityRecordFile.PendingFileName)
                    {
                        string clean = Path.Combine(machine, "Runtime", AlarmContinuityRecordFile.CleanFileName);
                        if (File.Exists(clean))
                            throw new InvalidOperationException("报警交接记录同时包含 clean 和 pending，不能载入配置。");
                        // 当前 Host 已核实 pending 内容等于本会话私有记录；恢复原始 clean 的
                        // 指纹仅用于首次载入资格比对，不创建文件或改动报警交接状态。
                        byte[] cleanBytes = Encoding.UTF8.GetBytes(AlarmContinuityRecordFile.CleanContent(DefaultMachineId));
                        using (var hash = SHA256.Create())
                            files.Add("Runtime/" + AlarmContinuityRecordFile.CleanFileName,
                                Convert.ToBase64String(hash.ComputeHash(cleanBytes)));
                        continue;
                    }
                    if (relative != "Runtime/" + AlarmContinuityRecordFile.CleanFileName
                        || !AlarmContinuityRecordFile.IsValidClean(entry, DefaultMachineId))
                        throw new InvalidOperationException("当前工程已有运行或恢复证据，不能作为原始新建设备载入。");
                }
                if (new FileInfo(entry).Length > 64 * 1024 * 1024 || files.Count >= 512)
                    throw new InvalidDataException("原始工程配置文件数量或大小超出限制。");
                // 工作区锁只含零字节；事务持有同一文件时也必须能够检查配置快照。
                if (relative == "Drafts/TaskWorkspace.lock" && new FileInfo(entry).Length == 0)
                {
                    using (var hash = SHA256.Create()) files.Add(relative, Convert.ToBase64String(hash.ComputeHash(Array.Empty<byte>())));
                    continue;
                }
                using (var stream = File.OpenRead(entry))
                using (var hash = SHA256.Create()) files.Add(relative, Convert.ToBase64String(hash.ComputeHash(stream)));
            }
        }

        /// <summary>仅容许正常离线关窗写出的空快照；签名及实时恢复许可仍由 Host 原门禁核查。</summary>
        private static bool IsEmptyShutdownSnapshot(string path)
        {
            JObject snapshot = ReadProjectDocument(path);
            string[] names = { "schemaVersion", "machineId", "configurationSignature", "savedAt", "canResume",
                "resumeBlockedReason", "deviceVariables" };
            return snapshot.Count == names.Length && names.All(name => snapshot.Property(name) != null)
                && snapshot["schemaVersion"]?.Type == JTokenType.Integer && (int)snapshot["schemaVersion"] == 2
                && (string)snapshot["machineId"] == DefaultMachineId
                && snapshot["canResume"]?.Type == JTokenType.Boolean && !(bool)snapshot["canResume"]
                && snapshot["deviceVariables"] is JArray variables && variables.Count == 0
                && snapshot["configurationSignature"]?.Type == JTokenType.String
                && System.Text.RegularExpressions.Regex.IsMatch((string)snapshot["configurationSignature"], "\\A[0-9A-F]{64}\\z")
                && snapshot["savedAt"]?.Type == JTokenType.String && DateTimeOffset.TryParse((string)snapshot["savedAt"], out _)
                && (string)snapshot["resumeBlockedReason"] == "尚无受控暂停时保存的流程断点。";
        }
    }
}
