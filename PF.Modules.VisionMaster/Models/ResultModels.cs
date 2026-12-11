using PF.Core.Entities.Vision;
using PF.Vision.VisionMaster.Models;
using Prism.Mvvm;
using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace PF.Modules.VisionMaster.Models;

/// <summary>结果表格的一行（一个控制量输出或一张取回的图像）。</summary>
public sealed class ResultRow : BindableBase
{
    /// <summary>键："模块名.输出名"。</summary>
    public string Key { get; init; } = "";

    /// <summary>类型（int / float / string / ROIBOX / POINT / pointset / CIRCLE / LINE / ROIANNULUS / IMAGE）。</summary>
    public string TypeName { get; init; } = "";

    /// <summary>值个数。</summary>
    public int Count { get; init; }

    /// <summary>值（数组展开前 20 个）。</summary>
    public string ValueText { get; init; } = "";

    /// <summary>取回的图像（IMAGE 行）。</summary>
    internal VisionImage? Image { get; init; }
}

/// <summary>图上叠加的一个图形（原图像素坐标）。</summary>
public sealed class OverlayItem : BindableBase
{
    /// <summary>所属结果键（表格选中某行时只高亮它）。</summary>
    public string Key { get; init; } = "";

    /// <summary>图形。</summary>
    public Geometry Geometry { get; init; } = Geometry.Empty;

    /// <summary>是否填充（点画成实心小圆）。</summary>
    public bool IsFilled { get; init; }

    private bool _isHighlighted;
    /// <summary>是否高亮。</summary>
    public bool IsHighlighted { get => _isHighlighted; set => SetProperty(ref _isHighlighted, value); }

    private bool _isDimmed;
    /// <summary>是否变淡（选中了别的行）。</summary>
    public bool IsDimmed { get => _isDimmed; set => SetProperty(ref _isDimmed, value); }
}

/// <summary>把 <see cref="VisionMasterResult"/> 转成表格行与叠加图形。</summary>
internal static class ResultFormatter
{
    private const int MaxShownValues = 20;

    public static List<ResultRow> BuildRows(VisionMasterResult result)
    {
        var rows = new List<ResultRow>();
        foreach (var kv in result.ControlOutputs.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            var (type, count, text) = Describe(kv.Value);
            rows.Add(new ResultRow { Key = kv.Key, TypeName = type, Count = count, ValueText = text });
        }
        foreach (var kv in result.IconicOutputs.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            var img = kv.Value as VisionImage;
            rows.Add(new ResultRow
            {
                Key = kv.Key,
                TypeName = "IMAGE",
                Count = img == null ? 0 : 1,
                ValueText = img == null ? "（空）" : $"{img.Width}×{img.Height} {img.PixelFormat}",
                Image = img,
            });
        }
        return rows;
    }

    public static List<OverlayItem> BuildOverlays(VisionMasterResult result, double pointRadius)
    {
        var list = new List<OverlayItem>();
        foreach (var kv in result.ControlOutputs)
        {
            switch (kv.Value)
            {
                case VisionRect[] rects:
                    foreach (var r in rects) list.Add(Item(kv.Key, RectGeometry(r)));
                    break;
                case VisionPoint[] points:
                    foreach (var p in points) list.Add(Item(kv.Key, new EllipseGeometry(new Point(p.X, p.Y), pointRadius, pointRadius), filled: true));
                    break;
                case VisionPoint[][] sets:
                    foreach (var set in sets)
                    foreach (var p in set ?? Array.Empty<VisionPoint>())
                        list.Add(Item(kv.Key, new EllipseGeometry(new Point(p.X, p.Y), pointRadius * 0.6, pointRadius * 0.6), filled: true));
                    break;
                case VisionCircle[] circles:
                    foreach (var c in circles)
                    {
                        var g = new GeometryGroup();
                        g.Children.Add(new EllipseGeometry(new Point(c.CenterX, c.CenterY), c.Radius, c.Radius));
                        g.Children.Add(Cross(c.CenterX, c.CenterY, pointRadius * 2));
                        list.Add(Item(kv.Key, g));
                    }
                    break;
                case VisionLine[] lines:
                    foreach (var l in lines) list.Add(Item(kv.Key, new LineGeometry(new Point(l.StartX, l.StartY), new Point(l.EndX, l.EndY))));
                    break;
                case VisionAnnulus[] rings:
                    foreach (var a in rings) list.Add(Item(kv.Key, AnnulusGeometry(a)));
                    break;
            }
        }
        foreach (var o in list) o.Geometry.Freeze();
        return list;

        static OverlayItem Item(string key, Geometry g, bool filled = false) => new() { Key = key, Geometry = g, IsFilled = filled };
    }

