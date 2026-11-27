using System;

namespace MotionControl.Framework.Runtime.Identity
{
    /// <summary>无设备运行时的配置页使用同一身份服务核验人工操作。</summary>
    public static class OperatorPermissionCheck
    {
        /// <summary>捕获具有指定权限的当前会话。</summary>
        public static long Capture(LocalIdentityService identity, IdentityPermission permission)
        {
            IdentitySession session = identity == null ? null : identity.CurrentSession;
            if (session == null || !identity.IsCurrent(session.Version, permission))
                throw new InvalidOperationException("当前用户没有此操作权限，请先登录。");
            return session.Version;
        }

        /// <summary>保存前检查身份和权限未变化。</summary>
        public static void Ensure(LocalIdentityService identity, long version, IdentityPermission permission)
        {
            if (identity == null || !identity.IsCurrent(version, permission))
                throw new InvalidOperationException("操作身份或权限已变化，请重新确认后再操作。");
        }
    }
}
