using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace MotionControl.VirtualController
{
    /// <summary>显式启用的十三轴双夹位设备模型；不属于通用任务运行时。</summary>
    internal sealed class RotaryProductionPlant
    {
        internal string A = "Empty", B = "Empty", Transfer = "Idle", Source, BufferResult;
        internal int Picks, Welds, Presses, Ok, Ng, Rotations, RejectedCommands;
        internal bool ParallelSeen;
        internal string LastRejection;
        internal readonly Dictionary<int, JObject> AxisEvidence = new Dictionary<int, JObject>();
    }

    internal sealed partial class ControllerState
    {
        private RotaryProductionPlant _rotaryProduction;

        private void ConfigureRotaryProductionPlant()
        {
            if (_rotaryProduction != null || _rotaryClearancePlant != null)
                throw new InvalidOperationException("本控制器已安装设备模型，不能覆盖状态。");
            foreach (string name in new[] { "A夹位", "B夹位", "缓存位", "下料位", "取料夹爪", "上料滑台" })
                if (!_materialSensors.ContainsKey(name)) throw new InvalidOperationException("缺少独立物料传感器：" + name);
            RequireActuator(40, 40, 60); RequireActuator(41, 41, 61); RequireActuator(42, 42, 62); RequireActuator(51, 51, 75);
            RequireCompletionFeedback(49); RequireCompletionFeedback(48); RequireCompletionFeedback(50);
            if (_camera == null || _camera.CompleteInput != 14 || _camera.OkInput != 18 || _camera.NgInput != 19)
                throw new InvalidOperationException("缺少本设备相机的独立完成和结果反馈。");
            if (_materialSensors.Values.Any(sensor => !MaterialKnown(sensor) || !IsEmpty(sensor)))
                throw new InvalidOperationException("新生产模型只能在所有物料位置明确无料时建立。");
            if (new[] { 6, 15, 16, 40, 41, 42, 45, 48, 49, 50, 51 }.Any(channel => _outputs[channel]))
                throw new InvalidOperationException("安装生产模型前相关输出必须关闭。");
            _rotaryProduction = new RotaryProductionPlant();
        }

        private JObject ReadRotaryProductionPlant()
        {
            var p = _rotaryProduction;
            if (p == null) return new JObject { ["ok"] = true, ["configured"] = false };
            return new JObject { ["ok"] = true, ["configured"] = true, ["plant"] = new JObject {
                ["aStage"] = p.A, ["bStage"] = p.B, ["transfer"] = p.Transfer,
                ["picks"] = p.Picks, ["welds"] = p.Welds, ["presses"] = p.Presses,
                ["okProducts"] = p.Ok, ["ngProducts"] = p.Ng, ["rotations"] = p.Rotations,
                ["parallelSeen"] = p.ParallelSeen, ["rejectedCommands"] = p.RejectedCommands,
                ["lastRejection"] = p.LastRejection,
                ["axes"] = new JArray(p.AxisEvidence.OrderBy(x => x.Key).Select(x => x.Value.DeepClone())) } };
        }

        private void RecordProductionAxis(int axis, string operation, double? target = null)
        {
            var p = _rotaryProduction;
            if (p == null || axis >= 13) return;
            if (!p.AxisEvidence.TryGetValue(axis, out JObject evidence))
                p.AxisEvidence[axis] = evidence = new JObject { ["axis"] = axis, ["homes"] = 0, ["moves"] = 0, ["stops"] = 0, ["targets"] = new JArray(), ["arrivals"] = new JArray() };
            evidence[operation] = (int)evidence[operation] + 1;
            if (target.HasValue && !((JArray)evidence["targets"]).Any(value => Math.Abs((double)value - target.Value) < 0.001))
                ((JArray)evidence["targets"]).Add(target.Value);
        }

        private void HomeProductionAxis(JObject request)
        {
            ValidateProductionHome(); Axis(request).Home(); RecordProductionAxis(RequireInt(request, "axis"), "homes");
        }

        private void MoveProductionAxis(JObject request)
        {
            int axis = RequireInt(request, "axis"); double target = RequireNumber(request, "position");
            ValidateProductionMove(axis, target);
            Axis(request).Move(target, RequireNumber(request, "speed"));
            RecordProductionAxis(axis, "moves", target);
            if (_rotaryProduction != null && axis == 11 && _rotaryProduction.Picks > 0) _rotaryProduction.Rotations++;
        }

        private void ProductionRequire(bool condition, string reason)
        {
            if (condition) return;
            _rotaryProduction.RejectedCommands++;
            _rotaryProduction.LastRejection = reason;
            throw new InvalidOperationException("十三轴设备动作条件不满足：" + reason);
        }

        private bool ProductionPresent(string name) => IsPresent(_materialSensors[name]) && MaterialKnown(_materialSensors[name]);
        private bool ProductionEmpty(string name) => IsEmpty(_materialSensors[name]) && MaterialKnown(_materialSensors[name]);
        private void ProductionMaterial(string name, bool present) => SetMaterial(_materialSensors[name], present);
        private bool WeldingA => At(11, -90);
        private string WeldCarrier => WeldingA ? "A夹位" : "B夹位";
        private string PressCarrier => WeldingA ? "B夹位" : "A夹位";
        private bool ProductionClamp(string name) => name == "A夹位" ? ActuatorClosed(41, 61) : ActuatorClosed(42, 62);
        private string ProductionStage(string name) => name == "A夹位" ? _rotaryProduction.A : _rotaryProduction.B;
        private void SetProductionStage(string name, string stage) { if (name == "A夹位") _rotaryProduction.A = stage; else _rotaryProduction.B = stage; }

        /// <summary>在控制器下发点独立核查测试机构，验证任务配置没有借用其他工位反馈。</summary>
        private void ValidateProductionMove(int axis, double target)
        {
            if (_rotaryProduction == null) return;
            if (axis == 6) ProductionRequire(At(7, 0), "取料 Z 未让位，禁止 Feeder_X 横移。");
            if (axis == 1 || axis == 3) ProductionRequire(At(12, 0) && At(7, 0), "焊接或取料 Z 未让位，禁止上料横移。");
            if (axis == 1 && target > 0.01) ProductionRequire((At(11, -90) || At(11, 90)) && At(3, 1)
                && ProductionPresent("上料滑台") && ProductionEmpty(WeldCarrier) && !ProductionClamp(WeldCarrier), "上料滑台或承接夹位不满足。");
            if (axis == 7 && target > 0.01) ProductionRequire(At(6, 1) && ProductionEmpty("取料夹爪"), "取料 X 不在拾取位或夹爪不空。");
            if (axis == 2 || axis == 12)
                if (target > 0.01) ProductionRequire((At(11, -90) || At(11, 90))
                    && ProductionClamp(axis == 12 ? WeldCarrier : PressCarrier)
                    && ProductionStage(axis == 12 ? WeldCarrier : PressCarrier) == (axis == 12 ? "Raw" : "Welded"), "转台未停稳、加工夹具未锁定或加工阶段不符。");
            if (axis == 4) ProductionRequire(At(5, 0), "相机 Z 未让位，禁止 Camera_X 横移。");
            if (axis == 8 || axis == 9) ProductionRequire(At(5, 0) && At(10, 0) && At(0, 0), "相机、剔除或下料机构未退出缓存区。");
            if (axis == 0 && target > 0.01)
                ProductionRequire(ProductionStage(PressCarrier) == "Pressed" && ProductionClamp(PressCarrier)
                    && ProductionEmpty("下料位") && At(2, 0), "压合载具未加工完成、未夹紧或下料承接位置不空。");
            if (axis == 0 && target < 0.01 && ProductionPresent("下料位"))
                ProductionRequire(ActuatorClosed(51, 75) && _rotaryProduction.Transfer == "Transit"
                    && ProductionEmpty(_rotaryProduction.Source), "原夹位未释放，禁止共同夹持时下料回撤。");
            if (axis == 5 && target > 0.01) ProductionRequire(ProductionPresent("缓存位") && At(8, 1) && At(9, 1) && At(4, 1), "缓存或相机未在检测位置，禁止相机下降。");
            if (axis == 10 && target > 0.01) ProductionRequire(_rotaryProduction.BufferResult == "NG" && _inputs[67]
                && At(8, 2) && At(9, 2) && At(5, 0), "未确认NG产品及剔除位置，禁止剔除下降。");
            if (axis == 11)
            {
                ProductionRequire(_inputs[82] && _rotaryProduction.Transfer == "Idle"
                    && new[] { 0, 1, 2, 3, 5, 6, 7, 10, 12 }.All(number => At(number, 0)), "旋转区被占用或相关模组未退出。");
                if (_rotaryProduction.Picks == 0 && _materialSensors.Values.All(sensor => MaterialKnown(sensor) && IsEmpty(sensor))
                    && Math.Abs(target + 90) < 0.001) return;
                ProductionRequire(ProductionStage(WeldCarrier) == "Welded" && ProductionClamp(WeldCarrier)
                    && ProductionEmpty(PressCarrier) && !ProductionClamp(PressCarrier), "待旋转载具未焊接/未锁定或另一夹位未清空。");
                ProductionRequire(Math.Abs(Math.Abs(target) - 90) < 0.001, "转台目标必须是本设备的正负 90 度。");
            }
        }

        /// <summary>该设备样例只声明顺序单轴动作，组路径不能绕过其专用机构条件。</summary>
        private void ValidateRotaryProductionGroup()
        {
            if (_rotaryProduction != null) ProductionRequire(false, "本设备模型未声明轴组路径的机构让位规则，请使用已配置的工位动作。");
        }

        private void ValidateProductionJog()
        {
            if (_rotaryProduction != null) ProductionRequire(false, "本设备模型未声明点动的机构让位规则。");
        }

        private void ValidateProductionHome()
        {
            if (_rotaryProduction != null)
                ProductionRequire(_materialSensors.Values.All(sensor => MaterialKnown(sensor) && IsEmpty(sensor)), "设备仍有料或物料反馈未知，禁止回零。");
        }

        private void ValidateProductionOutput(int channel, bool value)
        {
            if (_rotaryProduction == null || _outputs[channel] == value) return;
            if (!value)
            {
                if (channel == 41 || channel == 42)
                {
                    string carrier = channel == 41 ? "A夹位" : "B夹位";
                    ProductionRequire(MaterialKnown(_materialSensors[carrier]), carrier + "物料反馈未知或冲突，禁止松开。");
                    if (ProductionPresent(carrier))
                        ProductionRequire(_rotaryProduction.Transfer == "Shared" && _rotaryProduction.Source == carrier
                            && At(0, 1) && ActuatorClosed(51, 75)
                            && ProductionPresent("下料位"), "带料夹位松开前未确认下料共同夹持。");
                }
                if (channel == 40 && ProductionPresent("取料夹爪"))
                    ProductionRequire(At(6, 0) && At(7, 0) && At(1, 0) && At(3, 0) && ProductionEmpty("上料滑台"), "取料松开前上料滑台未就位或不空。");
                if (channel == 51 && ProductionPresent("下料位"))
                    ProductionRequire(At(0, 0) && At(8, 0) && At(9, 0) && ProductionEmpty("缓存位")
                        && _inputs[65] && _inputs[49], "下料夹爪松开前缓存承接未确认。");
                return;
            }
            if (channel == 40) ProductionRequire(_inputs[4] && At(6, 1) && At(7, 1) && ProductionEmpty("取料夹爪"), "取料位置、来料或夹爪状态不满足。");
            if (channel == 41 || channel == 42)
                ProductionRequire(At(1, 1) && At(3, 1) && ProductionPresent("上料滑台") && ProductionEmpty(WeldCarrier)
                    && (channel == 41) == WeldingA, "夹位接料位置或独立上料反馈不满足。");
            if (channel == 16) ProductionRequire((At(11, -90) || At(11, 90)) && At(12, 1) && ProductionClamp(WeldCarrier)
                && ProductionPresent(WeldCarrier) && ProductionStage(WeldCarrier) == "Raw", "焊接位没有正确装夹的待焊产品。");
            if (channel == 45) ProductionRequire((At(11, -90) || At(11, 90)) && At(2, 1) && ProductionClamp(PressCarrier)
                && ProductionPresent(PressCarrier) && ProductionStage(PressCarrier) == "Welded", "压合位产品尚未焊接或未正确装夹。");
            if (channel == 51) ProductionRequire(At(0, 1) && ProductionStage(PressCarrier) == "Pressed" && ProductionClamp(PressCarrier), "下料夹爪不在已压合产品的承接位置。");
            if (channel == 6) ProductionRequire(ProductionPresent("缓存位") && At(8, 1) && At(9, 1) && At(4, 1) && At(5, 1), "检测位或相机定位没有满足。");
            if (channel == 50) ProductionRequire(_rotaryProduction.BufferResult == "OK" && _inputs[66]
                && ProductionPresent("缓存位") && At(8, 0) && At(9, 2) && At(5, 0), "合格结果、出料位或出口许可不满足。");
            if (channel == 48) ProductionRequire(_rotaryProduction.BufferResult == "NG" && _inputs[67]
                && ProductionPresent("缓存位") && At(8, 2) && At(9, 2) && At(10, 1) && At(5, 0), "NG 结果、剔除位置或出口许可不满足。");
        }

        private void RefreshRotaryProductionPlant()
        {
            var p = _rotaryProduction;
            if (p == null) return;
            foreach (var item in p.AxisEvidence)
            {
                JObject status = _axes[item.Key].Snapshot();
                if ((bool)status["moving"] || Math.Abs((double)status["velocity"]) > 0.001 || !(bool)status["homed"]
                    || !(bool)status["servoEnabled"] || (bool)status["alarmActive"]) continue;
                double position = (double)status["position"];
                JArray requested = (JArray)item.Value["targets"], arrived = (JArray)item.Value["arrivals"];
                if (requested.Any(value => Math.Abs((double)value - position) <= 0.01)
                    && !arrived.Any(value => Math.Abs((double)value - position) <= 0.01)) arrived.Add(position);
            }
            if (_materialSensors.Values.Any(sensor => !MaterialKnown(sensor))) return;
            if (_outputs[16] && _outputs[45]) p.ParallelSeen = true;
            if (ActuatorClosed(40, 60) && At(6, 1) && At(7, 1) && _inputs[4] && ProductionEmpty("取料夹爪"))
            { ProductionMaterial("取料夹爪", true); p.Picks++; }
            if (ProductionPresent("取料夹爪") && ActuatorOpen(40, 60) && At(6, 0) && At(7, 0) && At(1, 0) && At(3, 0) && ProductionEmpty("上料滑台"))
            { ProductionMaterial("取料夹爪", false); ProductionMaterial("上料滑台", true); }
            if ((At(11, -90) || At(11, 90)) && ProductionPresent("上料滑台") && At(1, 1) && At(3, 1)
                && ProductionClamp(WeldCarrier) && ProductionEmpty(WeldCarrier))
            { ProductionMaterial("上料滑台", false); ProductionMaterial(WeldCarrier, true); SetProductionStage(WeldCarrier, "Raw"); }
            if ((At(11, -90) || At(11, 90)) && _outputs[16] && _inputs[16] && _inputs[68] && ProductionStage(WeldCarrier) == "Raw")
            { SetProductionStage(WeldCarrier, "Welded"); p.Welds++; }
            if ((At(11, -90) || At(11, 90)) && _outputs[45] && _inputs[45] && _inputs[64] && ProductionStage(PressCarrier) == "Welded")
            { SetProductionStage(PressCarrier, "Pressed"); p.Presses++; }
            if (p.Transfer == "Idle" && At(0, 1) && ActuatorClosed(51, 75)
                && ProductionStage(PressCarrier) == "Pressed" && ProductionClamp(PressCarrier) && ProductionEmpty("下料位"))
            { ProductionMaterial("下料位", true); p.Source = PressCarrier; p.Transfer = "Shared"; }
            if (p.Transfer == "Shared" && ProductionPresent("下料位") && ActuatorClosed(51, 75)
                && (p.Source == "A夹位" ? ActuatorOpen(41, 61) : ActuatorOpen(42, 62)))
            { ProductionMaterial(p.Source, false); SetProductionStage(p.Source, "Empty"); p.Transfer = "Transit"; }
            if (p.Transfer == "Transit" && At(0, 0) && At(8, 0) && At(9, 0) && ProductionEmpty("缓存位")
                && _inputs[65] && _outputs[49] && _inputs[49] && ActuatorOpen(51, 75))
            { ProductionMaterial("下料位", false); ProductionMaterial("缓存位", true); p.Transfer = "Idle"; p.Source = null; p.BufferResult = null; }
            if (ProductionPresent("缓存位") && _inputs[14] && (_inputs[18] != _inputs[19])) p.BufferResult = _inputs[18] ? "OK" : "NG";
            if (ProductionPresent("缓存位") && p.BufferResult == "OK" && _outputs[50] && _inputs[50])
            { ProductionMaterial("缓存位", false); p.Ok++; if (_camera != null) _camera.NextResult = "NG"; }
            if (ProductionPresent("缓存位") && p.BufferResult == "NG" && _outputs[48] && _inputs[48])
            { ProductionMaterial("缓存位", false); p.Ng++; if (_camera != null) _camera.NextResult = "OK"; }
        }
    }
}
