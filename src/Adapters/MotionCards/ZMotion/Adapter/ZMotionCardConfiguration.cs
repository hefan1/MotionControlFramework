using System;
using System.Net;
using System.Net.Sockets;

namespace MotionControl.Adapter.MotionCard.ZMotion
{
    /// <summary>
    /// 正运动网口控制器的连接配置。默认只连接本机仿真器，实体控制器须显式选择。
    /// </summary>
    public sealed class ZMotionCardConfiguration
    {
        /// <summary>设置本机仿真器的默认地址和运动超时。</summary>
        public ZMotionCardConfiguration()
        {
            SchemaVersion = 1;
            Address = "127.0.0.1";
            MotionTimeoutMilliseconds = 120000;
        }

        /// <summary>连接配置文件格式版本；当前适配器支持版本 1。</summary>
        public int SchemaVersion { get; set; }

        /// <summary>控制器 IPv4 地址。默认仿真模式只能使用本机地址。</summary>
        public string Address { get; set; }

        /// <summary>是否显式连接网口实体控制器，缺省为 false，只允许本机仿真器。</summary>
        public bool ConnectPhysicalController { get; set; }

        /// <summary>轴运动等待控制器完成的超时时间，单位为毫秒。</summary>
        public int MotionTimeoutMilliseconds { get; set; }

        /// <summary>检查连接模式、地址及超时，防止原有仿真配置误连实体控制器。</summary>
        public void Validate()
        {
            if (SchemaVersion != 1)
            {
                throw new InvalidOperationException("正运动控制器配置只支持 schemaVersion 1。");
            }

            IPAddress address;
            if (!IPAddress.TryParse(Address, out address)
                || address.AddressFamily != AddressFamily.InterNetwork
                || address.Equals(IPAddress.Any)
                || address.Equals(IPAddress.Broadcast)
                || address.GetAddressBytes()[0] == 0 || address.GetAddressBytes()[0] >= 224)
            {
                throw new InvalidOperationException("正运动控制器地址必须是有效的 IPv4 单播地址。");
            }

            if (!ConnectPhysicalController && !string.Equals(Address, "127.0.0.1", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "仿真模式只允许连接本机 127.0.0.1。连接实体网口控制器须显式设置 ConnectPhysicalController。");
            }

            if (ConnectPhysicalController && IPAddress.IsLoopback(address))
            {
                throw new InvalidOperationException("实体控制器模式不能使用本机回环地址。");
            }

            if (MotionTimeoutMilliseconds <= 0)
            {
                throw new InvalidOperationException("MotionTimeoutMilliseconds 必须大于 0。");
            }
        }
    }
}
