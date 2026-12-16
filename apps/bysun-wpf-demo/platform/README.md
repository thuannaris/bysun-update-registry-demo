# BYSUN Update Standard 1.0.0

Bộ cập nhật độc lập cho ứng dụng Windows dùng C# và .NET 10 LTS. Ứng dụng WPF, WinForms hoặc console có thể dùng cùng API. Có thể bọc API và giao thức Bootstrapper trong adapter cho công nghệ khác.

| Module | Vai trò |
| --- | --- |
| BYSUN.Update.Models | SemVer 2.0.0, kênh phát hành, metadata và trạng thái |
| BYSUN.Update.Security | Xác minh ECDSA P-256, SHA-256 và cấu hình cục bộ |
| BYSUN.Update.Client | Kiểm tra phiên bản, tải HTTPS, tiến trình, hủy, retry và bàn giao |
| BYSUN.Update.Bootstrapper | EXE Windows tự chứa, chờ host đóng, cài đặt, rollback và ghi log |
| BYSUN.Update.Tests | Unit test và integration test chạy bằng xUnit |

## Build và dùng NuGet

Chạy PowerShell tại thư mục chứa solution bằng .NET SDK 10. Mở file `.slnx` bằng Visual Studio hỗ trợ .NET 10. Kiểm tra phiên bản Windows 10/11 theo [danh sách hỗ trợ của .NET 10](https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md).

~~~powershell
dotnet restore .\BYSUN.Update.Standard.slnx
dotnet build .\BYSUN.Update.Standard.slnx -c Release --no-restore
dotnet test .\BYSUN.Update.Standard.slnx -c Release --no-build
foreach ($name in 'Models', 'Security', 'Client') {
    dotnet pack ".\src\BYSUN.Update.$name" -c Release --no-build -o .\artifacts\NuGet
}
foreach ($rid in 'win-x64', 'win-x86', 'win-arm64') {
    dotnet publish .\src\BYSUN.Update.Bootstrapper -c Release -r $rid --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ".\artifacts\Bootstrapper\$rid"
}
~~~

Đặt cả ba `.nupkg` trong nguồn NuGet cục bộ. Tham chiếu vào `BYSUN.Update.Client` phiên bản `1.0.0`. NuGet sẽ kéo theo Models và Security. Bootstrapper có runtime đi kèm, chọn EXE theo kiến trúc Windows.

~~~powershell
dotnet add package BYSUN.Update.Client --version 1.0.0 --source "<THU_MUC_CHUA_NUPKG>"
~~~

## Cài lần đầu

Installer của mỗi ứng dụng tạo một thư mục riêng trên ổ đĩa nội bộ. Dùng `%LOCALAPPDATA%\<NHA_PHAT_HANH>\<APP_ID>` để cập nhật theo quyền người dùng. Cấp quyền ghi cho tài khoản cập nhật và giới hạn các tài khoản khác bằng quyền NTFS. Lưu cấu hình, tài liệu, dữ liệu và log của ứng dụng bên ngoài `Current` vì công cụ thay toàn bộ thư mục này.

~~~text
<APP_ROOT>/
  Current/
    <HOST_EXE>
    .bysun-version
  Updater/
    BYSUN.Update.Bootstrapper.exe
    update-config.json
  .bysun/
    update.log
    install.lock
    jobs/
~~~

Installer ghi SemVer bản ban đầu vào `Current/.bysun-version` dạng UTF-8 không BOM. Bootstrapper quản lý `.bysun`, `.bysun-staging` và `.bysun-previous`. Điểm vào phải là EXE Windows đặt trực tiếp trong `Current`. Ứng dụng .NET gọi `StartUpdateAsync` từ apphost EXE của mình. Nếu có launcher, launcher có thể chạy `recover` khi `Current` vắng mặt sau lần cập nhật bị gián đoạn.

Tạo `Updater/update-config.json` từ mẫu sau bằng các giá trị thật do BYSUN cung cấp. AppId phân biệt hoa thường, bắt đầu bằng chữ cái ASCII hoặc chữ số, tối đa 64 ký tự. Ký tự còn lại có thể gồm dấu chấm, gạch dưới và gạch ngang. Phân phối cấu hình và khóa công khai SPKI PEM P-256 qua installer đáng tin cậy. Mỗi cấu hình dùng một khóa, thay khóa qua installer. Dùng feed riêng cho từng AppId để cô lập lỗi feed và lịch phát hành.

~~~json
{
  "appId": "<APP_ID>",
  "channel": "stable",
  "manifestUrl": "<MANIFEST_HTTPS_URL>",
  "publicKeyPem": "-----BEGIN PUBLIC KEY-----\n<SPKI_BASE64>\n-----END PUBLIC KEY-----",
  "entryPoint": "<HOST_EXE>.exe"
}
~~~

## Tích hợp ứng dụng

Giữ một `UpdateClient` xuyên suốt luồng cập nhật. Các hàm giao diện và thoát trong ví dụ do ứng dụng cung cấp. Sau khi bàn giao thành công, ứng dụng cần đóng cửa sổ, giải phóng tài nguyên và kết thúc tiến trình.

~~~csharp
using BYSUN.Update.Client;
using BYSUN.Update.Models;

using var updater = new UpdateClient(applicationRoot);
await updater.InitializeAsync(cancellationToken);
UpdateRelease? release = await updater.CheckForUpdatesAsync(cancellationToken);
if (release is not null && await ConfirmUpdateAsync(release.Version.ToString(), release.ReleaseNotes))
{
    var progress = new Progress<DownloadProgress>(value =>
        ShowProgress(value.Percent, value.Attempt));
    await updater.DownloadUpdateAsync(progress, cancellationToken);
    await updater.StartUpdateAsync(cancellationToken);
    RequestNormalApplicationExit();
}
~~~

