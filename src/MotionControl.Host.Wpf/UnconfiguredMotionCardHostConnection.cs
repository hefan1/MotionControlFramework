using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.IO;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Wpf.Configuration;

namespace MotionControl.Host.Wpf
{
    /// <summary>显式打开未选卡的工程时提供离线状态；读取旧映射不会创建任何厂商适配器。</summary>
    internal sealed class UnconfiguredMotionCardHostConnection : IMotionCardHostConnection
    {
        /// <summary>人工连接或读回请求返回的处理提示。</summary>
        internal const string ConfigurationRequired = "控制器尚未配置，请在设备工程页选择并应用控制器配置。";

        /// <summary>选卡前没有可用于连接的卡型。</summary>
        public IReadOnlyList<MotionCardSelectionOption> SupportedMotionCards => Array.Empty<MotionCardSelectionOption>();
        /// <summary>未与任何控制器建立连接。</summary>
        public bool IsConnected => false;
        /// <summary>未连接时没有控制器型号读回。</summary>
        public string ActualControllerType => string.Empty;
        /// <summary>未连接时没有控制器版本读回。</summary>
        public string ActualControllerVersion => string.Empty;
        /// <summary>未创建运动卡实例。</summary>
        public IMotionCard ConnectedMotionCard => null;
        /// <summary>未创建可读写的逻辑 IO。</summary>
        public ILogicalIo ConnectedLogicalIo => null;
        /// <summary>没有可用于运行的轴映射。</summary>
        public IReadOnlyList<AxisHardwareDefinition> AxisHardwareDefinitions => Array.Empty<AxisHardwareDefinition>();
        /// <summary>没有可用于运行的数字输入映射。</summary>
        public IReadOnlyList<DigitalIoHardwareDefinition> DigitalInputs => Array.Empty<DigitalIoHardwareDefinition>();
        /// <summary>没有可用于运行的数字输出映射。</summary>
        public IReadOnlyList<DigitalIoHardwareDefinition> DigitalOutputs => Array.Empty<DigitalIoHardwareDefinition>();

        /// <summary>拒绝用旧卡型隐式建立连接，提示人员明确选择控制器。</summary>
        public Task ConnectAsync(MotionCardSettingsDocument settings, CancellationToken cancellationToken)
            => Task.FromException(new InvalidOperationException(ConfigurationRequired));

        /// <summary>没有已建立的连接需要收尾。</summary>
        public Task DisconnectAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        /// <summary>重新连接同样要求工程先保存控制器选择。</summary>
        public Task ReconnectAsync(MotionCardSettingsDocument settings, CancellationToken cancellationToken)
            => ConnectAsync(settings, cancellationToken);

        /// <summary>未连接时拒绝读取控制器参数。</summary>
        public Task<AxisMappingCardParameters> ReadAxisParametersAsync(int axisNumber, CancellationToken cancellationToken)
            => Task.FromException<AxisMappingCardParameters>(new InvalidOperationException(ConfigurationRequired));

        /// <summary>未声明控制器适配器时没有可确认的回零模式。</summary>
        public IReadOnlyList<AxisHomeModeOption> GetSupportedHomeModes(MotionCardSelectionOption motionCard, int axisNumber)
            => Array.Empty<AxisHomeModeOption>();
    }
}
