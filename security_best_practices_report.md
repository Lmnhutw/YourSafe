# YourSafe — Đánh giá kiến trúc bảo mật vault

18/12/2026 · Working tree tại HEAD 624b3c8 · C#/.NET 10, WinUI 3, Windows

**Quyết định đề xuất** — Trước khi thêm Windows Hello, ngừng phát hành token tương thích chứa cả hai bí mật, xử lý token tồn đọng và trì hoãn giải mã dữ liệu đến sau OTP. Giữ cấu trúc Core, Presentation và WinUI hiện tại. Chưa cần đổi định dạng vault để thực hiện hai việc đầu.

## Phạm vi và giới hạn

Review tĩnh bốn câu hỏi về RAM, khóa phiên, mất file kèm Master Password và Windows Hello. Đã đọc source và test, chưa chạy test, đo heap, kiểm tra TPM, đọc vault thật hay kiểm thử xâm nhập. Không đánh giá toàn bộ extension hay quy trình release. Skill security-best-practices không có tài liệu C#/WinUI chuyên biệt. Các kết luận dựa trên mã và tài liệu nền tảng. Đường dẫn Core dưới đây tính từ src/PasswordTool.Core/Services/, Presentation từ src/PasswordTool.Presentation/.

| Tác nhân | Ranh giới cần bảo vệ |
|---|---|
| Chỉ có bản sao file trên máy khác | Bảo mật Vault Key (DEK), độ mạnh Master Password, Recovery Key và backup passphrase |
| Có cả Master Password | Cần một yếu tố mật mã độc lập nếu muốn chống giải mã offline |
| Mã chạy cùng tài khoản Windows | DPAPI CurrentUser không phân biệt ứng dụng. Cần bảo vệ thao tác sử dụng khóa và hạn chế bí mật lưu bền |
| Kiểm soát tiến trình hoặc hệ điều hành khi vault mở | Có thể quan sát kết quả giải mã. Mục tiêu là giảm phạm vi và thời gian lộ, không hứa bảo mật tuyệt đối |

## 01 · Cao · Token tồn tại sau khi khóa vault

**Tác động:** Khi token được ghi thành công, đối tượng có quyền sử dụng DPAPI của cùng người dùng trên máy có thể tiếp cận cả DEK và seed đăng nhập ngoài vòng đời vault. Chỉ sao chép token sang một máy khác thường chưa đủ.

AppFlowCoordinator.cs:223–245 gọi VerifyTotpForSession. VaultService.cs:674–680,1693–1710 yêu cầu ghi token một ngày khi đăng nhập mới đủ điều kiện. Các đường khác cũng ghi tại 397,485,811,891. VaultStorageService.cs:39,90–95 ghi .trusted-unlock. TrustedUnlockTokenService.cs:28–43,110–116,188–194,213,241 dùng DPAPI CurrentUser không yêu cầu UI, entropy dựa trên fingerprint và mục đích. Hạn dùng do ứng dụng kiểm tra. Đây không phải hạn hủy khóa của Windows.

VaultService.cs:1554–1575 không thu hồi token khi LockVault hoặc ClearSession. Core vẫn có đường xác minh OTP rồi mở bằng token tại 600–622. tests/PasswordTool.Core.Tests/RecoveryKeyAndDeadlineTests.cs:267–283 kỳ vọng mở theo cách đó sau ClearSession. README.md:295 mô tả UI không dùng token. Không có bằng chứng UI cung cấp đăng nhập chỉ bằng OTP. Bằng chứng về đường ghi và sử dụng trong Core có độ tin cậy cao, chưa kiểm tra file trên máy thật.

**P0** — Ngừng cả phát hành lẫn chấp nhận token trong Core. Kiểm tra ảnh hưởng đến client cũ. Khi nâng cấp, bỏ qua token kể cả khi xóa thất bại, thông báo lỗi dọn dẹp không chứa bí mật. Giữ đường đăng nhập chuẩn và recovery. Đổi kỳ vọng test cũ. Không dùng lại token cho Hello.

**Nếu nghi đã lộ khóa:** Đổi Master Password hiện bọc lại cùng DEK (VaultService.cs:791–811). Xóa token hoặc đổi mật khẩu không thu hồi bản sao DEK. Cần quy trình riêng tạo DEK mới, mã hóa lại, cập nhật các slot và recovery một cách nguyên tử, thay seed đăng nhập và luân chuyển thông tin tài khoản có khả năng đã lộ từ máy sạch. Bản sao vault cũ vẫn có thể đọc bằng khóa cũ.

