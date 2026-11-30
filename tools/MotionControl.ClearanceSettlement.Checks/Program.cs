using System;
using System.IO;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Runtime.Variables;
using MotionControl.Host.Wpf.Recovery;

namespace MotionControl.ClearanceSettlement.Checks
{
    internal static class Program
    {
        private static int Main()
        {
            try { ConfirmedEvidenceIsArchivedAndRestartCanPrepare(); Console.WriteLine("[通过] 清料结算完整保留历史证据"); return 0; }
            catch (Exception error) { Console.Error.WriteLine("[失败] " + error); return 1; }
        }

        private static void ConfirmedEvidenceIsArchivedAndRestartCanPrepare()
        {
            string root = Path.Combine(Path.GetTempPath(), "ClearanceSettlement_" + Guid.NewGuid().ToString("N"));
            try
            {
                var configuration = new MachineConfigurationStore(root);
                var store = new MachineRecoveryStore(configuration, "Machine01");
                Directory.CreateDirectory(configuration.GetMachineDirectory("Machine01"));
                store.Save(new MachineRecoveryDocument());
                store.MarkAutomaticRun();
                store.MarkClearanceStarted();
                store.MarkClearanceActionsObserved();
                store.MarkClearanceInspected("现场反馈和原资源已核查");
                bool refusedForeignMarker = false;
                try { store.ArchiveConfirmedClearance(false); }
                catch (InvalidOperationException) { refusedForeignMarker = true; }
                Check(refusedForeignMarker && store.HasClearanceEvidence() && store.HasUnfinishedAutomaticRun(),
                    "旧运行标记不匹配时错误放行清料证据。");
                store.ArchiveConfirmedClearance(true);
                Check(!store.HasClearanceEvidence() && !store.HasUnfinishedAutomaticRun(),
                    "现场已核查后活跃证据未结算。");
                string history = Path.Combine(configuration.GetMachineDirectory("Machine01"), "Runtime", "ControlledClearanceHistory");
                string[] archives = Directory.GetDirectories(history);
                Check(archives.Length == 1
                    && File.Exists(Path.Combine(archives[0], "AutomaticRun.pending"))
                    && File.Exists(Path.Combine(archives[0], "ControlledClearance.pending"))
                    && File.Exists(Path.Combine(archives[0], "ControlledClearance.actions-observed"))
                    && File.Exists(Path.Combine(archives[0], "ControlledClearance.settling"))
                    && File.Exists(Path.Combine(archives[0], "ControlledClearance.settled"))
                    && File.Exists(Path.Combine(archives[0], "RecoverySnapshot.before-clearance.json"))
                    && Directory.GetFiles(Path.Combine(archives[0], "ControlledClearanceInspections"), "*.json").Length == 1,
                    "旧运行、清料或现场核查证据未完整保留在历史目录。");
                var reopened = new MachineRecoveryCoordinator(new MachineRecoveryStore(configuration, "Machine01"),
                    new DeviceVariableStore(new DeviceVariableDefinition[0]), "Machine01");
                reopened.Load(out string warning);
                Check(string.IsNullOrWhiteSpace(reopened.RecoveryBlockReason),
                    "完整核查归档后重新打开仍被已结算的旧证据拦截：" + warning);
                store.MarkClearanceStarted();
                Check(store.HasClearanceEvidence(), "已结算设备不能开始下一次清料记录。");

                var interrupted = new MachineRecoveryStore(configuration, "Machine02");
                interrupted.MarkAutomaticRun();
                interrupted.MarkClearanceStarted();
                interrupted.MarkClearanceActionsObserved();
                interrupted.MarkClearanceInspected("核查完成");
                string runMarker = Path.Combine(configuration.GetMachineDirectory("Machine02"), "Runtime", "AutomaticRun.pending");
                using (new FileStream(runMarker, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    bool archiveFailed = false;
                    try { interrupted.ArchiveConfirmedClearance(true); }
                    catch (IOException) { archiveFailed = true; }
                    Check(archiveFailed && interrupted.HasClearanceEvidence(),
                        "归档中断时未保留活跃清料拦截证据。");
                }
                var incomplete = new MachineRecoveryCoordinator(interrupted,
                    new DeviceVariableStore(new DeviceVariableDefinition[0]), "Machine02");
                incomplete.Load(out warning);
                Check(!string.IsNullOrWhiteSpace(incomplete.RecoveryBlockReason),
                    "归档中断后重启错误放行自动准备。");
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        private static void Check(bool condition, string message)
        { if (!condition) throw new InvalidOperationException(message); }
    }
}
