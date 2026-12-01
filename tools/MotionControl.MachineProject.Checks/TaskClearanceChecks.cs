using System;
using System.IO;
using System.Linq;
using MotionControl.EquipmentProjects;
using MotionControl.EquipmentProjects.Preparation;
using MotionControl.Framework.Contracts.Clearance;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.TaskEngine.Device;
using Newtonsoft.Json.Linq;

namespace MotionControl.MachineProject.Checks
{
    internal static partial class Program
    {
        private static void CheckTaskClearanceConfiguration(string temporary)
        {
            string sourceRoot = Path.Combine(temporary, "ClearanceSource");
            string sourceMachine = Path.Combine(sourceRoot, "Source01");
            CreateFixture(sourceMachine, "Source01", "AxisA", "TaskEngine");
            File.Delete(Path.Combine(sourceMachine, "Parameters/Equipment.json"));
            Write(sourceRoot, "EquipmentProject.json",
                "{\"schemaVersion\":2,\"format\":\"MotionControlEquipmentProject\",\"machineId\":\"Source01\",\"equipmentId\":\"ClearanceDevice\",\"name\":\"清料测试设备\"}");
            Write(sourceMachine, "HardwareConfig/IoMapping.json",
                "{\"schemaVersion\":1,\"digitalInputs\":[{\"controllerId\":\"Card\",\"name\":\"急停\",\"channel\":0,\"activeHigh\":true},{\"controllerId\":\"Card\",\"name\":\"夹具到位\",\"channel\":1,\"activeHigh\":true}],\"digitalOutputs\":[{\"controllerId\":\"Card\",\"name\":\"夹具\",\"channel\":1,\"activeHigh\":true}]}");
            var store = new MachineConfigurationStore(sourceRoot);
            Require(TaskControlledClearanceLoader.Load(store, "Source01").Count == 0,
                "缺少可选清料配置时不应创建隐含动作。");
            const string path = TaskControlledClearanceLoader.ConfigurationPath;
            var valid = JObject.Parse(@"{
              'schemaVersion':1,
              'profiles':[{
                'id':'ClearA',
                'axisLimits':[{'name':'AxisA','minimum':-10,'maximum':10,'maximumSpeed':2,'maximumAcceleration':4,'maximumDeceleration':4}],
                'sharedResources':[], 'sharedFeedback':[],
                'recovery':{
                  'inputs':[{'name':'急停','expected':false},{'name':'夹具到位','expected':true}],
                  'axes':[{'name':'AxisA','minimum':-10,'maximum':10}],
                  'outputs':[{'name':'夹具','value':true}]},
                'actions':[
                  {'kind':'SetOutput','name':'夹紧','output':'夹具','beforeValue':false,'value':true,
                   'completionInputs':[{'name':'夹具到位','expected':true}],'completionConflicts':[],
                   'inputs':[{'name':'急停','expected':false}],
                   'axes':[{'name':'AxisA','minimum':-10,'maximum':10}],
                   'maintainInputs':[{'name':'急停','expected':false}], 'maintainAxes':[], 'maintainOutputs':[], 'timeoutMs':3000},
                  {'kind':'MoveAbsolute','name':'移到抛料点','axis':'AxisA','target':5,'tolerance':0.1,
                   'speed':1,'acceleration':2,'deceleration':2,
                   'inputs':[{'name':'急停','expected':false},{'name':'夹具到位','expected':true}],
                   'axes':[{'name':'AxisA','minimum':-10,'maximum':10}],
                   'maintainInputs':[{'name':'急停','expected':false},{'name':'夹具到位','expected':true}],
                   'maintainAxes':[], 'maintainOutputs':[{'name':'夹具','expected':true}], 'timeoutMs':3000}
                ]
              }]}".Replace('\'', '"'));
            Write(sourceMachine, path, valid.ToString());
            var loadedPlan = TaskControlledClearanceLoader.Load(store, "Source01").Single().Plan;
            Require(loadedPlan.Actions.Count == 2,
                "清料动作未按顺序装配。");
            var resourceProjection = new ControlledClearancePlan(loadedPlan.Actions, new[] { "共享区" });
            Require(resourceProjection.SharedResources.SequenceEqual(new[] { "共享区" }),
                "清料共享资源投影必须只包含设备显式声明的共享区域。");
            Require(resourceProjection.RequiredResources.Contains("共享区")
                    && resourceProjection.RequiredResources.Contains("Axis:AxisA")
                    && resourceProjection.RequiredResources.Contains("Output:夹具"),
                "清料完整资源集合必须保留共享区域、动作轴和输出。");
            var missingInput = (JObject)valid.DeepClone();
            missingInput["profiles"][0]["actions"][0]["completionInputs"][0]["name"] = "未映射输入";
            Write(sourceMachine, path, missingInput.ToString());
            ExpectFailure(() => TaskControlledClearanceLoader.Load(store, "Source01"), "清料输入未映射");
            var missingResource = (JObject)valid.DeepClone();
            ((JArray)missingResource["profiles"][0]["sharedResources"]).Add("未声明区域");
            ((JArray)missingResource["profiles"][0]["sharedFeedback"]).Add(
                JObject.Parse("{\"resourceName\":\"未声明区域\",\"inputs\":[{\"name\":\"急停\",\"expected\":false}]}"));
            Write(sourceMachine, path, missingResource.ToString());
            ExpectFailure(() => TaskControlledClearanceLoader.Load(store, "Source01"), "共享区域未在任务资源目录声明");
            var noSustainedCondition = (JObject)valid.DeepClone();
            ((JArray)noSustainedCondition["profiles"][0]["actions"][0]["maintainInputs"]).Clear();
            Write(sourceMachine, path, noSustainedCondition.ToString());
            ExpectFailure(() => TaskControlledClearanceLoader.Load(store, "Source01"), "持续输入条件");
            var outOfRange = (JObject)valid.DeepClone();
            outOfRange["profiles"][0]["actions"][1]["target"] = 20;
            Write(sourceMachine, path, outOfRange.ToString());
            ExpectFailure(() => TaskControlledClearanceLoader.Load(store, "Source01"), "安全边界");

            Write(sourceMachine, path, valid.ToString());
            var source = new MachineProjectPackageService(store, "Source01", new[] { "ZMotion" }, validateCard: CheckCard);
            string packagePath = Path.Combine(temporary, "Clearance.mcpkg.json");
            source.Export(packagePath);
            JObject package = JObject.Parse(File.ReadAllText(packagePath));
            Require(package["files"][path] != null, "v2 工程包未包含可选清料配置。");
            string targetRoot = Path.Combine(temporary, "ClearanceTarget");
            new MachineProjectCreationService().Create(targetRoot,
                new MachineProjectCreationSettings { EquipmentId = "ClearanceDevice", MachineName = "清料测试设备" });
            var target = new MachineProjectPackageService(new MachineConfigurationStore(targetRoot), "Machine01",
                new[] { "ZMotion", "Virtual" }, validateCard: CheckCard,
                resolveTaskCapabilities: backend => new TaskDeviceCapabilities(backend, true, true));
            Require(target.Preview(packagePath).Files.Contains(path), "v2 工程包清料配置未通过预检。");
            var badPackage = (JObject)package.DeepClone();
            SetPackageFile(badPackage, path, missingInput.ToString());
            string badPath = Path.Combine(temporary, "BadClearance.mcpkg.json");
            File.WriteAllText(badPath, badPackage.ToString());
            ExpectFailure(() => target.Preview(badPath), "清料输入未映射");
        }
    }
}
