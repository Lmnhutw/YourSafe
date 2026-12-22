# YourSafe • Đánh giá trước phát hành và kế hoạch Phase 7

**DONE · 22/12/2026** — Đã đóng 7A–7G theo xác nhận của chủ dự án. Xem [kết quả kiểm tra](phase-7-validation.md). Các nhận xét dưới đây mô tả thời điểm lập kế hoạch.

Phạm vi gồm dd79732, thay đổi 6C trong workspace và bản extension đang chỉnh sửa tại máy. Đây là rà soát mã theo các luồng chính, chưa có kiểm toán độc lập hoặc thử nghiệm nhiều máy. Chưa đủ bằng chứng để phát hành Hello hay TPM mặc định. Giữ hai cờ Release tách biệt.

## Luồng dữ liệu và ranh giới tin cậy

```mermaid
flowchart TD
    UI[WinUI] --> Flow[AppFlowCoordinator]
    Flow --> Auth[Mật khẩu và OTP]
    Auth --> Core[VaultService]
    Flow --> Hello[Hello trong phiên]
    Hello --> Core
    Auth --> TPM[Khóa thiết bị v5]
    Core --> Disk[Config, storage, journal và snapshots]
    Core --> Backup[Backup mã hóa]
    Core --> Plain[Clipboard và CSV rõ]
    Page[Trang web] --> Ext[Extension]
    Ext --> Host[Native host]
    Host --> Pipe[Pipe người dùng hiện tại]
    Pipe --> Approval[Xác nhận trên desktop]
    Approval --> Flow
```

Đường dẫn dưới đây tính từ gốc repo, hoặc từ src/PasswordTool.Core/Services khi chỉ có tên file. Dòng tham chiếu theo workspace lúc rà soát.

| Tình huống | Kiểm soát quan sát được | Giới hạn |
|---|---|---|
| Mất file hoặc máy | VaultStorageService.cs:41,88 dọn token cũ. MasterPasswordService.cs:208–217 ràng buộc slot v5 với thiết bị | Bản snapshot trước nâng cấp giữ chính sách cũ. Kiểm tra cả bản sao ngoài máy |
| Mất file và mật khẩu | VaultService.cs:579–580 xác nhận OTP trước khi mở dữ liệu đăng nhập mới | Seed được đọc bằng khóa vault. OTP là bước xác nhận của ứng dụng, không phải khóa mã hóa độc lập cho file v4 |
| Phiên Windows bị chiếm hoặc có malware | VaultService.Session.cs:11–52 kiểm tra danh tính, thời gian và OTP. VaultService.Hello.cs:69–92 quản lý thiết bị phiên | Bộ nhớ chống phát lại mất khi thoát. Không bảo đảm bí mật trước tiến trình kiểm soát desktop hoặc vault đang mở |
| Reset TPM hoặc đổi máy | VaultService.Pair.cs:8–32 đọc cặp nguồn. VaultStorageService.cs:195–241 kiểm tra đích và ghi qua journal | Cần cặp hợp lệ và Recovery Key hoặc backup cùng mật khẩu riêng. Mất toàn bộ dữ liệu nguồn thì khóa không tái tạo được dữ liệu |
| Lộ backup | VaultBackupService.cs:48–57 tạo bản sao độc lập | Bảo vệ phụ thuộc mật khẩu backup. Thay mật khẩu vault không thu hồi backup đã phát hành |
| Extension bị chiếm | browser-extension/src/worker.ts:63–101 theo dõi tab, origin và document. src/PasswordTool.NativeHost/Program.cs:9–11,36 và src/PasswordTool.WinUI/AutofillPipeServer.cs:34 dùng native messaging và pipe cùng user | Extension đã được cấp quyền có thể thấy dữ liệu đã duyệt. Kiểm tra danh tính peer và ràng buộc yêu cầu tới lúc điền |

## Phát hiện ưu tiên

### Cao

1. **Phát hành không ký, đã xác nhận.** .github/workflows/windows-release.yml:73,99–103 dùng SigningMode Disabled và công bố checksum. src/PasswordTool.WinUI/ReleaseUpdateCheck.cs:26 trỏ đến trang tải. Chưa có bằng chứng ứng dụng tự chạy gói tải xuống. Cần xác thực nhà phát hành và kiểm thử cài đặt trước khi phân phối rộng.
2. **CSV rõ có thể tồn tại sau crash.** VaultService.Csv.cs:43–61 tạo file tạm trong thư mục đích rồi đổi tên. finally xử lý lỗi thông thường. Chưa thử mất điện hay kết thúc tiến trình khi đang ghi. Cần giảm thời gian lưu rõ, giới hạn truy cập và cảnh báo thư mục đồng bộ. Không tuyên bố xóa an toàn trên SSD.
3. **Thiếu kiểm chứng phần cứng.** src/PasswordTool.WinUI/PlatformDeviceKey.cs:15–51 và ServiceRegistration.cs:41 có cờ phát hành riêng. Đây là điều kiện chặn phát hành tính năng, chưa có kết luận lỗi TPM. Cần kiểm thử khởi động lại, đổi tài khoản, mất khóa, hủy Hello và máy thay thế.

### Trung bình

