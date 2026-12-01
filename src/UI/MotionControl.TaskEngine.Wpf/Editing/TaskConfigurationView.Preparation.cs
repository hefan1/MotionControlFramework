using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MotionControl.TaskEngine.Editing;
using MotionControl.TaskEngine.Preparation;
using MotionControl.TaskEngine.Validation;

namespace MotionControl.TaskEngine.Wpf.Editing
{
    public partial class TaskConfigurationView
    {
        /// <summary>独立准备配置存储不改生产任务文件。</summary>
        private readonly TaskStationPreparationStore _preparationStore;
        /// <summary>正式 Host 对准备配置写入时的状态许可。</summary>
        private Func<string> _getPreparationUpdateBlockedReason;
        /// <summary>准备文件应用期间与 Host 工程切换、控制器连接操作互斥。</summary>
        private Func<Task<IDisposable>> _acquirePreparationUpdateGate;
        /// <summary>Host 将原准备编辑器放入设备准备页后，仍由本工作区持有草稿与门禁。</summary>
        private bool _preparationEditorDetached;
        /// <summary>任务工作区读取失败时，准备配置不能使用旧来源进行更新。</summary>
        private Exception _workspaceLoadError;
        /// <summary>准备任务已进入原任务编辑器，供 Host 导航到编辑页。</summary>
        public event Action PreparationTaskOpened;
        /// <summary>关闭时需要返回未保存的准备配置，供 Host 显示原编辑器。</summary>
        public event Action PreparationConfigurationRequested;

        /// <summary>移交同一准备编辑器的显示位置，不复制配置或创建第二份草稿。</summary>
        public UserControl TakePreparationEditor()
        {
            if (_preparationEditorDetached) return PreparationEditor;
            if (ReferenceEquals(MainTabs.SelectedItem, PreparationTab)) MainTabs.SelectedIndex = 0;
            PreparationTab.Content = null;
            MainTabs.Items.Remove(PreparationTab);
            _preparationEditorDetached = true;
            TaskEditingUi.SetLanguage(PreparationEditor, _language);
            return PreparationEditor;
        }

        /// <summary>进入设备准备的配置页签时刷新来源，已有未保存输入由编辑器保留。</summary>
        public void ShowPreparationConfiguration()
        {
            if (!_preparationEditorDetached) return;
            if (_workspace == null || _workspaceLoadError != null)
            {
                PreparationEditor.ShowWorkspaceUnavailable(_workspaceLoadError?.Message);
                return;
            }
            PreparationEditor.ShowDocument(_preparationStore, _machineId, _catalog, _workspace, _activeWorkspace,
                _getPreparationUpdateBlockedReason, _acquirePreparationUpdateGate);
        }

        /// <summary>接入正式 Host 的准备文件更新门禁。</summary>
        public void SetPreparationUpdateGuard(Func<string> getBlockedReason, Func<Task<IDisposable>> acquireGate)
        {
            _getPreparationUpdateBlockedReason = getBlockedReason ?? throw new ArgumentNullException(nameof(getBlockedReason));
            _acquirePreparationUpdateGate = acquireGate ?? throw new ArgumentNullException(nameof(acquireGate));
        }

        /// <summary>准备项有独立工具栏，原任务配置摘要只在其他标签显示。</summary>
        private void SetPreparationSectionVisibility(bool showIndependentEditor)
        {
            ConfigToolbar.Visibility = ConfigurationStatusScroll.Visibility = showIndependentEditor ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>切到准备标签时读取当前准备配置，并提供最新已知的任务与资源目录。</summary>
        private void PreparationTabChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ReferenceEquals(e.Source, MainTabs)) return;
            UpdateTaskLibraryActions();
            if (_workspace == null || PreparationEditor == null) return;
            bool selected = MainTabs.SelectedItem == PreparationTab;
            SetPreparationSectionVisibility(selected);
            if (!selected && _editor == null) ConfigurationAreaChanged?.Invoke(CurrentConfigurationArea);
            if (!selected) return;
            ShowIssues(new TaskValidationIssue[0]);
            PreparationEditor.ShowDocument(_preparationStore, _machineId, _catalog, _workspace, _activeWorkspace,
                _getPreparationUpdateBlockedReason, _acquirePreparationUpdateGate);
        }

        /// <summary>按准备任务引用进入原任务编辑器，不复制、不运行任务。</summary>
        private void OpenPreparationTask(string id)
        {
            if (OpenTaskById(id) && _preparationEditorDetached) PreparationTaskOpened?.Invoke();
        }

        /// <summary>准备文件改动使此前任务检查和工作区来源结论失效。</summary>
        private void PreparationFileChanged()
        {
            RefreshPermission(null, EventArgs.Empty);
        }

        /// <summary>把引用类别翻译为说明文字；任务匹配始终使用稳定标识，不依赖翻译文本。</summary>
        private string ReferenceText(TaskWorkspaceTaskReference reference)
        {
            string kind;
            switch (reference.Kind)
            {
                case TaskWorkspaceReferenceKind.ProductionStation: kind = T("工位"); break;
                case TaskWorkspaceReferenceKind.OperatorAction: kind = T("工位操作按钮"); break;
                case TaskWorkspaceReferenceKind.Initialization: kind = T("初始化任务"); break;
                case TaskWorkspaceReferenceKind.Preparation: kind = T("准备配置"); break;
                default: kind = T("子任务引用"); break;
            }
            return kind + "：" + reference.OwnerName + " [" + reference.OwnerId + "]\n" + reference.FieldPath;
        }

        /// <summary>有引用时直接禁用删除并说明位置；无法读取引用时也保留任务，点击处理仍再次核对。</summary>
        private void RefreshTaskDeletePermission()
        {
            if (RemoveTaskButton == null) return;
            var task = SelectedLibraryTask;
            RemoveTaskButton.IsEnabled = false;
            RemoveTaskButton.ToolTip = T("未选择或引用失效");
            if (_workspace == null || task == null) return;
            try
            {
                var references = _store.FindTaskReferences(_workspace, task.Definition.TaskId);
                RemoveTaskButton.IsEnabled = references.Count == 0;
                RemoveTaskButton.ToolTip = references.Count == 0 ? null
                    : T("任务仍被引用，不能删除") + "\n" + string.Join("\n", references.Select(ReferenceText));
            }
            catch (Exception error)
            {
                RemoveTaskButton.ToolTip = T("无法确认任务引用，不能删除") + "\n" + error.Message;
            }
        }
    }
}
