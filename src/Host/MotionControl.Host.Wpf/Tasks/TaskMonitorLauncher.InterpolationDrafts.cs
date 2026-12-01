using MotionControl.TaskEngine.Editing;

namespace MotionControl.Host.Wpf.Tasks
{
    internal sealed partial class TaskMonitorLauncher
    {
        private CoordinatedPathTaskDraftStore _interpolationDraftStore;
        private string _interpolationDraftBackend;
        internal CoordinatedPathTaskDraftStore InterpolationTaskDraftStore
        {
            get
            {
                var capabilities = HostTaskCapabilities.ForCurrentProject(_store, _machineId);
                string backend = capabilities?.BackendName;
                if (_interpolationDraftStore == null || _interpolationDraftBackend != backend)
                {
                    _interpolationDraftBackend = backend;
                    _interpolationDraftStore = new CoordinatedPathTaskDraftStore(_store, _machineId, capabilities, _actions);
                }
                return _interpolationDraftStore;
            }
        }
    }
}
