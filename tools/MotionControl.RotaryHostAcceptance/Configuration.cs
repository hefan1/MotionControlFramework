using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MotionControl.EquipmentProjects;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.TaskEngine.Configuration;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device;
using MotionControl.TaskEngine.Editing;
using Newtonsoft.Json.Linq;

namespace MotionControl.RotaryHostAcceptance
{
    internal static partial class Program
    {
        private static int _nodeId;
        private static readonly Dictionary<string, int> Inputs = new Dictionary<string, int> {
            {"启动按钮DI",0},{"停止按钮DI",1},{"复位按钮DI",2},{"急停状态DI",3},{"上料到位",4},
            {"相机触发反馈",6},{"检测完成",14},{"焊接完成",16},{"检测OK",18},{"检测NG",19},
            {"取料夹紧到位",40},{"A夹紧到位",41},{"B夹紧到位",42},{"压装完成",45},{"剔除完成",48},
            {"缓存载具到位",49},{"合格出料完成",50},{"下料夹紧到位",51},{"取料松开到位",60},
            {"A松开到位",61},{"B松开到位",62},{"压装合格",64},{"缓存接收允许",65},{"合格出口允许",66},
            {"不良出口允许",67},{"焊接合格",68},{"A夹位有料",69},{"A夹位无料",70},{"B夹位有料",71},
            {"B夹位无料",72},{"缓存位有料",73},{"缓存位无料",74},{"下料松开到位",75},{"下料位有料",76},
            {"下料位无料",77},{"取料夹爪有料",78},{"取料夹爪无料",79},{"上料滑台有料",80},{"上料滑台无料",81},
            {"旋转区清料允许",82},{"缓存区清料允许",83},{"焊接模组空闲",84},{"压合模组空闲",85},
            {"上料模组空闲",86},{"视觉模组空闲",87},{"出料模组空闲",88},{"下料交接许可",89} };
        private static readonly Dictionary<string, int> Outputs = new Dictionary<string, int> {
            {"相机触发",6},{"相机结果复位",15},{"焊接启动",16},{"取料夹紧",40},{"A夹紧",41},{"B夹紧",42},
            {"压装启动",45},{"剔除启动",48},{"缓存交接",49},{"合格出料",50},{"下料夹紧",51} };
        private static readonly Dictionary<string, string> MaterialKeys = new Dictionary<string, string> {
            {"取料夹爪","Grip"},{"上料滑台","Slide"},{"A夹位","CarrierA"},{"B夹位","CarrierB"},{"下料位","Unload"},{"缓存位","Buffer"} };

