using System;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Threading;
using MotionControl.TaskEngine.Wpf.Editing;

namespace MotionControl.TaskEngine.Wpf.Simulation
{
    /// <summary>旧同步检查等待真实后台观察及页面发布，不用固定休眠冒充观察完成。</summary>
    public static class TaskSourceObservationWait
    {
        public static void Refresh(TaskConfigurationView page)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            for (int pass = 0; pass < 2; pass++)
            {
                typeof(TaskConfigurationView).GetMethod("RefreshPermission", flags).Invoke(page, new object[] { null, EventArgs.Empty });
                var pending = (Task)typeof(TaskConfigurationView).GetField("_sourceObservationTask", flags).GetValue(page);
                if (pending == null || pending.IsCompleted) { pending?.GetAwaiter().GetResult(); continue; }
                var frame = new DispatcherFrame();
                var deadline = new DispatcherTimer(DispatcherPriority.Send, page.Dispatcher) { Interval = TimeSpan.FromSeconds(5) };
                deadline.Tick += (sender, args) => frame.Continue = false;
                pending.ContinueWith(done => page.Dispatcher.BeginInvoke(new Action(() => frame.Continue = false)));
                deadline.Start();
                try { Dispatcher.PushFrame(frame); }
                finally { deadline.Stop(); }
                if (!pending.IsCompleted) throw new TimeoutException("任务来源观察未在五秒内发布。");
                pending.GetAwaiter().GetResult();
            }
        }
    }
}
