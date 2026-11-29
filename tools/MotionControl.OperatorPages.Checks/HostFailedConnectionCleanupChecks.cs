using System;
using System.IO;
using System.Reflection;
using System.Threading;
using MotionControl.Adapter.MotionCard.ZMotion;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Wpf.Configuration;
using MotionControl.Host.Wpf;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>离线检查连接清理失败后的 Host 会话门禁，不连接 SDK 或控制器。</summary>
    internal static class HostFailedConnectionCleanupChecks
    {
        /// <summary>验证取消清理保留原卡、指示对象不暴露运动，并可重试断开。</summary>
        internal static void Run()
        {
            string root = Path.Combine(Path.GetTempPath(), "motion-cleanup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var connection = new ZMotionAxisMappingCardConnection(new MachineConfigurationStore(root), "Machine01");
                var card = new ZMotionCard("Original", new ZMotionCardConfiguration(),
                    new ZMotionAxisConfiguration[0], new ZMotionIoPointConfiguration[0],
                    new ZMotionIoPointConfiguration[0]);
                MethodInfo retain = typeof(ZMotionAxisMappingCardConnection).GetMethod("RetainPendingCleanup",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                if (retain == null) throw new InvalidOperationException("找不到待清理会话入口。");
                MethodInfo markPending = typeof(ZMotionCard).GetMethod("MarkConnectionCleanupPending",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                MethodInfo getHandle = typeof(ZMotionCard).GetMethod("GetConnectedHandle",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                if (markPending == null || getHandle == null) throw new InvalidOperationException("找不到 SDK 句柄保护入口。");
                markPending.Invoke(card, new object[] { new IntPtr(1) });
                if (card.IsConnected || !card.HasPendingConnectionCleanup) throw new InvalidOperationException("原始句柄状态未正确标为待清理。");
                try
                {
                    getHandle.Invoke(card, null);
                    throw new InvalidOperationException("待清理句柄错误地允许 SDK 读写。");
                }
                catch (TargetInvocationException error)
                {
                    if (!(error.InnerException is InvalidOperationException)
                        || !error.InnerException.Message.Contains("禁止读写和运动")) throw;
                }
                try
                {
                    card.ConnectAsync(CancellationToken.None).GetAwaiter().GetResult();
                    throw new InvalidOperationException("待清理句柄错误地允许重新连接。");
                }
                catch (InvalidOperationException error) when (error.Message.Contains("禁止重新连接")) { }
                retain.Invoke(connection, new object[] { card });
                if (connection.IsConnected || connection.ConnectedLogicalIo != null
                    || connection.ConnectedMotionCard != null || !connection.HasPendingCleanup)
                    throw new InvalidOperationException("待清理会话暴露了原卡运动或 IO，或者没有保留 Host 门禁。");

                var app = (App)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(App));
                FieldInfo connectionField = typeof(App).GetField("_cardConnection", BindingFlags.Instance | BindingFlags.NonPublic);
                MethodInfo pendingCheck = typeof(App).GetMethod("HasPendingMotionCardCleanup", BindingFlags.Instance | BindingFlags.NonPublic);
                MethodInfo taskGate = typeof(App).GetMethod("GetTaskApplyBlockedReason", BindingFlags.Instance | BindingFlags.NonPublic);
                MethodInfo projectGate = typeof(App).GetMethod("ReadEquipmentProjectApplyBlockedReason", BindingFlags.Instance | BindingFlags.NonPublic);
                if (connectionField == null || pendingCheck == null || taskGate == null || projectGate == null)
                    throw new InvalidOperationException("找不到 Host 会话及配置门禁。");
                connectionField.SetValue(app, connection);
                if (!(bool)pendingCheck.Invoke(app, null)
                    || !((string)taskGate.Invoke(app, null)).Contains("清理尚未确认")
                    || !((string)projectGate.Invoke(app, new object[] { false })).Contains("清理尚未确认"))
                    throw new InvalidOperationException("待清理会话没有阻止任务或设备工程应用。");

                var axisPage = new AxisMappingConfigurationView(new MachineConfigurationStore(root), "Machine01", connection);
                var ioPage = new IoMappingConfigurationView(new MachineConfigurationStore(root), "Machine01", connection);
                FieldInfo axisPageField = typeof(App).GetField("_axisMappingPage", BindingFlags.Instance | BindingFlags.NonPublic);
                FieldInfo ioPageField = typeof(App).GetField("_ioMappingPage", BindingFlags.Instance | BindingFlags.NonPublic);
                MethodInfo accessUpdate = typeof(App).GetMethod("UpdateHardwareConfigurationAccess", BindingFlags.Instance | BindingFlags.NonPublic);
                if (axisPageField == null || ioPageField == null || accessUpdate == null)
                    throw new InvalidOperationException("找不到硬件配置访问门禁。");
                axisPageField.SetValue(app, axisPage);
                ioPageField.SetValue(app, ioPage);
                accessUpdate.Invoke(app, null);
                if (((System.Windows.Controls.Button)axisPage.FindName("SaveConfigurationButton")).IsEnabled || ioPage.IsEnabled)
                    throw new InvalidOperationException("待清理时轴或 IO 配置入口仍可用。");

                using (var canceled = new CancellationTokenSource())
                {
                    canceled.Cancel();
                    try
                    {
                        connection.DisconnectAsync(canceled.Token).GetAwaiter().GetResult();
                        throw new InvalidOperationException("取消的清理错误地返回成功。");
                    }
                    catch (OperationCanceledException) { }
                }

                if (!connection.HasPendingCleanup || !card.HasPendingConnectionCleanup || card.IsConnected)
                    throw new InvalidOperationException("取消断开后丢失了待清理会话或原始句柄。");
                var disconnectedCard = new ZMotionCard("Original", new ZMotionCardConfiguration(),
                    new ZMotionAxisConfiguration[0], new ZMotionIoPointConfiguration[0],
                    new ZMotionIoPointConfiguration[0]);

                retain.Invoke(connection, new object[] { disconnectedCard });
                connection.DisconnectAsync(CancellationToken.None).GetAwaiter().GetResult();
                if (connection.HasPendingCleanup || connection.ConnectedMotionCard != null || connection.IsConnected)
                    throw new InvalidOperationException("成功断开后没有清除待清理状态。");

                accessUpdate.Invoke(app, null);
                if (!ioPage.IsEnabled)
                    throw new InvalidOperationException("原会话清理后 IO 配置仍不可用。");
                retain.Invoke(connection, new object[] { disconnectedCard });
                try
                {
                    connection.ConnectAsync(new MotionCardSettingsDocument(), CancellationToken.None).GetAwaiter().GetResult();
                    throw new InvalidOperationException("无效的后续连接配置被接受。");
                }
                catch (NotSupportedException) { }
                if (connection.HasPendingCleanup || connection.ConnectedMotionCard != null)
                    throw new InvalidOperationException("重试连接前没有先清理原会话。");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }
    }
}