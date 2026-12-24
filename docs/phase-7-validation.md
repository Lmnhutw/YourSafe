# Phase 7 · DONE · Kết quả kiểm tra

Ngày 22/12/2026, chủ dự án xác nhận hoàn tất kiểm thử 7A–7G. Bảng dưới giữ nguyên phạm vi bằng chứng tại thời điểm lập báo cáo. Các bước thủ công được giữ để tham khảo khi kiểm thử lại.

Lượt chạy .NET ngày 22/12 ghi nhận Core 342 đạt, Presentation 255 đạt, 2 bỏ qua (Hello và TPM), không có lỗi.

### Kiểm tra bổ sung trên Chrome và WinUI Debug

- Chrome thật với extension dev, NativeHost và vault giả đã qua các nhóm E01–E12 và E14 theo từng đợt. Không chạy ca hai trình duyệt khác nhau. E04 kiểm tra trạng thái hết hạn khi mở lại popup. E08 đã qua khi khôi phục bằng nút Restore của đúng dòng trong Trash. E11 xác nhận hết phiên một phút hủy yêu cầu, mật khẩu vẫn trống, popup khóa và không hiện tài khoản hay OTP. E14 đã qua khi mở lại desktop thử trong lúc bản cài đặt đang chạy. Thay đổi xử lý tiến trình chỉ áp dụng cho Debug có thư mục UI test.
- Đợt E11 cuối xác nhận đăng ký dev Chrome, manifest và các biến môi trường được khôi phục. Các đợt dùng profile riêng. Kết quả tổng hợp gồm những ca đã chạy lại sau khi sửa, không phải một lần chạy liên tục.
- `pwsh -File scripts/Test-Phase7Desktop.ps1 -Scenario Editor` đạt 5/5. Hết hạn xóa bản nháp có và không có TOTP. Hủy mở khóa hoặc nhập sai không phục hồi bản nháp. Hết hạn khi đang xác nhận Settings đóng hộp thoại và giữ nguyên hash cấu hình. UI Automation không đọc được nội dung PasswordBox hoặc bộ nhớ managed.

Đối chiếu [kế hoạch Phase 7](phase-7-security-review.md) với workspace hiện tại. Chưa phê duyệt phát hành. Giữ riêng hai cờ Hello và TPM theo [ma trận phần cứng](phase-6-validation.md).

| Đợt | Đã thực hiện | Còn cần xác minh |
|---|---|---|
| 7A | Phase7Pairs.json lưu năm cặp cấu hình và dữ liệu giả v1–v5. FrozenVaultTests kiểm tra SHA-256, từ chối OTP sai, bảo toàn nguồn khi sai, đăng nhập, cấp Recovery Key nếu cần và mở lại. | Đây là fixture tổng hợp từ code hiện tại, không phải file do từng bản phát hành lịch sử tạo ra. Thiết bị v5 giả chỉ dùng trong test. |
| 7B | Thử thiết bị giả và lỗi phiên Hello. | Hai mẫu TPM, máy thiếu TPM, khởi động lại, sleep, đổi người dùng và mất khóa trên máy thử. |
| 7C | CSV tạo file riêng cho người dùng Windows. Thử hủy giữa các dòng, đích đã tồn tại và thoát tiến trình ngay sau flush. | Thử đầy đĩa, mất điện và thư mục đồng bộ. Kiểm tra canary trên editor, clipboard thật và log. |
| 7D | Đọc v1 và v2. Khôi phục nhóm rỗng, màu, thứ tự, liên kết, Trash, lịch sử, TOTP và recovery codes. Từ chối đổi version, liên kết sai, backup hoặc cặp vault thay sau preview. Kiểm tra rollback hiện có. | Thử sự cố hệ thống tại từng điểm journal trên máy độc lập, mở lại và đối chiếu dữ liệu sau restart. |
| 7E | Chrome E2E với desktop và NativeHost thật, gồm OTP, clipboard, đổi tab, khóa, hủy, hết hạn và khởi động lại. | Phạm vi E2E lần này chỉ gồm Chrome. Xem [hướng dẫn extension](../browser-extension/README.md). |
| 7F | Ghim SHA action, kiểm tra NuGet và npm, tạo SBOM NuGet, test script release, bắt buộc chữ ký khi phát hành chính thức và chặn hạ phiên bản trong installer. | Chạy workflow trên runner có cấu hình ký hợp lệ, kiểm tra provenance, nâng cấp qua hai phiên bản và từ chối bản cũ. Xem [vận hành release](release-operations.md). |
| 7G | Trong Security Check, chọn Run full check. Đã kiểm tra WinUI Light và Dark ở 1100 × 720 DIP, 96 DPI, focus nút và đọc trạng thái bằng UI Automation. Test xóa dữ liệu hiển thị khi khóa. | Kiểm tra bằng Tab, DPI khác và tương phản cao. |