## 02 · Cao theo tình huống mất cả file và mật khẩu · OTP không độc lập về mật mã

MasterPasswordService.cs:122–149,176–181,211–215 hỗ trợ KDF, mặc định slot mới dùng Argon2id. Với cấu hình v3/v4, Master Password đúng cho phép lấy DEK và DEK giải mã luôn seed đăng nhập. VaultService.cs:526–529 dùng chính DEK đọc vault. RecoveryKeyService.cs:35–46 có đường độc lập khác tới DEK. KDF làm tăng chi phí đoán mật khẩu, không giúp khi đã biết mật khẩu.

**Trả lời câu 3** — Với cặp .config và .storage tương ứng cùng Master Password đúng, không còn yếu tố mật mã độc lập bắt buộc. OTP vẫn kiểm soát phiên hợp lệ qua ứng dụng. Đây là giới hạn mô hình, chưa có bằng chứng bỏ qua OTP qua giao diện. Backup mã hóa riêng có passphrase riêng (README.md:221–225).

**P1** — Ghi rõ cam kết bảo vệ offline. Nếu yêu cầu chống mất cả mật khẩu và file, thiết kế chế độ riêng cần thêm bí mật ngoài máy, chẳng hạn authenticator hỗ trợ PRF đã kiểm chứng. Phải loại bỏ đường chỉ dùng mật khẩu trong chế độ này, kiểm tra mọi slot cũ, snapshot và recovery. Không dùng mã OTP sáu chữ số làm khóa. Recovery độc lập cần entropy cao, lưu tách biệt và thử khôi phục trước khi chuyển đổi. Bật chế độ mới không bảo vệ hồi tố bản sao cũ.

## 03 · Trung bình đến cao · Giải mã toàn vault trước bước kiểm tra OTP cuối

**Trả lời câu 1** — AppFlowCoordinator.cs:223–245 gọi UnlockWithMasterPassword trước VerifyTotpForSession. VaultService.cs:519–549 giải mã cả VaultData và giữ DEK, seed đăng nhập, danh sách item, bao gồm các mục còn trong Trash. Models/VaultItem.cs:13–45 chứa mật khẩu, lịch sử, TOTP và recovery codes. EncryptionService.cs:25–26,69–73,148 tạo buffer UTF-8, chuỗi JSON đầy đủ rồi các object. Buffer được xóa trong finally. Không thể suy ra số byte hay số bản sao còn sống từ source.

EnsureOpen tại VaultService.cs:1795–1815 kiểm tra phiên, nên giải mã sớm không đồng nghĩa trả dữ liệu cho UI trước OTP. Khi xác minh thất bại coordinator gọi LockVault. Rủi ro là tăng phạm vi plaintext ngay cả khi yêu cầu bị từ chối.

**P1** — Core giữ trạng thái chờ xác minh ngắn hạn, chỉ xử lý DEK và seed cần thiết, kiểm tra OTP trước khi đọc payload. Khi lỗi, hủy hoặc hết hạn, xóa buffer và không công bố phiên. Deserialize trực tiếp từ byte UTF-8 có thể xóa để bỏ chuỗi JSON trung gian. Cách này vẫn tạo chuỗi cho từng trường. Nếu cần giải mã từng item, đánh giá định dạng mới sau khi đo, kèm migration, chống tráo item, backup và phục hồi khi ghi gián đoạn.

## 04 · Trung bình · Khóa logic và thời gian tồn tại của plaintext

**Trả lời câu 2** — VaultService.cs:91–104,1554–1575 xóa mảng DEK đang giữ bằng ZeroMemory, bỏ tham chiếu seed và VaultData. ClearSession còn xóa hạn đăng nhập. Chuỗi .NET bất biến không được bảo đảm xóa tức thì. Không có số liệu xác nhận plaintext tồn tại bao lâu. Token tại 01 là vấn đề riêng trên đĩa.

VaultService.cs:1880–1887,1910–1927 loại nhiều bí mật khỏi bản sao danh sách. AppFlowCoordinator.cs:365–392,414 giữ bảng khi LockTableAsync, xóa cache khi LockAsync, hủy autofill và đổi phiên bản vòng đời trước khi chờ Core. LockAsync vẫn có thể giữ phiên đăng nhập hợp lệ. README.md:173–174 mô tả khác biệt metadata. Khóa màn hình không đồng nghĩa đăng xuất.

