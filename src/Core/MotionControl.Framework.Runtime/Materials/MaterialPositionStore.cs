using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.Framework.Runtime.Configuration;
using Newtonsoft.Json;

namespace MotionControl.Framework.Runtime.Materials
{
    /// <summary>每台设备独立保存占料位置绑定；复用配置存储的原子替换与旧文件备份。</summary>
    public sealed class MaterialPositionStore
    {
        public const string RelativePath = "Parameters/MaterialPositions.json";
        private readonly MachineConfigurationStore _store;
        private readonly string _machineId;

        public MaterialPositionStore(MachineConfigurationStore store, string machineId)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _machineId = !string.IsNullOrWhiteSpace(machineId) ? machineId
                : throw new ArgumentException("设备编号不能为空。", nameof(machineId));
        }

        /// <summary>旧工程没有该文件时返回空配置；损坏或不支持的文件明确报错，供工程师修复。</summary>
        public MaterialPositionConfiguration Load()
        {
            string path = Path.Combine(_store.GetMachineDirectory(_machineId),
                RelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path)) return new MaterialPositionConfiguration();
            MaterialPositionConfiguration configuration = _store.LoadJson<MaterialPositionConfiguration>(_machineId, RelativePath);
            EnsureValid(MaterialPositionValidator.ValidateStructure(configuration));
            return configuration;
        }

        /// <summary>应用前核对引用和当前版本；跨进程串行写入，旧窗口不能覆盖较新的绑定。</summary>
        public string Save(MaterialPositionConfiguration configuration, IEnumerable<string> stationIds,
            IEnumerable<DeviceVariableDefinition> variables, IEnumerable<string> digitalInputNames)
        {
            EnsureValid(MaterialPositionValidator.ValidateBindings(configuration, stationIds, variables, digitalInputNames));
            string runtimeDirectory = Path.Combine(_store.GetMachineDirectory(_machineId), "Runtime");
            Directory.CreateDirectory(runtimeDirectory);
            string lockPath = Path.Combine(runtimeDirectory, "MaterialPositions.save.lock");
            FileStream saveLock;
            try { saveLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException error)
            { throw new InvalidOperationException("另一窗口正在保存物料位置，请稍后重试。", error); }
            using (saveLock)
            {
                MaterialPositionConfiguration current = Load();
                if (current.Revision != configuration.Revision)
                    throw new InvalidOperationException("物料位置已被其他编辑修改，请重新读取并核对差异。未保存的草稿仍保留。");
                if (current.Revision == int.MaxValue)
                    throw new InvalidOperationException("物料位置配置版本已达到上限，不能继续保存。");
                var next = JsonConvert.DeserializeObject<MaterialPositionConfiguration>(
                    JsonConvert.SerializeObject(configuration));
                next.Revision = current.Revision + 1;
                return _store.SaveJson(_machineId, RelativePath, next);
            }
        }

        private static void EnsureValid(IReadOnlyList<string> errors)
        {
            if (errors.Count != 0)
                throw new InvalidOperationException("物料位置配置未应用：" + string.Join("；", errors.Take(8))
                    + (errors.Count > 8 ? "；其余 " + (errors.Count - 8) + " 项错误。" : ""));
        }
    }
}
