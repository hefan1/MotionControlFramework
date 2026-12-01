using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using MotionControl.Framework.Contracts.Clearance;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.TaskEngine.Wpf.Editing;

namespace MotionControl.TaskEditing.Checks
{
    /// <summary>共享资源筛选、清场引用及草稿删除入口的专项 WPF 检查。</summary>
    internal static class SharedResourcePrototypeChecks
    {
        internal static void Run()
        {
            using (var files = new Workspace())
            {
                var draft = files.Store.Load(Workspace.Id);
                draft.Machine.NamedResources.Add("清场区");
                files.Store.SaveDraft(draft);
                string activeBytes = files.ActiveBytes();
                var page = new TaskConfigurationView(files.Configuration, Workspace.Id, () => null);
                page.OperatorIdentity = TestIdentity.Engineer();
                page.SelectConfigurationArea(TaskConfigurationArea.Resources);
                page.SetClearanceProfiles(new[] { ClearanceProfile() });

                var grid = (DataGrid)page.FindName("ResourcesGrid");
                var search = (TextBox)page.FindName("ResourceSearchBox");
                var details = (TextBlock)page.FindName("SelectedResourceText");
                var taskReferences = (ItemsControl)page.FindName("ResourceReferencesList");
                var clearanceReferences = (ItemsControl)page.FindName("ClearanceReferencesList");
                var remove = (Button)page.FindName("RemoveResourceButton");
                var filterNotice = (TextBlock)page.FindName("ResourceFilterNoticeText");
                var clearanceGrid = (DataGrid)page.FindName("ClearanceProfilesGrid");
                Require(clearanceGrid.Items.Count == 1 && clearanceGrid.Visibility == Visibility.Visible,
                    "正式清场方案未显示在共享资源页。 ");

                search.Text = "Inspect";
                Require(grid.Items.Cast<object>().Any(item => Name(item) == "拍照区域"),
                    "搜索没有匹配任务 ID。 ");
                search.Text = "ClearanceFixture";
                Require(grid.Items.Cast<object>().SingleOrDefault() != null
                    && Name(grid.Items.Cast<object>().Single()) == "清场区", "搜索没有匹配清场方案编号。 ");
                grid.SelectedItem = grid.Items.Cast<object>().Single();
                Require(details.Text.Contains("清场区") && clearanceReferences.Items.Count == 1
                    && !remove.IsEnabled && !page.HasUnsavedChanges, "清场引用未阻止移除，或筛选改变了草稿。 ");
                Remove(page, remove);
                Require(((TextBlock)page.FindName("StatusText")).Text.Contains("清场方案")
                    && !page.HasUnsavedChanges, "清场引用未在删除入口重复阻止。 ");

                search.Text = "没有匹配项";
                Require(grid.Items.Count == 0 && details.Text.Contains("清场区") && clearanceReferences.Items.Count == 1
                    && remove.Visibility == Visibility.Collapsed && filterNotice.Visibility == Visibility.Visible,
                    "筛选隐藏所选资源后，详情/引用或移除提示未保留。 ");
                search.Clear();
                Require(grid.SelectedItem != null && Name(grid.SelectedItem) == "清场区"
                    && remove.Visibility == Visibility.Visible && !page.HasUnsavedChanges,
                    "清除筛选没有恢复所选资源，或把搜索记为编辑。 ");

                page.SetClearanceProfiles(Array.Empty<ControlledClearanceProfile>(), "清料配置损坏");
                Require(!remove.IsEnabled && ((TextBlock)page.FindName("ClearanceProfilesStatusText")).Text.Contains("清料配置损坏")
                    && ((TextBlock)page.FindName("ClearanceProfilesEmptyText")).Visibility == Visibility.Collapsed,
                    "清料配置读取失败被误当成无清场方案。 ");
                Remove(page, remove);
                Require(((TextBlock)page.FindName("StatusText")).Text.Contains("不能移除") && !page.HasUnsavedChanges,
                    "清料配置读取失败后，删除入口没有拒绝。 ");

                page.SetClearanceProfiles(Array.Empty<ControlledClearanceProfile>());
                Require(remove.IsEnabled && taskReferences.Items.Count == 0, "解除清场引用后，空闲资源未恢复可移除状态。 ");
                page.SetClearanceProfileReader(() => new[] { ClearanceProfile() });
                Remove(page, remove);
                Require(!remove.IsEnabled && !page.HasUnsavedChanges,
                    "删除入口没有重读新增的清场方案引用。 ");
                page.SetClearanceProfileReader(() => { throw new InvalidOperationException("清场文件被占用"); });
                Remove(page, remove);
                Require(((TextBlock)page.FindName("ClearanceProfilesStatusText")).Text.Contains("清场文件被占用")
                    && !page.HasUnsavedChanges, "删除入口重读失败时未保留错误并拒绝。 ");
                page.SetClearanceProfileReader(() => Array.Empty<ControlledClearanceProfile>());
                Remove(page, remove);
                Require(page.HasUnsavedChanges && grid.Items.Cast<object>().All(item => Name(item) != "清场区")
                    && files.ActiveBytes() == activeBytes,
                    "移除空闲资源未留在任务草稿，或改写了当前运行文件。 ");
            }
        }

        private static ControlledClearanceProfile ClearanceProfile()
        {
            var permit = new ClearanceInputCondition("许可", true);
            var areaClear = new ClearanceInputCondition("清场区空闲", true);
            var axis = new ClearanceAxisCondition("X", 0, 1);
            var move = new ClearanceAbsoluteMove("退回", "X", 0.5, 0.1, new AxisMotionProfile(1, 2, 2),
                new[] { permit }, new[] { axis }, TimeSpan.FromSeconds(2), new[] { permit });
            var plan = new ControlledClearancePlan(new[] { move }, new[] { "清场区" });
            var recovery = new ControlledClearanceRecovery(new[] { permit, areaClear }, new[] { axis },
                Array.Empty<ClearanceRecoveryOutput>());
            return new ControlledClearanceProfile("ClearanceFixture", plan, recovery,
                new[] { new ClearanceAxisLimit("X", 0, 1, 1, 2, 2) },
                new[] { new ClearanceSharedFeedback("清场区", new[] { areaClear }) });
        }

        private static void Remove(TaskConfigurationView page, Button button)
        {
            typeof(TaskConfigurationView).GetMethod("RemoveResource_Click", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(page, new object[] { button, new RoutedEventArgs() });
        }

        private static string Name(object row) => (string)row.GetType().GetProperty("Name").GetValue(row);

        private static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException(message); }
    }
}
