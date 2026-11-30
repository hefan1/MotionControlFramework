using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.IO;
using MotionControl.Framework.Contracts.Variables;

namespace MotionControl.Framework.Runtime.Materials
{
    public enum MaterialPositionCondition { Unknown, Empty, Occupied, Conflict }

    /// <summary>一次变量与逻辑输入观察；不缓存为重启后的现场事实。</summary>
    public sealed class MaterialPositionObservation
    {
        public string PositionId { get; }
        public string Name { get; }
        public bool? OccupiedVariable { get; }
        public bool? EmptyInput { get; }
        public MaterialPositionCondition Condition { get; }
        public string Issue { get; }

        internal MaterialPositionObservation(MaterialPositionDefinition position, bool? occupied,
            bool? emptyInput, MaterialPositionCondition condition, string issue)
        {
            PositionId = position.Id;
            Name = position.Name;
            OccupiedVariable = occupied;
            EmptyInput = emptyInput;
            Condition = condition;
            Issue = issue;
        }
    }

    /// <summary>
    /// 用当前变量和真实逻辑 DI 观察占料。没有 DI 或读取失败只能报告未知；
    /// 动作入口必须在自身连接、权限及互锁门禁中重新调用，不能沿用页面上的旧观察。
    /// </summary>
    public static class MaterialPositionObserver
    {
        public static async Task<MaterialPositionObservation> ObserveAsync(MaterialPositionDefinition position,
            IDeviceVariableStore variables, ILogicalIo io, CancellationToken cancellationToken)
        {
            if (position == null) throw new ArgumentNullException(nameof(position));
            if (variables == null) throw new ArgumentNullException(nameof(variables));
            cancellationToken.ThrowIfCancellationRequested();
            bool? occupied = null;
            string variableIssue = null;
            try
            {
                var matches = variables.GetSnapshot().Where(item => item != null
                    && string.Equals(item.Name, position.OccupiedVariableName, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matches.Count != 1 || !string.Equals(matches[0].DataType, "Boolean", StringComparison.OrdinalIgnoreCase)
                    || !matches[0].HasValue || !bool.TryParse(matches[0].CurrentValue, out bool value))
                    variableIssue = "占料变量不存在、重复或当前值未知：" + position.OccupiedVariableName;
                else occupied = value;
            }
            catch (Exception error)
            {
                variableIssue = "占料变量读取失败：" + error.Message;
            }
            if (string.IsNullOrWhiteSpace(position.EmptyInputName) || !position.EmptyInputExpected.HasValue)
                return Unknown(position, occupied, null, variableIssue ?? "未配置可确认无料的逻辑输入，需按设备工艺人工核查。");
            if (io == null) return Unknown(position, occupied, null, "逻辑输入读取入口不可用。");
            bool empty;
            try
            {
                bool input = await io.ReadInputAsync(position.EmptyInputName, cancellationToken).ConfigureAwait(false);
                empty = input == position.EmptyInputExpected.Value;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                return Unknown(position, occupied, null, "无料输入读取失败：" + position.EmptyInputName + "；" + error.Message);
            }
            if (!occupied.HasValue)
                return Unknown(position, null, empty, variableIssue);
            if (occupied.Value == empty)
                return new MaterialPositionObservation(position, occupied, empty, MaterialPositionCondition.Conflict,
                    "占料变量与无料输入反馈冲突，请核查机构和接线。");
            return new MaterialPositionObservation(position, occupied, empty,
                empty ? MaterialPositionCondition.Empty : MaterialPositionCondition.Occupied, null);
        }

        /// <summary>供动作入口在本次命令门禁内重新读取；未知、冲突或占料均拒绝。</summary>
        public static async Task RequireEmptyForActionAsync(MaterialPositionDefinition position,
            IDeviceVariableStore variables, ILogicalIo io, CancellationToken cancellationToken)
        {
            MaterialPositionObservation observation = await ObserveAsync(position, variables, io, cancellationToken)
                .ConfigureAwait(false);
            if (observation.Condition != MaterialPositionCondition.Empty)
                throw new InvalidOperationException("物料位置 " + observation.Name + " 未确认无料："
                    + (observation.Issue ?? "当前反馈显示仍有料。"));
        }

        private static MaterialPositionObservation Unknown(MaterialPositionDefinition position,
            bool? occupied, bool? emptyInput, string issue)
        {
            return new MaterialPositionObservation(position, occupied, emptyInput, MaterialPositionCondition.Unknown, issue);
        }
    }
}
