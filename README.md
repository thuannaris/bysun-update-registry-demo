# BYSUN Update Registry

Registry phân phối bản cập nhật qua một manifest trung tâm. Mỗi AppId có GitHub Release riêng, ví dụ `bysun-media-v1.2.0`. Sáu AppId ban đầu nằm trong `registry/apps.json`: `bysun-media`, `bysun-pdf`, `bysun-image`, `bysun-toolbox`, `bysun-compress`, `bysun-sync`. Mã nguồn của sáu ứng dụng được cung cấp thông qua adapter riêng của từng ứng dụng. Demo Word Count có mã nguồn và adapter hoàn chỉnh.

## Manifest và ứng dụng khách

- `schema/manifest-payload.v1.json` mô tả nội dung và `schema/manifest-envelope.v1.json` mô tả lớp chữ ký. `examples/manifest-payload.v1.json` là mẫu minh họa.
- `manifest.json` có hai trường Base64 là `payload` và `signature`. Phần payload chứa `schemaVersion: 1`, `expiresUtc` và `releases`. Mỗi mục có AppId, SemVer, kênh, ghi chú, URL HTTPS, SHA-256, số byte ZIP và tổng byte sau giải nén.
- Chữ ký ECDSA P-256 dùng SHA-256 và định dạng P1363 (`r || s`, 64 byte). Client dùng khóa công khai SPKI PEM cài sẵn. Registry giữ bản mới nhất theo từng AppId và kênh, rồi loại mục Beta đã bị Stable vượt qua. Các Release cũ vẫn tồn tại trên GitHub.
- Tất cả client sản xuất cấu hình cùng URL `https://raw.githubusercontent.com/<OWNER>/<REPO>/bysun-registry/manifest.json` với AppId và kênh của mình. Client dùng HTTPS công khai. Token chỉ dùng trong GitHub Actions.
- Trình xác minh Task 01 đọc trực tiếp manifest v1 này. Nếu dùng trình tải nguyên bản Task 01, áp dụng `integration/Task01-GitHub-Release-assets.patch` từ thư mục chứa solution Task 01 rồi build, test và đóng gói lại Client. Bản vá chỉ cho URL asset GitHub Release đã được ký chuyển hướng một lần qua HTTPS đến miền phục vụ asset của GitHub. Manifest vẫn cấm chuyển hướng và gói vẫn phải vượt qua kiểm tra SHA-256.

~~~powershell
git apply --check "<DUONG_DAN_TOI_PATCH>"
git apply "<DUONG_DAN_TOI_PATCH>"
dotnet test .\BYSUN.Update.Standard.slnx -c Release
~~~

## Cấu hình GitHub và Secrets

1. Đưa nội dung thư mục Registry vào một repository public trên GitHub.com. Nếu mã ứng dụng cần giữ riêng tư, xây dựng nó qua adapter được kiểm soát hoặc dùng repository phát hành riêng đã có nguồn/adapter thích hợp. Workflow yêu cầu repository chứa Release công khai để tải được bằng client không có token.
2. Tạo nhánh `bysun-registry` từ nhánh mặc định. Giữ nhánh này làm nơi chứa manifest do workflow ghi. Bảo vệ nhánh mặc định và tag phát hành. Giới hạn quyền ghi, xóa và force-push nhánh manifest, đồng thời bảo đảm Actions có thể ghi normal commit lên nhánh này. Có thể bật Immutable Releases để GitHub bảo vệ tag và asset sau khi xuất bản.
3. Tạo Environment `registry-production` trong **Settings → Environments**. Giới hạn deployment từ nhánh mặc định và áp dụng yêu cầu duyệt nếu gói GitHub hỗ trợ. Job build có quyền đọc. Job công bố dùng `GITHUB_TOKEN` với `contents: write`; kiểm tra chính sách tổ chức nếu quyền ghi bị giới hạn.
4. Tạo cặp khóa ECDSA P-256 trong môi trường ký tin cậy. Đặt **khóa công khai** ở `keys/registry.public.pem` và phân phối cùng cấu hình client qua installer. Đưa toàn bộ **khóa riêng PEM dạng PKCS#8 hoặc SEC1 chưa mã hóa** vào Environment Secret `BYSUN_MANIFEST_PRIVATE_KEY_PEM`. Khóa riêng chỉ được cấp vào bước thực thi ký và công bố; lưu bản dự phòng trong kho bí mật được BYSUN quản lý. Dùng cặp khóa khác cho demo.
5. Với demo trên GitHub, tạo nhánh `bysun-demo-registry` và Environment `registry-demo`, đặt khóa công khai ở `keys/demo.public.pem` và đặt secret cùng tên trong Environment demo. Chạy workflow **Publish BYSUN release** từ nhánh mặc định với `target=demo`, `app_id=bysun-demo`, `version=1.0.0`. Sau đó có thể chạy `1.1.0-beta.1`, rồi `1.1.0`. Manifest demo nằm trên nhánh demo riêng.

Lịch **Renew published BYSUN manifest** ký lại manifest production mỗi tuần, giữ nguyên bản phát hành và gia hạn 30 ngày. Lịch bắt đầu có ích sau khi đã công bố bản đầu tiên. Nếu Environment yêu cầu duyệt, theo dõi và duyệt các lượt gia hạn trước khi manifest hết hạn. Có thể chạy workflow gia hạn thủ công.

## Thêm và phát hành ứng dụng

