using MotionControl.TaskEngine.Wpf.Editing;

namespace MotionControl.Host.Wpf
{
    public partial class MainWindow
    {
        /// <summary>复用工位配置的完整任务草稿、权限及应用事务；导航不写配置或启动任务。</summary>
        internal void ShowSharedMechanismConfiguration(string mechanismId)
        {
            ShowConfigurationPage("工位配置");
            (_taskConfigurationPage as TaskConfigurationView)?.FocusSharedMechanismConfiguration(mechanismId);
        }

        internal void ShowSharedMechanismFeedback(string page, string name)
        {
            if (page == "设备准备") { ShowEquipmentPreparation(); return; }
            if (page == "轴手动") { OpenTaskReference(page, name); return; }
            OperationNavigationRequested(this, new Operation.OperatorNavigationEventArgs(page, ioPointName: name));
        }
    }
}
