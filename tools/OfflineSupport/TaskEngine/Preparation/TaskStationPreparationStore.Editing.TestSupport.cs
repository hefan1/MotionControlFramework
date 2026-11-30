using System;

namespace MotionControl.TaskEngine.Preparation
{
    public sealed partial class TaskStationPreparationStore
    {
        /// <summary>模拟编辑锁释放异常。</summary>
        private Func<IDisposable, IDisposable> _wrapApplyLockForTest = null;
        /// <summary>模拟原子安装后的异常。</summary>
        private Action _afterInstallForTest = null;

        /// <summary>包装失败时仍释放原锁，与验证前的收尾行为一致。</summary>
        private IDisposable WrapApplyLockForTest(IDisposable editLock)
        {
            if (_wrapApplyLockForTest == null) return editLock;
            try { return _wrapApplyLockForTest(editLock) ?? throw new InvalidOperationException("准备编辑锁包装失败。"); }
            catch { editLock.Dispose(); throw; }
        }
    }
}
