# Bổ sung danh mục TDS/SDS cho Lab, COA và IQC

Trong Swagger của môi trường cần dùng, đăng nhập bằng tài khoản có quyền quản lý IQC hoặc COA và thuộc đúng công ty. Gọi `POST /api/v1/dev-and-qa/evaluation-standards/import-tds-catalog`. API lấy công ty và nhân viên từ phiên đăng nhập.

1. Chạy với `apply=false` (mặc định). Kiểm tra `data.companyId`, số lượng và các dòng `conflict`.
2. Chạy với `apply=true` để tạo các dòng còn thiếu trong một giao dịch. Khi chuyển sang môi trường khác, triển khai cùng phiên bản backend và lặp lại hai bước trên Swagger của môi trường đó.
3. Chạy lại với `apply=false` để kiểm tra số `pending`. Dòng đã tồn tại hoặc đang ngừng dùng được giữ nguyên.

Ví dụ phần tổng hợp của một lần xem trước trên công ty trống: `{"applied":false,"created":0,"pending":471,"existing":0,"conflicts":0}`. Trong phản hồi đầy đủ, `data.rows` liệt kê từng mã và tên ở hai ngôn ngữ. `pending` là dòng sẽ tạo, `created` là dòng đã lưu. `existing` là dòng đang hoạt động có tên khớp. `conflict` là dòng ngừng dùng, có nhiều ứng viên, hoặc trùng mã/tên nhưng khác nghĩa theo tên Anh. `existingCode` liệt kê mã DB liên quan hoặc bằng null khi chưa tìm thấy. Đối chiếu tên có bỏ khoảng trắng hai đầu và khác biệt hoa/thường; mã khác và các tên hoàn toàn khác trên DB đích cần đối chiếu nghiệp vụ khi xem trước.

Danh mục đóng gói cùng ứng dụng gồm 471 chỉ tiêu còn thiếu khi đối chiếu Vietaus Tam Phước. Dữ liệu này dùng giống nhau trên các môi trường. File Excel đi kèm dùng để kiểm tra nội dung đóng gói. Đơn vị và phương pháp là mặc định cho việc nhập liệu. Công thức, giới hạn đạt/rớt và kết quả công bố của từng nhà cung cấp không nằm trong gói. Chỉ tiêu mới có trạng thái hoạt động, mặc định không bắt buộc. QC có thể điều chỉnh cấu hình sau khi tạo.