4. **Backup v1 thiếu danh mục nhóm, xác nhận từ mã.** VaultService.cs:410,449–464 chỉ chuyển danh sách item. VaultBackupService.cs:364–382 giữ lịch sử và GroupId. VaultService.cs:1870–1894 xóa liên kết thiếu nhóm nếu LegacyFolder không tái tạo được. Có thể mất tên, màu, thứ tự, nhóm rỗng và liên kết. Không thể suy ra metadata đã thiếu từ file cũ.
5. **Nguồn có thể thay đổi sau xem trước.** VaultService.Pair.cs:8–32 đọc lại nguồn lúc khôi phục. Cặp sai khóa bị từ chối nhưng chưa ràng buộc bản xem trước với đúng phiên bản dữ liệu. Thử thay bằng cặp hợp lệ mới hơn dùng cùng Recovery Key. Yêu cầu xem lại nếu nội dung đổi.
6. **Chuỗi cung ứng.** .github/workflows/windows-release.yml:27–28 dùng tag action có thể thay đổi. Đề xuất ghim SHA đã rà soát, kiểm tra quyền từng job và lập SBOM cho gói phát hành.

### Thấp và giới hạn cần công bố

7. **Clipboard và RAM.** src/PasswordTool.WinUI/SensitiveClipboardService.cs:122–165,211–229 kiểm tra quyền sở hữu và đặt định dạng loại trừ lịch sử. Chưa đo thời gian sống chuỗi managed hoặc kiểm thử trình quản lý clipboard bên thứ ba. Không cam kết xóa tuyệt đối.

## Kiến trúc đích và thứ tự thực hiện sau phê duyệt

Giữ ứng dụng cục bộ. WinUI hiển thị trạng thái và thu nhận xác nhận. Presentation quản lý phiên và hủy. Core kiểm tra lại quyền ngay trước khi xuất, ghi hoặc trả bí mật. Dịch vụ hệ điều hành tách riêng Hello, TPM và clipboard. Chỉ trả trạng thái tổng hợp cho giao diện.

| Đợt | Phụ thuộc | Kết quả cần đạt và cách xác minh |
|---|---|---|
| 7A | 6C | Cố định bộ dữ liệu giả v1–v5, ghi nhận test sai OTP, thay file, hết phiên, khóa trong lúc mở và đổi credential. Đối chiếu bản Release với Debug |
| 7B | 7A | Chạy docs/phase-6-validation.md trên hai TPM khác nhau và máy thiếu TPM. Thử từ chối, restart, sleep, sign-out, mất khóa trên thiết bị thử. Phê duyệt từng cờ riêng sau 7D |
| 7C | 7A | Kiểm thử canary trên editor, log, clipboard, autofill, crash CSV. Thử hủy giữa các dòng và lỗi ổ đĩa. Bảo toàn clipboard mới và file đã có. Không lưu dump chứa dữ liệu thật |
| 7D | 7A | Thiết kế backup v2 có nhóm và metadata được xác thực. Đọc song song v1 .json và .yoursafe. So sánh từng trường, trash, lịch sử, TOTP, mã khôi phục. Thử nguồn đổi, lỗi journal và khôi phục sau mỗi điểm ngắt |
| 7E | 7A, 7C | Thử extension trên Chrome và Edge với trang giả, iframe, chuyển origin, tab mới, timeout, khóa khi chờ duyệt và disconnect. Không điền hoặc trả bí mật sau khi mất quyền |
| 7F | 7A, trước phát hành | Bắt đầu với SHA cố định, SBOM, kiểm tra dependency và provenance. Đánh giá chi phí ký qua dịch vụ hoặc chứng thư. Tách bản thử chưa ký. Từ chối gói sai chữ ký, sai publisher hoặc hạ phiên bản. Smoke test cài, nâng cấp, gỡ |
| 7G | 7B–7F | Security Center hiển thị chế độ vault, trạng thái mật khẩu, OTP, Recovery Key, Hello, TPM, thời gian phiên và lần xác minh backup. Chỉ dẫn ưu tiên theo rủi ro. Kiểm tra bàn phím, scaling, sáng, tối và tương phản cao |

## Di chuyển và quyết định phát hành

- Giữ vault cũ nguyên trạng khi cập nhật. Chỉ đổi chính sách sau xác thực, xác nhận lưu khóa mới và kiểm chứng đường phục hồi. Không hạ v5 tự động. Khi rollback ứng dụng phải giữ khả năng đọc v5 hoặc khôi phục sang đích trống bằng bản tương thích.
- Kiểm thử bản sao gốc trước và sau thao tác bằng so sánh byte. Xác minh lại sau khởi động. Giữ bản cũ đến khi người dùng chủ động xử lý, giải thích rủi ro của snapshot cũ.
- Điều kiện phát hành gồm hồi quy Core, Presentation, WinUI, extension và native host, kiểm tra cài đặt, ký gói, thử phục hồi độc lập và biên bản phần cứng. Ghi riêng test bỏ qua. Không bật cờ chỉ dựa vào build thành công.
- Chưa thực hiện thử nghiệm phá hủy, review mọi dependency, kiểm toán độc lập, kiểm tra UI toàn bộ theme hoặc chứng minh an toàn trên máy đã bị chiếm quyền.

Tham chiếu [Microsoft CNG](https://learn.microsoft.com/en-us/windows/win32/seccng/key-storage-property-identifiers), [Windows clipboard](https://learn.microsoft.com/en-us/windows/win32/dataxchg/clipboard-formats) và [GitHub Actions](https://docs.github.com/en/actions/reference/security/secure-use).
