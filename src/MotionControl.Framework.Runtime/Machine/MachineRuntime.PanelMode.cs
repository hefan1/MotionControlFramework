using System;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Runtime.Identity;

namespace MotionControl.Framework.Runtime.Machine
{
    /// <summary>当前设备实际可确认的手自动模式。</summary>
    public enum PanelMode { Unconfigured, Unknown, Manual, Auto }

    public sealed partial class MachineRuntime
    {
        private string _panelModeSource = "none";
        private string _panelStartSource = "both";
        private PanelMode _panelMode = PanelMode.Unconfigured;

        /// <summary>模式只表示当前控制器会话已确认的值，不代表设备已准备或允许启动。</summary>
        public PanelMode PanelMode
        {
            get
            {
                bool connected = IsConnectionSessionCurrent(ConnectionSessionId);
                lock (_controlInputLock) return _panelModeSource == "none" ? PanelMode.Unconfigured : connected ? _panelMode : PanelMode.Unknown;
            }
        }
        public string PanelModeSource { get { lock (_controlInputLock) return _panelModeSource; } }
        public string PanelStartSource { get { lock (_controlInputLock) return _panelStartSource; } }

        private void ResetPanelModeForNewSession()
        {
            lock (_controlInputLock) _panelMode = _panelModeSource == "none" ? PanelMode.Unconfigured : PanelMode.Unknown;
        }

        /// <summary>仅由设备安全配置装载或保存时调用；新配置必须重新选择模式。</summary>
        public void ConfigurePanelMode(string source, string startSource)
        {
            source = (source ?? "none").Trim().ToLowerInvariant();
            startSource = (startSource ?? "both").Trim().ToLowerInvariant();
            if (source != "none" && source != "screen" && source != "selector") source = "invalid";
            if (startSource != "both" && startSource != "field") startSource = "invalid";
            lock (_controlInputLock)
            {
                if (_panelModeSource != source || _panelStartSource != startSource)
                {
                    _panelModeSource = source;
                    _panelStartSource = startSource;
                    _panelMode = source == "none" ? PanelMode.Unconfigured : PanelMode.Unknown;
                }
            }
        }

        /// <summary>获取自动启动前的模式及来源原因；正式启动仍须在发令前核对。</summary>
        public string GetPanelStartModeIssue(bool fromScreen)
        {
            if (!IsConnectionSessionCurrent(ConnectionSessionId)) return "控制器连接或模式反馈未确认。";
            bool taskOwner = ControlOwner == MachineControlOwner.TaskEngine;
            lock (_controlInputLock)
            {
                if (_panelStartSource == "invalid") return "启动来源配置无效。";
                if (_panelModeSource == "selector") return "实体旋钮反馈及切换保护未接入。";
                if (_panelModeSource != "screen" && _panelModeSource != "none") return "手自动来源配置无效。";
                if (_panelModeSource == "screen" && _panelMode == PanelMode.Unknown) return "请先选择手动或自动模式。";
                if (_panelModeSource == "screen" && _panelMode != PanelMode.Auto) return "切到自动后可以启动。";
                if (_panelStartSource == "field" && string.IsNullOrWhiteSpace(_startInputName)) return "仅机台启动时必须配置现场启动按钮。";
                if (_panelStartSource == "field" && _controlInputIo == null) return "现场启动输入读取不可用。";
                if (_panelStartSource == "field" && taskOwner) return "任务入口的机台启动按钮尚未接入。";
                if (fromScreen && _panelStartSource == "field") return "请按机台启动按钮。";
                // 旧工程未配置模式时沿用原有联锁准入，界面仍明确显示未配置。
                return null;
            }
        }

        /// <summary>调试任务沿用手动模式，旧工程仍使用原有准入。</summary>
        public string GetPanelDebugModeIssue()
        {
            lock (_controlInputLock)
            {
                if (_panelModeSource == "none") return null;
                if (_panelModeSource == "selector") return "实体旋钮反馈及切换保护未接入。";
                if (_panelModeSource != "screen") return "手自动来源配置无效。";
                return _panelMode == PanelMode.Manual ? null : "请先切到手动模式再调试。";
            }
        }

        /// <summary>设备准备可在手动或自动模式执行，但不能采用未知模式反馈。</summary>
        public string GetPanelPreparationModeIssue()
        {
            if (!IsConnectionSessionCurrent(ConnectionSessionId)) return "控制器连接或模式反馈未确认。";
            lock (_controlInputLock)
            {
                if (_panelModeSource == "none") return null;
                if (_panelModeSource == "selector") return "实体旋钮反馈及切换保护未接入。";
                if (_panelModeSource != "screen") return "手自动来源配置无效。";
                return _panelMode == PanelMode.Manual || _panelMode == PanelMode.Auto ? null : "请先选择手动或自动模式。";
            }
        }

        /// <summary>屏幕切换只更新模式；命令锁内核实人员、连接、停稳及急停，不产生运动。</summary>
        public async Task SelectPanelModeAsync(PanelMode mode, long identityVersion, CancellationToken token)
        {
            if (mode != PanelMode.Manual && mode != PanelMode.Auto) throw new ArgumentOutOfRangeException(nameof(mode));
            Guid? session = ConnectionSessionId;
            long stopGeneration = CaptureProductionStartGeneration();
            await _commandLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                EnsureOperatorPermission(identityVersion, IdentityPermission.Run);
                EnsureConnectionSessionCurrent(session, "切换手自动模式");
                lock (_controlInputLock)
                    if (_panelModeSource != "screen") throw new InvalidOperationException(_panelModeSource == "selector" ? "设备由实体旋钮决定模式，屏幕不能切换。" : "未配置屏幕手自动切换。显示当前实际状态。 ");
                if (State == MachineRunState.Running || State == MachineRunState.Pausing || State == MachineRunState.Paused || IsPreparing || IsClearing)
                    throw new InvalidOperationException("当前仍有运行或可继续工序，请先停止并核查。");
                EnsureStopFeedbackReadSettled();
                EnsureNoManualOperationsInProgress("切换手自动模式");
                if (_flowScheduler.IsRunning || !_flowScheduler.IsSettlementConfirmed)
                    throw new InvalidOperationException("工位动作尚未确认收尾。");
                if (!IsEmergencyStopMonitoringConfigured() || await UpdateEmergencyStopAlarmAsync(token).ConfigureAwait(false) || _alarmService.HasLatchedStopAlarm)
                    throw new InvalidOperationException("急停或停机报警未恢复并复位。");
                foreach (var axis in _motionCards.Axes)
                {
                    EnsureConnectionSessionCurrent(session, "读取切换模式前轴状态");
                    var status = await axis.ReadStatusAsync(token).ConfigureAwait(false);
                    if (!AxisStopFeedback.IsConfirmedStopped(status)) throw new InvalidOperationException("轴停稳未确认：" + axis.Name + "。");
                }
                EnsureConnectionSessionCurrent(session, "切换手自动模式");
                EnsureOperatorPermission(identityVersion, IdentityPermission.Run);
                ExecuteOperatorIfCurrent(identityVersion, IdentityPermission.Run, () => ExecuteProductionStartIfCurrent(stopGeneration, () =>
                {
                    lock (_controlInputLock)
                    {
                        if (_panelModeSource != "screen") throw new InvalidOperationException("模式来源已变化，请重新操作。");
                        _panelMode = mode;
                    }
                }));
            }
            finally { _commandLock.Release(); }
        }
    }
}
