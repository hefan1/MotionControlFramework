using System;
using System.Collections.Generic;
using System.Linq;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Host.Wpf.Operation;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device.InMemory;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Wpf.Monitoring;

namespace MotionControl.StructuredDiagnostics.Checks
{
    /// <summary>直接检查不可变证据和只读投影，防止语言文案重新承担运行语义。</summary>
    internal static class DiagnosticChecks
    {
        /// <summary>同一个等待改成中文、英文或误导性原文，分类和对象仍由结构字段决定。</summary>
        internal static void TextDoesNotChooseKind()
        {
            foreach (string text in new[] { "等待轴到位：X=0", "Waiting for resources; fake=timeout", "活动时限999999ms" })
            {
                TaskNodeSnapshot node = Fixtures.Node("n", null, Fixtures.Diagnostic(text, Fixtures.Input(Fixtures.FirstInput)), text);
                Fixtures.Require(TaskOperatorText.WaitingStateKey(node) == "等待输入", "说明文字改变了等待类别。");
                Fixtures.Require(TaskOperatorText.Detail(node, Fixtures.Text).Contains(Fixtures.FirstInput), "显示丢失了结构化输入对象。");
                Fixtures.Require(!node.Diagnostics.IsTimeout && !node.Diagnostics.TimeoutMilliseconds.HasValue,
                    "普通说明被当成数值时限或已发生超时。");
            }
        }

        /// <summary>缺少诊断时保留原文，不能凭“等待输入”或“活动时限”猜测状态。</summary>
        internal static void MissingDiagnosticStaysMissing()
        {
            const string raw = "等待输入：原文;Input=Ready；活动时限123ms";
            TaskNodeSnapshot node = Fixtures.Node("old", null, null, raw);
            Fixtures.Require(TaskOperatorText.WaitingStateKey(node) == "等待类别未提供", "缺失类别被原文推断。");
            string detail = TaskOperatorText.Detail(node, Fixtures.Text);
            Fixtures.Require(detail.Contains("等待诊断未提供") && detail.Contains(raw), "未提供提示或原始说明丢失。");
            var legacyDiagnostic = new TaskStepDiagnostics(raw);
            Fixtures.Require(!legacyDiagnostic.HasWaitInformation && legacyDiagnostic.WaitItems.Count == 0,
                "旧诊断被误认为明确提供了空等待集合。");
        }

        /// <summary>名称中的分号等号原样显示；多输入、多资源或集合不完整时不任意启用唯一输入导航。</summary>
        internal static void PunctuationAndMultipleWaits()
        {
            StationWaitItem first = Fixtures.Input(Fixtures.FirstInput);
            StationWaitItem second = Fixtures.Input(Fixtures.SecondInput);
            var resource = new StationWaitItem(StationWaitKind.Resource, "resource.acquire_group", StationObjectKind.Resource,
                "区域;Camera=1", "区域;Camera=1", "已取得", null, StationValueQuality.NotProvided);
            var waits = new[] { first, second, resource };
            string rendered = StationOperatorPresentation.DescribeWaitItems(waits, true, Fixtures.Text);
            Fixtures.Require(waits.All(item => rendered.Contains(item.ObjectId)), "多项等待没有全部显示，或对象名称被拆分。");
            Fixtures.Require(rendered.Contains("区域;Camera=1：尚未取得")
                && !rendered.Contains("区域;Camera=1：期望")
                && !rendered.Contains("区域;Camera=1：采样"),
                "共享资源申请被误显示为硬件采样或反馈质量。");
            var pendingCard = StationOperatorPresentation.DescribeWaitCard(resource, Fixtures.Text);
            Fixtures.Require(pendingCard.Name == resource.ObjectId && pendingCard.ExpectedLabel == "占用申请"
                && pendingCard.ActualLabel == "取得情况" && pendingCard.Actual == "尚未取得"
                && pendingCard.ResultLabel == "活动时限" && pendingCard.Result == "未提供",
                "等待卡片没有保留资源标识，或把未取得伪装成采样值。");
            var timedResource = new StationWaitItem(StationWaitKind.Resource, "resource.acquire_group", StationObjectKind.Resource,
                "Axis:Conveyor_R", "Axis:Conveyor_R", "取得资源占用", "已取得", StationValueQuality.Good,
                satisfied: true, timeoutMilliseconds: 60000);
            var heldCard = StationOperatorPresentation.DescribeWaitCard(timedResource, Fixtures.Text);
            Fixtures.Require(heldCard.Name == "Axis:Conveyor_R" && heldCard.Actual == "已取得"
                && heldCard.Result == "60000 ms"
                && StationOperatorPresentation.DescribeWaitItem(timedResource, Fixtures.Text).Contains("活动时限 60000 ms"),
                "已取得资源或活动时限没有正确呈现。");
            var inputCard = StationOperatorPresentation.DescribeWaitCard(first, Fixtures.Text);
            Fixtures.Require(inputCard.ExpectedLabel == "目标或期望" && inputCard.ActualLabel == "采样值"
                && inputCard.ResultLabel == "采样状态" && inputCard.Actual == "未提供",
                "资源等待的显示分支改变了输入的采样反馈。");
            Fixtures.Require(OperationSnapshot.FindSingleWaitingInput(waits, true) == null,
                "多对象等待错误地选择了唯一输入。");
            Fixtures.Require(OperationSnapshot.FindSingleWaitingInput(new[] { first }, false) == null,
                "不完整集合错误地启用了唯一输入导航。");
            Fixtures.Require(OperationSnapshot.FindSingleWaitingInput(new[] { first }, true) == Fixtures.FirstInput,
                "单一明确输入的原始标识未被完整保留。");
        }

