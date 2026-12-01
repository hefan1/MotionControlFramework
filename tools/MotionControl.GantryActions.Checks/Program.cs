using System;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.GantryActions;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Configuration;
using MotionControl.TaskEngine.Device.Actions;

namespace MotionControl.GantryActions.Checks
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            if (args.Length != 1)
            {
                Console.Error.WriteLine("用法：MotionControl.GantryActions.Checks <Gantry 工程目录>");
                return 2;
            }

            try
            {
                var store = new MachineConfigurationStore(args[0]);
                var catalog = new TaskResourceCatalogLoader(store).Load("Machine01", new[] { "TransferArea" });
                const string file = "GantryCycle.json";

                // 通用 Host 不登记设备动作时，正式任务加载必须明确拒绝。
                try
                {
                    new TaskDefinitionStore(store, new DeviceActionRegistry()).Load("Machine01", file, catalog);
                    throw new InvalidOperationException("未登记设备动作时意外通过任务加载。");
                }
                catch (InvalidOperationException error)
                {
                    if (!error.Message.Contains(GantryGripActions.CloseActionId)) throw;
                    Console.WriteLine("PASS 未登记时明确拒绝：" + error.Message.Split('\n')[0]);
                }

                // 同一任务文件在设备项目的显式登记后可由正式加载入口接收。
                var actions = new DeviceActionRegistry();
                GantryGripActions.Register(actions);
                new TaskDefinitionStore(store, actions).Load("Machine01", file, catalog);
                Console.WriteLine("PASS 显式登记后正式任务加载成功：" + GantryGripActions.CloseActionId);
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }
    }
}
