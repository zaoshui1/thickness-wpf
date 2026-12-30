using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace ThicknessStation.App.Controls
{
    /// <summary>
    /// 实时曲线：传感器1、传感器2、厚度、上限、下限共 5 条。
    /// 厚度与上下限、两路位移量级差得多（位移几毫米、厚度几十毫米），同轴画会把曲线压成重合的直线，
    /// 因此上下分两区共用时间轴：上区厚度＋上下限，下区两路位移，各自的纵轴按自身数据自适应。
    /// 保留最近 180 个采样点；上下限随每次采样的参数一起记，改参数后曲线在对应位置折上去。
    /// </summary>
    public sealed class TrendChart : FrameworkElement
    {
        private sealed class Sample
        {
            public DateTime Time;
            public double A;
            public double B;
            public double T;
            public double Upper;
            public double Lower;
        }

        private sealed class LegendItem
        {
            public Brush Brush;
            public string Text;
            public bool Dashed;

            public LegendItem(Brush brush, string text, bool dashed)
            {
                Brush = brush;
                Text = text;
                Dashed = dashed;
            }
        }

        private static readonly Brush GridBrush = Freeze(Color.FromRgb(0xED, 0xF0, 0xF5));
        private static readonly Brush AxisBrush = Freeze(Color.FromRgb(0xD3, 0xDA, 0xE4));
        private static readonly Brush TextBrush = Freeze(Color.FromRgb(0x66, 0x74, 0x8A));
        private static readonly Brush CaptionBrush = Freeze(Color.FromRgb(0x8A, 0x95, 0xA6));
        private static readonly Brush LineA = Freeze(Color.FromRgb(0x25, 0x63, 0xEB));
        private static readonly Brush LineB = Freeze(Color.FromRgb(0xF5, 0x9E, 0x0B));
        private static readonly Brush LineT = Freeze(Color.FromRgb(0x16, 0xA3, 0x4A));
        private static readonly Brush LineUpper = Freeze(Color.FromRgb(0xDC, 0x26, 0x26));
        private static readonly Brush LineLower = Freeze(Color.FromRgb(0x7C, 0x3A, 0xED));
        private static readonly Brush Empty = Freeze(Color.FromRgb(0xB4, 0xBE, 0xCC));

        private const int Capacity = 180;
        private readonly List<Sample> _points = new List<Sample>(Capacity);

        private static Brush Freeze(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        public bool HasSamples
        {
            get { return _points.Count > 0; }
        }

        /// <summary>一次采样：两路位移、厚度，以及采样当时的判定上下限。</summary>
        public void AddPoint(DateTime time, double a, double b, double thickness, double upper, double lower)
        {
            _points.Add(new Sample { Time = time, A = a, B = b, T = thickness, Upper = upper, Lower = lower });
            if (_points.Count > Capacity) _points.RemoveRange(0, _points.Count - Capacity);
            InvalidateVisual();
        }

        public void Clear()
        {
            _points.Clear();
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth;
            double h = ActualHeight;
            if (w <= 0 || h <= 0) return;

            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));

            const double left = 64, right = 16, top = 40, bottom = 34, gap = 40;
            double width = Math.Max(1, w - left - right);
            double usable = Math.Max(40, h - top - bottom - gap);
            double topH = usable * 0.58;
            double botH = usable - topH;

            var topPlot = new Rect(left, top, width, topH);
            var botPlot = new Rect(left, top + topH + gap, width, botH);

            var typeface = new Typeface(new FontFamily("Microsoft YaHei"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var gridPen = new Pen(GridBrush, 1);
            var axisPen = new Pen(AxisBrush, 1);

            DrawLegend(dc, typeface, dpi);
            DrawCaption(dc, typeface, dpi, "厚度 / 上下限（mm）", topPlot.Left, topPlot.Top - 16);
            DrawCaption(dc, typeface, dpi, "位移（mm）", botPlot.Left, botPlot.Top - 16);

            if (_points.Count == 0)
            {
                var empty = new FormattedText("暂无采样数据（等待测量）", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 12.5, Empty, dpi);
                dc.DrawText(empty, new Point(topPlot.Left + (topPlot.Width - empty.Width) / 2, topPlot.Top + topPlot.Height / 2 - empty.Height / 2));
                dc.DrawRectangle(null, axisPen, topPlot);
                dc.DrawRectangle(null, axisPen, botPlot);
                return;
            }

            double tMin = double.MaxValue, tMax = double.MinValue;
            double dMin = double.MaxValue, dMax = double.MinValue;
            foreach (var p in _points)
            {
                tMin = Math.Min(tMin, Math.Min(p.T, Math.Min(p.Upper, p.Lower)));
                tMax = Math.Max(tMax, Math.Max(p.T, Math.Max(p.Upper, p.Lower)));
                dMin = Math.Min(dMin, Math.Min(p.A, p.B));
                dMax = Math.Max(dMax, Math.Max(p.A, p.B));
            }
            FitRange(ref tMin, ref tMax, 0.20);
            FitRange(ref dMin, ref dMax, 0.05);

            double tSpan = tMax - tMin;
            double dSpan = dMax - dMin;

            DrawGrid(dc, typeface, dpi, topPlot, tMin, tSpan, 4, "0.000", gridPen);
            DrawGrid(dc, typeface, dpi, botPlot, dMin, dSpan, 3, "0.000", gridPen);

            DrawTimeLabel(dc, typeface, dpi, botPlot, _points[0].Time, 0);
            DrawTimeLabel(dc, typeface, dpi, botPlot, _points[_points.Count / 2].Time, 0.5);
            DrawTimeLabel(dc, typeface, dpi, botPlot, _points[_points.Count - 1].Time, 1);

            dc.DrawRectangle(null, axisPen, topPlot);
            dc.DrawRectangle(null, axisPen, botPlot);

            var penUpper = new Pen(LineUpper, 1.4) { DashStyle = new DashStyle(new double[] { 5, 3 }, 0) };
            var penLower = new Pen(LineLower, 1.4) { DashStyle = new DashStyle(new double[] { 5, 3 }, 0) };
            var penA = new Pen(LineA, 1.6);
            var penB = new Pen(LineB, 1.6);
            var penT = new Pen(LineT, 2.2);

            DrawSeries(dc, topPlot, p => p.Lower, tMin, tSpan, penLower);
            DrawSeries(dc, topPlot, p => p.Upper, tMin, tSpan, penUpper);
            DrawSeries(dc, topPlot, p => p.T, tMin, tSpan, penT);
            DrawSeries(dc, botPlot, p => p.B, dMin, dSpan, penB);
            DrawSeries(dc, botPlot, p => p.A, dMin, dSpan, penA);
        }

        private static void FitRange(ref double min, ref double max, double minSpan)
        {
            double span = max - min;
            if (span < minSpan)
            {
                double center = (max + min) / 2;
                min = center - minSpan / 2;
                max = center + minSpan / 2;
            }
            else
            {
                double pad = span * 0.10;
                min -= pad;
                max += pad;
            }
        }

        private void DrawGrid(DrawingContext dc, Typeface typeface, double dpi, Rect plot, double min, double span, int divisions, string format, Pen gridPen)
        {
            for (int i = 0; i <= divisions; i++)
            {
                double y = plot.Bottom - plot.Height * i / divisions;
                dc.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));

                double v = min + span * i / divisions;
                var ft = new FormattedText(v.ToString(format, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 11, TextBrush, dpi);
                dc.DrawText(ft, new Point(plot.Left - ft.Width - 6, y - ft.Height / 2));
            }
        }

        private void DrawSeries(DrawingContext dc, Rect plot, Func<Sample, double> selector, double min, double span, Pen pen)
        {
            if (span <= 0) return;

            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                bool started = false;
                for (int i = 0; i < _points.Count; i++)
                {
                    double x = plot.Left + (i / (double)Math.Max(1, _points.Count - 1)) * plot.Width;
                    double y = plot.Bottom - (selector(_points[i]) - min) / span * plot.Height;
                    if (!started) { ctx.BeginFigure(new Point(x, y), false, false); started = true; }
                    else ctx.LineTo(new Point(x, y), true, false);
                }
            }
            geometry.Freeze();
            dc.DrawGeometry(null, pen, geometry);
        }

        private void DrawLegend(DrawingContext dc, Typeface typeface, double dpi)
        {
            var items = new[]
            {
                new LegendItem(LineA, "传感器1", false),
                new LegendItem(LineB, "传感器2", false),
                new LegendItem(LineT, "厚度", false),
                new LegendItem(LineUpper, "上限", true),
                new LegendItem(LineLower, "下限", true)
            };

            const double swatch = 16, pad = 5, span = 16, baseY = 12;
            var texts = new FormattedText[items.Length];
            double total = 0;
            for (int i = 0; i < items.Length; i++)
            {
                texts[i] = new FormattedText(items[i].Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 11.5, TextBrush, dpi);
                total += swatch + pad + texts[i].Width;
                if (i > 0) total += span;
            }

            double x = Math.Max(8, ActualWidth - total - 2);
            for (int i = 0; i < items.Length; i++)
            {
                DrawSwatch(dc, items[i], x, baseY + 4);
                dc.DrawText(texts[i], new Point(x + swatch + pad, baseY - 2));
                x += swatch + pad + texts[i].Width + span;
            }
        }

        private static void DrawSwatch(DrawingContext dc, LegendItem item, double x, double y)
        {
            if (!item.Dashed)
            {
                dc.DrawRectangle(item.Brush, null, new Rect(x, y, 16, 3));
                return;
            }

            dc.DrawRectangle(item.Brush, null, new Rect(x, y, 6, 2));
            dc.DrawRectangle(item.Brush, null, new Rect(x + 9, y, 7, 2));
        }

        private void DrawCaption(DrawingContext dc, Typeface typeface, double dpi, string text, double x, double y)
        {
            var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 10.5, CaptionBrush, dpi);
            dc.DrawText(ft, new Point(x, y));
        }

        private void DrawTimeLabel(DrawingContext dc, Typeface typeface, double dpi, Rect plot, DateTime time, double ratio)
        {
            var ft = new FormattedText(time.ToString("HH:mm:ss"), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 11, TextBrush, dpi);
            double x = plot.Left + ratio * plot.Width - ft.Width / 2;
            x = Math.Max(plot.Left, Math.Min(plot.Right - ft.Width, x));
            dc.DrawText(ft, new Point(x, plot.Bottom + 6));
        }
    }
}
