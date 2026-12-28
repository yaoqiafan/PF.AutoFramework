using ScottPlot;
using ScottPlot.Plottables;
using SkiaSharp;
using System;
using System.Collections.Generic;

namespace PF.Modules.Alarm.History
{
    /// <summary>
    /// 给柱子加微浮雕效果，光从左上方来。分两层：投影画在柱子下面，明暗过渡和高光画在柱子上面。
    /// 明暗只沿柱子的粗细方向变化，不沿数值方向，避免让人误以为颜色深浅代表数值。
    /// </summary>
    internal sealed class EmbossBarEffect : IPlottable
    {
        private readonly BarPlot _bars;
        private readonly bool _horizontal;
        private readonly bool _isShadow;
        private readonly SKColor _shadow;

        private EmbossBarEffect(BarPlot bars, bool horizontal, bool isShadow, Color shadow)
        {
            _bars = bars;
            _horizontal = horizontal;
            _isShadow = isShadow;
            _shadow = new SKColor(shadow.R, shadow.G, shadow.B, shadow.A);
        }

        /// <summary>给图上已有的柱子加效果</summary>
        public static void Apply(Plot plot, BarPlot bars, bool horizontal, Color shadow)
        {
            plot.PlottableList.Insert(plot.PlottableList.IndexOf(bars), new EmbossBarEffect(bars, horizontal, true, shadow));
            plot.PlottableList.Insert(plot.PlottableList.IndexOf(bars) + 1, new EmbossBarEffect(bars, horizontal, false, shadow));
        }

        public bool IsVisible { get; set; } = true;
        public IAxes Axes { get; set; } = new Axes();
        public IEnumerable<LegendItem> LegendItems => Array.Empty<LegendItem>();
        public AxisLimits GetAxisLimits() => AxisLimits.NoLimits;

        public void Render(RenderPack rp)
        {
            using var paint = new SKPaint { IsAntialias = true };
            using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 1.5f);

            foreach (var bar in _bars.Bars)
            {
                if (bar.Value <= 0) continue;
                var rect = GetRect(bar);
                float opacity = bar.FillColor.A / 255f;   // 悬停时变淡的柱子，效果跟着变淡

                if (_isShadow)
                {
                    paint.MaskFilter = blur;
                    paint.Color = _shadow.WithAlpha((byte)(_shadow.Alpha * opacity));
                    rp.Canvas.DrawRect(SKRect.Create(rect.Left + 1.5f, rect.Top + 1.5f, rect.Width, rect.Height), paint);
                    continue;
                }

                var end = _horizontal ? new SKPoint(rect.Left, rect.Bottom) : new SKPoint(rect.Right, rect.Top);
                using (var shader = SKShader.CreateLinearGradient(new SKPoint(rect.Left, rect.Top), end,
                           new[] { White(0.20f), White(0f), Black(0f), Black(0.18f) }, new[] { 0f, 0.45f, 0.55f, 1f }, SKShaderTileMode.Clamp))
                {
                    paint.Style = SKPaintStyle.Fill;
                    paint.Color = SKColors.Black;
                    paint.Shader = shader;
                    rp.Canvas.DrawRect(rect, paint);
                    paint.Shader = null;
                }

                // 上边和左边各一条细高光
                paint.Style = SKPaintStyle.Stroke;
                paint.StrokeWidth = 1;
                paint.Color = White(0.35f);
                rp.Canvas.DrawLine(rect.Left, rect.Top + 0.5f, rect.Right, rect.Top + 0.5f, paint);
                if (!_horizontal)
                    rp.Canvas.DrawLine(rect.Left + 0.5f, rect.Top + 1, rect.Left + 0.5f, rect.Bottom, paint);

                SKColor White(float a) => SKColors.White.WithAlpha((byte)(255 * a * opacity));
                SKColor Black(float a) => SKColors.Black.WithAlpha((byte)(255 * a * opacity));
            }
        }

        private SKRect GetRect(Bar bar)
        {
            double low = bar.Position - bar.Size / 2, high = bar.Position + bar.Size / 2;
            var a = Axes.GetPixel(_horizontal ? new Coordinates(bar.ValueBase, low) : new Coordinates(low, bar.ValueBase));
            var b = Axes.GetPixel(_horizontal ? new Coordinates(bar.Value, high) : new Coordinates(high, bar.Value));
            return new SKRect(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
        }
    }
}
