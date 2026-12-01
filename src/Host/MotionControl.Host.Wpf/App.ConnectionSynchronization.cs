using System;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.IO;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Runtime.Machine;

namespace MotionControl.Host.Wpf
{
    public partial class App
    {
        /// <summary>仅串行化 Host 运行时同步，不持有控制卡连接或工程应用门。</summary>
        private readonly SemaphoreSlim _connectionSynchronizationGate = new SemaphoreSlim(1, 1);
        /// <summary>最近完整发布运行时的 Host 连接对象。</summary>
        private IMotionCardHostConnection _synchronizedConnection;
        /// <summary>已发布运行时对应的实际卡对象，重连换卡后不能复用。</summary>
        private IMotionCard _synchronizedCard;
        /// <summary>已发布运行时对应的逻辑 IO 对象，映射上下文变化后不能复用。</summary>
        private ILogicalIo _synchronizedLogicalIo;
        /// <summary>已完整发布到设备页与任务入口的运行时。</summary>
        private MachineRuntime _synchronizedRuntime;
        /// <summary>发布时的运行时连接会话，不能仅凭同一卡引用判断会话未变化。</summary>
        private Guid? _synchronizedRuntimeSession;

        /// <summary>合并同连接通知并拒绝过期排队通知，避免页面首次加载重建正在使用的运行时。</summary>
        private async Task SynchronizeCardConnectionAsync()
        {
            if (_mainWindow == null || _cardConnection == null || _exitingApplication) return;
            IMotionCardHostConnection connection = _cardConnection;
            bool connected = connection.IsConnected;
            IMotionCard card = connection.ConnectedMotionCard;
            ILogicalIo logicalIo = connection.ConnectedLogicalIo;
            await _connectionSynchronizationGate.WaitAsync();
            try
            {
                if (!IsCurrentConnectionNotification(connection, connected, card, logicalIo)) return;
                try { await FinishPendingRuntimeCleanupsAsync(); }
                catch (Exception error)
                {
                    RecordRuntimeCleanupFailure(error);
                    return;
                }
                if (!IsCurrentConnectionNotification(connection, connected, card, logicalIo)) return;
                if (HasSynchronizedRuntimeConnection(connection, card, logicalIo)) return;
                await SynchronizeCardConnectionCoreAsync();
            }
            finally { _connectionSynchronizationGate.Release(); }
        }

        /// <summary>等待期间断开、重连或换连接对象后，旧通知不得清理或重建新的上下文。</summary>
        private bool IsCurrentConnectionNotification(IMotionCardHostConnection connection, bool connected, IMotionCard card, ILogicalIo logicalIo)
        {
            return !_exitingApplication && ReferenceEquals(connection, _cardConnection) && connection.IsConnected == connected
                && ReferenceEquals(card, connection.ConnectedMotionCard) && ReferenceEquals(logicalIo, connection.ConnectedLogicalIo);
        }

        /// <summary>只有连接、卡、逻辑 IO、运行时及有效会话全部相同，重复通知才可直接结束。</summary>
        private bool HasSynchronizedRuntimeConnection(IMotionCardHostConnection connection, IMotionCard card, ILogicalIo logicalIo)
        {
            return connection.IsConnected && _machineRuntime != null
                && ReferenceEquals(_synchronizedConnection, connection) && ReferenceEquals(_synchronizedCard, card)
                && ReferenceEquals(_synchronizedLogicalIo, logicalIo) && ReferenceEquals(_synchronizedRuntime, _machineRuntime)
                && _machineRuntime.IsConnectionSessionCurrent(_synchronizedRuntimeSession);
        }

        /// <summary>设备页和任务入口全部发布成功后才记住身份；中途失败不得视为同步完成。</summary>
        private void RememberSynchronizedRuntimeConnection(IMotionCardHostConnection connection, IMotionCard card, ILogicalIo logicalIo, MachineRuntime runtime)
        {
            _synchronizedConnection = connection;
            _synchronizedCard = card;
            _synchronizedLogicalIo = logicalIo;
            _synchronizedRuntime = runtime;
            _synchronizedRuntimeSession = runtime.ConnectionSessionId;
        }

        /// <summary>断连或初始化失败时清除已发布身份，后续有效连接必须重新完成装配。</summary>
        private void ClearSynchronizedRuntimeConnection()
        {
            _synchronizedConnection = null;
            _synchronizedCard = null;
            _synchronizedLogicalIo = null;
            _synchronizedRuntime = null;
            _synchronizedRuntimeSession = null;
        }
    }
}
