using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MotionControl.TaskEngine.Wpf.Editing;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>真实文件变化须撤销旧检查，不能重建编辑器或丢弃尚未完成的输入。</summary>
    internal static class TaskSourceObservationChecks
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        internal static async Task RunAsync()
        {
            var failures = new List<Exception>();
            foreach (string kind in new[] { "任务内容", "任务清单", "新增任务", "移除任务", "共享写入" })
                await CaseAsync(kind, () => FileChangeAsync(kind), failures);
            await CaseAsync("读取失败及恢复", ReadFailureAsync, failures);
            await CaseAsync("子编辑器输入与旧检查", EditorInputAsync, failures);
            await CaseAsync("轮询前子检查仍报告来源变化", ImmediateEditorCheckAsync, failures);
            await CaseAsync("过期观察不能撤销新检查", SupersededObservationAsync, failures);
            if (failures.Count != 0) throw new AggregateException("任务来源观察回归失败。", failures);
        }

        private static async Task CaseAsync(string name, Func<Task> check, List<Exception> failures)
        {
            try { await check(); Console.WriteLine("[来源通过] " + name); }
            catch (Exception error) { failures.Add(new InvalidOperationException(name, error)); }
        }

        private static TaskConfigurationView Create(PreviewFiles files)
        {
            var page = new TaskConfigurationView(files.Configuration, "TaskEditorPreview", () => null);
            page.OperatorIdentity = TestIdentity.Engineer();
            return page;
        }

        private static string TaskFile(PreviewFiles files) => Directory.GetFiles(
            Path.Combine(files.Configuration.GetMachineDirectory("TaskEditorPreview"), "Tasks"), "*.json").OrderBy(p => p).First();

        private static async Task FileChangeAsync(string kind)
        {
            using (var files = new PreviewFiles())
            {
                var page = Create(files);
                await ObserveAsync(page);
                Check(page);
                Require(Read(page, "_lastCheckIssues") != null, "前置检查未成功发布结果。");
                string task = TaskFile(files);
                FileStream writer = null;
                try
                {
                    if (kind == "任务清单") File.AppendAllText(Path.Combine(files.Configuration.GetMachineDirectory("TaskEditorPreview"), "Parameters", "TaskMachine.json"), Environment.NewLine);
                    else if (kind == "新增任务") File.Copy(task, Path.Combine(Path.GetDirectoryName(task), "ExternalTask.json"));
                    else if (kind == "移除任务") File.Delete(task);
                    else if (kind == "共享写入")
                    {
                        writer = new FileStream(task, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
                        writer.Seek(0, SeekOrigin.End); writer.WriteByte(32); writer.Flush();
                    }
                    else File.AppendAllText(task, Environment.NewLine);
                    await ObserveAsync(page);
                    Require(Read(page, "_lastCheckIssues") == null && (bool)Read(page, "_sourceChanged"),
                        "准备文件未变化时仍保留旧的任务检查结论：" + kind);
                    Require(!(bool)Read(page, "_sourceReadFailed"), "正常共享写入被误判成来源读取失败。");
                    if (writer != null)
                    {
                        bool rejected = false;
                        try { files.Store.ComputeSignature("TaskEditorPreview"); }
                        catch (IOException) { rejected = true; }
                        Require(rejected, "后台观察的共享读取不应放宽正式动作的严格来源读取。");
                    }
                }
                finally { writer?.Dispose(); await ObserveAsync(page); }
            }
        }

        private static async Task ReadFailureAsync()
        {
            using (var files = new PreviewFiles())
            {
                var page = Create(files); await ObserveAsync(page); Check(page);
                string task = TaskFile(files);
                using (var locked = new FileStream(task, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    await ObserveAsync(page);
                    Require((bool)Read(page, "_sourceReadFailed") && Read(page, "_lastCheckIssues") == null,
                        "任务文件独占时没有撤销旧检查并显示读取未知。");
                    Require(((TextBox)page.FindName("ErrorDiagnosticsText")).Text.Contains(Path.GetFileName(task)), "错误诊断丢失实际任务路径。");
                }
                await ObserveAsync(page);
                Require(!(bool)Read(page, "_sourceReadFailed") && Read(page, "_lastCheckIssues") == null,
                    "来源读取恢复后错误地恢复了旧成功结论。");
            }
        }

        private static async Task EditorInputAsync()
        {
            using (var files = new PreviewFiles())
            {
                var page = Create(files); await ObserveAsync(page);
                Require(page.OpenTaskById("Transfer"), "未能打开现有搬运任务。");
                var editor = (TaskEditorView)((ContentControl)page.FindName("ContentHost")).Content;
                typeof(TaskEditorView).GetMethod("Check_Click", Private).Invoke(editor, new object[] { null, new RoutedEventArgs() });
                Require(((TextBlock)editor.FindName("StatusText")).Text.Contains("检查结果"), "子编辑器没有先建立实际检查结果。");
                var name = (TextBox)editor.FindName("TaskNameBox");
                name.Text = "尚未保存的工艺输入";
                var box = Descendants<TextBox>(editor).FirstOrDefault(b => b != name && double.TryParse(b.Text, out _));
                Require(box != null, "没有可验证的数字输入。");
                box.Text = "-";
                File.AppendAllText(TaskFile(files), Environment.NewLine);
                await ObserveAsync(page);
                Require(ReferenceEquals(((ContentControl)page.FindName("ContentHost")).Content, editor)
                    && name.Text == "尚未保存的工艺输入" && box.Text == "-", "来源观察重建了编辑器或丢弃未完成输入。");
                Require(!((TextBlock)editor.FindName("StatusText")).Text.Contains("检查结果"), "来源变化后子编辑器仍保留旧检查成功文字。");
            }
        }

        private static async Task SupersededObservationAsync()
        {
            using (var files = new PreviewFiles())
            {
                var page = Create(files); await ObserveAsync(page);
                File.AppendAllText(TaskFile(files), Environment.NewLine);
                Refresh(page);
                Task old = ReadOptional(page, "_sourceObservationTask") as Task;
                page.LoadWorkspace();
                Check(page);
                Require(Read(page, "_lastCheckIssues") != null, "新工作区检查没有建立结果。");
                if (old != null) await WaitAsync(old);
                await ObserveAsync(page);
                Require(Read(page, "_lastCheckIssues") != null, "旧观察结果撤销了新工作区的检查。");
            }
        }

        private static async Task ImmediateEditorCheckAsync()
        {
            using (var files = new PreviewFiles())
            {
                var page = Create(files); await ObserveAsync(page);
                Require(page.OpenTaskById("Transfer"), "未能打开既有任务。");
                var editor = (TaskEditorView)((ContentControl)page.FindName("ContentHost")).Content;
                File.AppendAllText(TaskFile(files), Environment.NewLine);
                typeof(TaskEditorView).GetMethod("Check_Click", Private).Invoke(editor, new object[] { null, new RoutedEventArgs() });
                await ObserveAsync(page);
                Require((bool)Read(page, "_sourceChanged"), "子检查先读取新来源后，后台观察漏掉来源冲突。");
            }
        }

        private static void Check(TaskConfigurationView page) => typeof(TaskConfigurationView).GetMethod("Check_Click", Private)
            .Invoke(page, new object[] { null, new RoutedEventArgs() });
        private static void Refresh(TaskConfigurationView page) => typeof(TaskConfigurationView).GetMethod("RefreshPermission", Private)
            .Invoke(page, new object[] { null, EventArgs.Empty });
        private static async Task ObserveAsync(TaskConfigurationView page)
        {
            // 操作后的刷新可能已安排一次旧字节快照；等待它结束，再完成本次文件变化后的观察。
            for (int pass = 0; pass < 2; pass++)
            {
                Refresh(page);
                Task pending = ReadOptional(page, "_sourceObservationTask") as Task;
                if (pending != null) await WaitAsync(pending);
                else await Task.Yield();
            }
        }
        private static async Task WaitAsync(Task task)
        {
            if (await Task.WhenAny(task, Task.Delay(5000)) != task) throw new TimeoutException("来源观察未在五秒内完成。");
            await task;
        }
        private static object Read(object target, string name) => target.GetType().GetField(name, Private).GetValue(target);
        private static object ReadOptional(object target, string name) => target.GetType().GetField(name, Private)?.GetValue(target);
        private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
        {
            foreach (object child in LogicalTreeHelper.GetChildren(root))
                if (child is DependencyObject node)
                {
                    if (node is T found) yield return found;
                    foreach (T nested in Descendants<T>(node)) yield return nested;
                }
        }
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
