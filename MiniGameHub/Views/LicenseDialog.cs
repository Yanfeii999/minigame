using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MiniGameHub.Services;

namespace MiniGameHub.Views;

public class LicenseDialog : Window
{
    public bool IsActivated { get; private set; }

    public LicenseDialog(string statusMessage)
    {
        Title = "Kích hoạt bản quyền - Mini Game Hub";
        Width = 460;
        Height = 390;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        Background = new SolidColorBrush(Color.FromRgb(26, 22, 58));
        Foreground = Brushes.White;

        var root = new StackPanel { Margin = new Thickness(22) };

        root.Children.Add(new TextBlock
        {
            Text = "🔐 XÁC MINH BẢN QUYỀN THIẾT BỊ",
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(253, 224, 71)),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 6)
        });

        root.Children.Add(new TextBlock
        {
            Text = statusMessage,
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(248, 113, 113)),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 14)
        });

        root.Children.Add(new TextBlock { Text = "Mã thiết bị (HWID) của bạn:", FontSize = 12, Margin = new Thickness(0, 0, 0, 4) });
        var hwidRow = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        hwidRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hwidRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        string hwid = LicenseService.GetHwid();
        var hwidBox = new TextBox
        {
            Text = hwid,
            IsReadOnly = true,
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Padding = new Thickness(8, 6, 8, 6),
            Background = new SolidColorBrush(Color.FromRgb(15, 23, 42)),
            Foreground = Brushes.Cyan
        };
        Grid.SetColumn(hwidBox, 0);
        hwidRow.Children.Add(hwidBox);

        var copyBtn = new Button { Content = "Copy HWID", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(8, 0, 0, 0) };
        copyBtn.Click += (_, _) => Clipboard.SetText(hwid);
        Grid.SetColumn(copyBtn, 1);
        hwidRow.Children.Add(copyBtn);
        root.Children.Add(hwidRow);

        root.Children.Add(new TextBlock { Text = "Nhập License Key (MGH-...):", FontSize = 12, Margin = new Thickness(0, 0, 0, 4) });
        var keyBox = new TextBox
        {
            FontSize = 14,
            Padding = new Thickness(8, 6, 8, 6),
            Background = Brushes.White,
            Foreground = Brushes.Black,
            Margin = new Thickness(0, 0, 0, 16)
        };
        root.Children.Add(keyBox);

        var activateBtn = new Button
        {
            Content = "✔ KÍCH HOẠT NGAY",
            Height = 38,
            FontWeight = FontWeights.Bold,
            Background = new SolidColorBrush(Color.FromRgb(22, 163, 74)),
            Foreground = Brushes.White
        };
        activateBtn.Click += (_, _) =>
        {
            if (LicenseService.ActivateKey(keyBox.Text, out string msg))
            {
                MessageBox.Show(msg, "Thành công", MessageBoxButton.OK, MessageBoxImage.Information);
                IsActivated = true;
                DialogResult = true;
                Close();
            }
            else
            {
                MessageBox.Show(msg, "Lỗi kích hoạt", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        root.Children.Add(activateBtn);

        var resetBtn = new Button
        {
            Content = "🔄 Reset Thiết Bị (Đổi máy)",
            Height = 34,
            Margin = new Thickness(0, 10, 0, 0),
            Background = new SolidColorBrush(Color.FromRgb(37, 99, 235)),
            Foreground = Brushes.White
        };
        resetBtn.Click += (_, _) =>
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "https://yanfeii9999.github.io/resethwith-key/",
                UseShellExecute = true
            });
        };
        root.Children.Add(resetBtn);

        Content = root;
    }
}
