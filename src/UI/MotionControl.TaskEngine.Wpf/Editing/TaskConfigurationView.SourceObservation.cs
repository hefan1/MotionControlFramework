using System;
using System.Threading.Tasks;
using MotionControl.TaskEngine.Editing;
using MotionControl.TaskEngine.Validation;

namespace MotionControl.TaskEngine.Wpf.Editing
{
    public partial class TaskConfigurationView
    {
        // 只读观察与正式动作分开：后台可共享读取，检查和应用仍使用存储层的严格来源核对。
        private string _observedSourceSignature;
        private long _sourceObservationVersion;
        private long _scheduledObservationVersion = -1;
        private Task _sourceObservationTask;

        /// <summary>同一页面至多一个后台观察；任务、硬件目录及准备定义都在完整签名中。</summary>
        private void ObserveTaskSources()
        {
            if (_workspace == null || _sourceObservationTask != null && !_sourceObservationTask.IsCompleted
                && _scheduledObservationVersion == _sourceObservationVersion) return;
            Task previous = _sourceObservationTask;
            _scheduledObservationVersion = _sourceObservationVersion;
            _sourceObservationTask = ObserveTaskSourcesAsync(_workspace, _sourceObservationVersion, previous);
        }

        private async Task ObserveTaskSourcesAsync(TaskWorkspaceDocument workspace, long version, Task previous)
        {
            if (previous != null) await previous.ConfigureAwait(false);
            string signature = null;
            Exception failure = null;
            try { signature = await Task.Run(() => _store.ComputeObservationSignature(_machineId)).ConfigureAwait(false); }
            catch (Exception error) { failure = error; }

            // 构造页面时未必有 SynchronizationContext，明确回到创建该页的 Dispatcher。
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            await Dispatcher.InvokeAsync(() =>
            {
                if (version != _sourceObservationVersion || !ReferenceEquals(workspace, _workspace)) return;
                PublishSourceObservation(signature, failure);
            });
        }

        /// <summary>只撤销来源相关的结果；不重建步骤表单，不读取或覆盖尚未完成的输入。</summary>
        private void PublishSourceObservation(string signature, Exception error)
        {
            bool recovered = _sourceReadFailed && error == null;
            bool changed = !string.Equals(signature, _observedSourceSignature, StringComparison.Ordinal);
            if (error == null && !recovered && !changed) return;
            if (error != null)
            {
                bool firstFailure = !_sourceReadFailed;
                _sourceReadFailed = true;
                _sourceReadError = error;
                _sourceChanged = true;
                InvalidateSourceChecks(T("任务来源读取失败，旧检查结论失效"));
                if (firstFailure) ShowError(new InvalidOperationException(T("任务来源读取失败，旧检查结论失效"), error));
            }
            else
            {
                _observedSourceSignature = signature;
                _sourceReadFailed = false;
                _sourceReadError = null;
                _sourceChanged = signature != _workspace.BaseSignature;
                string message = T(recovered ? "任务来源读取已恢复，旧检查结论失效，请重新检查或装载"
                    : "来源文件已经变化，旧检查结论失效，请重新检查或装载");
                InvalidateSourceChecks(message);
                SetStatusText(message);
            }
            RefreshPermission(null, EventArgs.Empty);
        }

        private void InvalidateSourceChecks(string message)
        {
            _lastCheckIssues = null;
            ShowIssues(new TaskValidationIssue[0]);
            RefreshLibraryRows();
            _editor?.InvalidateSourceCheck(message);
        }

        /// <summary>明确操作发布新读取结果时撤销之前排队的观察，防止旧结果反过来清除新检查。</summary>
        private void AcceptActionSource(string signature)
        {
            _sourceObservationVersion++;
            _observedSourceSignature = signature;
            _sourceChanged = _workspace != null && signature != _workspace.BaseSignature;
            _sourceReadFailed = false;
            _sourceReadError = null;
        }

        /// <summary>来源检查读取失败时使旧检查结论失效，恢复读取后仍需重新检查。</summary>
        private bool _sourceReadFailed;
        /// <summary>保留读取失败的实际原因，重复阻断来源处理时仍可查看完整诊断。</summary>
        private Exception _sourceReadError;

        /// <summary>读取故障时不把未知来源当成已确认的冲突去同步或丢弃草稿。</summary>
        private bool CanResolveTaskSources()
        {
            ObserveTaskSources();
            if (!_sourceReadFailed && _workspace != null)
            {
                try
                {
                    ComputeSourceSignatureForAction();
                    RefreshPermission(null, EventArgs.Empty);
                }
                catch { /* 读取失败的原因已由 ComputeSourceSignatureForAction 保留。 */ }
            }
            if (!_sourceReadFailed) return true;
            ShowError(new InvalidOperationException(T("任务来源无法读取，请先恢复读取"), _sourceReadError));
            RefreshPermission(null, EventArgs.Empty);
            return false;
        }

        /// <summary>操作前核查完整来源；失败时保持未知状态，直到完整重读成功。</summary>
        private string ComputeSourceSignatureForAction()
        {
            _sourceObservationVersion++;
            try
            {
                string signature = _store.ComputeSignature(_machineId);
                if (_sourceReadFailed || signature != _observedSourceSignature)
                    InvalidateSourceChecks(T("来源文件已经变化，旧检查结论失效，请重新检查或装载"));
                AcceptActionSource(signature);
                return signature;
            }
            catch (Exception error)
            {
                _sourceReadFailed = true;
                _sourceReadError = error;
                _sourceChanged = true;
                InvalidateSourceChecks(T("任务来源读取失败，旧检查结论失效"));
                throw;
            }
        }

        /// <summary>检查或同步中途失败后重核来源，不能沿用异常发生前的按钮状态。</summary>
        private void RefreshSourceAfterActionFailure()
        {
            InvalidateSourceChecks(T("任务检查失败"));
            if (_workspace == null) return;
            try
            {
                _sourceChanged = ComputeSourceSignatureForAction() != _workspace.BaseSignature;
                _sourceReadFailed = false;
                _sourceReadError = null;
            }
            catch { /* 读取失败时保留未知状态与原始异常，交由页面展示。 */ }
        }

        /// <summary>子编辑器检查资源目录时也核对前后来源，不能把两份工程内容拼成一次成功。</summary>
        private MotionControl.TaskEngine.Catalog.TaskResourceCatalog LoadEditorCatalog()
        {
            string before = ComputeSourceSignatureForAction();
            var catalog = _store.LoadCatalog(_workspace);
            string after = ComputeSourceSignatureForAction();
            if (before != after) throw new InvalidOperationException(T("来源文件再次变化，请重新检查"));
            return catalog;
        }
    }
}
