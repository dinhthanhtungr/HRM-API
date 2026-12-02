# Lịch sử thao tác MFG

## Phạm vi và giao dịch

MfgAuditInterceptor ghi thay đổi scalar của entity ManufacturingSchema và
SchedualMfg/MfgOperationSchedule khi lưu qua ApplicationDbContext do DI tạo.
Version và bản thân audit không tạo audit lồng nhau. Các dòng NVL, phiếu chỉnh
màu/mẻ/item được nối về MFG bằng quan hệ persisted/tracked cùng company. Formula
dùng chung nhiều MFG ghi lịch sử ở từng MFG liên quan. Actor là EmployeeId và
snapshot tài khoản từ current user; actor null là writer hệ thống không đăng nhập.

Audit cùng SaveChanges/transaction với dữ liệu. Lỗi audit làm lần lưu thất bại;
rollback không để lại log thành công. Chỉ đổi UpdatedDate/UpdatedBy không tạo log.
CorrelationId nhóm các event trong cùng transaction, không phải khóa chống gửi
request trùng. EF writer từ chối sửa/xóa audit đã lưu; không có API sửa/xóa audit.

Đây không phải trigger toàn DB: raw SQL, ExecuteUpdate/Delete, trigger, SCADA và
ứng dụng cũ ghi DB trực tiếp không được quan sát tự động. Riêng API bổ sung tên
màu MFG có writer tường minh như mô tả dưới đây. Không backfill lịch sử cũ.

## Hai luồng ghi nhiều bước và ghi bulk

Lab tạo VA vẫn đóng selection/standard cũ ở lần SaveChanges đầu, rồi thêm
selection mới ở lần lưu sau trong cùng transaction. Không thay thứ tự này.
Sau khi Add VA, handler mở BeginNewManufacturingFormulaAudit với MFG và VA
đã được kiểm tra quyền. Scope chỉ chấp nhận VA Added, ID hợp lệ và cùng company;
resolver dùng MFG gốc này để ghi header và toàn bộ NVL ngay lần lưu đầu dù chưa
có ProductionSelectVersion mới. Scope giải phóng ở cả success/failure; không
lưu quan hệ tạm vào DB, không tạo audit lặp khi selection xuất hiện ở lần lưu sau.

API fill-colour-names tiếp tục ExecuteUpdate với recheck NULL/nguồn/company.
Chỉ sau affected > 0 mới thêm MfgAuditLogs: Action=Updated, EntityType=
MfgProductionOrder, OldValues.ColorName=null, NewValues.ColorName=màu đã áp dụng.
Metadata.Operation=FillManufacturingColourNamesCommand, Source=Product.ColourName;
actor lấy current user, PerformedAtUtc từ BE, CorrelationId của transaction bulk.
EventLog cũ vẫn giữ. Dry-run, không có nguồn, recheck xung đột và chạy lại không
thêm audit. Lỗi audit/EventLog hoặc lỗi ở trang sau rollback toàn transaction.
Một request retry phải dùng DbContext mới; không tái sử dụng tracker sau rollback.

Không thêm schema, không đổi API/permission, không sửa status Approved, không
đổi NVL/Std/lot hoặc thuật toán giữ chỗ. Các ca PostgreSQL cô lập kiểm tra VA
trước liên kết, TP đạt/lỗi/zero row, hai lần lưu, rollback sau lần đầu và lỗi
lần sau; bulk kiểm tra preview, NULL-only, conflict, nhiều trang và retry sau lỗi.

## Phiên bản NVL

Inform chụp item active trước Replace, chỉ thêm version khi có thay đổi. Không
đổi tên VA hoặc các chuyển trạng thái hiện hành. Luồng Process VA tiếp tục chụp
trước sửa theo hành vi cũ. ChangedBy/ChangedByAccountSnapshot là người lưu lần sửa
làm phát sinh bản chụp, không phải người tạo dữ liệu cũ. EffectiveFrom là thời
điểm chụp theo clock nghiệp vụ, không phải ngày bắt đầu sản xuất. Giữ ProductId
và itemType, không gộp TP đạt/lỗi hoặc nhiều dòng cùng NVL. VersionItems chưa có
LotNo: Lot trước/sau được giữ trong MfgAuditLogs. Approved của chỉnh màu không đổi.

