using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using BYSUN.Update.Client;
using BYSUN.Update.Models;
using BYSUN.Update.Security;

namespace BYSUN.Demo;

public partial class MainWindow : Window
{
    private UpdateClient? client;
    private UpdateRelease? offer;
    private CancellationTokenSource? operation;
    private bool handingOff;
    private string? updateLog;

    private static string Version => typeof(MainWindow).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    public MainWindow()
    {
        InitializeComponent();
        Title = $"BYSUN Demo — {Version}";
        VersionText.Text = $"Phiên bản {Version}";
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        string current = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        string? root = Path.GetDirectoryName(current);
        if (root is null || !string.Equals(Path.GetFileName(current), "Current", StringComparison.OrdinalIgnoreCase))
        {
            SetStatus("Ứng dụng chưa được cài đặt", "Khởi chạy BYSUN Demo từ thư mục Current do bộ cài tạo.");
            return;
        }

        var cancellation = new CancellationTokenSource();
        operation = cancellation;
        try
        {
            var config = await UpdateConfiguration.LoadAsync(root, cancellation.Token);
            client = new UpdateClient(root);
            await client.InitializeAsync(cancellation.Token);
            var installed = await config.ReadInstalledVersionAsync(cancellation.Token);
            if (!string.Equals(installed.ToString(), Version, StringComparison.Ordinal))
                throw new InvalidDataException("Phiên bản EXE khác với thông tin bản cài.");
            ChannelText.Text = $"Kênh cập nhật · {config.Channel}";
            updateLog = Path.Combine(config.StateDirectory, "update.log");
            LogMenu.IsEnabled = true;
            SetStatus("Sẵn sàng kiểm tra cập nhật", "Mở Help → Check for Updates để kiểm tra manifest trên GitHub.");
            CheckMenu.IsEnabled = true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception exception)
        {
            SetStatus("Lỗi khởi tạo cập nhật", exception.Message);
        }
        finally
        {
            operation = null;
            cancellation.Dispose();
        }
    }

    private async void OnCheck(object sender, RoutedEventArgs e)
    {
        if (client is null || operation is not null)
            return;

        using var cancellation = new CancellationTokenSource();
        operation = cancellation;
        CheckMenu.IsEnabled = false;
        ClearOffer();
        TransferPanel.Visibility = Visibility.Collapsed;
        SetStatus("Đang kiểm tra cập nhật", "Đang tải và xác minh chữ ký manifest.");
        try
        {
            offer = await client.CheckForUpdatesAsync(cancellation.Token);
            if (offer is null)
            {
                SetStatus("Đã là phiên bản mới nhất", $"BYSUN Demo {Version} đang dùng bản mới nhất của kênh đã chọn.");
                return;
            }

            OfferHeading.Text = $"BYSUN Demo {offer.Version}";
            ReleaseNotes.Text = offer.ReleaseNotes;
            OfferPanel.Visibility = Visibility.Visible;
            SetStatus("Có phiên bản mới", $"Tìm thấy bản {offer.Version}. Bạn có thể cập nhật ngay hoặc để sau.");
            UpdateButton.Focus();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception e1)
        {
            SetStatus("Kiểm tra cập nhật thất bại", e1.Message);
        }
        finally
        {
            operation = null;
            CheckMenu.IsEnabled = true;
        }
    }

    private async void OnUpdate(object sender, RoutedEventArgs e)
    {
        if (client is null || offer is null || operation is not null)
            return;

        using var cancellation = new CancellationTokenSource();
        operation = cancellation;
        bool restart = RestartOption.IsChecked == true;
        CheckMenu.IsEnabled = false;
        OfferPanel.Visibility = Visibility.Collapsed;
        TransferPanel.Visibility = Visibility.Visible;
        CancelButton.Visibility = Visibility.Visible;
        TransferProgress.Value = 0;
        TransferText.Text = "Đang kết nối…";
        SetStatus($"Đang tải bản {offer.Version}", "Công cụ sẽ xác minh SHA-256 trước khi cài.");
        var progress = new Progress<DownloadProgress>(value =>
        {
            if (operation != cancellation || handingOff)
                return;
            TransferProgress.Value = value.Percent;
            TransferText.Text = $"{value.Percent:0}% · {value.BytesReceived:N0}/{value.TotalBytes:N0} byte · Lượt {value.Attempt}";
        });

        try
        {
            await client.DownloadUpdateAsync(progress, cancellation.Token);
            CancelButton.Visibility = Visibility.Collapsed;
            SetStatus("Đang chuẩn bị cài đặt", "Gói đã được xác minh. BYSUN Demo sẽ đóng để Bootstrapper thay phiên bản.");
            await client.StartUpdateAsync(restart, cancellation.Token);
            handingOff = true;
            Close();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            SetStatus("Đã hủy tải", "Bản hiện tại vẫn sẵn sàng sử dụng.");
            OfferPanel.Visibility = Visibility.Visible;
        }
        catch (Exception exception)
        {
            SetStatus("Cập nhật thất bại", exception.Message);
            ClearOffer();
        }
        finally
        {
            operation = null;
            CancelButton.Visibility = Visibility.Collapsed;
            if (!handingOff)
            {
                TransferPanel.Visibility = Visibility.Collapsed;
                CheckMenu.IsEnabled = true;
            }
        }
    }

    private void OnLater(object sender, RoutedEventArgs e)
    {
        ClearOffer();
        SetStatus("Đã hoãn cập nhật", "Bạn có thể kiểm tra lại trong menu Help.");
    }

    private void OnCancel(object sender, RoutedEventArgs e) => operation?.Cancel();

    private void OnOpenLog(object sender, RoutedEventArgs e)
    {
        if (updateLog is null || !File.Exists(updateLog))
        {
            SetStatus("Chưa có nhật ký cài đặt", "Bootstrapper tạo nhật ký khi thực hiện một bản cập nhật.");
            return;
        }
        try
        {
            UpdateConfiguration.EnsureOrdinaryPath(updateLog);
            using var viewer = Process.Start(new ProcessStartInfo(updateLog) { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            SetStatus("Không thể mở nhật ký", exception.Message);
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!handingOff)
            operation?.Cancel();
        if (operation is null || handingOff)
            client?.Dispose();
    }

    private void ClearOffer()
    {
        offer = null;
        OfferPanel.Visibility = Visibility.Collapsed;
    }

    private void SetStatus(string title, string detail)
    {
        StatusTitle.Text = title;
        StatusDetail.Text = detail;
    }
}
