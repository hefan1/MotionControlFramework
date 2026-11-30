using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.IO;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Runtime.Materials;
using MotionControl.Framework.Runtime.Variables;

namespace MotionControl.MaterialPositions.Checks
{
    internal static class Program
    {
        private static int _checks;

        private static int Main()
        {
            try
            {
                MaterialPositionBindingsAndFeedback();
                Console.WriteLine("占料位置配置与反馈检查通过：" + _checks + " 项断言；未连接控制器。");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }

        private static void Check(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException(reason);
            _checks++;
        }

        private static void Reject(Action action, string reason)
        {
            try { action(); }
            catch (Exception error)
            {
                Check(error.ToString().Contains(reason), "拒绝原因不符合预期：" + error);
                return;
            }
            throw new InvalidOperationException("应拒绝但意外通过：" + reason);
        }

        private sealed class TestFiles : IDisposable
        {
            internal readonly string Root = Path.Combine(Path.GetTempPath(),
                "MotionControlMaterialPositionChecks-" + Guid.NewGuid().ToString("N"));
            internal readonly MachineConfigurationStore Store;
            internal TestFiles() { Store = new MachineConfigurationStore(Root); }
            public void Dispose() { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
        }

        private static void MaterialPositionBindingsAndFeedback()
        {
            using (var files = new TestFiles())
            {
                var store = new MaterialPositionStore(files.Store, "Machine01");
                Check(store.Load().Positions.Count == 0, "旧工程缺少物料位置文件时应为空配置。");
                var definition = new DeviceVariableDefinition { Name = "Carrier.Occupied", DataType = "Boolean" };
                var position = new MaterialPositionDefinition { Id = "CarrierA", Name = "A 夹位",
                    StationId = "Load", OccupiedVariableName = definition.Name,
                    EmptyInputName = "CarrierA.Empty", EmptyInputExpected = true };
                var configuration = new MaterialPositionConfiguration { Positions = new List<MaterialPositionDefinition> { position } };
                store.Save(configuration, new[] { "Load" }, new[] { definition }, new[] { "CarrierA.Empty" });
                Check(store.Load().Positions[0].EmptyInputName == "CarrierA.Empty", "物料位置保存后未按设备目录读回。");
                var oldWindow = store.Load();
                var newWindow = store.Load();
                newWindow.Positions[0].Name = "A 夹位（更新）";
                string saveLockPath = Path.Combine(files.Store.GetMachineDirectory("Machine01"),
                    "Runtime", "MaterialPositions.save.lock");
                using (new FileStream(saveLockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    Reject(() => store.Save(newWindow, new[] { "Load" }, new[] { definition },
                        new[] { "CarrierA.Empty" }), "另一窗口正在保存");
                store.Save(newWindow, new[] { "Load" }, new[] { definition }, new[] { "CarrierA.Empty" });
                Reject(() => store.Save(oldWindow, new[] { "Load" }, new[] { definition }, new[] { "CarrierA.Empty" }),
                    "已被其他编辑修改");
                Check(store.Load().Revision == 2 && store.Load().Positions[0].Name == "A 夹位（更新）",
                    "旧窗口覆盖了较新的物料位置绑定。");
                configuration.Positions.Add(new MaterialPositionDefinition { Id = "CarrierB", Name = "B 夹位",
                    StationId = "Load", OccupiedVariableName = definition.Name });
                Reject(() => store.Save(configuration, new[] { "Load" }, new[] { definition }, new[] { "CarrierA.Empty" }),
                    "占料变量无效或被多个位置共用");
                Check(store.Load().Positions.Count == 1, "无效配置覆盖了上次已保存的配置。");
                configuration.Positions.RemoveAt(1);
                position.StationId = "Missing";
                Reject(() => store.Save(configuration, new[] { "Load" }, new[] { definition }, new[] { "CarrierA.Empty" }),
                    "所属工位不存在");
                position.StationId = "Load";
                Reject(() => store.Save(configuration, new[] { "Load" },
                    new[] { new DeviceVariableDefinition { Name = definition.Name, DataType = "String" } },
                    new[] { "CarrierA.Empty" }), "必须唯一且为 Boolean");
                Reject(() => store.Save(configuration, new[] { "Load" }, new[] { definition }, Array.Empty<string>()),
                    "未配置为逻辑 DI");

                string path = Path.Combine(files.Store.GetMachineDirectory("Machine01"),
                    MaterialPositionStore.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                File.WriteAllText(path, "{\"schemaVersion\":1,\"positions\":[],\"futureSafety\":true}");
                Reject(() => store.Load(), "不支持的字段");
                File.WriteAllText(path, "{\"schemaVersion\":1,\"positions\":[{\"id\":\"C\",\"name\":\"C\",\"stationId\":\"Load\",\"occupiedVariableName\":\"Carrier.Occupied\",\"futureInterlock\":true}]}");
                Reject(() => store.Load(), "不支持的字段");
                File.WriteAllText(path, "{\"schemaVersion\":1}");
                Reject(() => store.Load(), "解析设备配置失败");
                File.WriteAllText(path, "{broken");
                Reject(() => store.Load(), "解析设备配置失败");
            }

            var variables = new DeviceVariableStore(new[] {
                new DeviceVariableDefinition { Name = "Carrier.Occupied", DataType = "Boolean" } });
            var selected = new MaterialPositionDefinition { Id = "CarrierA", Name = "A 夹位",
                StationId = "Load", OccupiedVariableName = "Carrier.Occupied",
                EmptyInputName = "CarrierA.Empty", EmptyInputExpected = true };
            var input = new MaterialInput { Value = true };
            MaterialPositionObservation unknown = Observe(selected, variables, input);
            Check(unknown.Condition == MaterialPositionCondition.Unknown && unknown.EmptyInput == true,
                "占料变量未知时应保留输入观察，但不能报告空料。");
            variables.SetBoolean("Carrier.Occupied", false);
            Check(Observe(selected, variables, input).Condition == MaterialPositionCondition.Empty,
                "占料为 false 且无料输入有效时应报告空料。");
            variables.SetBoolean("Carrier.Occupied", true);
            Check(Observe(selected, variables, input).Condition == MaterialPositionCondition.Conflict,
                "占料与无料输入同时有效时应报告冲突。");
            input.Value = false;
            Check(Observe(selected, variables, input).Condition == MaterialPositionCondition.Occupied,
                "占料与输入一致时应报告有料。");
            variables.SetBoolean("Carrier.Occupied", false);
            Check(Observe(selected, variables, input).Condition == MaterialPositionCondition.Conflict,
                "占料变量清零而无料输入未到位时应报告冲突。");
            input.Fail = true;
            Check(Observe(selected, variables, input).Condition == MaterialPositionCondition.Unknown,
                "DI 读取失败不能默认成空料。");
            Reject(() => MaterialPositionObserver.RequireEmptyForActionAsync(selected, variables, input,
                CancellationToken.None).GetAwaiter().GetResult(), "未确认无料");
            selected.EmptyInputName = null;
            selected.EmptyInputExpected = null;
            Check(Observe(selected, variables, input).Condition == MaterialPositionCondition.Unknown,
                "未配置 DI 的位置不能自动确认空料。");
        }

        private static MaterialPositionObservation Observe(MaterialPositionDefinition position,
            IDeviceVariableStore variables, ILogicalIo io)
        {
            return MaterialPositionObserver.ObserveAsync(position, variables, io, CancellationToken.None)
                .GetAwaiter().GetResult();
        }

        private sealed class MaterialInput : ILogicalIo
        {
            public bool Value { get; set; }
            public bool Fail { get; set; }
            public Task<bool> ReadInputAsync(string inputName, CancellationToken cancellationToken)
            {
                if (Fail) throw new InvalidOperationException("输入未读取");
                return Task.FromResult(Value);
            }
            public Task<bool> ReadOutputAsync(string outputName, CancellationToken cancellationToken)
                => throw new NotSupportedException();
            public Task WriteOutputAsync(string outputName, bool value, CancellationToken cancellationToken)
                => throw new NotSupportedException();
        }
    }
}
