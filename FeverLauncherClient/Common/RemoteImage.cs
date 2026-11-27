using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FeverLauncherClient.Common
{
    /// <summary>
    /// Attached property that loads an HTTP image in the background and applies it
    /// to an <see cref="Image"/> (as Source) or to a <see cref="Border"/>
    /// (as an <see cref="ImageBrush"/> background, which keeps rounded corners).
    /// Failures are silent: the placeholder underneath simply stays visible.
    /// </summary>
    public static class RemoteImage
    {
        private const int DecodeWidth = 800;
        private const int CacheLimit = 160;

        private static readonly HttpClient Client = CreateClient();
        private static readonly ConcurrentDictionary<string, BitmapImage> Cache =
            new ConcurrentDictionary<string, BitmapImage>(StringComparer.Ordinal);
        private static readonly ConcurrentDictionary<string, Task<BitmapImage>> InFlight =
            new ConcurrentDictionary<string, Task<BitmapImage>>(StringComparer.Ordinal);
        private static readonly object LoadGate = new object();

        public static readonly DependencyProperty SourceProperty = DependencyProperty.RegisterAttached(
            "Source",
            typeof(string),
            typeof(RemoteImage),
            new PropertyMetadata(null, OnSourceChanged));

        public static void SetSource(DependencyObject element, string value)
        {
            if (element == null)
            {
                throw new ArgumentNullException(nameof(element));
            }

            element.SetValue(SourceProperty, value);
        }

        public static string GetSource(DependencyObject element)
        {
            if (element == null)
            {
                throw new ArgumentNullException(nameof(element));
            }

            return (string)element.GetValue(SourceProperty);
        }

        private static async void OnSourceChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
        {
            string url = args.NewValue as string;
            var image = sender as Image;
            var border = sender as Border;

            if (image == null && border == null)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(url))
            {
                Apply(image, border, null);
                return;
            }

            string normalized = url.Trim();
            BitmapImage bitmap = await LoadAsync(normalized).ConfigureAwait(true);

            // The element may have been recycled by virtualization in the meantime.
            if (!string.Equals(GetSource(sender), url, StringComparison.Ordinal))
            {
                return;
            }

            Apply(image, border, bitmap);
        }

        private static void Apply(Image image, Border border, BitmapImage bitmap)
        {
            if (image != null)
            {
                image.Source = bitmap;
                return;
            }

            if (border == null)
            {
                return;
            }

            border.Background = bitmap == null
                ? null
                : new ImageBrush(bitmap)
                {
                    Stretch = Stretch.UniformToFill,
                    AlignmentX = AlignmentX.Center,
                    AlignmentY = AlignmentY.Center
                };
        }

        private static Task<BitmapImage> LoadAsync(string url)
        {
            BitmapImage cached;
            if (Cache.TryGetValue(url, out cached))
            {
                return Task.FromResult(cached);
            }

            lock (LoadGate)
            {
                if (Cache.TryGetValue(url, out cached))
                {
                    return Task.FromResult(cached);
                }

                Task<BitmapImage> pending;
                if (InFlight.TryGetValue(url, out pending))
                {
                    return pending;
                }

                pending = DownloadAsync(url);
                InFlight[url] = pending;
                return pending;
            }
        }

        private static async Task<BitmapImage> DownloadAsync(string url)
        {
            try
            {
                using (HttpResponseMessage response = await Client
                    .GetAsync(url, HttpCompletionOption.ResponseContentRead)
                    .ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        return null;
                    }

                    byte[] bytes = await response.Content
                        .ReadAsByteArrayAsync()
                        .ConfigureAwait(false);

                    BitmapImage bitmap = Decode(bytes);
                    if (bitmap != null)
                    {
                        if (Cache.Count > CacheLimit)
                        {
                            Cache.Clear();
                        }

                        Cache[url] = bitmap;
                    }

                    return bitmap;
                }
            }
            catch (Exception)
            {
                // A missing cover must never break the list.
                return null;
            }
            finally
            {
                Task<BitmapImage> ignored;
                InFlight.TryRemove(url, out ignored);
            }
        }

        private static BitmapImage Decode(byte[] bytes)
        {
            try
            {
                using (var stream = new MemoryStream(bytes))
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                    bitmap.DecodePixelWidth = DecodeWidth;
                    bitmap.StreamSource = stream;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    return bitmap;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static HttpClient CreateClient()
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression =
                    System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
            };

            HttpClient client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
            client.DefaultRequestHeaders.TryAddWithoutValidation(
                "User-Agent",
                "FeverGamePlatform");
            client.DefaultRequestHeaders.TryAddWithoutValidation(
                "Accept",
                "image/avif,image/webp,image/png,image/*,*/*;q=0.8");
            return client;
        }
    }
}
