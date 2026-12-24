# YourSafe — các mục còn lại sau review UI

## Đăng nhập, Passkey và Passwordless

- [ ] Mở màn hình đăng nhập với Master Password mặc định. Hiện ô mật khẩu và đặt con trỏ vào ô này. Hiện tại `KeySignInMethod` vẫn là ComboBox và khóa được đánh dấu ưu tiên có thể được chọn trước.
- [ ] Thay dropdown bằng nút **Sign-in options**. Chỉ hiện các cách đăng nhập khả dụng, cho chọn khóa theo tên và luôn có đường quay lại Master Password. Rà lại lựa chọn khóa ưu tiên để tránh tự chuyển sang Passwordless.
- [ ] Sửa mô tả theo phương thức thực tế. Với Master Password, có thể dùng “Enter your Master Password to unlock your vault.” Chỉ hướng dẫn nhập mã khi luồng yêu cầu Authenticator. Phân biệt khóa thay OTP với khóa có quyền mở vault không cần mật khẩu.
- [ ] Kiểm tra giao diện khi chưa đăng ký khóa, có nhiều khóa, hủy xác minh hoặc khóa không khả dụng. Giữ đường đăng nhập bằng Master Password và Authenticator.

Tệp liên quan gồm [MainPage.xaml](../src/PasswordTool.WinUI/MainPage.xaml) và [MainPage.Passkeys.cs](../src/PasswordTool.WinUI/MainPage.Passkeys.cs).

## Recover your vault

- [ ] Rút gọn mô tả đầu trang. Gợi ý “Choose a backup file or a copy of your vault to get started.” Vùng thả tệp cần thể hiện cả hai loại nguồn.
- [ ] Với bản sao lưu `.yoursafe` hoặc bản sao lưu mã hóa cũ `.json`, hiển thị **Backup password** và gợi ý “Enter the password used for this backup.”
- [ ] Với `.config`, hiển thị **Recovery Key** và nhắc đặt `.storage` cùng thư mục. Chưa chọn tệp thì không hiển thị gợi ý dành riêng cho `.config`.
- [ ] Kiểm tra khi đổi loại tệp, thiếu tệp đi kèm hoặc nhập sai thông tin. Giữ thông báo xác minh cục bộ và bảo toàn tệp nguồn.

Đây là màn hình khôi phục trước đăng nhập. Trong Backup & Recovery, **Create backup** tạo `.yoursafe`, **Export CSV** tạo `.csv` và **Import CSV** chỉ nhận `.csv`.

## Đã triển khai, còn cần xác minh

- [ ] Trên máy thử có TPM, kiểm tra Windows Hello cho cả hai chế độ. Xác minh thoát ứng dụng, khởi động lại Windows, hết phiên, đăng xuất chủ động và đổi thông tin xác thực. Kiểm tra mốc mặc định 7 ngày và các lựa chọn 24 giờ, 30 ngày, Never.
- [ ] Thử đăng ký, hủy và mở vault offline sau restart với khóa thật và khóa dự phòng. Xác nhận đường dự phòng Master Password + OTP. Các test giả lập chưa xác minh phần cứng.
- [ ] Rà lại bàn phím, chế độ tương phản cao và cửa sổ hẹp trên các màn hình đã sửa. Xác minh khôi phục độc lập và kiểm thử tiện ích Chrome đã cài theo [ghi chú Phase 8–9](phase-8-9-passkeys.md).