        /// <summary>未知、读取失败和未提供不会被显示为 false 或零；旧快照不跟随来源列表改变。</summary>
        internal static void QualityAndImmutableSnapshot()
        {
            var source = new List<StationWaitItem> { Fixtures.Input(Fixtures.FirstInput) };
            var status = new StationOperationStatus("S", "工位", "step", "工步", StationOperationState.Waiting, source);
            source.Add(Fixtures.Input(Fixtures.SecondInput));
            Fixtures.Require(status.WaitItems.Count == 1, "外部列表改变了已经发布的工位快照。");
            StationWaitItem unknown = Fixtures.Input("U", "False", StationValueQuality.Unknown);
            StationWaitItem failed = Fixtures.Input("F", "False", StationValueQuality.ReadFailed);
            Fixtures.Require(StationOperatorPresentation.DescribeValue(unknown, unknown.Actual, true, Fixtures.Text) == "未知",
                "未知输入被显示成有效布尔值。");
            Fixtures.Require(StationOperatorPresentation.DescribeValue(failed, failed.Actual, true, Fixtures.Text) == "未知",
                "读取失败被显示成有效布尔值。");
            Fixtures.Require(StationOperatorPresentation.DescribeValue(source[0], null, true, Fixtures.Text) == "未提供",
                "未采样被伪装为已知输入。");
            StationWaitItem noQuality = Fixtures.Input("N", "False", StationValueQuality.NotProvided);
            Fixtures.Require(StationOperatorPresentation.DescribeValue(noQuality, noQuality.Actual, true, Fixtures.Text) == "未提供",
                "没有采样质量的残留文本被伪装成有效实际值。");
            var axis = new StationWaitItem(StationWaitKind.Axis, "axis.position_settled", StationObjectKind.Axis,
                "R", "R", "90", "45", StationValueQuality.Good, unit: "deg");
            Fixtures.Require(StationOperatorPresentation.DescribeValue(axis, axis.Actual, true, Fixtures.Text) == "45 deg",
                "轴的来源单位丢失或被固定成毫米。");
        }

        /// <summary>英文失败说明不影响超时类别、实际父级时限、原始原因或采样时间。</summary>
        internal static void NumericTimeoutAndReason()
        {
            TaskStepDiagnostics original = Fixtures.Diagnostic("中文可以改写", Fixtures.Input(Fixtures.FirstInput));
            var error = new TaskExecutionException("task", "parent", "parent:1", "Deadline reached; actual=unknown",
                timeoutMilliseconds: 375, failureKind: TaskExecutionFailureKind.Timeout);
            TaskStepDiagnostics failed = original.WithTiming(9000, "child").WithFailure(error);
            Fixtures.Require(failed.IsTimeout && failed.TimeoutMilliseconds == 375 && failed.TimeoutNodeId == "parent",
                "显示使用了当前节点配置时限，而不是实际触发的父级时限。");
            Fixtures.Require(failed.ReasonCode == "execution.timeout" && failed.FailureMessage == "Deadline reached; actual=unknown",
                "失败原因代码或原始英文说明没有保留。");
            Fixtures.Require(failed.CapturedAtUtc == original.CapturedAtUtc && failed.WaitItems[0].ObjectId == Fixtures.FirstInput,
                "故障覆盖了最后一次采样对象或伪造了采样时间。");
            var ordinary = new TaskExecutionException("task", "n", "n:1", "等待超时，活动时限 1ms");
            Fixtures.Require(!original.WithFailure(ordinary).IsTimeout, "普通异常被中文说明误判成超时。");
        }

