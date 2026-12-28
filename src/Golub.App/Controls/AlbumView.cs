using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using Golub.Screens;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace Golub.App
{
    /// <summary>Картинки альбома мозаикой. Места им рассчитывает <see cref="MessageRow"/>.</summary>
    public sealed class AlbumView : UserControl
    {
        private readonly Canvas _canvas = new Canvas();
        private readonly List<Tile> _tiles = new List<Tile>();
        private CancellationTokenSource _loading = new CancellationTokenSource();
        private string _shown;

        public AlbumView()
        {
            Content = _canvas;
            HorizontalAlignment = HorizontalAlignment.Left;
            Visibility = Visibility.Collapsed;
        }

        /// <summary>Нажата картинка: передаётся её сообщение.</summary>
        internal event Action<MessageRow> Chosen;

        /// <param name="row">Строка с альбомом или без него.</param>
        internal void Show(MessageRow row)
        {
            Visibility = row.Album == null ? Visibility.Collapsed : Visibility.Visible;
            // Правка подписи или реакция не должны перерисовывать картинки.
            var name = row.Album == null ? null : string.Join(" ", row.Album.Select(tile => tile.Row.Picture.Identity + ":" + tile.Width + "x" + tile.Height));
            if (name == _shown && _tiles.Select(tile => tile.Row).SequenceEqual((row.Album ?? new AlbumTile[0]).Select(tile => tile.Row)))
                return;
            _shown = name;
            _loading.Cancel();
            _loading = new CancellationTokenSource();
            foreach (var tile in _tiles)
                tile.Close();
            _tiles.Clear();
            _canvas.Children.Clear();
            if (row.Album == null)
                return;
            _canvas.Width = row.Album.Max(tile => tile.X + tile.Width);
            _canvas.Height = row.AlbumHeight;
            foreach (var place in row.Album)
            {
                var tile = new Tile(place, _loading.Token);
                tile.View.Tapped += (sender, e) => Chosen?.Invoke(tile.Row);
                _tiles.Add(tile);
                _canvas.Children.Add(tile.View);
            }
        }

        private sealed class Tile
        {
            private readonly Image _placeholder = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            private readonly Image _picture = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            private readonly ProgressBar _progress = new ProgressBar { Maximum = 1, VerticalAlignment = VerticalAlignment.Bottom, Visibility = Visibility.Collapsed };

            public Tile(AlbumTile place, CancellationToken stop)
            {
                Row = place.Row;
                View = new Grid
                {
                    Width = place.Width, Height = place.Height, Background = new SolidColorBrush(Color.FromArgb(0x33, 0, 0, 0)),
                    Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, place.Width, place.Height) },
                };
                Canvas.SetLeft(View, place.X);
                Canvas.SetTop(View, place.Y);
                View.Children.Add(_placeholder);
                View.Children.Add(_picture);
                if (Row.VideoLength != null)
                    View.Children.Add(new Border
                    {
                        Background = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(4), Padding = new Thickness(6, 1, 6, 2), Child = new TextBlock { Text = "▶ " + Row.VideoLength, FontSize = 14, Foreground = new SolidColorBrush(Colors.White) },
                    });
                View.Children.Add(_progress);
                Row.PropertyChanged += OnChanged;
                ShowProgress();
                Load(place, stop);
            }

            public MessageRow Row { get; }
            public Grid View { get; }

            public void Close()
            {
                Row.PropertyChanged -= OnChanged;
            }

            private void OnChanged(object sender, PropertyChangedEventArgs e)
            {
                if (e.PropertyName == "Progress")
                    ShowProgress();
            }

            private void ShowProgress()
            {
                _progress.Value = Row.Progress;
                _progress.Visibility = Row.Progress > 0 ? Visibility.Visible : Visibility.Collapsed;
            }

            private async void Load(AlbumTile place, CancellationToken stop)
            {
                // Картинка заполняет место целиком и обрезается, поэтому бывает шире него.
                var width = Row.Picture.Height > 0 ? Math.Max(place.Width, place.Height * Row.Picture.Width / Row.Picture.Height) : place.Width;
                var isWanted = PhoneSettings.Current.LoadsPhotosNow || App.Client.IsFileLoaded(Row.Picture);
                var loading = isWanted ? Pictures.LoadAsync(Row.Picture, width, stop) : null;
                if (Row.Placeholder != null && loading?.IsCompleted != true)
                {
                    var placeholder = await Pictures.DecodeAsync(new MemoryStream(Row.Placeholder), 0);
                    if (!stop.IsCancellationRequested)
                        _placeholder.Source = placeholder;
                }
                var image = loading == null ? null : await loading;
                if (stop.IsCancellationRequested || image == null)
                    return;
                _picture.Source = image;
                _placeholder.Source = null;
            }
        }
    }
}
