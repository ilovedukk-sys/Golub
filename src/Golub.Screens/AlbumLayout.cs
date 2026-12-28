using System;
using System.Collections.Generic;
using System.Linq;

namespace Golub.Screens
{
    /// <summary>Место картинки в альбоме.</summary>
    public sealed class AlbumTile
    {
        internal AlbumTile(MessageRow row)
        {
            Row = row;
        }

        /// <summary>Сообщение с этой картинкой.</summary>
        public MessageRow Row { get; }
        public double X { get; internal set; }
        public double Y { get; internal set; }
        public double Width { get; internal set; }
        public double Height { get; internal set; }
    }

    /// <summary>
    /// Раскладывает картинки альбома по рядам. В ряду они одной высоты и вместе занимают всю ширину, а порядок сохраняется.
    /// </summary>
    internal static class AlbumLayout
    {
        private const double Gap = 3;
        private const int MaxInRow = 3;

        // Очень узкие и очень широкие картинки обрезаются по краям: иначе остальные в ряду стали бы крошечными.
        private const double MinRatio = 0.6;
        private const double MaxRatio = 2;

        /// <param name="ratios">Отношение ширины к высоте у каждой картинки.</param>
        /// <param name="width">Ширина альбома.</param>
        /// <param name="ideal">К какой высоте ряда стремиться.</param>
        /// <returns>X, Y, ширина и высота каждой картинки.</returns>
        public static double[][] Place(IReadOnlyList<double> ratios, double width, double ideal)
        {
            var fit = ratios.Select(ratio => double.IsNaN(ratio) || ratio <= 0 ? 1 : Math.Max(MinRatio, Math.Min(MaxRatio, ratio))).ToArray();
            // Лучшее разбиение для первых N картинок получается из лучших для меньшего их числа.
            var costs = new double[fit.Length + 1];
            var starts = new int[fit.Length + 1];
            for (var end = 1; end <= fit.Length; end++)
            {
                costs[end] = double.MaxValue;
                for (var start = Math.Max(0, end - MaxInRow); start < end; start++)
                {
                    var cost = costs[start] + Math.Pow(Math.Log(HeightOf(fit, start, end, width) / ideal), 2);
                    if (cost >= costs[end])
                        continue;
                    costs[end] = cost;
                    starts[end] = start;
                }
            }

            var places = new double[fit.Length][];
            var rows = new List<int>();
            for (var end = fit.Length; end > 0; end = starts[end])
                rows.Add(end);
            rows.Reverse();
            double y = 0;
            var first = 0;
            foreach (var end in rows)
            {
                var height = Math.Round(HeightOf(fit, first, end, width));
                double x = 0;
                for (var i = first; i < end; i++)
                {
                    // Последняя в ряду забирает остаток от округления, и правый край получается ровным.
                    var own = i == end - 1 ? width - x : Math.Round(fit[i] * height);
                    places[i] = new[] { x, y, own, height };
                    x += own + Gap;
                }
                y += height + Gap;
                first = end;
            }
            return places;
        }

        private static double HeightOf(double[] ratios, int start, int end, double width)
        {
            double sum = 0;
            for (var i = start; i < end; i++)
                sum += ratios[i];
            return (width - Gap * (end - start - 1)) / sum;
        }
    }
}