        /// <summary>通过产品创建服务建立独立 v2 工程，再装入本设备明确的配置；不复制旧恢复文件。</summary>
        private static void CreateProject(string root, int port, string samples)
        {
            Require(Path.IsPathRooted(root) && !Directory.Exists(root), "创建目标必须是尚不存在的绝对目录。");
            Require(Directory.Exists(samples), "样例目录不存在。");
            new MachineProjectCreationService().Create(root, new MachineProjectCreationSettings {
                EquipmentId = "RotaryAcceptance20261201", MachineName = "十三轴双夹位设备验收", PhysicalAxisCount = 64,
                UsedAxisCount = 13, DigitalInputCount = 0, DigitalOutputCount = 0, StationCount = 0, SoftwarePort = port });
            var store = new MachineConfigurationStore(root);
            JObject cards = store.LoadJson<JObject>(MachineId, "HardwareConfig/MotionCards.json");
            cards["motionCards"][0]["controllerId"] = CardId; store.SaveJson(MachineId, "HardwareConfig/MotionCards.json", cards);
            var axes = new JArray(); var inputs = new Dictionary<string, int>(Inputs);
            for (int i = 0; i < AxisNames.Length; i++)
            {
                bool rotation = AxisNames[i] == "Conveyor_R"; int origin = 100 + i * 3;
                axes.Add(new JObject { ["controllerId"] = CardId, ["name"] = AxisNames[i], ["axisNumber"] = i,
                    ["engineeringUnit"] = rotation ? "deg" : "mm", ["unitsPerEngineeringUnit"] = 1,
                    ["minimumPosition"] = rotation ? -120 : -100, ["maximumPosition"] = rotation ? 120 : 100,
                    ["softLimitEnabled"] = true, ["manualSpeed"] = rotation ? 180 : 20, ["positionTolerance"] = 0.01,
                    ["homeMode"] = 0, ["homeModeAdapterType"] = "Virtual", ["homeSearchSpeed"] = 20, ["homeCreepSpeed"] = 2,
                    ["homeAcceleration"] = 100, ["homeDeceleration"] = 100, ["datumInputChannel"] = origin });
                inputs[AxisNames[i] + "原点"] = origin; inputs[AxisNames[i] + "负限位"] = origin + 1; inputs[AxisNames[i] + "正限位"] = origin + 2;
            }
            store.SaveJson(MachineId, "HardwareConfig/AxisParameters.json", new JObject { ["schemaVersion"] = 1, ["axes"] = axes });
            store.SaveJson(MachineId, "HardwareConfig/IoMapping.json", new JObject { ["schemaVersion"] = 1,
                ["digitalInputs"] = IoRows(inputs), ["digitalOutputs"] = IoRows(Outputs) });
            store.SaveJson(MachineId, "HardwareConfig/SafetyInterlock.json", new JObject { ["schemaVersion"] = 1, ["emergencyStopInputName"] = "急停状态DI" });
            JObject variables = JObject.Parse(File.ReadAllText(Path.Combine(samples, "Variables.additions.json")));
            var definitions = (JArray)variables["variables"];
            foreach (var key in MaterialKeys.Values.Concat(new[] { "UnloadClamp" }))
                foreach (string suffix in new[] { "Present", "Empty" })
                    definitions.Add(new JObject { ["name"] = "RotaryMotion.Material" + key + suffix, ["dataType"] = "Boolean",
                        ["initialValue"] = "false", ["allowOperatorWrite"] = false, ["description"] = "独立物料或夹具反馈采样" });
            store.SaveJson(MachineId, "Parameters/DeviceVariables.json", variables);
            store.SaveJson(MachineId, "Parameters/AlarmCatalog.json", new JObject { ["schemaVersion"] = 1, ["alarms"] = new JArray(
                new JObject { ["code"] = "DEMO_SENSOR_TIMEOUT", ["message"] = "设备条件或动作反馈未满足，请查看当前工步与关联输入。", ["kind"] = "StopMachine" },
                new JObject { ["code"] = "FOUR_HANDSHAKE_TIMEOUT", ["message"] = "工位交接等待超时，请核对上下游条件。", ["kind"] = "StopMachine" }) });
            foreach (string file in Directory.GetFiles(samples, "RotaryMotion*.json"))
            {
                JObject task = JObject.Parse(File.ReadAllText(file));
                EnhanceTask(task);
                store.SaveJson(MachineId, "Tasks/" + Path.GetFileName(file), task);
            }
            JObject machine = JObject.Parse(File.ReadAllText(Path.Combine(samples, "TaskMachine.json")));
            foreach (string process in new[] { "Weld", "Press" })
            {
                JObject station = machine["stations"].Children<JObject>().Single(item =>
                    (string)item["stationId"] == "RotaryMotion" + process);
                station["mode"] = "OnRequest";
                station["requestVariable"] = "RotaryMotion." + process + "Request";
                station["completedVariable"] = "RotaryMotion." + process + "Done";
            }
            store.SaveJson(MachineId, "Parameters/TaskMachine.json", machine);
            store.SaveJson(MachineId, "Parameters/StationPreparation.json", JObject.Parse(File.ReadAllText(Path.Combine(samples, "StationPreparation.json"))));
            var workspace = new TaskWorkspaceStore(store, new TaskDeviceCapabilities("Virtual", false, false, true));
            var draft = workspace.Load(MachineId, false);
            var issues = workspace.Check(draft).Where(issue => issue.Severity.ToString() == "Error").ToArray();
            Require(issues.Length == 0, string.Join("\n", issues.Select(issue => issue.ToString())));
            var editable = workspace.Load(MachineId);
            workspace.RebaseDraftToCurrentSources(editable);
            editable.Machine = draft.Machine; editable.Tasks = draft.Tasks;
            workspace.SaveDraft(editable);
            Console.WriteLine("已创建并检查独立十三轴工程：" + root);
        }

