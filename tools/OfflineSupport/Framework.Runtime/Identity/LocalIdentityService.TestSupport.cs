using System;
using System.IO;

namespace MotionControl.Framework.Runtime.Identity
{
    public sealed partial class LocalIdentityService
    {
        /// <summary>离线验证可注入系统替换故障。</summary>
        private Action<string, string, string> replaceFile = (temporary, target, backup) => File.Replace(temporary, target, backup);
        /// <summary>离线验证可注入候选清理故障。</summary>
        private Action<string, Exception> cleanupTemporaryFile = CleanupTemporaryFile;
    }
}