**P1** — Khi đã nhận yêu cầu khóa, bảo đảm dọn dẹp hoàn tất kể cả nếu phía gọi hủy trong lúc chờ hàng đợi. Kiểm tra lại phiên ngay trước khi trả secret cho UI, clipboard hoặc browser. Kiểm tra editor, dialog, timer và tác vụ đang chạy. Đây là tiêu chí cần thử, chưa kết luận có race. Cân nhắc tùy chọn ẩn cả metadata khi khóa bảng. Không dựa vào ép GC.

## 05 · Điều kiện thiết kế Windows Hello

**Trả lời câu 4** — MVP chỉ mở lại trong phiên còn hạn trên thiết bị đã đăng ký. Giữ Master Password + OTP cho phiên mới. Tắt mặc định, yêu cầu xác thực lại khi đăng ký. Không cho Hello kéo dài phiên, cấp quyền đổi recovery hoặc tự mở sau khi bị thu hồi.

Core sở hữu chính sách phiên, hạn và DEK. Adapter Windows chỉ thực hiện thao tác khóa gắn thiết bị sau xác minh người dùng. WinUI hiển thị yêu cầu và xử lý hủy. Không lưu DEK mở được chỉ bằng DPAPI CurrentUser kèm một hộp thoại Hello. Chữ ký challenge hoặc kết quả boolean không cung cấp khóa giải mã. Cần prototype chứng minh có thao tác mật mã được nền tảng bảo vệ, yêu cầu xác minh mới và không thể gọi thầm. Nếu không đạt, giữ luồng hiện tại.

Để giới hạn trong phiên, tránh lưu một slot Hello độc lập có thể mở DEK lâu dài. Chỉ giữ vật liệu cần thiết cho phiên trong bộ nhớ, hủy khi hết phiên, đăng xuất hoặc thoát. Kiểm tra lại phiên và trạng thái khóa sau callback. Nếu muốn cùng hành vi khi khóa như hiện tại, cần chứng minh vật liệu còn giữ không tự giải mã được DEK. Khi reset Hello, đổi user, mất TPM hoặc hủy, từ chối và cho đăng nhập chuẩn. Máy đã bị kiểm soát vẫn có thể quan sát plaintext sau mở khóa.

## Tiêu chí kiểm chứng trước khi phát hành

1. Vault giả v3/v4, tạo mới, đăng nhập, đổi mật khẩu, recovery và nâng cấp từ token cũ kể cả file bị khóa. Không ghi token mới và Core từ chối token cũ sau nâng cấp.
2. Dùng spy trên đường đọc payload. OTP sai, hết hạn hoặc hủy không được giải mã VaultData. OTP đúng mở một lần. Giữ đúng luồng mở lại trong phiên.
3. Dùng dữ liệu giả có dấu nhận diện, đo số object còn được tham chiếu sau khóa bảng, khóa Windows, hết phiên, đóng editor và hủy tác vụ. Phân biệt object còn sống với byte tồn dư. Không thu dump của khách hàng.
4. Kiểm tra phản hồi autofill, clipboard và Hello tới muộn sau khóa. Không phát secret, không phục hồi phiên cũ. Kiểm tra hủy trong khi Core đang bận.
5. Trên máy thử, kiểm tra Hello không thể mở im lặng dưới cùng tài khoản, không hoạt động sau restart hoặc reset, không kéo dài phiên. Kiểm thử khôi phục trước mọi thay đổi định dạng khóa.

## Nguồn nền tảng

- [Microsoft về phạm vi DPAPI](https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptunprotectdata)
- [Microsoft về vòng đời System.String](https://learn.microsoft.com/en-us/dotnet/fundamentals/runtime-libraries/system-security-securestring)
- [Windows Hello và ký challenge](https://learn.microsoft.com/en-us/windows/apps/develop/security/windows-hello)
- [WebAuthn PRF](https://www.w3.org/TR/webauthn-3/#prf-extension)

## Prompt kiểm tra lại

**Purpose** — Review độc lập trước khi thay đổi code.

**Assumptions** — .NET 10, WinUI, vault local, dữ liệu thử tổng hợp.

**Final Prompt** — Chỉ đọc mã YourSafe. Đối chiếu báo cáo 01–05 với từng đường tạo, đọc, hủy và khôi phục DEK. Lập bảng trạng thái trước OTP, sau OTP, khóa bảng, khóa Windows và hết phiên. Phân biệt kiểm soát UI, Core và mật mã. Nêu bằng chứng file/dòng, phản ví dụ, mức tin cậy và test cần bổ sung. Không sửa code, không truy cập vault thật.