`GetUpdateStatus()` trả trạng thái hiện tại. `HandedOff` xác nhận Bootstrapper đã khởi chạy. Xem log hoặc mã thoát của Bootstrapper để xác nhận kết quả cài. Người dùng hoặc launcher có thể mở lại ứng dụng từ `Current/<HOST_EXE>` sau khi cài xong.

Client lấy URL gói từ manifest đã xác thực, dùng chứng thư TLS theo cấu hình Windows và chặn chuyển hướng. Khi mất kết nối, tải thiếu byte hoặc gặp HTTP 408/429/5xx, gói được tải lại từ đầu tối đa ba lượt, tính cả lượt đầu. `Attempt` trên sự kiện tiến trình thể hiện số lượt. Hủy tải sẽ dọn dữ liệu tải dở. Gọi `Dispose` sau khi thao tác bất đồng bộ đã kết thúc.

## Tạo và ký bản phát hành

Tạo ZIP chứa toàn bộ bản phân phối, với EXE ở gốc ZIP. Dùng `/` làm dấu phân cách trong ZIP. ZIP chứa tệp thường và thư mục với tên hợp lệ trên Windows, tối đa 20.000 entry. Bootstrapper tự ghi `.bysun-version`. Đo SHA-256, kích thước nén và tổng kích thước các tệp sau giải nén.

~~~powershell
$package = Get-Item .\package.zip
$hash = (Get-FileHash $package.FullName -Algorithm SHA256).Hash
$zip = [IO.Compression.ZipFile]::OpenRead($package.FullName)
try {
    $expandedSize = ($zip.Entries | Measure-Object -Property Length -Sum).Sum
} finally {
    $zip.Dispose()
}
[pscustomobject]@{ packageSize = $package.Length; expandedSize = $expandedSize; sha256 = $hash }
~~~

Tạo `payload.json` UTF-8. Thay placeholder trong mẫu, gồm ngày UTC còn hiệu lực, và thay hai số `0` bằng số byte đã đo. `releases` có thể gồm nhiều phiên bản hoặc AppId. Kênh Stable chọn bản ổn định mới nhất. Kênh Beta chọn bản có thứ tự SemVer cao nhất trong cả hai kênh. Phiên bản trên kênh Beta cần phần prerelease, ví dụ `2.1.0-beta.1`.

~~~json
{
  "schemaVersion": 1,
  "expiresUtc": "<UTC_ISO_8601>",
  "releases": [
    {
      "appId": "<APP_ID>",
      "version": "2.0.0",
      "channel": "stable",
      "releaseNotes": "<GHI_CHU_PHIEN_BAN>",
      "packageUrl": "<PACKAGE_HTTPS_URL>",
      "sha256": "<64_KY_TU_HEX>",
      "packageSize": 0,
      "expandedSize": 0
    }
  ]
}
~~~

Ký đúng các byte của payload bằng ECDSA P-256 và SHA-256. Manifest có hai trường Base64 là `payload` và `signature`. Chữ ký dùng P1363 64 byte (`r || s`). Manifest tối đa 1 MiB. Dùng công cụ sau trong môi trường ký phát hành với khóa riêng PEM EC hoặc PKCS#8. Giữ khóa riêng ngoài kho mã, gói cài đặt và máy người dùng.

~~~powershell
dotnet run --file .\tooling\SignManifest.cs -- .\payload.json "<DUONG_DAN_KHOA_RIENG_PEM>" .\manifest.json
~~~

Đưa ZIP lên HTTPS trước rồi đăng manifest đã ký tại URL cấu hình. BYSUN cung cấp URL, khóa và kho nguồn sản xuất. Gói NuGet bàn giao dùng nguồn cục bộ.

## Cài đặt, rollback và nhật ký

Bootstrapper lấy AppId, kênh và khóa từ cấu hình trong `Updater` và chỉ nhận GUID để tìm công việc cục bộ. Nó xác minh lại chữ ký, điều kiện nâng phiên bản, kích thước, SHA-256 và dung lượng trống. Công cụ chạy với quyền hiện tại, khóa mỗi thư mục ứng dụng, chờ host tối đa năm phút và kiểm tra các EXE trong thư mục cài đã dừng. Host cần dừng tiến trình con thuộc ứng dụng và ngăn khởi chạy lại trong lúc cài.

Bootstrapper giải nén bản mới vào thư mục cùng ổ đĩa, đổi tên `Current` thành bản sao lưu rồi đưa staging vào `Current`. Nếu thao tác đổi tên thứ hai lỗi, nó khôi phục bản trước. Nếu công cụ bị dừng giữa hai lần đổi tên, đóng ứng dụng rồi chạy lệnh khôi phục.

~~~powershell
& "<APP_ROOT>\Updater\BYSUN.Update.Bootstrapper.exe" recover
~~~

Xem `.bysun/update.log` để biết kết quả. Mã thoát `0` là thành công, `1` là lỗi thao tác và `2` là sai tham số. Bootstrapper giữ gói thất bại để chẩn đoán hoặc thử lại. Có thể dọn công việc cũ khi tiến trình tải và cài đặt đã dừng.

Rollback áp dụng cho giai đoạn cài đặt. Ứng dụng host chịu trách nhiệm kiểm tra sức khỏe sau khi khởi chạy, chuyển đổi dữ liệu và tương thích ngược. Installer bảo vệ cấu hình, Bootstrapper và các thư mục bằng quyền truy cập cục bộ. Bootstrapper và runtime đi kèm được cập nhật qua quy trình phân phối installer.
