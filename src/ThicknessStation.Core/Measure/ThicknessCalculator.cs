using System;
using ThicknessStation.Core.Config;

namespace ThicknessStation.Core.Measure
{
    /// <summary>一次厚度换算与判定的结果。</summary>
    public sealed class ThicknessResult
    {
        /// <summary>上传感器位移 A（mm）。</summary>
        public double ValueA { get; set; }
        /// <summary>下传感器位移 B（mm）。</summary>
        public double ValueB { get; set; }
        /// <summary>未修正厚度 T = L - A - B（mm）。</summary>
        public double ThicknessRaw { get; set; }
        /// <summary>修正后厚度 T + 偏差（mm），界面显示与报表用这个值。</summary>
        public double Thickness { get; set; }
        /// <summary>实际参与判定的数值（受“修正后是否参与判定”控制）。</summary>
        public double JudgeValue { get; set; }
        public bool Pass { get; set; }
        public string Result
        {
            get { return Pass ? "Pass" : "Fail"; }
        }
    }

    /// <summary>
    /// 厚度换算与判定（需求 2.5）：
    ///   T = L - A - B，加修正偏差；厚度落在上下限之间（含等于限值）判 Pass，超出判 Fail。
    /// </summary>
    public static class ThicknessCalculator
    {
        public static ThicknessResult Compute(double a, double b, ThicknessConfig config)
        {
            if (config == null) throw new ArgumentNullException("config");

            var measure = config.Measure ?? new MeasureConfig();
            var judge = config.Judge ?? new JudgeConfig();

            double raw = measure.BaseGapMm - a - b;
            double corrected = raw + measure.OffsetMm;
            double judgeValue = measure.OffsetInJudge ? corrected : raw;

            bool pass = judgeValue >= judge.LowerLimitMm && judgeValue <= judge.UpperLimitMm;

            return new ThicknessResult
            {
                ValueA = a,
                ValueB = b,
                ThicknessRaw = raw,
                Thickness = corrected,
                JudgeValue = judgeValue,
                Pass = pass
            };
        }

        /// <summary>厚度显示统一保留 4 位小数（与传感器分辨率一致）。</summary>
        public static string Format(double value)
        {
            return value.ToString("0.0000");
        }
    }
}
