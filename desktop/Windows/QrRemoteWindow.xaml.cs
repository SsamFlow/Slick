using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QRCoder;
using Slick.Services;

namespace Slick.Windows;

public partial class QrRemoteWindow : Window
{
    private const string ScanHint = "카메라로 찍으면 바로 열려요";
    private readonly SlideCoordinator? _coordinator;
    private readonly DispatcherTimer _hintTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private string? _url;

    public QrRemoteWindow(SlideCoordinator coordinator) : this()
    {
        _coordinator = coordinator;
        coordinator.RelayStateUpdated += Refresh;
        coordinator.StateUpdated += Refresh;
        Closed += (_, _) =>
        {
            _hintTimer.Stop();
            coordinator.RelayStateUpdated -= Refresh;
            coordinator.StateUpdated -= Refresh;
        };
        Refresh();
    }

    internal QrRemoteWindow(string previewUrl) : this()
    {
        SetQr(previewUrl);
        SetConnectionStatus(RelayPill, RelayStatusText, RelayConnectionState.Connected, 1, true);
    }

    private QrRemoteWindow()
    {
        InitializeComponent();
        _hintTimer.Tick += (_, _) =>
        {
            _hintTimer.Stop();
            HintText.Text = QrImage.Source is null ? "주소가 너무 길어요. 일반에서 확인해 주세요." : ScanHint;
        };
    }

    private void Refresh()
    {
        if (_coordinator is null) return;
        SetQr(_coordinator.GetMobileRemoteUrl());
        var relay = _coordinator.RelayService;
        SetConnectionStatus(RelayPill, RelayStatusText, relay.State, relay.ConnectedRemotesCount, _coordinator.Settings.RelayEnabled);
        RelayPill.ToolTip = relay.LastError;
    }

    private void SetQr(string url)
    {
        if (_url == url) return;
        _url = url;
        _hintTimer.Stop();

        if (System.Text.Encoding.UTF8.GetByteCount(url) > 2000)
        {
            QrImage.Source = null;
            HintText.Text = "주소가 너무 길어요. 일반에서 확인해 주세요.";
            return;
        }

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
        var pngQr = new PngByteQRCode(data);
        using var stream = new MemoryStream(pngQr.GetGraphic(10));
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        QrImage.Source = bitmap;
        HintText.Text = ScanHint;
    }

    internal static void SetConnectionStatus(Border pill, TextBlock label, RelayConnectionState state, int count, bool enabled)
    {
        bool connected = enabled && state == RelayConnectionState.Connected && count > 0;
        bool waiting = enabled && (state is RelayConnectionState.Connecting or RelayConnectionState.Connected);
        label.Text = connected ? $"● 휴대폰 {count}대 연결됨"
            : waiting ? "● 연결 기다리는 중" : "● 연결 끊김";
        pill.SetResourceReference(Border.BackgroundProperty, connected ? "OkSoft" : waiting ? "BrandSoft" : "Surface2");
        pill.SetResourceReference(TextElement.ForegroundProperty, connected ? "Ok" : waiting ? "Brand" : "Ink2");
    }

    private void OnCopyUrlClick(object sender, RoutedEventArgs e)
    {
        if (_url is null) return;
        try
        {
            Clipboard.SetText(_url);
            ShowHint("링크를 복사했어요.");
        }
        catch (ExternalException)
        {
            ShowHint("링크를 복사하지 못했어요. 다시 시도해 주세요.");
        }
    }

    private void OnRegenerateClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _coordinator?.RegenerateRoomCode();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowHint("새 QR을 만들지 못했어요. 다시 시도해 주세요.");
        }
    }

    private void ShowHint(string message)
    {
        HintText.Text = message;
        _hintTimer.Stop();
        _hintTimer.Start();
    }
}
