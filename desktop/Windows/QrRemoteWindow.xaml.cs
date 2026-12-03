using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using QRCoder;
using Slick.Services;

namespace Slick.Windows;

public partial class QrRemoteWindow : Window
{
    private readonly SlideCoordinator _coordinator;

    public QrRemoteWindow(SlideCoordinator coordinator)
    {
        InitializeComponent();
        _coordinator = coordinator;
        _coordinator.RelayStateUpdated += OnRelayStateUpdated;
        Closed += (_, _) => _coordinator.RelayStateUpdated -= OnRelayStateUpdated;
        RefreshQr();
    }

    public void RefreshQr()
    {
        string url = _coordinator.GetMobileRemoteUrl();
        UrlText.Text = url;

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
        var pngQr = new PngByteQRCode(data);
        byte[] bytes = pngQr.GetGraphic(10);

        using var ms = new MemoryStream(bytes);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = ms;
        bitmap.EndInit();
        bitmap.Freeze();
        QrImage.Source = bitmap;

        OnRelayStateUpdated();
    }

    private void OnRelayStateUpdated()
    {
        Dispatcher.InvokeAsync(() =>
        {
            var relay = _coordinator.RelayService;
            RelayStatusText.Text = relay.State switch
            {
                RelayConnectionState.Connected => $"연결됨 · 모바일 리모컨 {relay.ConnectedRemotesCount}대 접속 중",
                RelayConnectionState.Connecting => "SsamFlow 중계 서버 연결 중...",
                RelayConnectionState.Reconnecting => "다시 연결 중...",
                RelayConnectionState.FatalError => $"연결 오류: {relay.LastError}",
                _ => "모바일 리모컨 비활성화됨"
            };
        });
    }

    private void OnCopyUrlClick(object sender, RoutedEventArgs e)
    {
        System.Windows.Clipboard.SetText(_coordinator.GetMobileRemoteUrl());
        RelayStatusText.Text = "접속 링크를 클립보드에 복사했습니다.";
    }

    private void OnRegenerateClick(object sender, RoutedEventArgs e)
    {
        _coordinator.RegenerateRoomCode();
        RefreshQr();
    }
}
