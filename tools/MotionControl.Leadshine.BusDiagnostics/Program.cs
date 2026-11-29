using System;
using System.Globalization;
using MotionControl.VendorApi.Leadshine.Native;

namespace MotionControl.Leadshine.BusDiagnostics
{
    /// <summary>独立进程中读取 LTDMC 已发现控制卡的 EtherCAT 状态。</summary>
    internal static class Program
    {
        /// <summary>根据调用者指定的控制卡号、总线端口和物理轴号读取状态。</summary>
        private static int Main(string[] args)
        {
            ushort cardId;
            ushort port;
            ushort axis;
            if (args.Length != 3
                || !ushort.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out cardId)
                || !ushort.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out port)
                || !ushort.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out axis))
            {
                Console.Error.WriteLine("用法：MotionControl.Leadshine.BusDiagnostics.exe <控制卡号> <总线端口号> <物理轴号>");
                return 2;
            }

            bool opened = false;
            int exitCode = 1;
            try
            {
                short cardCount = LTDMC.dmc_board_init();
                opened = cardCount > 0;
                if (cardCount <= 0 || cardCount > 8)
                    throw new InvalidOperationException("雷赛控制卡初始化结果无效，卡数量或错误码：" + cardCount);

                ushort foundCount = 0;
                var cardTypes = new uint[8];
                var cardIds = new ushort[8];
                CheckResult(LTDMC.dmc_get_CardInfList(ref foundCount, cardTypes, cardIds), "读取控制卡列表", cardId);
                if (foundCount > cardIds.Length)
                    throw new InvalidOperationException("控制卡列表超出当前 SDK 示例允许的数量：" + foundCount);

                bool found = false;
                for (int index = 0; index < foundCount; index++)
                {
                    Console.WriteLine("已发现控制卡，卡号 {0}，类型 {1}", cardIds[index], cardTypes[index]);
                    if (cardIds[index] == cardId) found = true;
                }
                if (!found) throw new InvalidOperationException("未找到指定雷赛卡号：" + cardId);

                uint axisCount = 0;
                CheckResult(LTDMC.nmc_get_total_axes(cardId, ref axisCount), "读取总线轴数量", cardId);
                ushort busError = 0;
                CheckResult(LTDMC.nmc_get_errcode(cardId, port, ref busError), "读取总线错误", cardId);
                ushort slaves = 0;
                CheckResult(LTDMC.nmc_get_total_slaves(cardId, port, ref slaves), "读取总线从站数量", cardId);
                ushort axisState = 0;
                CheckResult(LTDMC.nmc_get_axis_state_machine(cardId, axis, ref axisState), "读取轴状态机，轴 " + axis, cardId);
                double position = 0;
                CheckResult(LTDMC.dmc_get_encoder_unit(cardId, axis, ref position), "读取编码器位置，轴 " + axis, cardId);
                double speed = 0;
                CheckResult(LTDMC.dmc_read_current_speed_unit(cardId, axis, ref speed), "读取轴速度，轴 " + axis, cardId);

                if (double.IsNaN(position) || double.IsInfinity(position) || double.IsNaN(speed) || double.IsInfinity(speed))
                    throw new InvalidOperationException("雷赛卡 " + cardId + " 轴 " + axis + " 的位置或速度反馈无效。");

                Console.WriteLine("卡号 {0}，端口 {1}，总线错误码 {2}，从站 {3}，轴数 {4}",
                    cardId, port, busError, slaves, axisCount);
                Console.WriteLine("轴号 {0}，状态机原始值 {1}，编码器位置 {2}，速度 {3}，单位由控制器当前配置决定。",
                    axis, axisState, position, speed);
                exitCode = busError == 0 ? 0 : 1;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine("雷赛总线诊断失败：" + error);
                exitCode = 1;
            }
            finally
            {
                if (opened)
                {
                    short result = LTDMC.dmc_board_close();
                    if (result != 0)
                    {
                        Console.Error.WriteLine("雷赛控制卡关闭失败，错误码：" + result);
                        exitCode = 1;
                    }
                }
            }
            return exitCode;
        }

        /// <summary>对每次 SDK 调用检查返回码并保留卡号和操作。</summary>
        private static void CheckResult(short result, string operation, ushort cardId)
        {
            if (result != 0)
                throw new InvalidOperationException("雷赛卡 " + cardId + " 执行“" + operation + "”失败，错误码：" + result);
        }
    }
}
