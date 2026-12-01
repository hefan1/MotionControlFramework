using System;
using System.Collections.Generic;
using System.Linq;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Editing;

namespace MotionControl.RotaryHostAcceptance
{
    internal static partial class Program
    {
        /// <summary>在新建双轴验收工程中装入可执行线弧任务；不连接控制器、不修改运行状态。</summary>
        private static void SeedPathProduction(string root)
        {
            var store = new MachineConfigurationStore(root);
            Require(!System.IO.Directory.Exists(System.IO.Path.Combine(root, "PathAcceptanceEvidence")), "仅允许为尚未运行的新验收工程装入路径。");
            var workspace = new TaskWorkspaceStore(store, PathCapabilities());
            var draft = workspace.Load(MachineId);
            var task = draft.Tasks.Single(item => item.Definition.TaskId == "PathIdle").Definition;
            task.Name = "线弧与空移验收任务";
            task.Root = new SequenceNode { Id = "path-production", Name = task.Name, TimeoutMs = 60000,
                Children = new List<TaskNode> { new CoordinatedPathNode {
                    Id = "path-line-arc", Name = "线弧加工及退回", ControllerId = PathCardId,
                    FirstAxis = "Path_X", SecondAxis = "Path_Y", StartX = 0, StartY = 0, StartTolerance = 0.02,
                    TimeoutMs = 60000, Profile = new TaskMotionProfile { Speed = 5, Acceleration = 50, Deceleration = 50 },
                    Segments = new List<TaskPathSegment> {
                        new TaskPathSegment { Kind = TaskPathSegmentKind.Linear, X = 10, Y = 0 },
                        new TaskPathSegment { Kind = TaskPathSegmentKind.Arc, X = 20, Y = 10, CenterX = 20, CenterY = 0, Clockwise = true,
                            StartOutput = new TaskPathOutput { Name = PathOutputName, Value = true },
                            EndOutput = new TaskPathOutput { Name = PathOutputName, Value = false } },
                        new TaskPathSegment { Kind = TaskPathSegmentKind.Rapid, X = 0, Y = 0 }
                    }
                } } };
            RequirePathIssuesClear(workspace.Check(draft));
            workspace.SaveDraft(draft);
            workspace.Apply(draft, out string warning);
            Require(string.IsNullOrWhiteSpace(warning), "发布路径验收任务时出现警告：" + warning);
            CheckPathProject(root);
            Console.WriteLine("PASS: 已通过正式任务工作区发布直线、圆弧、空移与段输出；控制器尚未启动。");
        }
    }
}