        private static JArray IoRows(IDictionary<string, int> values) => new JArray(values.OrderBy(x => x.Value).Select(x => new JObject {
            ["name"] = x.Key, ["controllerId"] = CardId, ["channel"] = x.Value, ["activeHigh"] = true }));

        private static IEnumerable<JObject> Nodes(JToken node)
        {
            if (node is JObject value && value["kind"] != null) yield return value;
            foreach (var child in node.Children()) foreach (var nested in Nodes(child)) yield return nested;
        }

        private static JObject NewNode(string kind, string name) => new JObject {
            ["kind"] = kind, ["id"] = "accept-" + (++_nodeId), ["name"] = name, ["timeoutMs"] = 10000 };
        private static JObject Output(string name, bool value) { var node = NewNode("SetOutput", (value ? "开启" : "关闭") + name); node["outputName"] = name; node["value"] = value; return node; }
        private static JObject RequiredInput(string name, bool expected) => new JObject { ["inputName"] = name, ["expected"] = expected };
        private static JObject ParkedAxis(string name, double position) => new JObject {
            ["axisName"] = name, ["minimumPosition"] = position - 0.01, ["maximumPosition"] = position + 0.01, ["requireHomed"] = true };
        private static JObject BeforeCommand(JArray inputs, JArray axes = null) => new JObject {
            ["inputs"] = inputs, ["axes"] = axes ?? new JArray() };
        private static JObject Pair(string position, bool present)
        {
            var node = NewNode("WaitExclusiveInputs", "确认" + position + (present ? "有料" : "无料"));
            node["firstInputName"] = position + "有料"; node["secondInputName"] = position + "无料";
            node["firstVariableName"] = "RotaryMotion.Material" + MaterialKeys[position] + "Present";
            node["secondVariableName"] = "RotaryMotion.Material" + MaterialKeys[position] + "Empty";
            node["requiredFirstValue"] = present; node["timeoutAlarmCodes"] = new JArray("DEMO_SENSOR_TIMEOUT"); return node;
        }
        private static JObject UnloadClamp(bool closed)
        {
            var node = NewNode("WaitExclusiveInputs", "确认下料夹具" + (closed ? "夹紧" : "松开"));
            node["firstInputName"] = "下料夹紧到位"; node["secondInputName"] = "下料松开到位";
            node["firstVariableName"] = "RotaryMotion.MaterialUnloadClampPresent"; node["secondVariableName"] = "RotaryMotion.MaterialUnloadClampEmpty";
            node["requiredFirstValue"] = closed; node["timeoutAlarmCodes"] = new JArray("DEMO_SENSOR_TIMEOUT"); return node;
        }
        private static JObject ByCarrier(JObject template, bool weld, bool present)
        {
            var node = NewNode("ConditionBranch", "核对当前" + (weld ? "焊接" : "压合") + "夹位物料");
            node["condition"] = template["condition"].DeepClone();
            var first = NewNode("Sequence", "核对A侧反馈"); first["children"] = new JArray(Pair(weld ? "A夹位" : "B夹位", present));
            var second = NewNode("Sequence", "核对B侧反馈"); second["children"] = new JArray(Pair(weld ? "B夹位" : "A夹位", present));
            node["whenTrue"] = first; node["whenFalse"] = second; return node;
        }