## Thử khôi phục sau khi ngắt tiến trình

Chạy `dotnet run --file scripts/RecoveryCrashSmoke.cs`. Tiến trình con khôi phục backup v2 giả và thoát ở từng điểm ghi. Tiến trình cha mở lại hai lần cho mỗi điểm. Trước commit, đích vẫn trống ở `staged` và `verified`. Sau `config-replaced` hoặc `vault-replaced`, journal phải hoàn tất cặp, đăng nhập được và giữ đúng mật khẩu cùng liên kết nhóm. Cả bốn trường hợp đã qua trên máy này. Thoát tiến trình không mô phỏng mất điện hoặc hỏng ổ đĩa.

## Quy trình tham khảo khi kiểm thử lại

Chỉ dùng tài khoản Windows thử nghiệm, dữ liệu giả và máy được phép kiểm thử. Chạy từng lệnh từ gốc repo trong PowerShell 7. Đóng ứng dụng Debug trước mỗi lần chạy.

1. Trên hai máy có TPM khác nhau, chạy `pwsh -File scripts/Test-Phase7Desktop.ps1 -Scenario TPM`. Test tạo khóa thử và dọn khi hoàn tất. Không xóa TPM hay khóa thật.
2. Trên tài khoản thử đã thiết lập Windows Hello, chạy `pwsh -File scripts/Test-Phase7Desktop.ps1 -Scenario Hello`. Xác nhận hai lần trong hộp thoại Windows. Chỉ ghi nhận đạt nếu test báo một ca pass và không skip. Không gửi PIN hoặc khóa cho ai.
3. Làm tiếp [ma trận Phase 6](phase-6-validation.md) với máy thiếu TPM, hủy Hello, restart, sleep, đổi người dùng và khôi phục sang máy khác. Giữ hai cờ Release tắt tới khi đủ bằng chứng.
4. Build Debug bằng `dotnet build src/PasswordTool.WinUI -c Debug -p:Platform=x64` và `dotnet build tests/PasswordTool.Core.Tests -c Debug`. Trong Settings → Accessibility → Contrast themes, ghi nhớ thiết lập hiện tại và chọn một theme tương phản. Chạy `pwsh -File scripts/Test-Phase7Desktop.ps1 -Scenario Contrast`. Khôi phục theme cũ sau test.
5. Trong Settings → System → Display, thử Scale 125% và 150% nếu màn hình hỗ trợ. Chạy `pwsh -File scripts/Test-Phase7Desktop.ps1 -Scenario SecurityCenter -Width 1000` mỗi lần. Kiểm tra thêm bằng Tab và Enter, tìm chữ bị cắt và khôi phục tỷ lệ cũ.
6. Trên runner có quyền ký, làm theo [release operations](release-operations.md). Kiểm tra workflow trước khi tạo tag vì tag production có thể công bố bản phát hành. Không gửi chứng thư riêng hay mật khẩu trong chat.

Script UI ghi báo cáo trong thư mục tạm in ở đầu lệnh. Chỉ chia sẻ trạng thái pass, fail, skip và thông báo lỗi đã bỏ dữ liệu nhạy cảm. Không chia sẻ cả thư mục thử.

## Kiểm tra CSV trên Windows

Chạy `dotnet run --file scripts/CsvCrashSmoke.cs` từ gốc repo. Tiến trình con tạo vault giả trong thư mục tạm và thoát ngay sau khi ghi các dòng. Tiến trình cha kiểm tra không còn file đích hoặc file tạm. Không dùng vault thật.

Windows đánh dấu file tạm để xóa khi đóng handle trong lúc ghi. Sau khi flush và kiểm tra phiên, ứng dụng bỏ dấu xóa, đóng handle và đổi tên. Nếu bị ngắt trong khoảng cuối này, file tạm vẫn có thể còn lại. Không cam kết xóa an toàn, xử lý mất điện hoặc thu hồi bản đã đồng bộ.

## Quy tắc tương thích

- Sao lưu từ desktop luôn ghi v2. Khôi phục đầy đủ dùng đích trống. Import vào vault đang có chỉ thêm mục mới và nhóm được tham chiếu, giữ nhóm cục bộ cùng tên.
- Không thể phục dựng metadata nhóm chưa từng được lưu trong v1. Giữ bản cũ cho tới khi kiểm tra được bản mới trên phiên bản hỗ trợ v2.
- Khi nguồn thay đổi, quay lại bước xem trước. Dữ liệu dùng để đối chiếu cũng chính là dữ liệu được giải mã. Không ghi nội dung vault, mật khẩu hoặc mã OTP vào biên bản.