        /// <summary>工位只来自当前列表任务提供器；未装载保持未知，读取失败不能沿用上次成功快照。</summary>
        internal static void TaskStationSourceStatus()
        {
            OperationSnapshot disconnected = OperationSnapshot.Read(null, () => { throw new InvalidOperationException("无 Runtime 不应调用任务来源。"); });
            Fixtures.Require(!disconnected.HasRuntime && !disconnected.State.HasValue && disconnected.Stations.Count == 0,
                "缺少 Runtime 时伪造了正常整机或工位状态。");
            using (var fixture = new RuntimeFixture())
            {
                OperationSnapshot absent = OperationSnapshot.Read(fixture.Runtime);
                Fixtures.Require(absent.HasRuntime && absent.State == fixture.Runtime.State && absent.Stations.Count == 0
                    && absent.StationReadError == null, "未装载任务时从整机状态猜测了工位状态。");
                var nodes = new[] {
                    Fixtures.Node("first", null, Fixtures.Diagnostic("第一输入", Fixtures.Input(Fixtures.FirstInput))),
                    Fixtures.Node("second", null, Fixtures.Diagnostic("第二输入", Fixtures.Input(Fixtures.SecondInput)))
                };
                StationOperationStatus status = TaskStationOperationProjection.Read(Fixtures.Station(StationTaskState.Executing, nodes));
                var station = new StationOverviewData {
                    Id = status.StationId, Name = status.StationName, IndependentState = status.State,
                    CurrentStepId = status.StepId, CurrentStep = status.StepName, Detail = status.Description,
                    WaitItems = status.WaitItems, HasWaitInformation = status.HasWaitInformation,
                    StatusCapturedAtUtc = status.CapturedAtUtc,
                    WaitingInputName = OperationSnapshot.FindSingleWaitingInput(status.WaitItems, status.HasWaitInformation)
                };
                OperationSnapshot supplied = OperationSnapshot.Read(fixture.Runtime, () => new[] { station });
                Fixtures.Require(supplied.Stations.Count == 1 && supplied.Stations[0].IndependentState == StationOperationState.Waiting
                    && supplied.Stations[0].WaitItems.Count == 2 && supplied.Stations[0].WaitingInputName == null
                    && supplied.Stations[0].WaitItems.All(item => item.Actual == null && item.Quality == StationValueQuality.NotProvided),
                    "列表工位结构状态丢失了多等待，或把未采样值伪装成有效反馈。");
                var failure = new InvalidOperationException("状态源读取失败;id=工位");
                OperationSnapshot failed = OperationSnapshot.Read(fixture.Runtime, () => { throw failure; });
                Fixtures.Require(ReferenceEquals(failed.StationReadError, failure) && failed.Stations.Count == 0,
                    "状态读取失败丢失原异常，或保留了上次成功的工位状态。");
                OperationSnapshot unavailable = OperationSnapshot.Read(fixture.Runtime, () => null);
                Fixtures.Require(unavailable.Stations.Count == 0 && unavailable.StationReadError == null,
                    "任务来源撤销后仍显示上次工位或将未装载伪装成读取错误。");
            }
        }

        /// <summary>并行工位只列活动末端；缺失一支时保留其他支，交接等待不混入上次周期。</summary>
        internal static void ParallelStationProjection()
        {
            var root = Fixtures.Node("root", null, Fixtures.Diagnostic("父级等待", Fixtures.Input("不应重复的父项")));
            var first = Fixtures.Node("first", "root", Fixtures.Diagnostic("第一支", Fixtures.Input(Fixtures.FirstInput)));
            var second = Fixtures.Node("second", "root", Fixtures.Diagnostic("第二支", Fixtures.Input(Fixtures.SecondInput)));
            StationOperationStatus complete = TaskStationOperationProjection.Read(Fixtures.Station(StationTaskState.Executing,
                new[] { root, first, second }));
            Fixtures.Require(complete.WaitItems.Count == 2 && complete.HasWaitInformation && complete.StepId == null,
                "并行投影重复父节点，或把多个活动步骤选成唯一工步。");
            var missing = Fixtures.Node("missing", "root", null, "custom wait text");
            StationOperationStatus partial = TaskStationOperationProjection.Read(Fixtures.Station(StationTaskState.Executing,
                new[] { root, first, missing }));
            Fixtures.Require(!partial.HasWaitInformation && partial.WaitItems.Count == 1,
                "缺失一支时伪装成完整集合，或丢弃了已知支的证据。");
            string partialText = StationOperatorPresentation.DescribeWaitItems(partial.WaitItems, partial.HasWaitInformation, Fixtures.Text);
            Fixtures.Require(partialText.Contains(Fixtures.FirstInput) && partialText.Contains("部分等待诊断未提供"), "部分诊断提示不完整。");
            var branchItems = new[] {
                new StationWaitItem(StationWaitKind.Parallel, "parallel.children", StationObjectKind.Step,
                    "first", "第一支", null, null, StationValueQuality.NotProvided),
                new StationWaitItem(StationWaitKind.Parallel, "parallel.children", StationObjectKind.Step,
                    "second", "第二支", null, null, StationValueQuality.NotProvided)
            };
            var registeringParent = Fixtures.Node("root", null, new TaskStepDiagnostics("并行分支登记中",
                waitKind: StationWaitKind.Parallel, reasonCode: "parallel.children", waitItems: branchItems));
            StationOperationStatus registering = TaskStationOperationProjection.Read(Fixtures.Station(StationTaskState.Executing,
                new[] { registeringParent, first }));
            Fixtures.Require(!registering.HasWaitInformation && registering.StepId == null
                && registering.WaitItems.Count == 2 && registering.WaitItems.Any(item => item.ObjectId == "second"),
                "尚未登记的并行分支从投影消失，或第一支被误认为完整工位状态。");
            var finishedSecond = Fixtures.Node("second", "root", null, state: TaskNodeState.Completed);
            StationOperationStatus oneRemaining = TaskStationOperationProjection.Read(Fixtures.Station(StationTaskState.Executing,
                new[] { registeringParent, first, finishedSecond }));
            Fixtures.Require(oneRemaining.HasWaitInformation && oneRemaining.WaitItems.Count == 1
                && oneRemaining.WaitItems[0].ObjectId == Fixtures.FirstInput,
                "已经登记并完成的分支被重新显示为未登记等待。");
            StationOperationStatus handshake = TaskStationOperationProjection.Read(Fixtures.Station(StationTaskState.WaitingRequest,
                new[] { first, second }, Fixtures.Diagnostic("新周期交接", Fixtures.Input("本周期交接输入"))));
            Fixtures.Require(handshake.WaitItems.Count == 1 && handshake.WaitItems[0].ObjectId == "本周期交接输入",
                "交接等待混入了最近完成周期的旧节点。");
        }