        /// <summary>补齐真实承接顺序与双反馈；保留原样例文件，改动只写入新工程。</summary>
        private static void EnhanceTask(JObject task)
        {
            string id = (string)task["taskId"];
            foreach (JObject node in Nodes(task["root"]))
            {
                if ((string)node["kind"] == "MoveAxis")
                    node["profile"] = new JObject { ["speed"] = (string)node["axisName"] == "Conveyor_R" ? 360 : 20, ["acceleration"] = 1000, ["deceleration"] = 1000 };
                // 资源段覆盖取得资源及整个工艺，不能与内部反馈使用相同的超时预算。
                // 否则父段先超时会掩盖具体动作的报警和保步恢复证据。
                if ((string)node["kind"] == "ResourceScope") node["timeoutMs"] = 60000;
                else if ((int?)node["timeoutMs"] >= 30000 && (string)node["kind"] != "Sequence"
                    && !IsIdleWait(node)) node["timeoutMs"] = 10000;
                if ((string)node["kind"] == "WaitInput" && (string)node["inputName"] == "检测完成") node["timeoutMs"] = 2000;
            }
            if (id.EndsWith("Prepare", StringComparison.Ordinal) || id.EndsWith("Init", StringComparison.Ordinal))
            {
                var children = (JArray)task["root"]["children"];
                foreach (string position in MaterialKeys.Keys.Reverse()) children.Insert(0, Pair(position, false));
            }
            if (id.EndsWith("Init", StringComparison.Ordinal))
                foreach (JObject completion in Nodes(task).Where(node => (string)node["kind"] == "SetVariable"
                    && ((string)node["variableName"] == "RotaryMotion.WeldDone"
                        || (string)node["variableName"] == "RotaryMotion.PressDone")).ToArray())
                    completion.Remove();
            if (id.EndsWith("Weld", StringComparison.Ordinal) || id.EndsWith("Press", StringComparison.Ordinal))
            {
                // 工位请求由任务机等待和复归，任务只保留实际工艺动作，避免空闲时误触发超时报警。
                var children = (JArray)task["root"]["children"];
                Require(children.Count == 5 && (string)children[0]["kind"] == "WaitCondition"
                    && (string)children[1]["kind"] == "ResourceScope"
                    && (string)children[2]["kind"] == "SetVariable"
                    && (string)children[3]["kind"] == "WaitCondition"
                    && (string)children[4]["kind"] == "SetVariable",
                    "焊接/压合样例交接结构已变化，需重新核对：" + id);
                task["root"]["children"] = new JArray(children[1].DeepClone());
            }
            if (id.EndsWith("Table", StringComparison.Ordinal))
            {
                JObject load = Nodes(task).Single(node => (string)node["name"] == "取料与夹位上料");
                var children = (JArray)load["children"];
                var feedWait = children.Single(node => (string)node["kind"] == "WaitInput"
                    && (string)node["inputName"] == "上料到位");
                feedWait.Remove();
                ((JArray)task["root"]["children"]).Insert(0, feedWait);
                JObject branch = (JObject)children.Single(node => (string)node["name"] == "夹紧当前焊接夹位");
                var gripperClosed = children.Single(node => (string)node["name"] == "确认取料夹紧到位 / 取料松开到位" && (bool?)node["requiredFirstValue"] == true);
                gripperClosed.AddAfterSelf(Pair("取料夹爪", true));
                var park = children.Single(node => (string)node["kind"] == "MoveAxis" && (string)node["axisName"] == "Feeder_X" && (string)node["target"]["constant"] == "0");
                park.AddAfterSelf(new JToken[] { Output("取料夹紧", false), Pair("取料夹爪", false), Pair("上料滑台", true) });
                branch.AddAfterSelf(new JToken[] { ByCarrier(branch, true, true), Pair("上料滑台", false) });
                JObject scope = Nodes(task).Single(node => (string)node["name"] == "占用压合位和缓存区执行下料");
                scope["timeoutMs"] = 120000;
                ((JArray)scope["resources"]).Add("Output:下料夹紧");
                var old = ((JArray)scope["body"]["children"]).Select(node => node.DeepClone()).ToArray();
                var moveBack = old.Single(node => (string)node["kind"] == "MoveAxis" && (string)node["axisName"] == "Unload_X" && (string)node["target"]["constant"] == "0");
                scope["body"]["children"] = new JArray(old.Take(7).Concat(new JToken[] {
                    Pair("下料位",false),Pair("缓存位",false),old[8],Output("下料夹紧",true),UnloadClamp(true),Pair("下料位",true),
                    old[7],ByCarrier(branch,false,false),moveBack,old[9],old[10],Output("下料夹紧",false),UnloadClamp(false),
                    Pair("下料位",false),Pair("缓存位",true),old[11],old[12],old[13],old[14],old[15],old[17] }));
                JObject rotary = Nodes(task).Single(node => (string)node["name"] == "占用两个加工区域旋转双夹位");
                string[] rotationClearanceAxes = { "Weld_Z", "Press_Z", "Feeder_Z", "Load_X", "Transfer_Y",
                    "Unload_X", "Camera_Z", "Feeder_X", "Reject_Z" };
                foreach (string axis in rotationClearanceAxes) ((JArray)rotary["resources"]).Add("Axis:" + axis);
                var permit = NewNode("WaitInput", "等待旋转区域允许"); permit["inputName"] = "旋转区清料允许"; permit["expected"] = true;
                permit["timeoutAlarmCodes"] = new JArray("DEMO_SENSOR_TIMEOUT"); ((JArray)rotary["body"]["children"]).Insert(0, permit);
                // 已完成的等待在暂停后不会重放。旋转和原夹位松开都在实际下发处复核设备条件。
                foreach (JObject move in Nodes(rotary).Where(node => (string)node["kind"] == "MoveAxis"
                    && (string)node["axisName"] == "Conveyor_R"))
                {
                    bool aAtWeld = (string)move["target"]["constant"] == "90";
                    string loaded = aAtWeld ? "A" : "B", empty = aAtWeld ? "B" : "A";
                    move["commandInterlock"] = BeforeCommand(new JArray(
                        RequiredInput("旋转区清料允许", true),
                        RequiredInput(loaded + "夹紧到位", true), RequiredInput(loaded + "松开到位", false),
                        RequiredInput(loaded + "夹位有料", true), RequiredInput(loaded + "夹位无料", false),
                        RequiredInput(empty + "夹紧到位", false), RequiredInput(empty + "松开到位", true),
                        RequiredInput(empty + "夹位有料", false), RequiredInput(empty + "夹位无料", true)),
                        new JArray(rotationClearanceAxes.Select(name => ParkedAxis(name, 0))
                            .Concat(new[] { ParkedAxis("Conveyor_R", aAtWeld ? -90 : 90) })));
                }
                foreach (JObject release in Nodes(scope).Where(node => (string)node["kind"] == "SetOutput"
                    && (bool?)node["value"] == false
                    && ((string)node["outputName"] == "A夹紧" || (string)node["outputName"] == "B夹紧")))
                {
                    string carrier = ((string)release["outputName"]).Substring(0, 1);
                    release["commandInterlock"] = BeforeCommand(new JArray(
                        RequiredInput("下料交接许可", true),
                        RequiredInput("下料夹紧到位", true), RequiredInput("下料松开到位", false),
                        RequiredInput("下料位有料", true), RequiredInput("下料位无料", false),
                        RequiredInput(carrier + "夹位有料", true), RequiredInput(carrier + "夹位无料", false)),
                        new JArray(ParkedAxis("Unload_X", 1)));
                }
                var handoff = (JArray)scope["body"]["children"];
                var releaseBranch = handoff.Single(node => (string)node["name"] == "松开压合位夹具");
                var releasePermit = NewNode("WaitInput", "等待下料交接许可");
                releasePermit["inputName"] = "下料交接许可"; releasePermit["expected"] = true;
                releasePermit["timeoutMs"] = 60000;
                releasePermit["timeoutAlarmCodes"] = new JArray("FOUR_HANDSHAKE_TIMEOUT");
                handoff.Insert(handoff.IndexOf(releaseBranch), releasePermit);
            }
            if (id.EndsWith("Inspect", StringComparison.Ordinal))
            {
                // 出口被上游主动挡住时，等待窗口须覆盖背压建立和解除；动作反馈仍使用短超时。
                var inspectionScope = Nodes(task).Single(node => (string)node["name"] == "占用缓存和检测区");
                inspectionScope["timeoutMs"] = 150000;
                var sorting = Nodes(inspectionScope).Single(node => (string)node["name"] == "按检测结果分拣");
                sorting["timeoutMs"] = 120000;
                foreach (JObject outlet in Nodes(sorting).Where(node => (string)node["kind"] == "WaitInput"
                    && ((string)node["inputName"] == "合格出口允许" || (string)node["inputName"] == "不良出口允许")))
                    outlet["timeoutMs"] = 90000;
                var children = (JArray)inspectionScope["body"]["children"];
                children.Insert(0, Pair("缓存位", true));
                var clear = children.Single(node => (string)node["kind"] == "SetVariable" && (string)node["variableName"] == "RotaryMotion.BufferOccupied");
                clear.AddBeforeSelf(Pair("缓存位", false));
            }
        }

        private static bool IsIdleWait(JObject node) =>
            ((string)node["kind"] == "WaitInput" && (string)node["inputName"] == "上料到位")
            || ((string)node["kind"] == "WaitCondition" && (string)node["name"] == "等待缓存位有料");
    }
}
