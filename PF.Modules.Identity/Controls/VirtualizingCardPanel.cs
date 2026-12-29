using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace PF.Modules.Identity.Controls
{
    /// <summary>
    /// 等宽等高卡片的换行面板，只生成可见的行，账号多时进入页面不卡顿。
    /// 每行列数按宽度自动算，卡片拉伸铺满整行；卡片高度取内容的实际高度（要求每张卡片一样高）。
    /// </summary>
    public class VirtualizingCardPanel : VirtualizingPanel, IScrollInfo
    {
        private double _itemHeight = 200;
        private double _itemWidth;
        private int _columns = 1;
        private Size _extent, _viewport;
        private double _offset;

        /// <summary>卡片最小宽度，放得下几张就排几列</summary>
        public double MinItemWidth { get; set; } = 260;

        /// <summary>卡片间距</summary>
        public double Gap { get; set; } = 12;

        private double RowHeight => _itemHeight + Gap;

        /// <inheritdoc/>
        protected override Size MeasureOverride(Size availableSize)
        {
            int count = ItemsControl.GetItemsOwner(this)?.Items.Count ?? 0;
            double width = double.IsInfinity(availableSize.Width) ? MinItemWidth : availableSize.Width;
            _columns = Math.Max(1, (int)((width + Gap) / (MinItemWidth + Gap)));
            _itemWidth = Math.Max(0, (width - Gap * (_columns - 1)) / _columns);

            // 先按上次的卡片高度生成；实际高度不同（首次、切换界面密度）时按新高度再来一遍
            for (int pass = 0; pass < 2; pass++)
            {
                int rows = (count + _columns - 1) / _columns;
                double extent = Math.Max(0, rows * RowHeight - Gap);
                double viewport = double.IsInfinity(availableSize.Height) ? extent : availableSize.Height;
                UpdateScrollInfo(new Size(width, extent), new Size(width, viewport));

                int first = Math.Min(count, (int)(_offset / RowHeight) * _columns);
                int last = Math.Min(count, ((int)((_offset + viewport) / RowHeight) + 1) * _columns) - 1;
                double measured = Realize(first, last);
                Recycle(first, last);
                if (measured <= 0 || Math.Abs(measured - _itemHeight) < 0.5) break;
                _itemHeight = measured;
            }
            return new Size(width, Math.Min(_extent.Height, _viewport.Height));
        }

        /// <summary>生成并测量指定范围的卡片，返回最高的一张的高度</summary>
        private double Realize(int first, int last)
        {
            _ = InternalChildren; // 访问一次才会创建 ItemContainerGenerator
            if (last < first) return 0;

            double height = 0;
            var generator = ItemContainerGenerator;
            var start = generator.GeneratorPositionFromIndex(first);
            int childIndex = start.Offset == 0 ? start.Index : start.Index + 1;
            using (generator.StartAt(start, GeneratorDirection.Forward, true))
            {
                for (int i = first; i <= last; i++, childIndex++)
                {
                    if (generator.GenerateNext(out bool isNew) is not UIElement child) break;
                    if (isNew)
                    {
                        if (childIndex >= InternalChildren.Count) AddInternalChild(child);
                        else InsertInternalChild(childIndex, child);
                        generator.PrepareItemContainer(child);
                    }
                    child.Measure(new Size(_itemWidth, double.PositiveInfinity));
                    height = Math.Max(height, child.DesiredSize.Height);
                }
            }
            return height;
        }

        private void Recycle(int first, int last)
        {
            var generator = ItemContainerGenerator;
            for (int i = InternalChildren.Count - 1; i >= 0; i--)
            {
                var position = new GeneratorPosition(i, 0);
                int index = generator.IndexFromGeneratorPosition(position);
                if (index >= first && index <= last) continue;
                generator.Remove(position, 1);
                RemoveInternalChildRange(i, 1);
            }
        }

        /// <inheritdoc/>
        protected override Size ArrangeOverride(Size finalSize)
        {
            for (int i = 0; i < InternalChildren.Count; i++)
            {
                int index = ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
                if (index < 0) continue;
                InternalChildren[i].Arrange(new Rect(
                    index % _columns * (_itemWidth + Gap), index / _columns * RowHeight - _offset, _itemWidth, _itemHeight));
            }
            return finalSize;
        }

        /// <inheritdoc/>
        protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
        {
            if (args.Action is NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Replace or NotifyCollectionChangedAction.Move
                && args.ItemUICount > 0)
            {
                var position = args.Action == NotifyCollectionChangedAction.Move ? args.OldPosition : args.Position;
                RemoveInternalChildRange(position.Index, args.ItemUICount);
            }
            base.OnItemsChanged(sender, args);
        }

        /// <inheritdoc/>
        protected override void BringIndexIntoView(int index)
        {
            double top = index / _columns * RowHeight;
            if (top < _offset) SetVerticalOffset(top);
            else if (top + _itemHeight > _offset + _viewport.Height) SetVerticalOffset(top + _itemHeight - _viewport.Height);
        }

        private void UpdateScrollInfo(Size extent, Size viewport)
        {
            double offset = Math.Max(0, Math.Min(_offset, extent.Height - viewport.Height));
            if (extent == _extent && viewport == _viewport && offset == _offset) return;
            (_extent, _viewport, _offset) = (extent, viewport, offset);
            ScrollOwner?.InvalidateScrollInfo();
        }

        #region IScrollInfo（只支持纵向）

        /// <inheritdoc/>
        public ScrollViewer? ScrollOwner { get; set; }
        /// <inheritdoc/>
        public bool CanVerticallyScroll { get; set; }
        /// <inheritdoc/>
        public bool CanHorizontallyScroll { get; set; }
        /// <inheritdoc/>
        public double ExtentWidth => _extent.Width;
        /// <inheritdoc/>
        public double ExtentHeight => _extent.Height;
        /// <inheritdoc/>
        public double ViewportWidth => _viewport.Width;
        /// <inheritdoc/>
        public double ViewportHeight => _viewport.Height;
        /// <inheritdoc/>
        public double HorizontalOffset => 0;
        /// <inheritdoc/>
        public double VerticalOffset => _offset;

        /// <inheritdoc/>
        public void SetVerticalOffset(double offset)
        {
            offset = Math.Max(0, Math.Min(offset, _extent.Height - _viewport.Height));
            if (offset == _offset) return;
            _offset = offset;
            ScrollOwner?.InvalidateScrollInfo();
            InvalidateMeasure();
        }

        /// <inheritdoc/>
        public void SetHorizontalOffset(double offset) { }
        /// <inheritdoc/>
        public void LineUp() => SetVerticalOffset(_offset - 40);
        /// <inheritdoc/>
        public void LineDown() => SetVerticalOffset(_offset + 40);
        /// <inheritdoc/>
        public void PageUp() => SetVerticalOffset(_offset - _viewport.Height);
        /// <inheritdoc/>
        public void PageDown() => SetVerticalOffset(_offset + _viewport.Height);
        /// <inheritdoc/>
        public void MouseWheelUp() => SetVerticalOffset(_offset - 100);
        /// <inheritdoc/>
        public void MouseWheelDown() => SetVerticalOffset(_offset + 100);
        /// <inheritdoc/>
        public void LineLeft() { }
        /// <inheritdoc/>
        public void LineRight() { }
        /// <inheritdoc/>
        public void PageLeft() { }
        /// <inheritdoc/>
        public void PageRight() { }
        /// <inheritdoc/>
        public void MouseWheelLeft() { }
        /// <inheritdoc/>
        public void MouseWheelRight() { }

        /// <inheritdoc/>
        public Rect MakeVisible(Visual visual, Rect rectangle)
        {
            for (int i = 0; i < InternalChildren.Count; i++)
            {
                if (InternalChildren[i] != visual && !InternalChildren[i].IsAncestorOf(visual)) continue;
                BringIndexIntoView(ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0)));
                break;
            }
            return rectangle;
        }

        #endregion
    }
}
