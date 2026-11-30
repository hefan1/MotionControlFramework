using System;
using MotionControl.Framework.Runtime.Identity;

namespace MotionControl.Framework.Runtime.Machine
{
    /// <summary>人工操作会话的明确注入与二次核验；设备自动流程不依赖界面登录状态。</summary>
    public sealed partial class MachineRuntime
    {
        /// <summary>Host 注入的本机身份服务；未注入时人工操作保守拒绝。</summary>
        public LocalIdentityService OperatorIdentity { get; set; }

        /// <summary>捕获当前人工操作身份；排队或等待后仍需调用 EnsureOperatorPermission。</summary>
        public long CaptureOperatorPermission(IdentityPermission permission)
        {
            LocalIdentityService identity = OperatorIdentity;
            IdentitySession session = identity == null ? null : identity.CurrentSession;
            if (session == null || !identity.IsCurrent(session.Version, permission))
                throw new InvalidOperationException("当前用户没有此操作权限，请登录具有相应权限的账号。");
            return session.Version;
        }

        /// <summary>实际下发前核查原会话和权限，身份变化时不执行尚未下发的操作。</summary>
        public void EnsureOperatorPermission(long version, IdentityPermission permission)
        {
            LocalIdentityService identity = OperatorIdentity;
            if (identity == null || !identity.IsCurrent(version, permission))
                throw new InvalidOperationException("操作身份或权限已变化，请重新确认后再操作。");
        }

        /// <summary>身份核查与短时内存许可发布作为同一个操作，不可在回调中等待设备。</summary>
        public void ExecuteOperatorIfCurrent(long version, IdentityPermission permission, Action publish)
        {
            LocalIdentityService identity = OperatorIdentity;
            if (identity == null) throw new InvalidOperationException("身份服务不可用，未发放操作许可。");
            identity.ExecuteIfCurrent(version, permission, publish);
        }
    }
}
