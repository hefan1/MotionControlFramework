using System;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Wpf.Configuration;

namespace MotionControl.Host.Wpf
{
    /// <summary>人工连接入口：持有连接门后、接触控制器前复核原身份。</summary>
    public interface IOperatorCheckedControllerConnection
    {
        /// <summary>先等待工程和连接门，再调用原会话校验，然后连接控制器。</summary>
        Task ConnectAsync(MotionCardSettingsDocument settings, Action checkOperator, CancellationToken cancellationToken);
    }
}
