using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MiniGameHub.Services;

namespace MiniGameHub.Views;

public class RemoteControlDialog : Window
{
    public RemoteControlDialog()
    {
        Title = "Điều khiển qua điện thoại (QR)";
        Width = 420;
        Height = 470;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        Background = new SolidColorBrush(Color.FromRgb(26, 22, 58));
        Foreground = Brushes.White;

        RemoteControlService.Start();
        string url = RemoteControlService.GetRemoteUrl();
        var endpoints = RemoteControlService.GetAllLocalIpEndpoints();

        Height = 515;
        var root = new StackPanel { Margin = new Thickness(20) };

        root.Children.Add(new TextBlock
        {
            Text = "📱 QUÉT MÃ QR ĐỂ ĐIỀU KHIỂN",
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(253, 224, 71)),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8)
        });

        root.Children.Add(new TextBlock
        {
            Text = "Kết nối cùng Wi-Fi, Điểm phát sóng 4G (Hotspot), hoặc Bluetooth Tethering (không cần Internet).",
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 10)
        });

        var netCombo = new ComboBox
        {
            Margin = new Thickness(0, 0, 0, 12),
            Padding = new Thickness(8, 5, 8, 5),
            FontSize = 12
        };
        foreach (var ep in endpoints)
            netCombo.Items.Add(ep.Label);
        netCombo.SelectedIndex = 0;
        root.Children.Add(netCombo);

        var qrBorder = new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 12)
        };

        var qrImage = new Image
        {
            Width = 220,
            Height = 220,
            Source = new BitmapImage(new Uri($"https://api.qrserver.com/v1/create-qr-code/?size=220x220&data={Uri.EscapeDataString(url)}"))
        };
        qrBorder.Child = qrImage;
        root.Children.Add(qrBorder);

        var urlBox = new TextBox
        {
            Text = url,
            IsReadOnly = true,
            TextAlignment = TextAlignment.Center,
            FontSize = 13,
            Padding = new Thickness(8, 6, 8, 6),
            Background = new SolidColorBrush(Color.FromRgb(15, 23, 42)),
            Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
            Margin = new Thickness(0, 0, 0, 14)
        };
        root.Children.Add(urlBox);

        netCombo.SelectionChanged += (_, _) =>
        {
            int idx = netCombo.SelectedIndex;
            if (idx >= 0 && idx < endpoints.Count)
            {
                string newUrl = RemoteControlService.GetRemoteUrlForIp(endpoints[idx].Ip);
                urlBox.Text = newUrl;
                qrImage.Source = new BitmapImage(new Uri($"https://api.qrserver.com/v1/create-qr-code/?size=220x220&data={Uri.EscapeDataString(newUrl)}"));
            }
        };

        var closeBtn = new Button
        {
            Content = "Đóng",
            Width = 100,
            Height = 34,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsCancel = true
        };
        closeBtn.Click += (_, _) => Close();
        root.Children.Add(closeBtn);

        RemoteControlService.OnPhoneConnected += HandlePhoneConnected;
        Closed += (_, _) => RemoteControlService.OnPhoneConnected -= HandlePhoneConnected;

        Content = root;
    }

    private void HandlePhoneConnected()
    {
        Dispatcher.Invoke(() =>
        {
            if (IsVisible) Close();
        });
    }
}
