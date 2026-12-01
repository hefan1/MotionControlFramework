namespace MotionControl.CoordinatedPath.Checks
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--task-draft-gap")
            {
                if (typeof(MotionControl.TaskEngine.Definitions.TaskNode).Assembly.GetType("MotionControl.TaskEngine.Definitions.CoordinatedPathNode") == null)
                { System.Console.Error.WriteLine("FAIL: 任务格式没有可执行多段轨迹节点，插补路径无法保存为正式任务。"); return 1; }
                return 0;
            }
            return ActualChecks.Run(args.Length == 0 ? null : args[0]);
        }
    }
}
