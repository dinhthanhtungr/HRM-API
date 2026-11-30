# Phản hồi khách và duyệt yêu cầu phối mẫu

Khi Sale chọn khách, `GET /api/v1/plm/sample-requests/customers/{customerId}/overdue-feedback` trả `unansweredSampleCount` và `requiresLeaderReview`. Bộ đếm tính từng lần gửi mẫu kg còn thiếu phản hồi. Chip, báo giá và mẫu chưa gửi không được tính. Kết quả mẫu đã được ghi nhận sẽ ra khỏi bộ đếm, kể cả phản hồi không đạt.

`pendingRequests` nhóm các mẫu đó theo hồ sơ với `sampleRequestId`, `requestCode` và `sampleCount`. Mảng chỉ gồm hồ sơ người dùng có quyền xem, nên tổng của danh sách có thể thấp hơn bộ đếm dùng để xét duyệt.

Khi gửi yêu cầu cho khách ngoài, backend kiểm tra lại. Tối đa 5 mẫu còn thiếu phản hồi thì giữ luồng hiện hành. Từ 6 mẫu, yêu cầu lưu ở trạng thái `WaitingFeedbackLeaderApproval` và hoãn thông báo gửi Lab. Leader trong phạm vi quản lý có thể gọi `POST /api/v1/plm/sample-requests/{id}/feedback-review/approve` với `{"reason":"..."}`. Backend ghi người duyệt và lý do. Worker kiểm tra hàng chờ mỗi phút và tự tiếp tục khi bộ đếm giảm còn tối đa 5.

Mốc 7 ngày lịch chỉ áp dụng cho nhắc nhở. Worker rà báo giá, chip và mẫu quá hạn mỗi giờ, gộp các mục mới quá hạn trên cùng yêu cầu và gửi thông báo gắn với hồ sơ đó cho Sale phụ trách. Các chip có phản hồi tùy chọn được loại khỏi nhắc nhở. Mỗi mục được đánh dấu đã nhắc theo ID và thời điểm gửi đã lưu để tránh báo lại trong lần quét sau.
