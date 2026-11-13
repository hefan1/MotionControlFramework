using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using MotionControl.VendorApi.ZMotion.Native;

namespace MotionControl.ZMotionSimulatorCheck
{
    /// <summary>显式连接指定的正运动网口控制器，只读取身份并释放本次句柄。</summary>
    internal static class ControllerIdentityInspection
    {
        /// <summary>校验 IPv4 地址，读取型号、版本和标识，报告 SDK 错误与句柄释放结果。</summary>
        internal static int Run(string[] args)
        {
            IPAddress address;
            if (args.Length != 2 || !IPAddress.TryParse(args[1], out address)
                || address.AddressFamily != AddressFamily.InterNetwork
                || address.Equals(IPAddress.Any) || address.Equals(IPAddress.Broadcast))
            {
                Console.Error.WriteLine("用法：--controller-identity <控制器 IPv4 地址>");
                return 2;
            }

            IntPtr handle = IntPtr.Zero;
            Exception operationError = null;
            try
            {
                int openResult = zmcaux.ZAux_OpenEth(address.ToString(), out handle);
                if (openResult != 0 || handle == IntPtr.Zero)
                    throw new InvalidOperationException("正运动控制器 " + address + " 连接失败，SDK 错误码 " + openResult + "，句柄有效：" + (handle != IntPtr.Zero) + "。");

                var type = new StringBuilder(256);
                var version = new StringBuilder(256);
                var controllerId = new StringBuilder(256);
                int readResult = zmcaux.ZAux_GetControllerInfo(handle, type, version, controllerId);
                if (readResult != 0)
                    throw new InvalidOperationException("读取正运动控制器 " + address + " 身份失败，SDK 错误码 " + readResult + "。");

                Console.WriteLine("控制器地址：" + address);
                Console.WriteLine("控制器类型：" + type.ToString().Trim());
                Console.WriteLine("软件版本：" + version.ToString().Trim());
                Console.WriteLine("控制器标识：" + controllerId.ToString().Trim());
                Console.WriteLine("只读取身份，未检查轴、IO 或运动能力。");
            }
            catch (Exception error)
            {
                operationError = error;
            }

            if (handle != IntPtr.Zero)
            {
                try
                {
                    int closeResult = zmcaux.ZAux_Close(handle);
                    if (closeResult != 0)
                        throw new InvalidOperationException("释放本次控制器连接失败，SDK 错误码 " + closeResult + "。");
                }
                catch (Exception closeError)
                {
                    operationError = operationError == null ? closeError : new AggregateException(
                        "身份检查失败，释放本次连接也失败。", operationError, closeError);
                }
            }

            if (operationError == null) return 0;
            Console.Error.WriteLine(operationError.ToString());
            return 1;
        }
    }
}