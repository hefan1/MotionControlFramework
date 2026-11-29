using System;
using System.IO;
using MotionControl.Framework.Runtime.Identity;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>只为隔离的内部检查创建个人账号，不读取或修改正式用户。</summary>
    internal static class TestIdentity
    {
        /// <summary>创建并登录独立工程师，用于验证授权后的正常路径。</summary>
        internal static LocalIdentityService Engineer()
        {
            var identity = new LocalIdentityService(Path.Combine(Path.GetTempPath(), "motion-ui-test-users-" + Guid.NewGuid().ToString("N")));
            identity.Setup("test-admin", "test-password", "test-recovery");
            identity.Login("test-admin", "test-password");
            identity.CreateUser("test-engineer", "test-password", IdentityRole.Engineer);
            identity.Login("test-engineer", "test-password");
            return identity;
        }
    }
}