## API đọc

### Lịch sử nghiệp vụ gọn

FE dùng GET /api/v1/plm/production-orders/{id}/audit-activities?filter=all|changes|pdf&pageSize=20&cursor={activityId}
và GET /api/v1/plm/production-orders/{id}/audit-activities/{activityId} khi mở chi tiết.
List trả items/nextCursor; không tính tổng dòng kỹ thuật. Cursor phân trang theo cả
nhóm (CorrelationId, PerformedBy) trong một MFG/company, không theo thời gian làm tròn.
CorrelationId rỗng được tách theo ID từng log. Nhóm không có thay đổi nghiệp vụ ròng
được bỏ qua; danh sách lấy 2 thay đổi đầu và tổng số thay đổi, chi tiết mới trả đủ.
Chuỗi preview tối đa 120 ký tự; HasMoreDetails cho phép mở nội dung đầy đủ cả khi
chỉ có một ghi chú dài. Phần tự sinh AUTO_PLPU_NOTE được bỏ khỏi thay đổi ghi chú
để tránh lặp thông tin NVL; raw log vẫn giữ nguyên. PDF cũ thiếu intent chỉ hiện
Tạo PDF, không suy đoán là xem/tải/in.
Chỉ Developer được đọc; vẫn kiểm tra capability xem MFG, company, MFG active và
visibility vật tư/chỉnh màu. Không có endpoint ghi/sửa lịch sử từ client.

Mỗi đối tượng có Group ngắn trong response để FE chỉ hiện tiêu đề một lần, không
gộp hai dòng/batch khác nhau chỉ vì trùng tên. Đối tượng không phải NVL dùng tên
nghiệp vụ thay vì mã màu/code snapshot. Dữ liệu ban đầu có Kind=initial, không
diễn giải thành nhiều thao tác Thêm. Chọn VA không có bản ghi đóng trước đó dùng
Kind=selected (Đã chọn), không suy đoán đây là lần đầu trong toàn lịch sử.
Trạng thái khởi tạo lịch trùng trạng thái đích của MFG trong cùng lượt được ẩn
khỏi bản đọc gọn; raw log vẫn đầy đủ. Ghi chú chỉ mở nội dung khi người xem yêu cầu.
Trạng thái New mặc định lúc tạo không được coi là một thay đổi phụ. Bản thân
thao tác tạo MFG/lịch vẫn được giữ kể cả không còn field phụ cần hiển thị.

EmployeeFullName lấy từ Employees theo PerformedBy và cùng company, kể cả nhân viên
đã inactive. Đây là tên hiện tại; đổi tên nhân viên sẽ đổi tên hiển thị lịch sử.
Không trả username hay GUID nhân viên trong DTO gọn. Không tìm thấy nhân viên thì
FE hiện Không xác định nhân viên; writer hệ thống không có actor hiện Hệ thống.

Chỉ allowlist field nghiệp vụ được trả. Không có company/link ID, giá, timestamp
kỹ thuật, version Name, snapshot tên hoặc JSON gốc. PDF phân biệt View/Download/Print,
lot tự bổ sung trong cùng transaction được diễn giải là tự bổ sung khi tạo PDF.
Không chứng nhận giấy đã in. API audit-history cũ giữ nguyên contract cho chẩn đoán.

Audit mới của dòng công thức/chỉnh màu thêm BusinessBefore/BusinessAfter trong
Metadata JSON sẵn có, không thêm bảng/cột. Chỉ dùng ảnh chụp này để so sánh thay dòng
theo đủ itemType + itemId + category + lot và duy nhất một cặp. Không cộng gộp TP
đạt/lỗi, lot hoặc dòng trùng; trường hợp mơ hồ giữ riêng thao tác thêm/bỏ. Lịch sử
cũ thiếu giá trị được đánh dấu BeforeKnown/AfterKnown=false, không suy đoán là 0.
Không sửa/backfill audit cũ, không đổi nghiệp vụ, Approved hay giao dịch ghi audit.

