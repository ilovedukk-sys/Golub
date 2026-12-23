using System;
using Windows.Foundation;
using Windows.UI.Xaml.Controls;

namespace Golub.App
{
    /// <summary>Ставит элементы в ряд, а те, что не поместились, — в следующий. Готовой такой панели в Windows Phone 8.1 нет.</summary>
    public sealed class WrapPanel : Panel
    {
        protected override Size MeasureOverride(Size available)
        {
            return Place(available.Width, false);
        }

        protected override Size ArrangeOverride(Size final)
        {
            Place(final.Width, true);
            return final;
        }

        private Size Place(double width, bool isFinal)
        {
            double x = 0, y = 0, row = 0, widest = 0;
            foreach (var child in Children)
            {
                if (!isFinal)
                    child.Measure(new Size(width, double.PositiveInfinity));
                var size = child.DesiredSize;
                if (x > 0 && x + size.Width > width)
                {
                    x = 0;
                    y += row;
                    row = 0;
                }
                if (isFinal)
                    child.Arrange(new Rect(x, y, size.Width, size.Height));
                x += size.Width;
                row = Math.Max(row, size.Height);
                widest = Math.Max(widest, x);
            }
            return new Size(widest, y + row);
        }
    }
}
