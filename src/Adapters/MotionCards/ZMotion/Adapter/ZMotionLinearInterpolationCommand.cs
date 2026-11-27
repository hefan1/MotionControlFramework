using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.VendorApi.ZMotion.Native;

[assembly: InternalsVisibleTo("MotionControl.ZMotionInterpolation.Checks")]

namespace MotionControl.Adapter.MotionCard.ZMotion
{
    /// <summary>正运动插补 SDK 边界，供离线验证；不表示控制卡已接通插补。</summary>
    internal interface IZMotionInterpolationSdk
    {
        /// <summary>设置主轴插补速度。</summary>
        int SetSpeed(IntPtr handle, int axis, float speed);
        /// <summary>设置主轴插补加速度。</summary>
        int SetAccel(IntPtr handle, int axis, float acceleration);
        /// <summary>设置主轴插补减速度。</summary>
        int SetDecel(IntPtr handle, int axis, float deceleration);
        /// <summary>按轴列表顺序下发绝对直线。</summary>
        int MoveAbs(IntPtr handle, int[] axes, float[] positions);
        /// <summary>按轴列表下发停止；调用成功不表示轴已停稳。</summary>
        int Cancel(IntPtr handle, int[] axes, int mode);
    }

    /// <summary>官方 ZAux 原始调用；实际卡型和固件能力须单独验证。</summary>
    internal sealed class ZMotionInterpolationSdk : IZMotionInterpolationSdk
    {
        /// <summary>设置主轴速度。</summary>
        public int SetSpeed(IntPtr h, int a, float v) { return zmcaux.ZAux_Direct_SetSpeed(h, a, v); }
        /// <summary>设置主轴加速度。</summary>
        public int SetAccel(IntPtr h, int a, float v) { return zmcaux.ZAux_Direct_SetAccel(h, a, v); }
        /// <summary>设置主轴减速度。</summary>
        public int SetDecel(IntPtr h, int a, float v) { return zmcaux.ZAux_Direct_SetDecel(h, a, v); }
        /// <summary>下发绝对直线。</summary>
        public int MoveAbs(IntPtr h, int[] a, float[] p) { return zmcaux.ZAux_Direct_MoveAbs(h, a.Length, a, p); }
        /// <summary>按调用方给定模式请求停止。</summary>
        public int Cancel(IntPtr h, int[] a, int m) { return zmcaux.ZAux_Direct_CancelAxisList(h, a.Length, a, m); }
    }

    /// <summary>仅封装参数和返回码；尚未接入轴组占用、实时互锁和停止收尾，禁止用于正式设备运动。</summary>
    internal sealed class ZMotionLinearInterpolationCommand
    {
        /// <summary>可注入的原始 SDK 接口。</summary>
        private readonly IZMotionInterpolationSdk sdk;
        /// <summary>创建插补参数转换器。</summary>
        public ZMotionLinearInterpolationCommand(IZMotionInterpolationSdk sdk) { this.sdk = sdk ?? throw new ArgumentNullException(nameof(sdk)); }

        /// <summary>在首轴设置曲线并保持轴与位置顺序下发；调用方负责状态与互锁。</summary>
        public void Send(IntPtr handle, int[] axes, float[] positions, AxisMotionProfile profile)
        {
            Validate(handle, axes);
            if (positions == null || positions.Length != axes.Length) throw new ArgumentException("插补轴和位置数量不匹配。");
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            foreach (float p in positions) if (float.IsNaN(p) || float.IsInfinity(p)) throw new ArgumentException("插补位置无效。");
            float speed = ToFloat(profile.Speed), acceleration = ToFloat(profile.Acceleration), deceleration = ToFloat(profile.Deceleration);
            Check(sdk.SetSpeed(handle, axes[0], speed), "设置插补速度");
            Check(sdk.SetAccel(handle, axes[0], acceleration), "设置插补加速度");
            Check(sdk.SetDecel(handle, axes[0], deceleration), "设置插补减速度");
            Check(sdk.MoveAbs(handle, axes, positions), "下发直线插补；实际设备状态需要核查");
        }

        /// <summary>以模式 0 请求取消当前动作，不清除缓冲中的后续动作；返回后仍须逐轴核实停止和缓冲状态。</summary>
        public void Stop(IntPtr handle, int[] axes)
        {
            Validate(handle, axes);
            Check(sdk.Cancel(handle, axes, 0), "请求插补组停止");
        }
        /// <summary>拒绝无效句柄和重复轴。</summary>
        private static void Validate(IntPtr handle, int[] axes)
        {
            if (handle == IntPtr.Zero) throw new ArgumentException("控制器句柄无效。");
            if (axes == null || axes.Length < 2) throw new ArgumentException("插补至少需要两轴。");
            var unique = new HashSet<int>();
            foreach (int axis in axes) if (axis < 0 || !unique.Add(axis)) throw new ArgumentException("插补轴无效或重复。");
        }
        /// <summary>将正数工程参数转为可表示的单精度数。</summary>
        private static float ToFloat(double value)
        {
            float converted = (float)value;
            if (float.IsNaN(converted) || float.IsInfinity(converted) || converted <= 0) throw new ArgumentOutOfRangeException(nameof(value), "插补参数超出控制器可表示范围。");
            return converted;
        }
        /// <summary>报告原始 SDK 错误码。</summary>
        private static void Check(int result, string operation)
        {
            if (result != 0) throw new InvalidOperationException("正运动" + operation + "失败，错误码：" + result);
        }
    }
}
