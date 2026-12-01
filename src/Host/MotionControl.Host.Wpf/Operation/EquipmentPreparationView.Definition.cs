using System;
using System.Linq;
using System.Windows;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Contracts.Preparation;
using MotionControl.Framework.Runtime.Machine;

namespace MotionControl.Host.Wpf.Operation
{
    public partial class EquipmentPreparationView
    {
        private MachineRuntime _definitionRuntime;
        private Guid? _definitionSession;
        private MachineControlOwner _definitionOwner;
        private long _definitionVersion = -1;
        private string _definitionStationId;
        private PreparationDefinitionSummary _definitionSummary;
        private PreparationDefinitionSummary _displayedDefinitionSummary;
        private string _definitionError;

        /// <summary>只显示已安装准备项的静态定义；准备结果和当前反馈继续以 Runtime 快照为准。</summary>
        private void UpdatePreparationDefinition(MachineRuntime runtime, Guid? session, MachineControlOwner owner,
            long version, bool scopeTrusted, PreparationRow selected)
        {
            PreparationDefinitionExpander.Header = PageText("准备定义", "Preparation definition");
            PreparationAcceptanceHeadingText.Text = PageText("准备验收条件", "Preparation acceptance criteria");
            if (!scopeTrusted || selected == null)
            {
                _definitionRuntime = null;
                _definitionStationId = null;
                _definitionSummary = null;
                _definitionError = null;
                PreparationDefinitionExpander.Visibility = Visibility.Collapsed;
                return;
            }

            if (!ReferenceEquals(_definitionRuntime, runtime) || _definitionSession != session
                || _definitionOwner != owner || _definitionVersion != version
                || !string.Equals(_definitionStationId, selected.Id, StringComparison.Ordinal))
            {
                _definitionRuntime = null;
                _definitionSummary = null;
                _definitionError = null;
                try
                {
                    var summary = runtime.ReadPreparationItemDefinition(selected.Id, out long readVersion);
                    if (!ReferenceEquals(runtime, _runtime) || !runtime.IsConnectionSessionCurrent(session)
                        || runtime.ControlOwner != owner || readVersion != version
                        || runtime.PreparationConfigurationVersion != version
                        || owner == MachineControlOwner.TaskEngine
                            && _hasPublishedTaskSession?.Invoke(runtime, session) != true
                        || !ReferenceEquals(selected, CurrentPreparationSelection()))
                        throw new InvalidOperationException(PageText("准备配置已变化，请重新选择。",
                            "Preparation configuration changed; select again."));
                    _definitionRuntime = runtime;
                    _definitionSession = session;
                    _definitionOwner = owner;
                    _definitionVersion = version;
                    _definitionStationId = selected.Id;
                    _definitionSummary = summary;
                }
                catch (Exception error)
                {
                    _definitionError = error.GetBaseException().Message;
                }
            }

            PreparationDefinitionExpander.Visibility = Visibility.Visible;
            bool hasSummary = _definitionSummary != null;
            PreparationTaskText.Visibility = hasSummary && !string.IsNullOrWhiteSpace(_definitionSummary.TaskName)
                ? Visibility.Visible : Visibility.Collapsed;
            PreparationTaskText.Text = hasSummary
                ? PageText("准备任务：", "Preparation task: ") + _definitionSummary.TaskName : string.Empty;
            PreparationRelatedStationsText.Visibility = hasSummary ? Visibility.Visible : Visibility.Collapsed;
            PreparationRelatedStationsText.Text = !hasSummary ? string.Empty
                : PageText("关联工位（仅用于定位）：", "Related stations (navigation only): ")
                    + (_definitionSummary.RelatedStations.Count == 0
                        ? PageText("未配置", "Not configured")
                        : string.Join("、", _definitionSummary.RelatedStations));
            PreparationAcceptanceHeadingText.Visibility = hasSummary
                && _definitionSummary.AcceptanceConditions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!ReferenceEquals(_displayedDefinitionSummary, _definitionSummary))
            {
                PreparationAcceptanceList.ItemsSource = hasSummary
                    ? _definitionSummary.AcceptanceConditions.Select(value => "• " + value).ToArray() : null;
                _displayedDefinitionSummary = _definitionSummary;
            }
            PreparationDefinitionNoteText.Text = _definitionError != null
                ? PageText("准备定义读取失败：", "Unable to read preparation definition: ") + _definitionError
                : !hasSummary
                    ? PageText("该准备项未提供定义摘要；请核对设备项目。",
                        "This preparation item does not provide a definition summary. Check the equipment project.")
                    : PageText("以上是工程验收目标，不是当前实测结果；当前动作和准备结果见上方。",
                        "These are configured targets, not live measurements. See the current action and result above.");
        }
    }
}
