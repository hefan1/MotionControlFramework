using System;
using System.IO;
using System.Linq;
using MotionControl.Framework.Runtime.Configuration;
using Newtonsoft.Json;

namespace MotionControl.EquipmentProjects.Communications
{
    /// <summary>
    /// 设备工程的通讯配置读写入口。只维护参数文件，不建立协议连接；
    /// 联机收发由 MotionControl.Communications 独立运行时执行，设备专用协议另行提供。
    /// </summary>
    public sealed class MachineCommunicationConfigurationStore
    {
        public const string RelativePath = "Parameters/Communication.json";
        private static readonly object SaveGate = new object();
        private readonly MachineConfigurationStore _store;

        public MachineCommunicationConfigurationStore(MachineConfigurationStore store)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
        }

        /// <summary>不存在时提供可编辑的空配置；存在但无效时明确报错，不静默重置。</summary>
        public MachineCommunicationConfiguration Load(string machineId)
        {
            string file = Path.Combine(_store.GetMachineDirectory(machineId),
                RelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(file)) return new MachineCommunicationConfiguration();
            int schemaVersion = _store.ReadSchemaVersion(machineId, RelativePath);
            if (schemaVersion != 1)
                throw new InvalidDataException("只支持通讯配置 schemaVersion=1。");
            MachineCommunicationConfiguration configuration = _store.LoadJson<MachineCommunicationConfiguration>(machineId, RelativePath);
            var issues = MachineCommunicationConfigurationValidator.Validate(configuration);
            if (issues.Count > 0)
                throw new InvalidDataException("设备通讯配置无效：" + string.Join("；", issues.Take(12)));
            return configuration;
        }

        /// <summary>
        /// 先核对版本和全部引用，再由设备配置存储原子写入并备份旧文件。
        /// 调用方应在设备停止并取得工程配置权限后使用；保存不等于连接成功。
        /// </summary>
        /// <returns>旧配置的备份路径；首次保存返回 null。</returns>
        public string Save(string machineId, MachineCommunicationConfiguration configuration)
        {
            if (configuration == null) throw new ArgumentNullException(nameof(configuration));
            var issues = MachineCommunicationConfigurationValidator.Validate(configuration);
            if (issues.Count > 0)
                throw new InvalidDataException("不能保存设备通讯配置：" + string.Join("；", issues.Take(12)));
            lock (SaveGate)
            {
                string runtimeDirectory = Path.Combine(_store.GetMachineDirectory(machineId), "Runtime");
                Directory.CreateDirectory(runtimeDirectory);
                string lockPath = Path.Combine(runtimeDirectory, "Communication.save.lock");
                FileStream saveLock;
                try { saveLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException error)
                { throw new InvalidOperationException("另一窗口正在保存通讯配置，请稍后重试。", error); }
                using (saveLock)
                {
                    MachineCommunicationConfiguration current = Load(machineId);
                    if (current.Revision != configuration.Revision)
                        throw new InvalidOperationException("通讯配置已被其他编辑修改，请重新读取后核对差异。");
                    if (current.Revision == int.MaxValue)
                        throw new InvalidOperationException("通讯配置版本已达到上限，不能继续保存。");
                    // 保存副本，失败时页面中的草稿及版本不被改写。
                    var next = JsonConvert.DeserializeObject<MachineCommunicationConfiguration>(
                        JsonConvert.SerializeObject(configuration));
                    next.Revision = current.Revision + 1;
                    return _store.SaveJson(machineId, RelativePath, next);
                }
            }
        }
    }
}
