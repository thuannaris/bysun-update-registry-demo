# BYSUN Demo cho Windows

BYSUN Demo là ứng dụng WPF x64 để kiểm tra cập nhật đầy đủ bằng nền tảng BYSUN Update Standard và GitHub Registry. Mỗi bản là một EXE Windows được build với phiên bản assembly tương ứng. AppId của ứng dụng là `bysun-wpf-demo`. Gói chạy yêu cầu .NET 10 Desktop Runtime x64. Bootstrapper được cài riêng trong `Updater` và có runtime đi kèm.

## Cài lần đầu và cập nhật

1. Giải nén bộ cài BYSUN Demo 1.0.0. Mở PowerShell 7.5 trở lên và chạy `./Install-BYSUNDemo.ps1`. Có thể truyền `-InstallRoot` để chọn một thư mục cài đặt mới, ví dụ khi thử nhiều lần.
2. Chạy `Current/BYSUN.Demo.exe` trong thư mục cài đặt. Mở **Help → Check for Updates**.
3. Chọn **Later** để hoãn hoặc **Update Now** để tải. Bỏ chọn **Restart automatically after update** nếu muốn tự mở lại ứng dụng. Khi tải và xác minh thành công, host đóng, Bootstrapper kiểm tra lại manifest và SHA-256 rồi đổi thư mục cài. Chỉ khởi động lại sau khi cài thành công.
4. Từ bản 1.1.0, mục **Help → Open Update Log** mở tệp `.bysun/update.log`.

Bộ cài xác minh chữ ký của snapshot 1.0.0 và SHA-256 của ZIP trước khi giải nén. Ứng dụng dùng URL công khai của nhánh `bysun-demo-registry`, khóa công khai SPKI của demo và luồng tải HTTPS dành cho GitHub Release. Việc ký phát hành được thực hiện trong GitHub Actions Environment `registry-demo`. Mỗi AppId được chọn riêng trong manifest dùng chung.

## Build và phát hành

Tại thư mục gốc Registry, dùng .NET SDK 10 và PowerShell 7.5 trở lên.

~~~powershell
./scripts/Build-Package.ps1 -AppId bysun-wpf-demo -Version 1.1.0 -OutputDirectory ./artifacts/wpf -Demo
dotnet publish ./apps/bysun-wpf-demo/platform/src/BYSUN.Update.Bootstrapper -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ./artifacts/bootstrapper
~~~

Workflow **Publish BYSUN release** nhận `app_id=bysun-wpf-demo`, `target=demo` và phiên bản. Nó build WPF, kiểm tra metadata đã nhúng phiên bản, upload Release rồi công bố manifest đã ký. Chọn một commit đã được xem xét có release notes phù hợp với phiên bản.

## Kiểm tra lỗi thật trên Windows

`tests/Test-BootstrapperFailure.ps1` nhận đường dẫn một bản 1.0.0 mới cài, snapshot manifest 1.1.0 và ZIP 1.1.0 đã tải qua GitHub. Mỗi ca dùng một thư mục cài đặt mới.

- **BadHash** sửa một byte ở ZIP đã tải và chạy Bootstrapper thật. Kiểm tra mã thoát, lỗi SHA-256 và hash EXE cũ.
- **BadSignature** sửa một byte chữ ký của snapshot đã tải. Kiểm tra cơ chế từ chối manifest và dấu vết phiên bản cũ.
- **Rollback** giữ một handle Windows thật lên thư mục staging với quyền chia sẻ đọc và ghi. Windows chặn thao tác đổi tên cần quyền chia sẻ xóa. Script kiểm tra dòng log Bootstrapper khôi phục thư mục cũ, mã thoát và SHA-256 của EXE 1.0.0.

~~~powershell
./apps/bysun-wpf-demo/tests/Test-BootstrapperFailure.ps1 -InstallRoot "<THU_MUC_CAI_MOI>" -Manifest ./manifest-1.1.0.json -Package ./bysun-wpf-demo-1.1.0.zip -Case Rollback
~~~

Nếu thật sự bị gián đoạn giữa các thao tác đổi tên, đóng ứng dụng rồi chạy `Updater/BYSUN.Update.Bootstrapper.exe recover`. Nhật ký cho biết việc cài đặt, khôi phục và yêu cầu tự khởi động lại.
