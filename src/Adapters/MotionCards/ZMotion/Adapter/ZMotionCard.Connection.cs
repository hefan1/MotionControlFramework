using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.VendorApi.ZMotion.Native;

namespace MotionControl.Adapter.MotionCard.ZMotion
{
    /// <summary>正运动适配器中负责连接与断开的实现部分。</summary>
    public sealed partial class ZMotionCard
    {
        /// <summary>按显式连接模式连接控制器并读取控制器身份。</summary>
        public Task ConnectAsync(CancellationToken cancellationToken)
        {
            return Task.Run(() => Connect(cancellationToken), cancellationToken);
        }

        /// <summary>异步断开控制器连接并清除当前控制器信息。</summary>
        public Task DisconnectAsync(CancellationToken cancellationToken)
        {
            return Task.Run(() => Disconnect(cancellationToken), cancellationToken);
        }

        /// <summary>通过 ZAux_OpenEth 连接配置地址，核对连接模式、控制器身份和轴反馈。</summary>
        private void Connect(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            lock (_nativeLock)
            {
                if (_handle != IntPtr.Zero)
                {
                    if (_connectionCleanupPending)
                        throw new InvalidOperationException("正运动连接失败后的原句柄尚未释放，禁止重新连接，请重试安全断开。");
                    return;
                }

                IntPtr openedHandle = IntPtr.Zero;
                try
                {
                    CheckResult(
                        zmcaux.ZAux_OpenEth(_configuration.Address, out openedHandle),
                        "连接 ZDevelop 控制器",
                        null);
                    if (openedHandle == IntPtr.Zero)
                    {
                        throw new InvalidOperationException(
                            "正运动控制卡 '" + ControllerId + "' 连接成功码返回，但没有取得有效句柄。");
                    }

                    var type = new StringBuilder(256);
                    var version = new StringBuilder(256);
                    var controller = new StringBuilder(256);
                    CheckResult(
                        zmcaux.ZAux_GetControllerInfo(openedHandle, type, version, controller),
                        "读取控制器身份",
                        null);

                    var actualType = type.ToString().Trim();
                    if (string.IsNullOrWhiteSpace(actualType))
                    {
                        throw new InvalidOperationException("正运动控制卡 '" + ControllerId + "' 未返回控制器类型，不能接管。");
                    }

                    bool isSimulation = string.Equals(actualType, SimulationControllerType, StringComparison.OrdinalIgnoreCase);
                    if ((!_configuration.ConnectPhysicalController && !isSimulation)
                        || (_configuration.ConnectPhysicalController && actualType.IndexOf("Simu", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        throw new InvalidOperationException(
                            "正运动控制卡 '" + ControllerId + "' 的连接模式和控制器身份不匹配。实际类型：" + actualType + "。");
                    }

                    foreach (var axis in _axesByNumber.Values)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        int idle = 0;
                        int statusBits = 0;
                        int enabled = 0;
                        float velocity = 0;
                        float position = 0;
                        CheckResult(zmcaux.ZAux_Direct_GetIfIdle(openedHandle, axis.AxisNumber, ref idle), "接管前读取轴运动状态", axis.Name);
                        CheckResult(zmcaux.ZAux_Direct_GetMspeed(openedHandle, axis.AxisNumber, ref velocity), "接管前读取轴速度", axis.Name);
                        CheckResult(zmcaux.ZAux_Direct_GetMpos(openedHandle, axis.AxisNumber, ref position), "接管前读取轴反馈位置", axis.Name);
                        CheckResult(zmcaux.ZAux_Direct_GetAxisEnable(openedHandle, axis.AxisNumber, ref enabled), "接管前读取伺服状态", axis.Name);
                        CheckResult(zmcaux.ZAux_Direct_GetAxisStatus(openedHandle, axis.AxisNumber, ref statusBits), "接管前读取轴状态", axis.Name);
                        EnsureStoppedFeedback(axis.Name, idle, velocity);
                        EnsureFiniteMotionPositions(axis.Name, position, position);
                    }

                    ActualControllerType = actualType;
                    ActualControllerVersion = version.ToString().Trim();
                    ActualControllerId = controller.ToString().Trim();
                    _handle = openedHandle;
                    openedHandle = IntPtr.Zero;
                    _axisParametersApplied = false;
                    foreach (var axis in _axesByNumber.Values)
                    {
                        axis.ClearHomedState();
                    }
                }
                catch (DllNotFoundException error)
                {
                    CloseFailedConnection(openedHandle, error);
                    throw new InvalidOperationException(
                        "正运动原生库或其依赖项未找到。请按厂商 SDK 部署匹配当前进程位数的运行库。",
                        error);
                }
                catch (BadImageFormatException error)
                {
                    CloseFailedConnection(openedHandle, error);
                    throw new InvalidOperationException(
                        "正运动原生库位数与上位机进程不匹配，请核对 SDK DLL 与 Host 的 x86/x64 配置。",
                        error);
                }
                catch (Exception error)
                {
                    CloseFailedConnection(openedHandle, error);
                    throw;
                }
            }
        }

        /// <summary>确认所有已映射物理轴停稳后释放句柄，并清除控制器身份和轴回零状态。</summary>
        private void Disconnect(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            lock (_nativeLock)
            {
                if (_handle == IntPtr.Zero)
                {
                    return;
                }

                var handle = _handle;
                foreach (ZMotionAxis axis in _axesByNumber.Values)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    axis.EnsureMotionSettled();
                    int idle = 1;
                    CheckResult(
                        zmcaux.ZAux_Direct_GetIfIdle(handle, axis.AxisNumber, ref idle),
                        "断开前确认轴已停止",
                        axis.Name);
                    float velocity = 0;
                    CheckResult(
                        zmcaux.ZAux_Direct_GetMspeed(handle, axis.AxisNumber, ref velocity),
                        "断开前读取轴速度",
                        axis.Name);
                    EnsureStoppedFeedback(axis.Name, idle, velocity);
                }

                CheckResult(zmcaux.ZAux_Close(handle), "断开控制器", null);
                _handle = IntPtr.Zero;
                _connectionCleanupPending = false;
                _axisParametersApplied = false;
                ActualControllerType = null;
                ActualControllerVersion = null;
                ActualControllerId = null;
                foreach (var axis in _axesByNumber.Values)
                {
                    axis.ClearHomedState();
                }
            }
        }

