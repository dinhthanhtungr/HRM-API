# Trích TDS/MSDS cục bộ

Chạy trên máy Windows có quyền đọc các thư mục nguồn, từ PowerShell tại repo:

```powershell
.\tools\tds-local\run.ps1
```

Công cụ đọc `MaterialDocumentImport.SourceRoots`, đuôi tệp và tùy chọn thư mục con từ cấu hình Development của HRM. Có thể truyền đường dẫn bằng `-Config`. Python (pypdf, openpyxl) đọc dữ liệu; Node và @oai/artifact-tool ghi workbook. Các thành phần này có sẵn trong gói dependencies của Codex Desktop trên máy phát triển. Nếu PowerShell không tự tìm thấy gói, truyền `-Dependencies` trỏ tới thư mục chứa `python` và `node`. Chạy độc lập với API, Swagger và Visual Studio. Công cụ chỉ đọc nguồn và không sử dụng khóa, mô hình hay dịch vụ AI.

Đầu ra mặc định là `artifacts/tds-local/TDS-MSDS-local.xlsx`. Đóng workbook trước khi thay thế. Giữ thư mục làm việc ở vị trí riêng vì chứa văn bản từ tài liệu nguồn. Đổi nơi lưu bằng `-Work` và `-Output`. Kết quả phân tích cục bộ được lưu theo SHA-256 và loại tệp trong thư mục cache; có thể chạy lại sau gián đoạn. Khi thay đổi quy tắc trích, dùng phiên bản cache mới. Nếu có workbook khôi phục của HRM ở `artifacts/tds-recovery/baseline.xlsx`, các tệp trùng nội dung được dùng lại theo SHA-256. Có thể truyền `-Baseline` để chọn workbook gốc khác hoặc `-Baseline ''` để chỉ dùng bộ trích cục bộ.

## Đọc workbook

- **Documents** ghi từng tệp, thư mục, mã băm, số dòng thông số và căn cứ nhận diện loại tài liệu. `title` dựa vào tiêu đề trong văn bản, `filename` dựa vào tên tệp, `unconfirmed` cần QC xác nhận. Tệp trùng nội dung được ghi `duplicate`.
- **Specifications** giữ tên, giá trị, đơn vị, phương pháp, điều kiện, vị trí và dòng căn cứ. Lọc `Document type` và `Extraction source` để phân biệt TDS/SDS, dữ liệu workbook cũ và ứng viên đọc cục bộ. Giá trị có thể chứa cả đơn vị hoặc điều kiện khi chúng nằm cùng ô nguồn.
- **Review** ghi các dòng ứng viên không tách được cột, PDF thiếu lớp chữ, tệp cần OCR/chuyển đổi và lỗi đọc. Dòng bị bỏ qua bởi bộ nhận diện tên thuộc tính có thể không có cảnh báo riêng.
- **Đối chiếu tên** thống kê tên tính chất từ các dòng đã trích và để QC ghi tên chuẩn.

Bộ trích đọc lớp chữ PDF theo bố cục, hàng bảng DOCX/XLSX và văn bản TXT/CSV UTF-8. Với tệp mới chưa có trong workbook cũ, nó dùng từ vựng tính chất vật liệu và quy tắc cột để tìm ứng viên; không dịch tên hay suy ra kết quả đạt/rớt. Bảng nhiều grade, dòng ngắt bất thường, PDF scan, ảnh và Office cũ cần đối chiếu riêng. Tệp lớn hơn 10 MiB được ghi vào Review. Số dòng xuất được không chứng minh đã lấy hết thông số của một tài liệu.
