using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Preparation;

namespace MotionControl.Preparation.Checks
{
    internal static partial class Program
    {
        /// <summary>验证通用运行时只按当前连接与安装版本公开准备项的实际步骤。</summary>
        private static async Task PreparationStepFeedbackChecksAsync()
        {
            var fixture = new Fixture();
            var item = new FeedbackPreparation("Feedback");
            fixture.Runtime.ConfigurePreparations(new IStationPreparation[] { item });
            await fixture.ConnectAsync();
            try
            {
                Guid? session = fixture.Runtime.ConnectionSessionId;
                long version = fixture.Runtime.PreparationConfigurationVersion;
                Ensure(fixture.Runtime.ReadPreparationStepReport(item.StationId, session, version).Availability
                    == PreparationStepAvailability.NotStarted, "未执行准备却显示步骤反馈。");

                Task running = fixture.Runtime.PrepareAsync(null, session, CancellationToken.None);
                await AwaitStepAsync(item.Entered.Task);
                PreparationStepReport active = null;
                for (int attempt = 0; attempt < 100; attempt++)
                {
                    active = fixture.Runtime.ReadPreparationStepReport(item.StationId, session, version);
                    if (active.Availability == PreparationStepAvailability.Available) break;
                    await Task.Delay(10);
                }
                Ensure(active.Availability == PreparationStepAvailability.Available
                    && active.RunState == PreparationStepRunState.Running
                    && active.Steps.Count == 1 && active.Steps[0].State == PreparationStepState.Waiting,
                    "运行时未公开当前连接的实际等待步骤：" + active.Availability + "。");
                item.Complete();
                await AwaitStepAsync(running);
                var completed = fixture.Runtime.ReadPreparationStepReport(item.StationId, session, version);
                Ensure(completed.Availability == PreparationStepAvailability.Available
                    && completed.RunId == active.RunId
                    && completed.RunState == PreparationStepRunState.Completed
                    && completed.Steps[0].State == PreparationStepState.Completed,
                    "运行时未保留准备完成后的真实步骤。");

                await fixture.Runtime.DisconnectAsync(CancellationToken.None);
                await fixture.ConnectAsync();
                Guid? nextSession = fixture.Runtime.ConnectionSessionId;
                Ensure(fixture.Runtime.ReadPreparationStepReport(item.StationId, session, version).Availability
                    == PreparationStepAvailability.Unavailable, "旧连接会话仍能读取准备步骤。");
                Ensure(fixture.Runtime.ReadPreparationStepReport(item.StationId, nextSession, version).Availability
                    == PreparationStepAvailability.NotStarted, "重连后仍显示上次连接已完成的真实步骤。");

                fixture.Runtime.ConfigurePreparations(new IStationPreparation[] { new FeedbackPreparation("Replacement") });
                long nextVersion = fixture.Runtime.PreparationConfigurationVersion;
                Ensure(fixture.Runtime.ReadPreparationStepReport(item.StationId, nextSession, version).Availability
                    == PreparationStepAvailability.Unavailable, "旧安装版本仍能读取旧步骤。");
                Ensure(fixture.Runtime.ReadPreparationStepReport("Replacement", nextSession, nextVersion).Availability
                    == PreparationStepAvailability.NotStarted, "新安装准备项继承了旧步骤。");

                fixture.Runtime.ConfigurePreparations(new IStationPreparation[] { new Preparation("NoFeedback", fixture) });
                Ensure(fixture.Runtime.ReadPreparationStepReport("NoFeedback", nextSession,
                    fixture.Runtime.PreparationConfigurationVersion).Availability == PreparationStepAvailability.NotProvided,
                    "未实现步骤接口的设备准备项没有明确标记为未提供。");
            }
            finally
            {
                item.Complete();
                if (fixture.Runtime.ConnectionSessionId.HasValue && !fixture.Runtime.IsPreparing)
                    await fixture.Runtime.DisconnectAsync(CancellationToken.None);
            }
        }

        private static async Task AwaitStepAsync(Task task)
        {
            if (await Task.WhenAny(task, Task.Delay(5000)) != task)
                throw new InvalidOperationException("准备步骤反馈检查等待超时。");
            await task;
        }

        private sealed class FeedbackPreparation : IStationPreparation, IPreparationStepFeedback
        {
            private readonly object _sync = new object();
            private readonly TaskCompletionSource<bool> _release =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            private PreparationStepReport _report = PreparationStepReport.Status(PreparationStepAvailability.NotStarted);
            internal readonly TaskCompletionSource<bool> Entered =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            internal FeedbackPreparation(string id) { StationId = id; }
            public string StationId { get; }
            public string StationName => StationId;
            public IReadOnlyCollection<string> Dependencies => Array.Empty<string>();
            public Task ValidateStartAsync(CancellationToken token) { token.ThrowIfCancellationRequested(); return Task.CompletedTask; }
            public Task ValidateReadyAsync(CancellationToken token) { token.ThrowIfCancellationRequested(); return Task.CompletedTask; }
            public PreparationStepReport ReadPreparationStepReport() { lock (_sync) return _report; }

            public async Task ExecuteAsync(IProgress<StationPreparationProgress> progress, CancellationToken token)
            {
                string runId = Guid.NewGuid().ToString("N");
                SetReport(runId, PreparationStepRunState.Running, PreparationStepState.Waiting);
                Entered.TrySetResult(true);
                await _release.Task;
                token.ThrowIfCancellationRequested();
                SetReport(runId, PreparationStepRunState.Completed, PreparationStepState.Completed);
            }

            internal void Complete() { _release.TrySetResult(true); }

            private void SetReport(string runId, PreparationStepRunState runState, PreparationStepState stepState)
            {
                var step = new PreparationStepEntry(runId + ":step", string.Empty, "Task", "Step",
                    "等待夹具反馈", stepState, "夹具到位", DateTime.UtcNow);
                lock (_sync) _report = new PreparationStepReport(PreparationStepAvailability.Available,
                    "准备任务", runId, runState, string.Empty, new[] { step });
            }
        }
    }
}