        /// <summary>组合条件保留合法变量标识及未知、未读取质量；特殊显示名称不改变稳定引用。</summary>
        internal static void UnreadConditionReferences()
        {
            var device = new InMemoryTaskDevice(Fixtures.Catalog());
            var variables = device.ReadVariables();
            Fixtures.Require(variables.Single(value => value.Name == Fixtures.UnknownVariable).DisplayName == Fixtures.UnknownVariableDisplayName
                && variables.Single(value => value.Name == Fixtures.UnreadVariable).DisplayName == Fixtures.UnreadVariableDisplayName,
                "变量的特殊显示名称没有与合法稳定标识分别保存。");
            var all = new TaskCondition { Kind = TaskConditionKind.All, Conditions = new List<TaskCondition> {
                Fixtures.Compare(Fixtures.Variable(Fixtures.UnknownVariable), Fixtures.True()),
                Fixtures.Compare(Fixtures.Variable(Fixtures.UnreadVariable), Fixtures.True())
            } };
            bool decision;
            string reason;
            var observations = new List<TaskObservedValue>();
            bool known = TaskConditionEvaluator.TryEvaluate(all, device.Catalog, device.ReadVariables(), out decision, out reason, observations);
            Fixtures.Require(!known && observations.Any(value => value.ObjectId == Fixtures.UnknownVariable && value.Quality == StationValueQuality.Unknown)
                && observations.Any(value => value.ObjectId == Fixtures.UnreadVariable && value.Quality == StationValueQuality.NotProvided),
                "组合条件的未知或尚未读取变量被遗漏，或后续变量被伪装成已采样。");
            observations.Clear();
            known = TaskConditionEvaluator.TryEvaluate(Fixtures.Compare(Fixtures.True(), Fixtures.Variable(Fixtures.UnreadVariable)),
                device.Catalog, device.ReadVariables(), out decision, out reason, observations);
            Fixtures.Require(!known && observations.Any(value => value.ObjectId == Fixtures.UnreadVariable
                && value.ObjectKind == StationObjectKind.Variable && value.Quality == StationValueQuality.Unknown),
                "常量左侧遮蔽了右侧未知变量的稳定对象引用。");
            IReadOnlyList<TaskObservedValue> interlockValues = TaskNodeExecutor.DescribeInterlockWaits(
                new TaskInterlock { Condition = all },
                Fixtures.Compare(Fixtures.True(), Fixtures.Variable(Fixtures.UnreadVariable)), false);
            Fixtures.Require(interlockValues.Any(value => value.ObjectId == Fixtures.UnknownVariable)
                && interlockValues.Any(value => value.ObjectId == Fixtures.UnreadVariable)
                && interlockValues.All(value => value.Actual == null && value.Quality == StationValueQuality.NotProvided),
                "互锁条件没有列出完整变量引用，或把设备的整组结论伪装成逐项采样。");
        }
    }
}
