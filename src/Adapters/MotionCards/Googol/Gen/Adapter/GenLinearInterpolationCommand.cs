using System;
using System.Runtime.CompilerServices;
using MotionControl.VendorApi.Googol.Gen;

[assembly: InternalsVisibleTo("MotionControl.Adapter.MotionCard.Googol.Gen.Checks")]

namespace MotionControl.Adapter.MotionCard.Googol.Gen
{
    /// <summary>固高 GEN 二维插补 SDK 调用边界；不负责会话、资源及轴安全，不能独立用于设备运行。</summary>
    internal interface IGenInterpolationSdk
    {
        /// <summary>设置已校验的坐标系映射。</summary>
        short SetCoordinate(short core, short coordinate, ref GenNative.CoordinateParameters prm);
        /// <summary>清除指定 FIFO。</summary>
        short Clear(short core, short coordinate, short fifo);
        /// <summary>向 FIFO 写入二维直线，参数使用控制器脉冲单位。</summary>
        short LineXY(short core, short coordinate, int x, int y, double velocity, double acceleration, double endVelocity, short fifo);
        /// <summary>按掩码启动坐标系。</summary>
        short Start(short core, short mask, short option);
        /// <summary>查询 FIFO 运行状态和完成段数。</summary>
        short Status(short core, short coordinate, out short running, out int segment, short fifo);
    }

    /// <summary>调用目标设备安装的 GEN 原生库；未在实际 SDK 上验证。</summary>
    internal sealed class GenInterpolationSdk : IGenInterpolationSdk
    {
        /// <summary>设置坐标系参数。</summary>
        public short SetCoordinate(short core, short coordinate, ref GenNative.CoordinateParameters prm) => GenNative.GTN_SetCrdPrm(core, coordinate, ref prm);
        /// <summary>清空缓存。</summary>
        public short Clear(short core, short coordinate, short fifo) => GenNative.GTN_CrdClear(core, coordinate, fifo);
        /// <summary>写入二维直线。</summary>
        public short LineXY(short core, short coordinate, int x, int y, double velocity, double acceleration, double endVelocity, short fifo) => GenNative.GTN_LnXY(core, coordinate, x, y, velocity, acceleration, endVelocity, fifo);
        /// <summary>启动坐标系。</summary>
        public short Start(short core, short mask, short option) => GenNative.GTN_CrdStart(core, mask, option);
        /// <summary>读取坐标系状态。</summary>
        public short Status(short core, short coordinate, out short running, out int segment, short fifo) => GenNative.GTN_CrdStatus(core, coordinate, out running, out segment, fifo);
    }

    /// <summary>仅供隔离核对的 GEN 二维单段指令序列；不得跳过现有连接、轴和安全门禁。</summary>
    internal sealed class GenLinearInterpolationCommand
    {
        private readonly IGenInterpolationSdk sdk;
        /// <summary>创建可注入 SDK 的指令序列。</summary>
        public GenLinearInterpolationCommand(IGenInterpolationSdk sdk) { this.sdk = sdk ?? throw new ArgumentNullException(nameof(sdk)); }
        /// <summary>设置坐标系、清缓冲、写段并启动；参数均已转换为控制器脉冲单位。</summary>
        public void ConfigureAndStart(short core, short coordinate, short fifo, GenNative.CoordinateParameters prm, int x, int y, double speed, double acceleration)
        {
            if (core < 1 || coordinate < 1 || coordinate > 2 || fifo < 0 || fifo > 1 || prm.Dimension != 2
                || prm.Profile == null || prm.Profile.Length != 8 || prm.OriginPosition == null || prm.OriginPosition.Length != 8)
                throw new ArgumentException("GEN 二维坐标系参数无效。");
            int xCount = 0, yCount = 0;
            foreach (short map in prm.Profile) { if (map == 1) xCount++; else if (map == 2) yCount++; else if (map != 0) throw new ArgumentException("GEN 坐标轴映射无效。"); }
            if (xCount != 1 || yCount != 1 || x < -1073741824 || x > 1073741823 || y < -1073741824 || y > 1073741823)
                throw new ArgumentException("GEN 二维映射或目标超出范围。");
            if (!Valid(speed) || !Valid(acceleration) || !Valid(prm.MaxVelocity) || !Valid(prm.MaxAcceleration)
                || speed > prm.MaxVelocity || acceleration > prm.MaxAcceleration)
                throw new ArgumentException("GEN 速度或加速度超出坐标系范围。");
            Check(sdk.SetCoordinate(core, coordinate, ref prm), "设置坐标系");
            Check(sdk.Clear(core, coordinate, fifo), "清除 FIFO");
            Check(sdk.LineXY(core, coordinate, x, y, speed, acceleration, 0, fifo), "写入直线段");
            short mask = (short)(1 << (coordinate - 1));
            Check(sdk.Start(core, mask, fifo == 0 ? (short)0 : mask), "启动坐标系");
        }
        /// <summary>读取坐标系运行状态和完成段数；不能代替轴的到位反馈。</summary>
        public void ReadStatus(short core, short coordinate, short fifo, out short running, out int segment)
        {
            Check(sdk.Status(core, coordinate, out running, out segment, fifo), "读取坐标系状态");
            if ((running != 0 && running != 1) || segment < 0) throw new InvalidOperationException("GEN 坐标系状态无效。");
        }
        /// <summary>验证厂商手册要求的速度范围。</summary>
        private static bool Valid(double value) => !double.IsNaN(value) && !double.IsInfinity(value) && value > 0 && value < 32767;
        /// <summary>保留原始厂商返回码。</summary>
        private static void Check(short result, string action) { if (result != 0) throw new InvalidOperationException("固高 GEN " + action + "失败，错误码：" + result); }
    }
}
