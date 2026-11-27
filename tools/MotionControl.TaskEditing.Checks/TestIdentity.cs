using System;
using System.IO;
using MotionControl.Framework.Runtime.Identity;

namespace MotionControl.TaskEditing.Checks
{
    /// <summary>测试专用隔离用户，不访问正式本机账号。</summary>
    internal static class TestIdentity
    {
        /// <summary>创建并登录具备配置权限的独立工程师。</summary>
        internal static LocalIdentityService Engineer()
        {
            var identity = new LocalIdentityService(Path.Combine(Path.GetTempPath(), "motion-task-test-users-" + Guid.NewGuid().ToString("N")));
            identity.Setup("test-admin", "test-password", "test-recovery");
            identity.Login("test-admin", "test-password");
            identity.CreateUser("test-engineer", "test-password", IdentityRole.Engineer);
            identity.Login("test-engineer", "test-password");
            return identity;
        }
    }
}