GET /api/v1/plm/production-orders/{id}/audit-history?pageNumber=1&pageSize=25
yêu cầu authenticated, role Developer, plm.production-order.view và MFG active cùng company.
Role gate dùng ApplicationRoleSets.PLM.ManufacturingAuditViewers và từ chối trước
khi query DB, kể cả role khác có claim xem lệnh/NVL. Không thêm permission seed.
Giới hạn này chỉ áp dụng đọc lịch sử; mọi role vẫn được ghi audit khi lưu nghiệp vụ.
PageSize 1–100, thứ tự PerformedAtUtc DESC rồi Id DESC. OperationResult trả
PagedResult; items=[] là chưa có lịch sử trong phạm vi được xem.

Ví dụ item:

```json
{
  "action": "Updated",
  "entityType": "ManufacturingFormulaMaterial",
  "actorAccountSnapshot": "plpu-account",
  "performedAtUtc": "2026-12-01T02:00:00Z",
  "oldValues": { "Quantity": 0.4, "LotNo": "A" },
  "newValues": { "Quantity": 0.6, "LotNo": null }
}
```

Mỗi item là một entity thay đổi. RecordId, ManufacturingFormulaId, PerformedBy
và CorrelationId là GUID. Update chứa các property C# đã đổi; Create có
OldValues=null, Delete có NewValues=null. JSON field null là xóa giá trị; field
vắng mặt không được ghi nhận thay đổi. Metadata giữ mã/tên item, loại và lot để
nhận diện dòng. PerformedAtUtc là UTC do BE ghi, cột timestamptz.

Không có quyền xem NVL: chỉ trả event header MFG/lịch/công đoạn. Role thuộc
ManufacturingAdjustmentExcludedRoles không được đọc event chỉnh màu, kể cả có
claim manage cũ, theo rule đọc phiếu hiện hành. Không có quyền giá công thức:
loại price/cost/margin khỏi JSON trước khi trả, kể cả metadata. Dữ liệu mới
được ghi theo cùng quyền đang có, không mở thêm role hoặc capability.

POST PDF hiện có nhận optional intent=View|Download|Print, mặc định View. Enum
lạ bị từ chối. Sau render thành công ghi PdfGenerated, actor, UTC, VA, số bytes
và Intent cùng transaction, cả khi không bổ sung lot. Không lưu bytes PDF.
Intent là yêu cầu client, không xác nhận đã tải xong hoặc giấy đã in;
ConfirmedPhysicalPrint=false. FE không được gửi actor/time/nội dung audit tùy ý.

## Yêu cầu schema trước triển khai

Không có migration tự chạy hoặc thay đổi schema lúc startup. Mỗi môi trường
phải cập nhật schema trước khi chạy code vì lỗi audit không bị bỏ qua:

- Thêm manufacturing.MfgAuditLogs theo MfgAuditLogConfiguration và hai index
  company/MFG/time/ID, CorrelationId; không cascade xóa lịch sử.
- Thêm ManufacturingFormulaVersions.changed_by (uuid nullable),
  changed_by_account_snapshot (varchar(256) nullable). Dòng cũ giữ null.
- Bỏ unique index ux_mfm_version_items_version_material. PK từng dòng và index
  tra cứu version/material giữ nguyên để lưu được nhiều lot/loại cùng NVL.

Theo xác nhận user, schema đã được áp dụng riêng vào localhost/dev_enviroment_v1
ngày 2026-12-01. Đối chiếu hash dữ liệu cũ của 4.743 version không đổi, số dòng
35.889 version item giữ nguyên; các cột actor lịch sử giữ null, audit ban đầu 0.
VAEDb trên máy chủ chưa được cập nhật. Không đổi cấu hình kết nối hoặc restart/deploy.
