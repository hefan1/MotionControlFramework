using System;
using System.IO;
using MotionControl.EquipmentProjects;
using MotionControl.Framework.Runtime.Configuration;

namespace MotionControl.MachineProject.Checks
{
    internal static partial class Program
    {
        /// <summary>导入生成独立工程，重名及损坏文件不覆盖现有工程或留下可打开的半成品。</summary>
        private static void CheckImportedProject(string temporary)
        {
            string sourceRoot = Path.Combine(temporary, "ImportSource");
            string sourceMachine = Path.Combine(sourceRoot, "Source01");
            CreateFixture(sourceMachine, "Source01", "ImportedAxis", "TaskEngine");
            Write(sourceMachine, "Parameters/Equipment.json", "{\"schemaVersion\":1,\"definition\":\"ConfiguredTaskMachine\",\"equipmentId\":\"Imported01\",\"name\":\"导入设备\",\"executionOwner\":\"TaskEngine\"}");
            var source = new MachineProjectPackageService(new MachineConfigurationStore(sourceRoot), "Source01",
                new[] { "ConfiguredTaskMachine" }, new[] { "ZMotion", "Virtual" }, validateCard: CheckCard);
            string package = Path.Combine(temporary, "ImportSource.mcpkg.json");
            source.Export(package);
            string parent = Path.Combine(temporary, "ImportedProjects");
            Directory.CreateDirectory(parent);
            Func<MachineConfigurationStore, MachineProjectPackageService> factory = store =>
                new MachineProjectPackageService(store, "Machine01", new[] { "ConfiguredTaskMachine" },
                    new[] { "ZMotion", "Virtual" }, validateCard: CheckCard);
            var creation = new MachineProjectCreationService();
            MachineProjectCreationResult result = creation.Import(package, parent, factory, path => { });
            Require(MachineProjectCreationService.ReadProjectRoot(result.ProjectFilePath) == Path.Combine(parent, "Imported01"), "导入工程路径不正确。");
            Require(File.ReadAllText(Path.Combine(result.MachineDirectory, "HardwareConfig/AxisParameters.json")).Contains("ImportedAxis"), "导入轴配置缺失。");
            byte[] existing = File.ReadAllBytes(result.ProjectFilePath);
            ExpectAnyFailure(() => creation.Import(package, parent, factory, path => { }));
            Require(System.Linq.Enumerable.SequenceEqual(existing, File.ReadAllBytes(result.ProjectFilePath)), "重复标识覆盖了现有工程。");
            string damaged = Path.Combine(temporary, "Damaged.mcpkg.json");
            File.WriteAllText(damaged, File.ReadAllText(package).Replace("ImportedAxis", "DamagedAxis"));
            string emptyParent = Path.Combine(temporary, "ImportedInvalid");
            Directory.CreateDirectory(emptyParent);
            ExpectAnyFailure(() => creation.Import(damaged, emptyParent, factory, path => { }));
            Require(!Directory.Exists(Path.Combine(emptyParent, "Imported01")), "损坏工程被发布。");
            Func<MachineConfigurationStore, MachineProjectPackageService> unsupportedFactory = store =>
                new MachineProjectPackageService(store, "Machine01", new[] { "ConfiguredTaskMachine" },
                    new[] { "Virtual" }, validateCard: CheckCard);
            ExpectAnyFailure(() => creation.Import(package, emptyParent, unsupportedFactory, path => { }));
            Require(!Directory.Exists(Path.Combine(emptyParent, "Imported01")), "不支持的控制器被发布。");
            string racedParent = Path.Combine(temporary, "ImportedRace");
            Directory.CreateDirectory(racedParent);
            int calls = 0;
            ExpectAnyFailure(() => creation.Import(package, racedParent, factory, path =>
            {
                if (++calls == 2) Write(path, "owner.txt", "外部创建的工程");
            }));
            Require(File.ReadAllText(Path.Combine(racedParent, "Imported01", "owner.txt")) == "外部创建的工程", "并发创建的目标被覆盖。");
        }
    }
}