        /// <summary>取得当前连接句柄；未连接时抛出带控制卡标识的异常。</summary>
        private IntPtr GetConnectedHandle()
        {
            if (_handle == IntPtr.Zero)
            {
                throw new InvalidOperationException("正运动控制卡 '" + ControllerId + "' 尚未连接。");
            }

            if (_connectionCleanupPending)
            {
                throw new InvalidOperationException("正运动连接失败后的原句柄尚未释放，禁止读写和运动，请先重试安全断开。");
            }

            return _handle;
        }

        /// <summary>标记连接失败后未释放的句柄，后续只允许安全断开重试。</summary>
        private void MarkConnectionCleanupPending(IntPtr handle)
        {
            _handle = handle;
            _connectionCleanupPending = true;
            _axisParametersApplied = false;
        }

        /// <summary>连接或身份校验失败时回收已打开句柄，并保留清理异常。</summary>
        private void CloseFailedConnection(IntPtr handle, Exception originalError)
        {
            if (handle == IntPtr.Zero)
            {
                return;
            }

            try
            {
                var closeResult = zmcaux.ZAux_Close(handle);
                if (closeResult != 0)
                {
                    throw new ZMotionApiException(ControllerId, "回收失败的连接句柄", null, closeResult);
                }
            }
            catch (Exception closeError)
            {
                MarkConnectionCleanupPending(handle);
                throw new AggregateException(
                    "正运动连接或身份核对失败，且回收连接句柄时也发生错误。",
                    originalError,
                    closeError);
            }
        }
    }
}