    private static (string Type, int Count, string Text) Describe(object? value)
    {
        switch (value)
        {
            case null: return ("null", 0, "（空）");
            case int[] a: return ("int", a.Length, Join(a.Select(v => v.ToString(CultureInfo.InvariantCulture))));
            case float[] a: return ("float", a.Length, Join(a.Select(v => v.ToString("0.####", CultureInfo.InvariantCulture))));
            case string[] a: return ("string", a.Length, Join(a.Select(v => $"\"{v}\"")));
            case VisionRect[] a: return ("ROIBOX", a.Length, Join(a.Select(r => $"中心({r.CenterX:0.##}, {r.CenterY:0.##}) {r.Width:0.##}×{r.Height:0.##} ∠{r.Angle:0.##}")));
            case VisionPoint[] a: return ("POINT", a.Length, Join(a.Select(p => p.ToString())));
            case VisionPoint[][] a: return ("pointset", a.Length, Join(a.Select(s => $"[{s?.Length ?? 0} 点]")));
            case VisionCircle[] a: return ("CIRCLE", a.Length, Join(a.Select(c => c.ToString())));
            case VisionLine[] a: return ("LINE", a.Length, Join(a.Select(l => l.ToString())));
            case VisionAnnulus[] a: return ("ROIANNULUS", a.Length, Join(a.Select(r => $"圆心({r.CenterX:0.##}, {r.CenterY:0.##}) R{r.InnerRadius:0.##}~{r.OuterRadius:0.##}")));
            case IList list: return (value.GetType().Name, list.Count, Join(list.Cast<object?>().Select(o => o?.ToString() ?? "null")));
            default: return (value.GetType().Name, 1, value.ToString() ?? "");
        }
    }

    private static string Join(IEnumerable<string> items)
    {
        var all = items.ToList();
        var shown = string.Join("；", all.Take(MaxShownValues));
        return all.Count > MaxShownValues ? $"{shown} …（共 {all.Count} 个）" : shown;
    }

    private static Geometry RectGeometry(VisionRect r)
    {
        double rad = r.Angle * Math.PI / 180.0, cos = Math.Cos(rad), sin = Math.Sin(rad);
        double hw = r.Width / 2.0, hh = r.Height / 2.0;
        Point P(double dx, double dy) => new(r.CenterX + dx * cos - dy * sin, r.CenterY + dx * sin + dy * cos);
        var fig = new PathFigure { StartPoint = P(-hw, -hh), IsClosed = true };
        fig.Segments.Add(new PolyLineSegment(new[] { P(hw, -hh), P(hw, hh), P(-hw, hh) }, true));
        return new PathGeometry(new[] { fig });
    }

    private static Geometry AnnulusGeometry(VisionAnnulus a)
    {
        var g = new GeometryGroup();
        var c = new Point(a.CenterX, a.CenterY);
        if (a.AngleExtend <= 0 || a.AngleExtend >= 360)
        {
            g.Children.Add(new EllipseGeometry(c, a.OuterRadius, a.OuterRadius));
            if (a.InnerRadius > 0) g.Children.Add(new EllipseGeometry(c, a.InnerRadius, a.InnerRadius));
            return g;
        }
        g.Children.Add(Arc(c, a.OuterRadius, a.StartAngle, a.AngleExtend));
        if (a.InnerRadius > 0) g.Children.Add(Arc(c, a.InnerRadius, a.StartAngle, a.AngleExtend));
        return g;
    }

    private static Geometry Arc(Point c, double r, double startDeg, double extendDeg)
    {
        Point At(double deg) => new(c.X + r * Math.Cos(deg * Math.PI / 180), c.Y + r * Math.Sin(deg * Math.PI / 180));
        var fig = new PathFigure { StartPoint = At(startDeg) };
        fig.Segments.Add(new ArcSegment(At(startDeg + extendDeg), new Size(r, r), 0, extendDeg > 180, SweepDirection.Clockwise, true));
        return new PathGeometry(new[] { fig });
    }

    private static Geometry Cross(double x, double y, double size)
    {
        var g = new GeometryGroup();
        g.Children.Add(new LineGeometry(new Point(x - size, y), new Point(x + size, y)));
        g.Children.Add(new LineGeometry(new Point(x, y - size), new Point(x, y + size)));
        return g;
    }
}
