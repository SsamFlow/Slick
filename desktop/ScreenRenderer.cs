using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Slick.Models;
using Slick.Services;
using Slick.Windows;

namespace Slick;

internal static class ScreenRenderer
{
    private const int Scale = 2;
    private static readonly string[] Pages = ["display", "keys", "keys-listening", "remote", "general"];

    public static void Render(string directory)
    {
        Directory.CreateDirectory(directory);

        var preview = new AppSettings
        {
            IsActive = true,
            StartWithWindows = true,
            TargetMode = TargetMode.PowerPoint,
            // 예시 모니터 3대(가운데 주 모니터, 왼쪽 프로젝터, 오른쪽 세로형) 중 왼쪽 프로젝터를 골라요.
            TargetMonitorIndex = MonitorService.Sample[1].Index,
            TargetMonitor = MonitorService.Sample[1].ToIdentity(),
            RelayEnabled = true,
            RemotePaired = true,
            RoomCode = "SlickDemo23",
            KeyMappings = new Dictionary<int, SlideAction>
            {
                [0x22] = SlideAction.Next,
                [0x21] = SlideAction.Prev,
                [0x42] = SlideAction.BlackScreen
            }
        };

        foreach (bool dark in new[] { false, true })
        {
            Theme.SetDark(dark);
            string suffix = dark ? "-dark.png" : ".png";
            for (int i = 0; i < Pages.Length; i++)
            {
                string page = Pages[i];
                using var window = new UnshownWindow(new SettingsWindow(preview));
                ((SettingsWindow)window.Value).SetPreviewPage(i < 2 ? i : i - 1,
                    listening: page == "keys-listening", saved: i == 0,
                    updateVersion: page == "general" ? new Version(1, 2, 0) : null);
                Save(window.DetachContent(), Path.Combine(directory, "settings-" + page + suffix));
            }

            var other = preview.Copy();
            other.TargetMode = TargetMode.OtherApp;
            using (var window = new UnshownWindow(new SettingsWindow(other)))
                Save(window.DetachContent(), Path.Combine(directory, "settings-display-other" + suffix));

            string remoteUrl = $"{preview.RemoteWebBaseUrl}/remote#r={Uri.EscapeDataString(preview.RoomCode)}";
            using (var window = new UnshownWindow(new QrRemoteWindow(remoteUrl)))
                Save(window.DetachContent(), Path.Combine(directory, "qr" + suffix));

            using (var window = new UnshownWindow(new OsdWindow()))
            {
                ((OsdWindow)window.Value).SetAction(SlideAction.Next, new PowerPointStatus(true, 12, 30, false), "");
                Save(OsdStage(window.DetachContent()), Path.Combine(directory, "osd" + suffix));
            }

            Save(new TrayMenuPreview(TargetMode.OtherApp), Path.Combine(directory, "tray-menu" + suffix));
        }
    }

    private static FrameworkElement OsdStage(FrameworkElement toast)
    {
        var stage = new Grid();
        var slide = new Border { Margin = (Thickness)Application.Current.FindResource("PreviewSlideMargin") };
        slide.SetResourceReference(Border.BackgroundProperty, "PreviewSlide");
        slide.SetResourceReference(Border.CornerRadiusProperty, "RadiusSmall");
        stage.Children.Add(slide);
        toast.HorizontalAlignment = HorizontalAlignment.Right;
        toast.VerticalAlignment = VerticalAlignment.Bottom;
        toast.SetResourceReference(FrameworkElement.MarginProperty, "OsdInset");
        stage.Children.Add(toast);

        var frame = new Border { Width = 520, Height = 200, Child = stage };
        frame.SetResourceReference(Border.BackgroundProperty, "PreviewStage");
        frame.SetResourceReference(Border.CornerRadiusProperty, "RadiusCard");
        return frame;
    }

    private static void Save(FrameworkElement content, string path)
    {
        content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = new Size(Math.Ceiling(content.DesiredSize.Width), Math.Ceiling(content.DesiredSize.Height));
        content.Arrange(new Rect(size));
        content.UpdateLayout();

        var bitmap = new RenderTargetBitmap((int)size.Width * Scale, (int)size.Height * Scale,
            96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private sealed class UnshownWindow(Window window) : IDisposable
    {
        public Window Value => window;

        public FrameworkElement DetachContent()
        {
            var content = (FrameworkElement)window.Content;
            var nameScope = NameScope.GetNameScope(window);
            window.Content = null;
            if (nameScope is not null)
                NameScope.SetNameScope(content, nameScope);
            if (!double.IsNaN(window.Width))
                content.Width = window.Width;
            if (!double.IsNaN(window.Height))
                content.Height = window.Height;
            return content;
        }

        public void Dispose() => window.Close();
    }
}
