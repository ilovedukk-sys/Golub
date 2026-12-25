using System;
using Golub.Screens;
using Windows.Foundation;
using Windows.UI.Xaml.Media;

namespace Golub.App
{
    /// <summary>Рисует громкость голосового столбиками.</summary>
    internal static class VoiceBars
    {
        public const int Count = 48;

        private const double Step = 4;
        private const double Thickness = 2.5;
        private const double Shortest = 2;

        public const double Width = Count * Step;

        /// <param name="voice">Громкость по времени; если отправитель её не прислал, получится ровная полоса.</param>
        public static Geometry Draw(byte[] voice, double height)
        {
            var bars = new GeometryGroup();
            for (var i = 0; i < Count; i++)
            {
                var loudest = 0;
                for (var j = voice.Length * i / Count; j < Math.Max(voice.Length * i / Count + 1, voice.Length * (i + 1) / Count) && j < voice.Length; j++)
                    loudest = Math.Max(loudest, voice[j]);
                var length = Math.Max(Shortest, height * loudest / Waveform.Max);
                bars.Children.Add(new RectangleGeometry { Rect = new Rect(i * Step, height - length, Thickness, length) });
            }
            return bars;
        }
    }
}