1. Thêm mục `{"appId":"bysun-new","entryPoint":"BYSUN.New.exe"}` vào `registry/apps.json`. AppId dùng chữ thường ASCII, số và dấu gạch ngang, dài 2–64 ký tự. Đổi `entryPoint` của mục đã đăng ký nếu EXE thật mang tên khác với tên mẫu.
2. Thêm mã nguồn, `apps/bysun-new/Build.ps1` và `apps/bysun-new/notes/1.0.0.md`. Adapter nhận `-Version` và `-StagingDirectory`; kiểm tra source, build, chạy test và đưa toàn bộ bản phân phối Windows vào staging. Thoát với lỗi nếu bất kỳ bước nào thất bại. Có thể bắt đầu từ adapter của demo. Gói chứa EXE tại gốc, tối đa 20.000 entry, với các đường dẫn phù hợp Windows. Bootstrapper Task 01 tự ghi `.bysun-version`.
3. Merge thay đổi đã duyệt lên nhánh mặc định. Chạy **Publish BYSUN release** với AppId, phiên bản và `target=production`. Workflow suy ra Stable hoặc Beta từ SemVer. Phiên bản phát hành bỏ hậu tố build metadata, tối đa 80 ký tự, với ba thành phần số phù hợp metadata PE/.NET.
4. Workflow tạo draft Release, tải ZIP, kiểm tra tên, kích thước và SHA-256 do GitHub trả về, sau đó công bố Release. Nó xác nhận tag trỏ tới commit đã build rồi ký và xác minh manifest mới trước khi ghi có điều kiện theo SHA của manifest cũ. Có chung một hàng đợi công bố cho phát hành và gia hạn. Toàn bộ luồng trên GitHub dùng `release.yml`, `Build-Package.ps1`, `Get-PackageHash.ps1` và `Release.ps1`.

Khi upload, kiểm tra digest hay công bố Release thất bại, manifest công khai giữ bản trước. Nếu Release đã công bố nhưng ghi manifest lỗi, chạy lại từ đúng commit với ZIP tái tạo cho cùng SHA-256. Workflow tái sử dụng Release đã có khi toàn bộ định danh trùng. Nếu ZIP khác, đối chiếu commit và asset đã phát hành trước khi xử lý draft lỗi hoặc chọn một phiên bản mới. Workflow từ chối ghi đè asset và từ chối phát hành lại phiên bản đã có trong manifest.

### Khôi phục có kiểm soát

Adapter và workflow luôn từ chối bản thấp hơn hoặc bằng Stable hiện tại. Khi cần khôi phục, tạo PR có duyệt để đưa mã ứng dụng về trạng thái đã biết là tốt, chạy test lại và phát hành với **SemVer Stable cao hơn**. Ghi rõ lý do và phiên bản nguồn trong Release Notes. Cách này cho phép Task 01 tiếp nhận bản phục hồi mà vẫn giữ kiểm tra chống hạ phiên bản.

### Tạo chữ ký thủ công

Dùng PowerShell 7.5 trở lên. Công cụ nhận khóa riêng qua biến môi trường `BYSUN_MANIFEST_PRIVATE_KEY_PEM`, xác thực bằng khóa công khai sau khi ký và tạo file đích mới. Dùng trong môi trường ký được kiểm soát.

~~~powershell
./scripts/Get-PackageHash.ps1 -Package ./package.zip
./scripts/Sign-Manifest.ps1 -PayloadPath ./payload.json -PublicKeyPath ./keys/registry.public.pem -OutputPath ./manifest.json
~~~

## Giới hạn GitHub

- GitHub Releases hỗ trợ tối đa 1.000 asset trên mỗi Release và mỗi tệp phải nhỏ hơn 2 GiB. Registry chỉ tạo một ZIP mỗi Release và chặn ZIP từ 2 GiB. [Giới hạn GitHub Releases](https://docs.github.com/en/repositories/releasing-projects-on-github/about-releases)
- Workflow đặt giới hạn 30 phút cho từng job build và publish, dưới giới hạn 6 giờ mỗi job trên GitHub-hosted runner. Artifact trung gian lưu 3 ngày. Dung lượng artifact và chi phí phút chạy phụ thuộc gói và cấu hình của repository. GitHub Actions cho phép một lượt chạy và tối đa 100 lượt chờ trong nhóm dùng `queue: max`. [Giới hạn Actions](https://docs.github.com/en/actions/reference/limits) · [Hàng đợi đồng thời](https://docs.github.com/en/actions/how-tos/write-workflows/choose-when-workflows-run/control-workflow-concurrency)
- Giới hạn tương thích Task 01 là 1 MiB cho manifest đã ký, tối đa 2.048 mục và 32.768 ký tự ghi chú mỗi mục. Workflow kiểm tra kích thước trước khi bắt đầu xuất bản.

## Kiểm thử demo cục bộ

Chạy trên Windows x64 với .NET 10 SDK và PowerShell 7.5+. Demo là một ứng dụng console đếm từ Unicode. Lệnh tạo bản Stable, Beta và Stable kế tiếp, chạy self-test và xác minh EXE đóng gói. Bộ kiểm thử thực hiện API bằng mô phỏng trong bộ nhớ; phần build, ZIP, SHA-256 và ECDSA chạy thật. Workflow **Verify demo release locally on runner** dùng cùng lệnh trên runner GitHub, với quyền đọc và khóa kiểm thử sinh tạm trong bộ nhớ.

~~~powershell
./tests/Test-DemoRelease.ps1 -OutputDirectory ./artifacts/demo
~~~

Tạo thư mục đầu ra mới cho mỗi lượt kiểm thử. Để đo đường đi qua GitHub Releases và Contents API thật, dùng workflow **Publish BYSUN release** với cấu hình demo ở trên.
