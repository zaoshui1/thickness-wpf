using System;
using System.Globalization;
using System.Windows;
using ThicknessStation.App.ViewModels;
using ThicknessStation.Core.Data;
using ThicknessStation.Core.Measure;

namespace ThicknessStation.App.Controls
{
    /// <summary>
    /// 数据库页“插入记录”表单：按 Product 表字段录入一条记录。
    /// 厚度与结果留空时按当前参数（基准间距 L、修正偏差、上下限）自动计算，也可手工指定。
    /// </summary>
    public partial class InsertRecordDialog : Window
    {
        private readonly MainViewModel _owner;

        public InsertRecordDialog(MainViewModel owner)
        {
            InitializeComponent();
            _owner = owner;
            // 结果选项用字符串列表：选中项即字符串，下拉框内显示与选中一致（不再用内联 ComboBoxItem 对象）
            ResultCombo.ItemsSource = new[] { "自动判定", "Pass", "Fail" };
            ResultCombo.SelectedIndex = 0;
            TimeBox.Text = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

            var measure = owner.Config.Measure;
            var judge = owner.Config.Judge;
            if (measure != null && judge != null)
            {
                if (measure.BaseGapMm <= 0 || judge.UpperLimitMm <= judge.LowerLimitMm)
                {
                    CalcText.Text = string.Format(
                        "注意：当前参数未填全（L = {0:0.0000}，上限 {1:0.0000}，下限 {2:0.0000}），先到设置页填好基准间距与上下限，自动计算才有效；也可以在“厚度/结果”里直接手填。",
                        measure.BaseGapMm, judge.UpperLimitMm, judge.LowerLimitMm);
                }
                else
                {
                    CalcText.Text = string.Format("自动计算口径：厚度 = L({0:0.0000}) − A − B + 偏差({1:0.0000})，落在 {2:0.0000} ~ {3:0.0000} mm 之间判 Pass。",
                        measure.BaseGapMm, measure.OffsetMm, judge.LowerLimitMm, judge.UpperLimitMm);
                }
            }
        }

        /// <summary>点“插入”后由调用方读取；取消时为 null。</summary>
        public ProductRecord Record { get; private set; }

        private void OnCalc(object sender, RoutedEventArgs e)
        {
            double a, b;
            if (!TryNumber(Value1Box.Text, out a) || !TryNumber(Value2Box.Text, out b))
            {
                MessageBox.Show("请先填写传感器 1 与传感器 2 的位移值（mm）。", "按参数计算", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var calc = ThicknessCalculator.Compute(a, b, _owner.Config);
            ThicknessBox.Text = ThicknessCalculator.Format(calc.Thickness);
            ResultCombo.SelectedIndex = calc.Pass ? 1 : 2;
            CalcText.Text = string.Format("按参数计算：厚度 {0} mm，结果 {1}（判定值 {2} mm）。",
                ThicknessCalculator.Format(calc.Thickness), calc.Result, ThicknessCalculator.Format(calc.JudgeValue));
        }

        private void OnOk(object sender, RoutedEventArgs e)
        {
            DateTime time;
            if (!DateTime.TryParseExact(TimeBox.Text.Trim(), new[] { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out time))
            {
                MessageBox.Show("时间格式不正确，示例：2026-12-27 08:30:00。", "插入记录", MessageBoxButton.OK, MessageBoxImage.Warning);
                TimeBox.Focus();
                return;
            }

            double a, b;
            if (!TryNumber(Value1Box.Text, out a))
            {
                MessageBox.Show("传感器 1 位移必须是数字（mm）。", "插入记录", MessageBoxButton.OK, MessageBoxImage.Warning);
                Value1Box.Focus();
                return;
            }
            if (!TryNumber(Value2Box.Text, out b))
            {
                MessageBox.Show("传感器 2 位移必须是数字（mm）。", "插入记录", MessageBoxButton.OK, MessageBoxImage.Warning);
                Value2Box.Focus();
                return;
            }

            var calc = ThicknessCalculator.Compute(a, b, _owner.Config);

            double thickness = calc.Thickness;
            string text = ThicknessBox.Text.Trim();
            if (text.Length > 0 && !TryNumber(text, out thickness))
            {
                MessageBox.Show("厚度必须是数字（mm），留空则按参数自动计算。", "插入记录", MessageBoxButton.OK, MessageBoxImage.Warning);
                ThicknessBox.Focus();
                return;
            }

            string result;
            switch (ResultCombo.SelectedIndex)
            {
                case 1: result = "Pass"; break;
                case 2: result = "Fail"; break;
                default: result = calc.Result; break;
            }

            Record = new ProductRecord
            {
                Time = time,
                Sn = ResolveSn(time),
                Value1 = a,
                Value2 = b,
                Thickness = thickness,
                Result = result,
                RunLogPath = string.Empty,
                ReportPath = string.Empty
            };
            DialogResult = true;
        }

        /// <summary>工件号留空时按“前缀 + yyyyMMdd-当日序号”续编。</summary>
        private string ResolveSn(DateTime time)
        {
            string manual = SnBox.Text.Trim();
            if (manual.Length > 0) return manual;

            var files = _owner.Config.Files;
            string prefix = files == null || string.IsNullOrWhiteSpace(files.SnPrefix) ? string.Empty : files.SnPrefix.Trim();

            int next = 1;
            try
            {
                next = _owner.Store.GetMaxDailySequence(prefix, time) + 1;
            }
            catch (Exception)
            {
                next = 1;
            }
            return prefix + time.ToString("yyyyMMdd") + "-" + next.ToString("0000");
        }

        private static bool TryNumber(string text, out double value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                || double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out value);
        }
    }
}
