using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.VendorApi.Leadshine.Native;

[assembly: InternalsVisibleTo("MotionControl.LeadshineAdapter.Checks")]

namespace MotionControl.Adapter.MotionCard.Leadshine
{
    /// <summary>雷赛单段插补 SDK 边界；只供隔离核对，不代表驱动已经支持运行插补。</summary>
    internal interface ILeadshineInterpolationSdk
    {
        /// <summary>设置坐标系速度和加减速时间；失败返回厂商错误码。</summary>
        short SetProfile(ushort card, ushort coordinate, double speed, double accelerationTime, double decelerationTime);
        /// <summary>按既有轴序提交绝对终点；失败返回厂商错误码。</summary>
        short LineAbsolute(ushort card, ushort coordinate, ushort[] axes, double[] positions, ushort mode);
        /// <summary>读取控制器坐标系运行标志；仅 0 和 1 是有效状态。</summary>
        short CheckCoordinateDone(ushort card, ushort coordinate);
        /// <summary>请求控制器按指定模式停止坐标系。</summary>
        short StopCoordinate(ushort card, ushort coordinate, ushort stopMode);
    }

    /// <summary>雷赛 LTDMC 原始调用；具体卡型、坐标系、单位和 SDK 版本仍须单独验证。</summary>
    internal sealed class LeadshineInterpolationSdk : ILeadshineInterpolationSdk
    {
        /// <summary>设置单段矢量曲线，起始和停止速度为零。</summary>
        public short SetProfile(ushort card, ushort coordinate, double speed, double accelerationTime, double decelerationTime)
        { return LTDMC.dmc_set_vector_profile_unit(card, coordinate, 0, speed, accelerationTime, decelerationTime, 0); }

        /// <summary>调用雷赛单段直线插补；实际运动不得绕过设备命令门禁。</summary>
        public short LineAbsolute(ushort card, ushort coordinate, ushort[] axes, double[] positions, ushort mode)
        { return LTDMC.dmc_line_unit(card, coordinate, checked((ushort)axes.Length), axes, positions, mode); }

        /// <summary>读取坐标系运行标志，结果仍须结合各轴状态复核。</summary>
        public short CheckCoordinateDone(ushort card, ushort coordinate)
        { return LTDMC.dmc_check_done_multicoor(card, coordinate); }

        /// <summary>请求坐标系停止；返回成功不代表全部轴已停稳。</summary>
        public short StopCoordinate(ushort card, ushort coordinate, ushort stopMode)
        { return LTDMC.dmc_stop_multicoor(card, coordinate, stopMode); }
    }

    /// <summary>
    /// 单段插补参数换算和 SDK 返回值检查；尚未与轴锁、派发凭证和停车收尾接入，不能用于设备运行。
    /// </summary>
    internal sealed class LeadshineLinearInterpolationCommand
    {
        /// <summary>可注入的厂商接口。</summary>
        private readonly ILeadshineInterpolationSdk sdk;

        /// <summary>创建单段命令转换器。</summary>
        public LeadshineLinearInterpolationCommand(ILeadshineInterpolationSdk sdk)
        { this.sdk = sdk ?? throw new ArgumentNullException(nameof(sdk)); }

        /// <summary>读取坐标系停止标志，未知状态报告错误；调用方必须另外确认所有轴反馈。</summary>
        public bool IsCoordinateStopped(ushort card, ushort coordinate)
        {
            short state = sdk.CheckCoordinateDone(card, coordinate);
            if (state == 0) return false;
            if (state == 1) return true;
            throw new InvalidOperationException("雷赛插补坐标系状态未知，返回值：" + state);
        }

        /// <summary>请求坐标系减速停止；该操作不等于已确认轴组停稳。</summary>
        public void StopCoordinate(ushort card, ushort coordinate)
        {
            short result = sdk.StopCoordinate(card, coordinate, 0);
            if (result != 0) throw new InvalidOperationException("雷赛插补坐标系停止失败，错误码：" + result);
        }

        /// <summary>校验目标并按曲线、路径顺序下发；调用方必须负责状态、互锁、组占用和未知状态收尾。</summary>
        public void Send(ushort card, ushort coordinate, ushort[] axes, double[] positions, AxisMotionProfile profile)
        {
            if (axes == null || positions == null || axes.Length < 2 || axes.Length != positions.Length || axes.Length > ushort.MaxValue)
                throw new ArgumentException("雷赛插补轴与位置数量无效。");
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            var unique = new HashSet<ushort>();
            for (int index = 0; index < axes.Length; index++)
                if (!unique.Add(axes[index]) || double.IsNaN(positions[index]) || double.IsInfinity(positions[index]))
                    throw new ArgumentException("雷赛插补轴重复或目标位置无效。");
            double accelerationTime = profile.Speed / profile.Acceleration;
            double decelerationTime = profile.Speed / profile.Deceleration;
            if (double.IsInfinity(accelerationTime) || double.IsNaN(accelerationTime) || accelerationTime <= 0
                || double.IsInfinity(decelerationTime) || double.IsNaN(decelerationTime) || decelerationTime <= 0)
                throw new ArgumentException("雷赛插补加减速时间无效。");
            short result = sdk.SetProfile(card, coordinate, profile.Speed, accelerationTime, decelerationTime);
            if (result != 0) throw new InvalidOperationException("设置雷赛插补曲线失败，错误码：" + result);
            result = sdk.LineAbsolute(card, coordinate, axes, positions, 1);
            if (result != 0) throw new InvalidOperationException("发送雷赛插补失败，错误码：" + result + "；设备状态需要核查。");
        }
    }
}
