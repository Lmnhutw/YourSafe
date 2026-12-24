# Phase 8 · Đề xuất sau khi kết thúc Phase 7

Review ngày 22/12/2026. Đã triển khai 8A–8C và kiểm tra bằng dữ liệu giả. Chưa xác nhận lại trên trình duyệt và WinUI thật.

## Chạy nhiều fixture

Trong `browser-extension`, đặt `YOURSAFE_BROWSER_EXECUTABLE` và `YOURSAFE_PLAYWRIGHT_PACKAGE` theo [README](../browser-extension/README.md). Chạy `npm.cmd run test:campaign -- fixtures.json`. Thay PID và thư mục ví dụ bằng các desktop thử nghiệm riêng đã đánh dấu và chuẩn bị dữ liệu. Port mặc định là 49173. E11 cần timeout đã lưu một phút trước khi đăng nhập.

```json
[
  {"pid":101,"directory":"D:/fixtures/base","cases":["E01","E02","E03","E04","E05","E06","E07"]},
  {"pid":102,"directory":"D:/fixtures/edit","cases":["E08"]},
  {"pid":103,"directory":"D:/fixtures/browser","cases":["E09","E10"]},
  {"pid":104,"directory":"D:/fixtures/expiry","cases":["E11"],"minutes":1},
  {"pid":105,"directory":"D:/fixtures/end","cases":["E12","E14"]}
]
```

Đọc `campaign-<uuid>.json` để xem selected, verified, failed, blocked và notRun. Bước cleanup E08 có kết quả riêng. Runner bỏ phần còn lại của fixture lỗi và chỉ chuyển nhóm khi báo cáo đúng lượt xác nhận registry, manifest và môi trường đã khôi phục. Mã thoát 0 khi đạt, 2 khi chỉ bị chặn, 1 khi lỗi hoặc thiếu ca. Chạy `npm.cmd run test:e2e:self-check` để mô phỏng lỗi mà không sửa registry.

## Đề xuất ban đầu

## 8A · Ưu tiên cao · Phân biệt lỗi khôi phục với lỗi tìm phần tử UI

Log E08 đi qua bước kiểm tra không còn yêu cầu phê duyệt rồi timeout tại `restoreDeleted`. Chưa đủ dữ liệu để kết luận mục bị mất. Trong [script điều khiển](../scripts/AutofillTestControl.ps1), bước này tìm tiêu đề rồi lọc theo ListItem hoặc DataItem. [XAML](../src/PasswordTool.WinUI/MainPage.xaml) gắn tên vào Grid và đặt tên riêng cho nút Restore từng dòng.

Đề xuất chờ ListTrashItems sẵn sàng, tìm đúng nút Restore theo tên truy cập của mục giả và kiểm tra mục quay lại vault. Báo riêng kết quả hủy phê duyệt và kết quả dọn dữ liệu. Khi khôi phục thất bại, bỏ fixture đó trước khi chạy nhóm kế tiếp.

## 8B · Ưu tiên cao · Bảo toàn kết quả khi một nhóm dừng

[Runner E2E](../browser-extension/test/extension-e2e.mjs) ghi kết quả từng ca nhưng ném lại lỗi khiến các ca phía sau không chạy. Tách nhóm theo fixture, giữ E11 với thời hạn một phút và E14 đóng ứng dụng ở cuối. Ghi rõ danh sách ca đã chọn, đã đạt, lỗi, bị chặn và chưa chạy. Chỉ tiếp tục sau khi xác nhận đăng ký và manifest đã được khôi phục.

Tiêu chí nghiệm thu là khi cố ý gây lỗi dọn dữ liệu trên fixture giả, báo cáo vẫn chỉ ra ca nào chưa chạy, nhóm độc lập có thể chạy tiếp và toàn lượt trả mã lỗi.

## 8C · Trước phát hành · Đồng bộ hướng dẫn ký

[README extension](../browser-extension/README.md) mô tả bản desktop không ký, trong khi [workflow Windows](../.github/workflows/windows-release.yml) gọi publish với `-SigningMode Required` cho bản chính thức. Đối chiếu riêng tag chính thức và tag thử với [hướng dẫn vận hành](release-operations.md). Tài liệu cần nêu điều kiện ký và đăng ký trình duyệt của từng loại bản dựng. Giữ quyết định bật Hello và TPM riêng theo [ma trận phần cứng](phase-6-validation.md).
