# Báo giá CRM

Footer PDF báo giá có ba cột: trái `ISO 9001/ISO 14001/ISO 45001`, giữa `26-10-2020`,
phải `VA-SA-F01(02)`. Cấu hình tại `Pdf:Quotation`; cấu hình null/rỗng/toàn khoảng trắng
dùng giá trị mặc định trên, không làm mất footer. Giá trị tùy chỉnh không rỗng vẫn được giữ.
Fallback này áp dụng cho footer báo giá, giữ nguyên cách xử lý footer tài liệu khác.

Tên file export PDF: `VA-SA-F01 {ExternalId}.pdf`; ExternalId vẫn được sanitize.
Không thay đổi nội dung PDF, quyền export hoặc dữ liệu báo giá.

## Bỏ bước làm tròn policy (17/11/2026)

FormulaPriceCalculator không áp dụng RoundingIncrement/RoundingRule của policy lên chi phí,
giá chuẩn và giá tier tự tính. Giữ precision tiền hiện hành đến 1 đồng; giá nhập tay vẫn giữ
precision lưu 6 số lẻ. NVL 585 + sản xuất 6000, margin 30% cho giá 9407; offset -400 cho tier 9007.
Tier thủ công và mức cộng/trừ giữ nguyên. Field làm tròn còn trong contract/dữ liệu để tương thích,
không còn tác dụng trong calculator này. Không migration/backfill hay sửa giá đã duyệt/giá khách
và snapshot lịch sử; FE và BE cần cập nhật cùng nhau.

## Đồng bộ ngày báo giá mẫu khi gửi BBG

Khi Sale đánh dấu Đã gửi thành công (Sent hoặc PendingSendConfirmation), cập nhật
SampleRequest.RealPriceQuoteDate bằng thời điểm thao tác mới nhất, cùng lần
SaveChanges. Duyệt gửi về sau không ghi đè ngày mẫu bằng ngày duyệt. Quotation.SentDate
vẫn theo luồng duyệt hiện có. Chỉ dùng SampleRequestId trên line active,
đối chiếu cùng company/customer/product và SampleRequest active còn mở. Không suy
ra hồ sơ theo Product, không ghi đè ngày mới hơn, không đổi hồ sơ Completed/Cancelled.
Replay BBG đã Sent/đang chờ duyệt không đồng bộ lại. Ghi AuditLog thay đổi
ngày, không tạo Trial, không đổi lifecycle/giá/snapshot hay phản hồi khách.

## Metadata báo giá trong Notification Hub

Trang feed có `quotationInfo` (mã báo giá, khách hàng, Sale) theo scope đọc hội thoại và company hiện hành.
Tab Tất cả không phụ thuộc vào việc trang 50 hội thoại hỗn hợp có chứa đúng báo giá đó hay chưa; tab Báo giá
vẫn dùng metadata hội thoại làm nguồn chính. Đây chỉ là display metadata, không có giá và không sửa snapshot
dòng báo giá. Xem [contract feed](../../Notifications/README.md#metadata-phối-mẫu-của-từng-trang-feed).

ACCUser xem quotation, workbench/workspace, queue, lookup và export theo phạm vi khách hàng toàn công ty qua BuildReadScopeAsync. Query đọc pricing management data cho phép ACCUser; gate command legacy và snapshot báo giá giữ nguyên. Company, active record và quan hệ customer/product/formula vẫn được kiểm tra.

## Lưu form trong một transaction

`PUT /api/v1/crm/quotations/{quotationId}/save` dành cho nút Lưu trên form sửa báo giá.
FE validate phần thực sự gửi rồi dùng một mutation, thay cho PATCH header rồi PUT lines/customer-price-tiers.
Rule giá trống/0, dialog thay giá chuẩn và chống tạo trùng xem [contract lưu/phục hồi](SAVE_RECOVERY_CONTRACT.md).
Tạo báo giá mới vẫn dùng `POST /api/v1/crm/quotations`. Các API cũ tiếp tục hoạt động riêng lẻ;
gọi nhiều API cũ không có bảo đảm transaction chung.

API mới giữ `[Authorize]`, company scope và customer visibility như các API cập nhật hiện hành.
Chỉ báo giá active ở Draft/PendingApproval/Approved/PendingSendConfirmation được lưu. Sent bị khóa.
Không thêm hoặc đổi capability/role mapping; giữ company/customer ownership scope hiện hành.
Header, terms và lines/tiers dùng service chung với API cũ và cùng một transaction, bao gồm đồng bộ tiêu đề
conversation nếu thay dòng. Nhánh 0/10/20 lưu một lần, không phát notification hay đổi trạng thái. Nhánh 90
còn xử lý request message/notification/outbox trong cùng transaction theo mục 12.0.1. Validation hoặc concurrency
thất bại thì rollback toàn bộ và bỏ tracked changes.

Request sửa header và thay dòng ở Draft:

```json
{
  "expectedUpdatedDate": "2026-10-04T09:00:00.123456",
  "header": {
    "note": "Giao theo lịch đã thống nhất",
    "terms": []
  },
  "clearFields": ["contactPhone"],
  "lines": [
    {
      "productId": "22222222-2222-4222-8222-222222222222",
      "sampleRequestId": null,
      "productPricingVersionId": null,
      "priceMode": 50,
      "quantity": 100,
      "unit": "Kg",
      "unitPrice": 100000,
      "discountPercent": 0,
      "isActive": true,
      "priceTiers": [
        {
          "quantityRangeLabel": "Tất cả số lượng",
          "minQuantity": null,
          "maxQuantity": null,
          "unitPrice": 100000,
          "commissionAmount": 0,
          "sortOrder": 0,
          "isActive": true
        }
      ]
    }
  ]
}
```

- `expectedUpdatedDate` bắt buộc ở top level, lấy nguyên token từ detail/lần lưu thành công.
  Không gửi `header.expectedUpdatedDate`. Token sai trả HTTP 409; FE giữ draft và cho đối chiếu/tải lại.
- `header` không gửi hoặc `null`: giữ nguyên header/terms. Header dùng field của `UpdateQuotationRequest`;
  field không gửi/`null` giữ nguyên theo PATCH hiện hành; chuỗi trắng của field nullable bị từ chối.
  FE cần xóa field thì dùng `clearFields`, không dựa vào `null`.
- `header.terms` không gửi/`null`: giữ điều khoản. `[]`: ngừng áp dụng toàn bộ điều khoản tùy chỉnh.
- `clearFields` mặc định `[]`, không được `null`; whitelist: `contactId`, `contactName`, `contactPhone`,
  `customerAddressSnapshot`, `validUntil`, `paymentTerms`, `deliveryTerms`, `note`.
  Không vừa gửi value cho field vừa liệt kê field đó trong clearFields. Xóa contactId không tự xóa
  contactName/contactPhone; muốn xóa cả snapshot thì liệt kê cả ba field.
- `lines` không gửi/`null`: giữ dòng. Gửi danh sách: thay toàn bộ dòng, chỉ Draft. `[]` xóa toàn bộ dòng;
  báo giá không có dòng active vẫn không được yêu cầu giá/đánh dấu đã gửi.
- `customerPriceLines` không gửi/`null`: giữ mức giá khách. Draft/PendingApproval/Approved/PendingSendConfirmation được gửi
  danh sách này; phải có ít nhất một dòng. Không gửi đồng thời `lines` và `customerPriceLines`.
  Mỗi phần tử theo `UpdateQuotationCustomerPriceTierLineRequest`:
  `{ "quotationLineId": "<id dòng đã lưu>", "note": null, "priceTiers": [...] }`.
  Chỉ cập nhật dòng được liệt kê; `note: null`/không gửi xóa note theo contract tier-only hiện hành.
  Không cập nhật product, sample, version, mode, quantity hoặc unit ở nhánh này.
- PendingApproval/Approved cho echo customer/currency/rate/quotationDate không đổi, nhưng không cho
  thay các field đó. API lưu cũ không bị thay đổi rule do endpoint mới.
- Giá thủ công không yêu cầu policy Published. Mẫu nội bộ VietAus cùng công ty tiếp tục được dùng chung.
  Đổi tiền tệ khi đã có pricing snapshot và mẫu riêng không tương thích khách mới vẫn bị chặn.
  Việc lưu nguyên tử không thay cách tính giá/tổng tiền hiện hành.

Response HTTP 200 trả trực tiếp totals snapshot đã lưu và token mới:

```json
{
  "subTotal": 10000000,
  "discountAmount": 0,
  "taxPercent": 0,
  "taxAmount": 0,
  "totalAmount": 10000000,
  "updatedDate": "2026-10-04T09:01:00.123456"
}
```

Response không trả EF entity, cost hoặc margin. Nó không phải full detail: FE GET detail để hydrate baseline
sau khi lưu thành công; nếu GET thất bại thì báo lưu đã thành công nhưng chưa tải được dữ liệu mới,
không gửi lại mutation mù. HTTP 400 trả OperationResult với `success: false`, `message` theo validation
hiện hành; HTTP 409 dùng cùng envelope cho concurrency. Lỗi mạng/timeout không xác định được server đã
commit hay chưa: FE kiểm tra lại detail trước khi retry. Endpoint không cung cấp idempotency key.

## 1. Module này dùng để làm gì?

Module Quotation quản lý một báo giá từ lúc sale tạo bản nháp đến khi ghi nhận đã gửi cho khách hàng.

Module hiện hỗ trợ:

- Quản lý bộ luật tính giá Powder/Compound theo phiên bản Draft/Published cho từng công ty.

Khi hệ thống tính giá tham khảo, policy gắn đúng `CategoryId` của sản phẩm được ưu tiên và không xét
`Profile` legacy. Chỉ khi không có policy cho category đó, hệ thống mới fallback sang policy chung
(`CategoryId = null`) theo `Profile` Powder/Compound.

API policy trả cả tier đang tắt với `isActive = false` để màn quản lý chỉnh lại được; engine tính giá chỉ dùng
tier có `isActive = true`.

- Tra cứu sản phẩm đã phát triển xong, công thức, nguyên vật liệu và giá tham khảo.
- Tạo báo giá nháp.
- Sửa thông tin chung của báo giá.
- Thay toàn bộ danh sách sản phẩm.
- Lưu các bậc giá theo khối lượng.
- Cập nhật lại giá sau khi sale đã xin giá bên ngoài.
- Tính subtotal, chiết khấu, VAT và tổng thanh toán.
- Điều phối duyệt giá chuẩn, snapshot giá đã duyệt và ghi nhận báo giá đã gửi.
- Xem danh sách và chi tiết báo giá.

Module hiện **không** tự gửi email và không theo dõi khách hàng chấp nhận/từ chối. Trạng thái `Approved`
chỉ có nghĩa toàn bộ sản phẩm đã có giá chuẩn nội bộ được duyệt, không phải khách hàng đã chấp nhận.

## 2. Controller và Application khác nhau thế nào?

Controller:

```text
HRM.Api/Controllers/CRM/CustomerCare/QuotationsController.cs
```

chỉ làm bốn việc:

1. Khai báo route và yêu cầu đăng nhập.
2. Nhận body, route parameter hoặc query string.
3. Tạo Command/Query và gửi qua MediatR.
4. Chuyển kết quả thành HTTP response.

Validation, phân quyền dữ liệu, truy vấn database, tính tiền và thay đổi trạng thái nằm trong:

```text
HRM.Application/Features/CRM/Quotations
```

## 3. Quy trình sử dụng

```text
GET product-pricing-options
        |
        | Tra cứu sản phẩm, công thức và giá tham khảo
        v
POST quotations
        |
        | Tạo báo giá Draft
        v
PATCH quotation / PUT lines
        |
        | Sửa header hoặc thay danh sách sản phẩm
        v
POST request
        |
        | Draft -> PendingApproval; BE chờ đủ giá chuẩn
        v
President/Developer approve ProductPricingVersion
        |
        | BE gắn nguồn giá chuẩn, bổ sung tier còn thiếu; PendingApproval -> Approved
        v
PUT customer-price-tiers
        |
        | Sale chỉnh giá thực gửi khách nhưng không đổi product/source
        v
POST mark-sent
        |
        | Draft/PendingApproval/Approved -> Sent khi tier gửi khách hợp lệ
        v
Quotation chuyển sang Sent
```

State machine do backend kiểm soát:

```text
Draft -> PendingApproval -> Approved -> Sent
PendingApproval/Approved -> Draft khi Sale thu hồi
Approved -> PendingApproval khi giá chuẩn hết hiệu lực
Draft/PendingApproval/Approved -> Sent khi Sale xác nhận đã gửi khách
```

## 4. Danh sách API

| Method | Route | Mục đích |
|---|---|---|
| `POST` | `/api/v1/crm/quotations` | Tạo báo giá nháp |
| `PATCH` | `/api/v1/crm/quotations/{quotationId}` | Sửa thông tin chung |
| `PUT` | `/api/v1/crm/quotations/{quotationId}/lines` | Thay toàn bộ dòng sản phẩm |
| `POST` | `/api/v1/crm/quotations/{quotationId}/refresh-prices` | Ghi giá mới cho các dòng |
| `POST` | `/api/v1/crm/quotations/{quotationId}/request` | Gửi yêu cầu báo giá nội bộ |
| `PUT` | `/api/v1/crm/quotations/{quotationId}/customer-price-tiers` | Sale sửa tier thực gửi khách khi đang chờ hoặc đã đủ giá chuẩn |
| `POST` | `/api/v1/crm/quotations/{quotationId}/withdraw-pricing-request` | Sale thu hồi yêu cầu về Draft |
| `POST` | `/api/v1/crm/quotations/{quotationId}/mark-sent` | Ghi nhận đã gửi khách hàng |
| `GET` | `/api/v1/crm/quotations` | Lấy danh sách báo giá |
| `GET` | `/api/v1/crm/quotations/customer-terms?customerId={customerId}` | Gợi ý terms khi FE chọn khách hàng |
| `GET` | `/api/v1/crm/quotations/product-pricing-options` | Tra cứu sản phẩm/công thức/giá |
| `GET` | `/api/v1/crm/quotations/pricing-policies` | Xem lịch sử bộ luật tính giá |
| `POST` | `/api/v1/crm/quotations/pricing-policies` | Tạo bản nháp bộ luật tính giá |
| `PUT` | `/api/v1/crm/quotations/pricing-policies/{policyId}` | Cập nhật trực tiếp policy hiện có và công bố ngay |
| `POST` | `/api/v1/crm/quotations/pricing-policies/{policyId}/publish` | Công bố bộ luật tính giá |
| `POST` | `/api/v1/crm/quotations/pricing-policies/{policyId}/preview` | Tính thử các tier của Draft/Published |

Trong response của pricing policy, tier chưa cấu hình `PriceOffset` trả `priceOffset = 0`
để FE luôn nhận một giá trị số, đồng thời `requiresManualPrice = true` để không nhầm với
offset 0 đã được cấu hình chủ đích. Khi ghi policy, request vẫn có thể gửi
`priceOffset = null` để biểu thị tier cần nhập giá thủ công.

Khi cập nhật policy, tier có `SortOrder` đã tồn tại giữ nguyên ID; tier có
`SortOrder` mới được đăng ký thêm mới để EF thực hiện INSERT, tránh nhận nhầm
thành UPDATE khi tier đã có GUID do BE tạo.

| `GET` | `/api/v1/crm/quotations/pricing-queue` | Hàng đợi yêu cầu định giá cho President/Developer |
| `GET` | `/api/v1/crm/quotations/{quotationId}/pricing-workspace` | Workspace định giá theo đúng báo giá cho President/Developer |
| `GET` | `/api/v1/crm/quotations/products/{productId}/pricing` | Tự chọn một công thức và tính giá cho sản phẩm |
| `GET` | `/api/v1/crm/quotations/{quotationId}/pricing-comparison` | So sánh snapshot với giá hiện tại của toàn bộ lines |
| `GET` | `/api/v1/crm/quotations/{quotationId}` | Xem chi tiết báo giá |
| `GET` | `/api/v1/crm/quotations/{quotationId}/pdf` | Xem hoặc tải PDF báo giá |

## 5. Chi tiết từng API

### 5.1. Tạo báo giá nháp

```http
POST /api/v1/crm/quotations
```

Gọi khi sale bấm tạo báo giá.

Request có thể chứa:

- Khách hàng, địa chỉ snapshot (`customerAddressSnapshot`) và người liên hệ
  (`contactId`, `contactName`, `contactPhone`).
- Tiền tệ, tỷ giá.
- `taxPercent` áp dụng cho toàn báo giá.
- Ngày báo giá và hạn hiệu lực.
- Điều khoản thanh toán/giao hàng.
- Ghi chú.
- `terms`: tối đa 20 điều khoản song ngữ tùy chỉnh để snapshot và in PDF.

`contactName` và `contactPhone` là snapshot trên Quotation. Khi create/PATCH có `contactId` nhưng không gửi hai
field snapshot, backend lấy tên và số điện thoại hiện tại từ Contact. Giá trị FE gửi được ưu tiên; `contactPhone`
tối đa 50 ký tự. Với PATCH, không gửi field nghĩa là giữ nguyên, còn gửi chuỗi trắng nghĩa là xóa snapshot.
`GET /{quotationId}` trả lại `contactPhone`; PDF dùng trực tiếp snapshot này cho dòng `Điện thoại/Tel`.
Nếu snapshot là `null` hoặc chuỗi trắng thì PDF để trống, không fallback về `Customer.Phone` hoặc `Contact.Phone`.

`customerAddressSnapshot` cũng là dữ liệu snapshot, tối đa 1.000 ký tự. Khi create không gửi field, backend lấy
`Customer.RegistrationAddress`; khi đổi Customer bằng PATCH mà không gửi địa chỉ, backend tự snapshot địa chỉ của
Customer mới. PATCH không gửi field thì giữ nguyên, gửi chuỗi trắng thì xóa. GET detail trả field này và PDF ưu tiên
snapshot, chỉ fallback về `Customer.RegistrationAddress` cho dữ liệu cũ.

### 5.1.1. Gợi ý terms theo khách hàng

```http
GET /api/v1/crm/quotations/customer-terms?customerId={customerId}
```

FE gọi endpoint này khi người dùng chọn customer trước khi tạo quotation. Backend chỉ tìm quotation thuộc cùng
company và customer mà người gọi được quyền xem; không dùng dữ liệu customer/quotation ngoài phạm vi đó. Nếu có
quotation gần nhất chứa ít nhất một term active, response trả các term active theo `sortOrder`, kèm
`sourceQuotationId`, `sourceQuotationExternalId`, `sourceQuotationDate` và `usedDefaultTerms = false`.

Nếu customer chưa có term active trong lịch sử quotation, response có `sourceQuotationId = null` và
`usedDefaultTerms = true`, với 6 terms mặc định: giao hàng 7 ngày, kho khách hàng, bao PP 25kg, tối thiểu 1000kg,
thanh toán ngay và hiệu lực 15 ngày kể từ ngày backend tạo response. Các terms này chỉ là gợi ý cho form; FE phải gửi
chúng trong `POST /api/v1/crm/quotations` để lưu thành snapshot của quotation mới. Endpoint không tạo hoặc sửa dữ liệu.

```json
{
  "customerId": "00000000-0000-0000-0000-000000000000",
  "sourceQuotationId": null,
  "sourceQuotationExternalId": null,
  "sourceQuotationDate": null,
  "usedDefaultTerms": true,
  "terms": [
    {
      "quotationTermId": "00000000-0000-0000-0000-000000000000",
      "labelVi": "Thời hạn giao hàng",
      "labelEn": "Delivery date (from PO receipt)",
      "valueVi": "7 ngày",
      "valueEn": "7 days",
      "sortOrder": 0,
      "isActive": true
    }
  ]
}
```

`quotationTermId = 00000000-0000-0000-0000-000000000000` trong default response nghĩa là term chưa được lưu.
Khi dùng lịch sử customer, ID khác rỗng và chỉ dùng để truy vết quotation nguồn; FE không gửi ID này trong create request.
- Danh sách `lines` ban đầu.

Backend thực hiện:

- Kiểm tra khách hàng thuộc phạm vi được xem.
- Tạo báo giá trạng thái `Draft`.
- Tự sinh mã prefix `BG` theo tháng nếu không có `externalId`.
- Snapshot dữ liệu dòng sản phẩm.
- Tính lại toàn bộ tổng tiền.
- Ghi audit người tạo và thời gian tạo.

Mỗi line phải có ít nhất một `priceTiers` đang bật (`isActive = true`). Backend kiểm tra cấu trúc khoảng giá nhưng
không bắt buộc tier phải bao phủ `quantity`, sau đó lưu toàn bộ tiers thành snapshot. `QuotationLine.UnitPrice` và `LineTotal`
không lấy từ tier: nếu line tham chiếu bảng giá đã duyệt thì dùng `ProductPricingVersion.StandardSellingPrice`; nếu là
giá thủ công được cho phép thì dùng `QuotationLineRequest.UnitPrice`. Việc Sale sửa customer tiers không làm đổi giá
chuẩn và tổng tiền của line.
Không còn hỗ trợ line nháp không có giá hoặc giá cố định trực tiếp.

Mỗi tier có `commissionAmount >= 0`, mặc định `0`. FE chỉ gửi `unitPrice` và `commissionAmount`; không gửi
`customerUnitPrice`. Backend tính và lưu `customerUnitPrice = unitPrice + commissionAmount` trong cùng thao tác ghi
tier. Response detail trả cả ba giá. PDF, nội dung xác nhận đã gửi và giá báo gần nhất dùng trực tiếp
`customerUnitPrice`; `unitPrice` tiếp tục là giá gốc chưa gồm hoa hồng.

Response thành công là `201 Created`, có `quotationId`, `externalId` và các totals vừa lưu.

### 5.2. Sửa thông tin chung

```http
PATCH /api/v1/crm/quotations/{quotationId}
```

Endpoint này chỉ sửa header:

- Customer/contact.
- Currency và exchange rate.
- VAT.
- Ngày báo giá, hạn hiệu lực.
- Điều khoản.
- Danh sách `terms` tùy chỉnh.
- Ghi chú.

Ở `Draft` có thể sửa toàn bộ các field trên. Ở `PendingApproval` và `Approved`, người dùng nhìn thấy khách hàng theo CRM visibility được sửa contact,
`validUntil`, VAT, payment/delivery terms và note. Customer, currency, exchange rate và quotation date bị khóa;
product/line/source vẫn chỉ sửa được ở `Draft`. `Sent` không cho PATCH.

`terms` có replace semantics rõ ràng: không gửi field thì giữ nguyên; gửi danh sách mới thì các term active cũ
được tắt và danh sách mới được lưu; gửi `[]` là tắt toàn bộ điều khoản tùy chỉnh. Mỗi item gồm
`labelVi`, `labelEn`, `valueVi`, `valueEn`, `sortOrder`, `isActive`; `labelVi` và ít nhất một value là bắt buộc.

Endpoint này không sửa:

- Dòng sản phẩm.
- Đơn giá hoặc price tiers.
- Status.
- Sale phụ trách.
- Company và audit fields.

Nếu VAT thay đổi, backend tính lại `taxAmount` và `totalAmount`. Response trả `QuotationTotalsDto`.

Concurrency contract cho các thao tác ghi trên báo giá:

- `GET /api/v1/crm/quotations/{quotationId}` trả `updatedDate`.
- FE giữ nguyên giá trị `updatedDate` đó và gửi lại trong request field `expectedUpdatedDate` nếu màn hình đang có token này.
- Backend so sánh `expectedUpdatedDate` với `Quotation.UpdatedDate` hiện tại trong DB sau khi đã check company/visibility.
- Nếu FE có gửi `expectedUpdatedDate` và giá trị khác nhau, backend trả `409 Conflict` với message yêu cầu reload trước khi lưu lại.
- Response mutate thành công trả lại `updatedDate` mới trong `QuotationTotalsDto` để FE có thể cập nhật token.

### 5.3. Thay toàn bộ dòng sản phẩm

```http
PUT /api/v1/crm/quotations/{quotationId}/lines
```

Request:

```json
{
  "expectedUpdatedDate": "2026-07-27T10:15:30.123",
  "lines": []
}
```

Đây là thao tác **replace toàn bộ**, không phải cập nhật từng dòng:

- Dòng cũ bị xóa khỏi aggregate.
- Backend tạo lại các dòng từ request.
- Các dòng mới có thể nhận `quotationLineId` mới.
- Backend snapshot lại mã, tên và đơn vị sản phẩm.
- Backend tính lại subtotal, discount, VAT và total.
- Các request ghi đồng thời trên cùng `quotationId` (`PATCH`, thay line, refresh giá,
  mark-sent) được xử lý tuần tự trong một instance API và khóa dòng Quotation bằng
  transaction PostgreSQL `FOR UPDATE`. Vì vậy nhiều API process cũng không cùng sửa
  aggregate tại một thời điểm.
- Riêng thao tác thay toàn bộ line sẽ tự xóa tracking state, tải lại aggregate mới nhất
  và thử lưu lại một lần nếu vẫn gặp `DbUpdateConcurrencyException`.

Mỗi dòng cần:

- `productId`.
- `quantity > 0`.
- Ít nhất một `priceTiers` có `isActive = true`; tier không bắt buộc phải khớp `quantity`.
- `productPricingVersionId` là tùy chọn, dùng để lưu nguồn version giá đã duyệt nếu Sale chọn nguồn đó.

Backend kiểm tra khoảng khối lượng rồi lưu đúng các đơn giá Sale nhập thành snapshot của báo giá;
`QuotationLine.UnitPrice` lấy từ `ProductPricingVersion.StandardSellingPrice` khi dùng bảng giá đã duyệt, hoặc từ
`QuotationLineRequest.UnitPrice` khi dùng giá thủ công được cho phép. Tier khớp quantity không quyết định giá line.
Việc sửa giá trong báo giá không cập nhật ngược `ProductPricingVersion`.

`sampleRequestId` là tùy chọn (`null` nghĩa là dòng không liên kết yêu cầu mẫu). Nếu có, mẫu phải còn active,
cùng company và đúng product của dòng; customer của mẫu phải là khách đang báo giá **hoặc khách nội bộ
`KH_VIETAUS` cùng company**. Mẫu nội bộ được dùng để báo giá cho mọi khách trong công ty; mẫu của khách thường
khác vẫn bị từ chối. Quy tắc này áp dụng khi tạo, cập nhật và thay thế dòng báo giá.

### 5.4. Ghi giá mới sau khi xin giá

```http
POST /api/v1/crm/quotations/{quotationId}/refresh-prices
```

Endpoint nhận version giá mới mà Sale đã chọn. Backend tải version `Approved`, kiểm tra company/product/currency,
sao chép tiers vào snapshot của đúng `QuotationLine`, rồi tính lại line total và tổng báo giá.

Ví dụ:

```json
{
  "lines": [
    {
      "quotationLineId": "00000000-0000-0000-0000-000000000000",
      "productPricingVersionId": "00000000-0000-0000-0000-000000000000"
    }
  ]
}
```

Backend kiểm tra toàn bộ request trước khi ghi để tránh cập nhật dở dang một phần.

### 5.5. Ghi nhận đã gửi khách hàng

```http
POST /api/v1/crm/quotations/{quotationId}/mark-sent
```

Gọi sau khi nhân viên đã thực sự gửi báo giá cho khách hàng bằng quy trình bên ngoài.

Backend:

- Người dùng nhìn thấy khách hàng theo CRM visibility được gọi. Cho phép `Draft`, `PendingApproval` hoặc `Approved` chuyển sang `Sent`.
- Ghi `SentDate`.
- Thêm `QuotationStatusHistory`.
- Có thể lưu note từ request.

Endpoint này **không gửi email và không tạo file báo giá**.

Gọi lại với báo giá đã `Sent` là idempotent: không tạo thêm history trùng.

### 5.5.1. Gửi yêu cầu và tự hoàn tất duyệt giá

`POST /api/v1/crm/quotations/{quotationId}/request` chỉ nhận báo giá `Draft` có line active và nằm trong CRM visibility của người gọi.
Backend chuyển sang `PendingApproval`, ghi history, tạo action message/topic `QuotationRequested`, sau đó kiểm tra
ngay mọi line. Một line đủ điều kiện khi có `ProductPricingVersion` VND active, `Approved`, cùng company/product,
`StandardSellingPrice > 0`, có tier active không âm và chưa quá hạn rà soát. Khi toàn bộ line đủ, backend snapshot
version id và tính lại totals rồi chuyển báo giá sang `Approved` ngay. Với quotation khác VND, backend đổi giá chuẩn
và tier VND sang tiền tệ báo giá bằng `giá báo giá = giá VND / exchangeRate` trước khi snapshot. Tier Sale đã nhập
trong lúc chờ được giữ làm giá thực gửi khách; nếu line chưa có tier hợp lệ, backend mới fallback snapshot tier từ
bảng giá chuẩn đã quy đổi.

Response bổ sung `quotationStatus` và `updatedDate`. Worker lifecycle chạy lại reconciliation theo giờ để phục hồi
trường hợp side effect tức thời bị gián đoạn.

```json
{
  "quotationId": "00000000-0000-0000-0000-000000000000",
  "conversationId": "00000000-0000-0000-0000-000000000000",
  "messageId": "00000000-0000-0000-0000-000000000000",
  "notificationId": "00000000-0000-0000-0000-000000000000",
  "requestedAt": "2026-08-29T10:00:00+07:00",
  "quotationStatus": 10,
  "updatedDate": "2026-08-29T10:00:00+07:00"
}
```

`quotationStatus` dùng enum số hiện hành (`Draft=0`, `PendingApproval=10`, `Approved=20`, `Sent=30`). Giá trị
`Approved` ngay trong response nghĩa là mọi line đã được snapshot thành công. `updatedDate`
luôn là token persist mới nhất, không phải thời gian notification.

### 5.5.2. Sửa tier gửi khách và thu hồi

`PUT /api/v1/crm/quotations/{quotationId}/customer-price-tiers` nhận Draft/PendingApproval/Approved/PendingSendConfirmation và
cho phép người dùng nhìn thấy khách hàng theo CRM visibility thao tác. Sale có thể chuẩn bị rồi gửi giá khách trong lúc President/Developer tiếp tục xử lý
giá chuẩn nội bộ; `mark-sent` yêu cầu giá chuẩn đã duyệt còn hiệu lực theo mục 12.
Request gồm `expectedUpdatedDate` và các line `{ quotationLineId, priceTiers, note }`. Endpoint chỉ thay snapshot
tier gửi khách/note, giữ nguyên product và `ProductPricingVersionId`, validate khoảng không chồng lấn và giá `>= 0`,
sau đó tính lại totals. Response là `QuotationTotalsDto` có token `updatedDate` mới.

```json
{
  "expectedUpdatedDate": "2026-08-29T10:00:00+07:00",
  "lines": [
    {
      "quotationLineId": "00000000-0000-0000-0000-000000000000",
      "priceTiers": [
        {
          "quantityRangeLabel": "50 - 100 kg",
          "minQuantity": 50,
          "maxQuantity": 100,
          "minInclusive": true,
          "maxInclusive": true,
          "unitPrice": 120000,
          "commissionAmount": 5000,
          "sortOrder": 0,
          "isActive": true
        }
      ],
      "note": "Giá riêng cho lần gửi này"
    }
  ]
}
```

`priceTiers = []` bị từ chối; `unitPrice = 0` và `commissionAmount = 0` hợp lệ, giá âm bị từ chối.
`commissionAmount` là tiền hoa hồng trên mỗi đơn vị, không ghi đè `unitPrice`; `customerUnitPrice` do BE tính và
không thuộc request contract. `note = null` hoặc chuỗi trắng xóa note
của line vì đây là PUT contract đầy đủ cho line được gửi. Các line không xuất hiện trong request được giữ nguyên.

`POST /api/v1/crm/quotations/{quotationId}/withdraw-pricing-request` nhận `expectedUpdatedDate` và `reason` bắt buộc,
tối đa 500 ký tự. Người dùng nhìn thấy khách hàng theo CRM visibility được chuyển `PendingApproval` hoặc `Approved` về `Draft`; snapshot cũ được giữ để
tham khảo. Backend ghi history và system message trong thread. `Sent` không thể thu hồi.

Quyền mutation của các endpoint trên dùng cùng CRM customer visibility với list/detail: Sale thường chỉ thao tác trên khách hàng trong scope của mình, leader thao tác trong các group mình quản lý, còn user có full customer view như Sale Admin, President hoặc Developer thao tác trên mọi khách hàng cùng công ty. Không endpoint nào trong nhóm này còn bắt buộc người gọi phải trùng `Quotation.SaleEmployeeId`.

```json
{
  "expectedUpdatedDate": "2026-08-29T10:05:00+07:00",
  "reason": "Khách thay đổi sản phẩm"
}
```

### 5.6. Lấy danh sách báo giá

```http
GET /api/v1/crm/quotations
```

Phục vụ màn hình danh sách. Hỗ trợ:

- `pageNumber`, `pageSize`.
- `keyword`.
- `customerId`.
- `saleEmployeeId`.
- `status`.
- `from`, `to`.
- `sortBy`, `sortDirection`.

Response là dữ liệu tóm tắt; không chứa đầy đủ lines và histories.

List và GET detail trả thêm `displayStatus: { code, tone, reasonCode }`, BE tổng hợp cùng một rule.
FE chỉ dịch code sang nhãn và hiển thị tone, không suy trạng thái từ giá, status hoặc review.
`Draft` giữ Nháp; PendingApproval/Approved có review PendingReapproval trả `PendingPriceUpdate`
(Chờ cập nhật giá); thiếu chuẩn hoặc đang chờ lần đầu trả `PendingPriceApproval`; Approved đủ chuẩn trả
`Approved`. PendingSendConfirmation, Sent và các bước sau gửi giữ mã tương ứng. Mã không biết trả `Unknown`.
Draft không tự chuyển sang chờ chỉ vì chưa có chuẩn; phải gửi yêu cầu theo workflow hiện hành.
`reasonCode=StandardPriceReviewRequired` là lý do tổng quát, không khẳng định riêng Sale/Lab/quá hạn.
Ví dụ: `{"status":20,"displayStatus":{"code":"PendingPriceUpdate","tone":"warning","reasonCode":"StandardPriceReviewRequired"}}`.
Detail áp dụng cùng yêu cầu Sale chưa thu hồi của đúng quotation/product như list, bỏ qua dòng inactive.
`status` lưu, filter/sort theo status, quyền thao tác và giá/snapshot giữ nguyên; displayStatus không cấp quyền.
FE cũ vẫn dùng status; FE mới gặp response cũ thiếu displayStatus chỉ hiển thị status cũ, không tự tính review.

`standardPriceReview` tổng hợp tình trạng giá chuẩn của các dòng active. Yêu cầu định giá từ Sale
được xét theo đúng `quotationId` và Product của dòng, trong company/customer scope của người gọi.
Nếu yêu cầu chưa thu hồi mới hơn `ApprovedAt ?? UpdatedDate ?? CreatedDate` của giá chuẩn Approved
hiện hành, `state = PendingReapproval`, `requiresPricingAction = true` và dòng được tính vào
`affectedLineCount`, dù Product đã có giá chuẩn trước đó. FE nên hiện “Đang chờ duyệt lại giá” thay cho
“Đã có giá chuẩn” khi state này xuất hiện. Duyệt giá tại hoặc sau mốc yêu cầu, hoặc thu hồi yêu cầu,
sẽ bỏ lý do chờ từ Sale; các lý do Lab/quá hạn vẫn được tính độc lập. Chưa có giá chuẩn thì giữ
`PendingInitialApproval`. API không thay đổi giá hay snapshot của báo giá.

Ví dụ đã có giá chuẩn nhưng Sale đang yêu cầu lại:

```json
{"standardPriceReview":{"state":"PendingReapproval","requiresPricingAction":true,"affectedLineCount":1}}
```

### 5.7. Tra cứu dữ liệu định giá sản phẩm

```http
GET /api/v1/crm/quotations/product-pricing-options
```

Đây là endpoint tra cứu trước khi lập báo giá, **không phải danh sách báo giá**.

Mặc định endpoint lấy tất cả Product active của công ty hiện tại. Product là dữ liệu gốc và nhận thêm
`currency` (mặc định `VND`):

- Có `ProductPricingVersion` Draft/Approved: trả `currentPricing` và không trả Formula để tra cứu giá.
- Không có version giá: trả các nguồn đủ điều kiện trong `pricingSources`.
- Formula chỉ đủ điều kiện khi ở `Approved`, `SampleSent` hoặc `Completed`.
- MFG Formula đủ điều kiện khi đang `IsSelect`, `Processing`, `Completed` hoặc có version `Released`.
- Product chưa có nguồn hợp lệ vẫn được trả để FE hiển thị `NoEligibleSource`.
- Sample Request gần nhất chỉ là dữ liệu bổ sung; không có Sample Request không làm Product biến mất.

Hỗ trợ:

- `requestType`: nếu truyền thì chỉ lấy Product có Sample Request active thuộc loại này.
- `status`: nếu truyền thì chỉ lấy Product có Sample Request active ở trạng thái này.
- `quotationId`: lọc chính xác sản phẩm thuộc một báo giá active trong công ty hiện tại.
- `quotationStatus`: enum trạng thái báo giá; nếu truyền thì chỉ lấy sản phẩm đã nằm trong báo giá active có trạng thái đó.
- `keyword`: tìm theo mã/tên sản phẩm, mã Sample Request, `Formula.ExternalId`, tên Formula hoặc `Quotation.ExternalId`.
  Khi keyword bắt đầu bằng prefix báo giá từ `DocumentPrefix.BBG`, prefix Sample Request từ `DocumentPrefix.TP`
  hoặc prefix Formula từ `DocumentPrefix.VU`, backend chỉ tìm đúng nhóm mã đó bằng `StartsWith`.
- `pageNumber`, `pageSize`.
- `sortBy = externalId | colourCode | productName | updatedDate | createdDate`.
- `sortDirection = asc | desc`.
- `currency`: tiền tệ của bảng giá cần tra cứu, mặc định `VND`.

Nếu không truyền `sortBy`, backend mặc định sắp xếp theo ngày tạo Product giảm dần.
`updatedDate`, `createdDate` và `externalId` dùng dữ liệu Sample Request gần nhất
phù hợp với bộ lọc; Product không có Sample Request vẫn có mặt trong kết quả.

Mỗi sản phẩm trả:

- Thông tin Sample Request gần nhất nếu có; các field này là `null` khi chưa có.
- Mã và tên sản phẩm.
- `pricingStatus = NoEligibleSource | WaitingForPricing | WaitingForApproval | Draft | Approved`.
- `currentPricing`: version giá hiện hành; Sale chỉ nhận version `Approved`, President/Developer thấy Draft mới nhất.
- `approvedStandardSellingPrice`: giá chuẩn của version `Approved` mới nhất có giá lớn hơn 0.
- `approvedStandardSellingPriceEffectiveFrom`: thời điểm President/Developer duyệt giá, lấy từ `ApprovedAt`.
- `systemCalculatedStandardSellingPrice`: giá realtime của nguồn định giá hợp lệ được backend ưu tiên
  (nguồn khách chọn trước, sau đó theo loại nguồn và ngày cập nhật). Field này là `null` nếu current user không có
  capability `pricing.system-calculated-price.view`; riêng `SaleUser` không có capability này.
- `standardSellingPrice`: giá FE nên hiển thị, ưu tiên `approvedStandardSellingPrice`; chỉ fallback sang
  `systemCalculatedStandardSellingPrice` khi current user có quyền xem giá hệ thống. Vì vậy Sale không có giá
  Approved sẽ nhận `null`, không nhận giá realtime làm fallback.
- `publisherNote`: ghi chú công khai của cùng version `Approved` đang cung cấp giá chuẩn; `null` khi giá đang
  fallback từ hệ thống hoặc người duyệt không nhập ghi chú.
- `standardSellingPriceSource = ApprovedPricingVersion | SystemCalculated | Unavailable` cho biết nguồn của
  `standardSellingPrice`; FE không tự suy nguồn từ `currentPricing` hoặc `formulas`.
- `hasPricingVersion`, `hasEligiblePricingSource` và `pricingSources`.
- `formulas` chỉ còn dữ liệu chi tiết tương thích cho Formula đủ điều kiện khi Product chưa có version giá.

Các field pricing được map bằng `IPricingVisibilityService`, không suy trực tiếp từ role trong handler.
`SaleUser` chỉ nhận giá Approved; giá hệ thống, cost NVL, chi phí sản xuất, margin và history bị trả `null` hoặc
danh sách rỗng. Việc được xem giá bán tiêu chuẩn không cấp quyền xem chi phí nội bộ.

Mỗi Formula trả:

- `isCustomerSelected`: `true` khi Formula có `IsSelect = true`, ngược lại là `false`.
- Chi phí NVL snapshot: `materialCost`.
- Chi phí NVL tính theo giá mới nhất: `realtimeMaterialCost`.
- Chi phí sản xuất đã lưu và hiệu lực.
- Giá bán tiêu chuẩn đã lưu và hiệu lực.
- Lợi nhuận cộng thêm.
- `pricing` do `FormulaPriceCalculator` tính.
- Danh sách nguyên vật liệu và giá gần nhất.

`materialCost` là snapshot đang lưu tại `Formula.TotalPrice`.

`realtimeMaterialCost` được xác định như sau:

- Là tổng `FormulaMaterial.Quantity * latestUnitPrice` của toàn bộ item trong công thức.
- Không tự ghi đè `Formula.TotalPrice`.
- Trả `null` nếu công thức rỗng hoặc thiếu ít nhất một giá.

`realtimeMaterialCost` là đầu vào duy nhất của `FormulaPriceCalculator`.
`materialCost` snapshot chỉ để hiển thị/đối chiếu và không tham gia `costBase`,
lợi nhuận, giá bán hiệu lực hoặc suggested price tiers.

Nếu công thức rỗng hoặc thiếu giá:

- `isRealtimeMaterialCostComplete = false`.
- `missingMaterialPriceCount` cho biết số item thiếu giá.
- `realtimeMaterialCost = null`.
- `pricing = null`; backend không fallback về `materialCost` snapshot.
- `manufacturingCost` vẫn luôn được trả cho role có quyền xem chi phí.
- `standardSellingPrice`, `profitMarginRate` và tiers trả `null` nếu không thể tính từ
  policy Published và material cost realtime.

Contract giá của mỗi Formula lấy từ `FormulaPricingEngine`: manufacturing cost mặc định,
profit margin, rounding và tiers đều thuộc policy DB. `Formula.ProductionPrice` và
`Formula.PresidentPrice` chỉ còn là field legacy read-only để hiển thị lịch sử, không là
nguồn giá chính và không được dùng làm fallback.

`pricing` gồm:

- Profile `Powder` hoặc `Compound`.
- Chi phí sản xuất hiệu lực.
- `costBase`.
- `standardSellingPrice`.
- `profitMarginRate`.
- Các bậc giá gợi ý theo khối lượng.

Các bậc giá gợi ý lấy `standardSellingPrice` làm giá nền. Khi tạo báo giá,
backend vẫn lưu giá được chọn thành snapshot trên Quotation.

### Bộ luật tính giá theo công ty

`President` và `Developer` có thể tạo một policy `Draft` cho từng tổ hợp
`company + profile + currency`. Request tạo/sửa phải luôn có `name`, currency ISO 3 ký tự,
`defaultManufacturingCost`, `defaultProfitMarginRate`, `roundingRule`,
`roundingIncrement`, `effectiveFrom` và tiers. Mỗi bản nháp nhận `version` kế tiếp trong
tổ hợp đó. Policy đã publish không sửa trực tiếp; cần tạo version Draft mới.

Provider chỉ resolve policy `Published`, `isActive = true`, đúng company/profile/currency
và có `effectiveFrom <= thời điểm hiện tại`. Khi publish, policy Published cũ trong cùng tổ
hợp chuyển thành `Superseded`. Không có policy phù hợp thì flow tạo Product Pricing Version
trả error code `PricingPolicyMissing`, không dùng giá/tier mặc định từ calculator.

`Product.FormulaPricingProfile` là profile được cấu hình tường minh cho sản phẩm; flow mới
không suy profile từ product code hoặc `Additive`. Product chưa cấu hình profile sẽ bị từ chối
trước khi resolve policy.

`priceOffset` được cộng vào `standardSellingPrice`; số âm là giảm giá và `null`
nghĩa là tier phải nhập giá thủ công. Các khoảng được phép có khoảng trống nhưng
không được chồng lấn. `roundingRule` (`Nearest`, `Up`, `Down`) cùng
`roundingIncrement` quyết định cách làm tròn cost, standard price và tier price;
`defaultProfitMarginRate` chỉ dùng khi preview/tạo đề xuất chưa có giá bán tiêu chuẩn.

Thay đổi policy không cập nhật ngược `ProductPricingTier` hoặc
`QuotationLinePriceTier` đã lưu. Các bảng này tiếp tục là snapshot lịch sử.

Mỗi `ProductPricingVersion` mới lưu `FormulaPricingPolicyId`; response trả thêm
`formulaPricingPolicyVersion` từ policy được gắn để truy vết chính xác luật đã dùng sinh giá.
`HasManualTierAdjustment = true` khi ít nhất một giá tier khác giá policy gợi ý hoặc policy có tier
`priceOffset = null` cần nhập thủ công. `QuotationLine` truy vết
policy thông qua `ProductPricingVersionId`; không lưu thêm policy trên header báo giá.

Endpoint yêu cầu user đã đăng nhập và tự giới hạn dữ liệu theo company hiện tại.

### Pricing Engine dùng chung

`HRM.Application/Commons/Pricing/Services/FormulaPricingEngine` là boundary dùng chung
cho cả API đọc và luồng ghi/duyệt giá.
Engine nhận company, product/source reference, profile đã cấu hình tường minh, currency,
material cost hoặc danh sách material realtime, manufacturing override, selling price,
profit margin và `changedField`.

Engine batch-resolve policy bằng key `companyId + profile + currency`, chỉ nhận Published
policy còn active và đã hiệu lực. Result luôn mang `formulaPricingPolicyId` và version,
profile/source, trạng thái đầy đủ giá nguyên vật liệu, cost base, margin, giá chuẩn và tiers
gợi ý. `PricingPolicyMissing` là lỗi ổn định khi không resolve được policy; thiếu giá material
không fallback mà trả `isMaterialCostComplete = false` cùng `missingMaterialPriceCount`.
Mọi làm tròn và tier manual (`priceOffset = null`) lấy từ policy definition.

Quyền xem dữ liệu được áp dụng tại backend:

- `President` và `Developer` nhận đầy đủ chi phí, lợi nhuận, kết quả tính giá, nguyên vật liệu, giá gần nhất và nhà cung cấp.
- Các role còn lại chỉ nhận thông tin định danh sản phẩm, thông tin định danh công thức,
  và `standardSellingPrice`.
- Với các role còn lại, `materialCost`, `realtimeMaterialCost`,
  `isRealtimeMaterialCostComplete`, `missingMaterialPriceCount`,
  `manufacturingCost`, `profitMarginRate`,
  `pricingUpdatedDate`, `pricing` và `materials` đều trả `null`.

Backend phải tải giá mới nhất để tính giá mặc định và tỷ lệ lợi nhuận cho user
được phép xem giá bán, nhưng không trả danh sách NVL hoặc giá nhà cung cấp cho
user không có quyền xem đầy đủ.

### 5.7.1. Tự chọn công thức và tính giá theo sản phẩm

```http
GET /api/v1/crm/quotations/products/{productId}/pricing?currency=VND&customerId={customerId}
```

`currency` là bắt buộc; `customerId` là tùy chọn. Backend kiểm tra product active, company scope
và customer visibility. `customerId` chỉ dùng để tìm giá đã gửi gần nhất của đúng khách hàng;
nếu không truyền thì `latestQuotedPricing = null`.

Backend chọn nguồn công thức theo rule chung của Product Pricing Workbench. Response là một
**line preview** chưa persist và tách rõ bốn phần giá:

- `priceTiers`: tier khởi tạo cho cột **Giá báo lần này**. Sale sửa rồi gửi lại trong
  create/replace lines để lưu snapshot.
- `approvedPricing`: giá chuẩn mới nhất President đã duyệt, gồm version, status, `approvedAt`, `publisherNote`,
  nguồn và tiers. Chưa có version Approved thì object này là `null`.
- `systemCalculatedPricing`: tier hệ thống tính realtime từ nguồn công thức, giá NVL và pricing
  policy hiện hành. Object này độc lập với giá Approved để FE so sánh.
- `latestQuotedPricing`: snapshot tier của báo giá `Sent` gần nhất, cùng customer, product và
  currency. Chưa từng gửi hoặc không truyền `customerId` thì object này là `null`.

`defaultPriceTierSource` giải thích nguồn dùng để tạo `priceTiers`:

- `ApprovedPricingVersion`: ưu tiên `approvedPricing.priceTiers`.
- `SystemCalculated`: chưa có tier Approved, dùng `systemCalculatedPricing.priceTiers`.
- `null`: cả hai nguồn đều không có tier.

API không trả `defaultPriceTiers` vì nội dung đó trùng với `priceTiers`.

```json
{
  "productId": "product-guid",
  "productExternalId": "TP4909",
  "productName": "Hạt màu",
  "currency": "VND",
  "defaultPriceTierSource": "ApprovedPricingVersion",
  "canApplyToQuotation": true,
  "priceTiers": [
    {
      "isSnapshot": false,
      "requiresManualPrice": false,
      "quantityRangeLabel": "< 50 kg",
      "unitPrice": 215000,
      "standardUnitPrice": 215000,
      "latestQuotedUnitPrice": 210000
    }
  ],
  "approvedPricing": {
    "productPricingVersionId": "pricing-version-guid",
    "version": 3,
    "status": "Approved",
    "approvedAt": "2026-08-20T15:52:00",
    "publisherNote": "Áp dụng cho đơn từ 100 kg",
    "sourceType": "Formula",
    "sourceId": "formula-guid",
    "sourceExternalId": "VU260600325",
    "sourceName": "F001",
    "priceTiers": [
      {
        "quantityRangeLabel": "< 50 kg",
        "unitPrice": 215000,
        "requiresManualPrice": false
      }
    ]
  },
  "systemCalculatedPricing": {
    "pricingStatus": "Available",
    "calculatedAt": "2026-08-23T10:30:00",
    "sourceType": "Formula",
    "sourceId": "formula-guid",
    "sourceExternalId": "VU260600325",
    "sourceName": "F001",
    "priceTiers": [
      {
        "quantityRangeLabel": "< 50 kg",
        "unitPrice": 218000,
        "requiresManualPrice": false
      }
    ]
  },
  "latestQuotedPricing": {
    "quotationId": "quotation-guid",
    "quotationExternalId": "BBG260800002",
    "quotationDate": "2026-08-18T00:00:00",
    "sentDate": "2026-08-18T16:20:00",
    "priceTiers": [
      {
        "quantityRangeLabel": "< 50 kg",
        "unitPrice": 210000,
        "requiresManualPrice": false
      }
    ]
  }
}
```

Preview có `quantity = 0`, `unitPrice = 0`, `discountPercent = 0` và `lineTotal = 0`;
FE cập nhật khi người dùng nhập số lượng/chọn tier. Tất cả tier preview có
`isSnapshot = false`. Tier hệ thống chưa tính được giá có `unitPrice = null` trong
`systemCalculatedPricing`; ở `priceTiers` tương ứng dùng `unitPrice = 0` cùng
`requiresManualPrice = true` để Sale có ô nhập. Giá `0` do người dùng chủ đích nhập vẫn hợp lệ.
Khi Sale lưu lines, backend lưu đúng tiers FE gửi thành snapshot của báo giá.

### 5.7.2. So sánh snapshot với giá hiện tại theo báo giá

```http
GET /api/v1/crm/quotations/{quotationId}/pricing-comparison
```

Endpoint dùng khi mở một báo giá đã có nhiều dòng. FE không gọi
`GET /products/{productId}/pricing` lặp lại cho từng line. Backend kiểm tra company và phạm vi customer,
sau đó tải công thức, nguyên vật liệu và giá nguồn theo batch để tính toàn bộ current price tiers trong một request.

Response:

```json
{
  "quotationId": "quotation-guid",
  "calculatedAt": "2026-07-27T10:00:00",
  "lines": [
    {
      "quotationLineId": "line-guid",
      "productId": "product-guid",
      "productExternalId": "LL5911",
      "productName": "Hạt màu xám",
      "savedPriceMode": "Tiered",
      "savedUnitPrice": 101000,
      "savedPriceTiers": [],
      "currentProductPricingVersionId": "pricing-version-guid",
      "currentProductPricingVersion": 3,
      "currentPublisherNote": "Áp dụng cho đơn từ 100 kg",
      "isUsingLatestApprovedPricing": true,
      "formulaId": "formula-guid",
      "formulaExternalId": "VU260700126",
      "formulaName": "F001",
      "formulaSelectionSource": "CustomerSelected",
      "currentPricingStatus": "Available",
      "isCurrentPricingComplete": true,
      "missingMaterialPriceCount": 0,
      "currentPriceTiers": [],
      "hasDifference": true
    }
  ]
}
```

Quy tắc:

- `savedPriceMode`, `savedUnitPrice`, `savedPriceTiers` là snapshot trong database và không bị tính lại.
- `currentProductPricingVersionId`, `currentProductPricingVersion` và `currentPublisherNote` cùng lấy từ
  `ProductPricingVersion` active, `Approved` mới nhất trong đúng company/product/currency. Chưa có version giá
  đã duyệt thì ba field này đều `null`; `currentPublisherNote` cũng `null` khi người duyệt không nhập ghi chú.
- `currentPriceTiers` được tính từ giá NVL hiện tại bằng cùng `QuotationCurrentPricingResolver` với endpoint
  pricing một sản phẩm.
- API chỉ đọc, không tự ghi current tiers đè lên snapshot.
- `hasDifference` chỉ có giá trị khi current pricing đầy đủ; nếu không đủ dữ liệu thì trả `null`.
- Response không trả material cost, manufacturing cost hoặc margin, nên sale có thể xem current selling tiers
  mà không nhận dữ liệu chi phí nhạy cảm.
- Khi sale chủ động áp dụng current tiers, FE mới gửi snapshot mới qua API ghi giá/lines hiện có.

`currentPricingStatus`:

- `Available`: toàn bộ current tiers có giá.
- `ProductNotFound`: sản phẩm không còn active trong company.
- `FormulaNotFound`: không tìm thấy công thức ưu tiên hoặc fallback.
- `FormulaMaterialsMissing`: công thức không có dòng nguyên vật liệu active.
- `MaterialPriceMissing`: thiếu ít nhất một giá nguồn hiện tại.
- `ManualTierPriceRequired`: có tier theo rule yêu cầu Ban giám đốc nhập giá thủ công.

### 5.7.3. Hàng đợi định giá

```http
GET /api/v1/crm/quotations/pricing-queue?pageNumber=1&pageSize=15&keyword=BBG
```

Endpoint chỉ dành cho `President` và `Developer`. Một báo giá xuất hiện trong hàng đợi khi:

- Báo giá còn `Draft` và nằm trong company/customer visibility hiện tại.
- Đã có action message `QuotationRequested` trong InternalMail.
- Còn ít nhất một line chưa có `ProductPricingVersion` trạng thái `Approved` theo đúng product và currency.

Kết quả luôn sắp theo lần yêu cầu báo giá mới nhất giảm dần, sau đó theo `quotationDate` giảm dần. Response trả
`requestedAt`, số line, số line còn chờ giá và danh sách mã sản phẩm để FE dựng hàng đợi trước khi mở workspace.

### 5.7.4. Workspace định giá theo báo giá

```http
GET /api/v1/crm/quotations/{quotationId}/pricing-workspace
```

Endpoint dành riêng cho `President` và `Developer`, dùng để dựng màn hình định giá theo công việc thay vì bắt FE
ghép quotation detail, pricing options, pricing source và pricing history. Backend kiểm tra company/customer
visibility, sau đó batch-load version giá và nguồn Formula/MFG Formula cho toàn bộ sản phẩm trong báo giá.

Header trả `quotationId`, `quotationExternalId`, khách hàng, Sale phụ trách, currency, status. Mỗi line trả:

- Định danh line và snapshot mã/tên sản phẩm.
- `pricingState = NoEligibleSource | WaitingForPricing | Draft | ApprovedAvailable | Applied`.
- `appliedProductPricingVersionId`, `appliedUnitPrice`, `appliedPriceTiers` đang snapshot trong báo giá.
- `hasNewerApprovedPricing` để Sale biết snapshot hiện tại không còn là version Approved mới nhất.
- `draftPricing`, `approvedPricing` đầy đủ cho President/Developer.
- `pricingSources` đủ điều kiện, đã batch-load để FE không gọi N+1 theo từng sản phẩm. Mỗi nguồn chứa danh sách
  NVL, số lượng chuẩn, đơn giá mới nhất, thành tiền, nguồn giá và ngày giá để dựng tooltip. Dòng có `itemType`
  là `Material` hoặc `MaterialFailure` trả thêm `availabilitySummary` theo trạng thái mua canonical của PLM;
  `Product`/`ProductFailure` không serialize field này và không bung thành cây NVL con. Nếu NVL chưa có record
  trạng thái riêng thì summary mặc định là `Available`.
- `currentMaterialCost` là tổng NVL theo giá nguồn mới nhất; không lấy `Formula.TotalPrice`.
- `storedMaterialCostSnapshot` và `storedPricingUpdatedDate` là dữ liệu của Draft/Approved gần nhất để FE hiển thị
  nhỏ bên dưới giá hiện tại.
- `effectivePricing` chứa chi phí sản xuất hiệu lực, giá bán tiêu chuẩn, tỷ lệ lợi nhuận và rule tier do engine tính
  từ policy Published của đúng company/profile/currency.
- `displayPriceTiers` dùng tier đã lưu khi version gần nhất có `ProductPricingTiers`; nếu chưa có thì trả tier gợi ý
  từ engine/policy. `priceTiersAreStored` và `displayPriceTiers[].isStored` giúp FE phân biệt hai trường hợp.

Thứ tự ưu tiên state là `Applied` -> `ApprovedAvailable` -> `Draft` -> `WaitingForPricing` -> `NoEligibleSource`.
Endpoint chỉ đọc, không tự áp dụng giá vào quotation. Sau khi President approve, Sale vẫn gọi
`POST /api/v1/crm/quotations/{quotationId}/refresh-prices` để chủ động tạo snapshot.

### 5.8. Xem chi tiết báo giá

```http
GET /api/v1/crm/quotations/{quotationId}
```

Response gồm:

- Header báo giá.
- Customer/contact/sale.
- Currency và totals.
- VAT.
- Lines.
- Price tiers snapshot của từng line.
- Lịch sử trạng thái.

`lines[].standardPriceReview` là trạng thái live của giá chuẩn Product, không làm thay đổi tier snapshot trong báo giá. Khi Lab xác nhận Formula sau lần BGD duyệt giá gần nhất hoặc giá đã quá hạn rà soát, endpoint trả `state = PendingReapproval`, cùng `hasFormulaConfirmationPending`/`isPricingReviewExpired` và `pricingReviewDueDate`. Sale chỉ hiển thị cảnh báo; việc duyệt giá mới hoặc giữ giá hiện tại thuộc Executive Pricing Review.

Mỗi `lines[]` tách bốn nguồn tier độc lập. FE không phải ghép giá chuẩn, giá hệ thống và giá báo cũ vào
từng hàng snapshot:

Giá chuẩn và giá hệ thống luôn lấy nguồn VND, kể cả khi báo giá là USD. Trong detail,
`approvedPricing.currency`, `systemCalculatedPricing.currency` và `realtimePriceComparison.currency`
vẫn là `VND`: các giá tham chiếu này chưa chia tỷ giá. FE hiển thị theo tiền tệ báo giá bằng
`giá VND / quotation.exchangeRate` đúng một lần. `priceTiers` đã có snapshot và
`latestQuotedPricing` là giá theo tiền tệ báo giá, không chia tỷ giá lại. Khi dòng chưa có tier,
BE dựng `priceTiers` với `isSnapshot = false` và quy đổi sang tiền tệ báo giá trước khi trả về.
API product pricing preview không nhận tỷ giá nên trả giá khởi tạo và `currency = VND`;
giá báo gần nhất vẫn có currency riêng của báo giá khách hàng.
Ví dụ nguồn chuẩn `70000 VND`, báo giá `USD`, `exchangeRate = 25000`: tham chiếu trả
`70000` cùng `currency = VND`, còn tier khởi tạo của detail là `2.8 USD`.
API pricing comparison trả `currentPriceTiers` theo VND để FE quy đổi một lần khi dựng form;
`hasDifference` quy đổi nội bộ giá hiện tại sang tiền tệ báo giá để so với snapshot khách, không đổi giá trả về.
Đối chiếu xác nhận gửi lấy nguồn VND rồi quy đổi đúng một lần trước khi so với snapshot khách hàng;
tỷ giá ngoại tệ phải lớn hơn 0. Báo giá VND không chia tỷ giá.

- `priceTiers`: giá **báo lần này** của chính quotation. Đây là list duy nhất Sale được sửa và gửi trong
  `PUT /quotations/{quotationId}/lines`. Khi đã lưu, từng tier có `isSnapshot = true`. GET detail trả cả tier
  đang tắt; FE dùng `isActive = false` để nhận biết tier không được áp dụng vào tính giá hiện tại.
- `approvedPricing`: object giá President đã duyệt, gồm version, `status`, `approvedAt`, `standardSellingPrice`,
  công thức nguồn và `priceTiers`. Chưa từng duyệt thì `null`.
- `realtimePriceComparison`: read-model so sánh giá chuẩn Approved với giá chuẩn tham chiếu đã
  quy đổi theo chi phí NVL realtime của đúng Formula/VA lưu trên version Approved. Object này
  không ghi đè `unitPrice`, tier hoặc snapshot của báo giá; chưa có giá Approved thì `null`.
- `systemCalculatedPricing`: object giá realtime từ công thức/NVL/policy hiện hành, gồm `pricingStatus`,
  `calculatedAt`, `standardSellingPrice`, nguồn và `priceTiers`. Nó không ghi dữ liệu vào quotation.
- `latestQuotedPricing`: object tiers của quotation `Sent` gần nhất cho cùng customer + product + currency,
  gồm quotation, `sentDate` và `priceTiers`. Chưa từng gửi thì `null`.

`defaultPriceTierSource` giải thích nguồn dùng để dựng `priceTiers` khi line chưa có snapshot: ưu tiên
`ApprovedPricingVersion`, sau đó `SystemCalculated`. Các tier được dựng có `isSnapshot = false` và
`quotationLinePriceTierId = Guid.Empty`; chúng chỉ là dữ liệu khởi tạo để Sale nhập trước khi lưu. Tier bắt
buộc nhập tay có `unitPrice = 0` và `requiresManualPrice = true`. FE gửi lại list đó qua API create/replace
lines để lưu thành snapshot; GET detail không tự ghi database.

Giá báo gần nhất chỉ lấy trong phạm vi báo giá mà người gọi được phép xem, cùng công ty và tiền tệ,
đồng thời không lấy chính báo giá hiện tại.

### 5.9. Xuất PDF báo giá

```http
GET /api/v1/crm/quotations/{quotationId}/pdf
GET /api/v1/crm/quotations/{quotationId}/pdf?download=true
```

- Mặc định trả `application/pdf` với `Content-Disposition: inline` để xem/in trên trình duyệt.
- `download=true` trả file tải xuống tên `Bao-gia-{ExternalId}.pdf`.
- Áp dụng cùng company/customer visibility với API xem chi tiết để chống IDOR.
- PDF chỉ dùng snapshot sản phẩm, price tiers, commission và totals đang lưu trên Quotation;
  không tải lại Formula hoặc giá NVL realtime.
- Header nhóm giá hiển thị đơn vị sản phẩm và currency snapshot của Quotation theo dạng
  `Đơn giá/Unit price (KG/VND)` hoặc `Đơn giá/Unit price (KG/USD)`. Nếu các dòng dùng nhiều đơn vị
  khác nhau thì PDF không ghép một nhãn đơn vị chung để tránh diễn giải sai.
- Giá tier in cho khách là `unitPrice + commissionAmount`; API vẫn trả riêng hai field để FE chỉnh và hiển thị.
  Khi tổng hai field bằng `0`, PDF để trống ô giá để không thể hiện nhầm là giá bán 0 đồng.
- Báo giá `Draft` có watermark nền `BẢN NHÁP / DRAFT` và dòng nhắc tài liệu nội bộ; khi trạng thái là `Sent`
  thì hai dấu hiệu này tự biến mất. FE không truyền cờ watermark.
- Label cột price tiers lấy từ snapshot `Customer.QuotationLinePriceTiers.QuantityRangeLabel`;
  khi in PDF sẽ ẩn hậu tố nội bộ như `liên hệ BGĐ` hoặc `liên hệ Ban giám đốc` nếu label có kèm theo.
- Header của bảng giá dùng chữ đậm; các giá trị trong thân bảng dùng chữ thường để dễ đọc.
- Mỗi dòng sản phẩm trên PDF có cột `Ghi chú/Note`, lấy từ snapshot
  `Customer.QuotationLines.Note`; để trống thì in `-`. Cột này không lấy từ
  `Quotation.Note` (ghi chú chung của cả báo giá).
- Dòng `Điện thoại/Tel` của khách hàng dùng trực tiếp `Quotation.ContactPhone`; không lấy
  `Customer.Phone` và không fallback sang `Contact.Phone` khi snapshot trống.
- Tên khách hàng, nhân viên phụ trách và thông tin công ty vẫn được đọc từ dữ liệu liên kết tại thời điểm
  xuất PDF; địa chỉ và tên/số điện thoại người liên hệ dùng snapshot trên Quotation theo contract ở mục 5.1.
  Muốn chứng từ đã gửi bất biến hoàn toàn thì cần lưu thêm các snapshot header còn thiếu hoặc lưu chính file PDF khi `mark-sent`.
- Header/footer ISO dùng cấu hình `Pdf:Quotation` và tự fallback sang text nếu thiếu ảnh.
- QuestPDF license lấy từ `Pdf:QuestPdfLicense`; chỉ cấu hình `Community` khi doanh nghiệp
  đáp ứng đúng điều kiện license.
- Endpoint tạo file on-demand và chưa lưu file PDF vào storage.
- Sau bảng giá, PDF chỉ hiển thị `Quotation.Note` do FE gửi; nếu note trống thì không hiển thị khối ghi chú.
  Khối `Các điều khoản khác` ưu tiên `Quotation.Terms` active theo `sortOrder`, ghép label/value Việt-Anh.
  Báo giá cũ chưa có bất kỳ term snapshot nào tiếp tục dùng mẫu legacy từ `DeliveryTerms`, `PaymentTerms`,
  `ValidUntil` và các giá trị mặc định trong renderer.
- Lời chào, chữ ký và thông tin liên hệ của nhân viên Sale hiển thị ngay dưới khối `Các điều khoản khác`.
  Khối địa chỉ trụ sở, chi nhánh và nhà máy VIETAUS lấy từ cấu hình `Pdf:Quotation` chỉ hiển thị ở cuối trang cuối cùng, ngay phía trên các phần chân trang lặp lại trên mỗi trang.
  Dòng website/hotline và slogan
  thương hiệu được đặt cuối trang với màu theo mẫu báo giá. Hàng cuối footer lần lượt hiển thị chuẩn ISO,
  ngày hiệu lực biểu mẫu và mã biểu mẫu từ `IsoStandards`, `EffectiveDate`, `FormCode`.

Các asset mặc định:

```text
wwwroot/images/Logos/VietAusLogo.png
wwwroot/images/Iso/bureau-veritas.png
wwwroot/images/Iso/GRS.png
wwwroot/images/Iso/QR.png
```

`FormCode` và `EffectiveDate` phải được cấu hình đúng form ISO của báo giá,
không dùng lại mã form Delivery Order.

## 6. Bảng giá sản phẩm nội bộ

Giá nội bộ được tách khỏi công thức kỹ thuật và snapshot gửi khách:

- `ProductPricingVersion` lưu một phiên bản giá của `Product + Currency`, có trạng thái
  `Draft`, `Approved`, `Superseded` hoặc `Cancelled`.
- `Note` là ghi chú nội bộ tùy chọn cho từng version giá chuẩn. Chuỗi rỗng chỉ được lưu
  là `null`; chỉ President/Developer nhận lại ghi chú đã lưu, Sale nhận `null`.
- Nguồn ghi mới dùng đúng một cặp `sourceType + sourceId`: `Formula` hoặc `ManufacturingFormula`.
  `SourceFormulaId` và `SourceManufacturingFormulaId` là hai FK tương ứng. Các field nguồn cũ vẫn được giữ
  để đọc dữ liệu lịch sử, nhưng contract ghi mới không nhận chúng.
- Entity/config hiện yêu cầu cột `SourceManufacturingFormulaId`; thay đổi này không kèm migration hoặc script database.
- `ProductPricingTier` lưu các bậc số lượng và đơn giá thuộc một phiên bản giá.
- Khi Formula có một dòng thành phần kiểu `Product`, BE lấy giá vốn thành phẩm theo thứ tự:
  `ProductPricingVersion` đang `Approved` mới nhất của đúng `Company + Currency` và có
  `StandardSellingPrice`; nếu chưa có, BE lấy tổng `Quantity × giá NVL` của `Formula.IsSelect = true`
  đang áp dụng cho TP đó; nếu Formula được chọn trống, thiếu giá hoặc có vòng lặp thì BE thử Formula
  `SampleSent` mới cập nhật nhất; chỉ khi cả hai Formula không tính được mới fallback sang
  `MerchandiseOrderDetails.UnitPriceAgreed` gần nhất. Nguồn đơn nội bộ là legacy transaction fallback.
  Formula lồng nhau được resolve theo cùng thứ tự ưu tiên; các truy vấn đều batch theo danh sách product id,
  không query từng dòng Formula.
- `QuotationLine.ProductPricingVersionId` chỉ dùng để truy vết nguồn giá. Giá thực sự gửi khách
  vẫn phải được sao chép vào `QuotationLinePriceTiers` để báo giá cũ không đổi khi bảng giá nội bộ thay đổi.
- `FormulaPricingPolicyTier`, `ProductPricingTier`, `QuotationLine` và `QuotationLinePriceTier` có
  `IsActive`; PUT tạo/cập nhật có thể gửi `false`. Các GET, PDF, pricing workspace/reference và tổng tiền
  chỉ sử dụng bản ghi active, nên bản ghi inactive không xuất hiện trong response.

API quản lý bảng giá:

- `GET /api/v1/crm/quotations/product-pricing-workbench?view=NeedsPricing&currency=VND`: danh sách
  Product-centric cho President/Developer và chế độ đọc giới hạn cho Sale. Bảng giá chuẩn được quản lý bằng VND; không truyền `currency` cũng mặc định
  là VND. Mỗi `Product + Currency` chỉ có một dòng. Mọi thứ tự sắp xếp đều
  ưu tiên sản phẩm thuộc báo giá đang yêu cầu định giá trước, tiếp theo là giá chuẩn đã hết hạn, rồi các giá chuẩn
  có ngày hết hạn gần nhất; `sortBy` của FE chỉ sắp xếp trong từng nhóm ưu tiên này. `view` nhận `NeedsPricing`, `Draft`, `Approved`, `All`,
  `MaterialCostChanged` hoặc `ProductionMaterialCostChanged`;
  mặc định là `All`.
  `NeedsPricing` trả Product có ít nhất một nguồn cần BGD xử lý: Sale vừa gửi yêu cầu báo giá mới hơn lần duyệt
  giá gần nhất, giá đã đến hạn rà soát, hoặc chi phí NVL realtime của
  source Approved tăng ít nhất `MaterialCostChangeThresholdPercent`. Mỗi item trả mảng `pricingAttentionSources`
  gồm `SaleQuotationRequested`, `ReviewExpired`, `MaterialCostIncreased`; một Product có thể đồng thời có nhiều
  giá trị. Tạm thời `LabFormulaConfirmed` (công thức cần cập nhật) không tự đưa Product vào view này. Request của
  Sale bị loại khi đã thu hồi hoặc khi có version Approved mới hơn.
  Vì vậy việc duyệt giá mới hoặc xác nhận giữ giá hiện tại sẽ tự đóng nguyên nhân `SaleQuotationRequested`.
  `MaterialCostChanged` trả Product mà chi phí NVL realtime của chính Formula/VA đã lưu trên bản giá
  `Approved` mới nhất tăng so với `MaterialCostSnapshot` của bản đó; view này không áp dụng ngưỡng 5%, nên mọi
  mức tăng dương đều khớp. `NeedsPricing` vẫn chỉ thêm nguồn `MaterialCostIncreased` khi mức tăng đạt
  `MaterialCostChangeThresholdPercent`.
  `ProductionMaterialCostChanged` dùng VA `Checking` được chọn ở lệnh sản xuất mới nhất của Product làm chi phí
  realtime, nhưng vẫn so với cùng snapshot `Approved`. Snapshot bằng 0, thiếu giá realtime, giá không tăng, hoặc
  tăng dưới ngưỡng đều không khớp. Các view cost-change và `NeedsPricing` mới chạy batch load giá realtime; các view
  `All`, `Draft`, `Approved` không chịu chi phí đó.
  Tiền tệ của quotation request không được dùng để lọc hàng đợi: mã BBG VND và USD đều có thể đưa Product vào
  workbench, nhưng bản ghi giá chuẩn hiển thị và quản lý tại đây vẫn là VND.
  `President` và `Developer` nhận đầy đủ dữ liệu quản lý giá. `SaleUser` được phép đọc nhưng response bị giới hạn:
  chỉ các product thuộc customer visibility của Sale và có version `Approved` với giá chuẩn dương được xuất hiện.
  Danh sách giữ metadata nguồn, giá bán tiêu chuẩn và `publisherNote` của version Approved; các field giá hệ thống, chi phí,
  margin, version id và ngày nội bộ trả `null`/giá trị mặc định. `canOpenPricingDetail = true` cho phép FE giữ thao
  tác mở drawer; `canManagePricing = false` chỉ khóa các thao tác ghi, duyệt và đổi nguồn.
  Mỗi item có giá Approved trả thêm `realtimePriceComparison`. Sale thấy giá chuẩn realtime,
  chênh lệch giá chuẩn, phần trăm biến động NVL, trạng thái và cờ cảnh báo; ba số cost
  tuyệt đối `approvedMaterialCostSnapshot`, `realtimeMaterialCost`, `materialCostDifference` vẫn `null`
  khi không có capability `pricing.material-cost.view`.
  Có thể gửi `sortBy=createdDate&sortDirection=asc|desc` để đổi thứ tự này.
  `All` chỉ gồm sản phẩm có Formula/MFG Formula đủ điều kiện, đã có `ProductPricingVersion`, hoặc đang nằm trong
  báo giá đã gửi yêu cầu định giá. Khi không truyền `keyword`, workbench ẩn sản phẩm có Sample Request của khách nội bộ
  `KH_VIETAUS`; khi người dùng chủ động tìm bằng `keyword`, các sản phẩm này được phép xuất hiện. Khi `keyword` bắt đầu bằng `BBG`, API cũng tìm trực tiếp các dòng active của
  báo giá active bất kể tiền tệ mà người gọi có quyền xem, kể cả khi báo giá đã chuyển khỏi `PendingApproval`.
  Keyword tìm theo mã/tên Product và mã Sample Request active liên quan; tìm mã Sample Request không phân biệt hoa thường và vẫn giữ company/customer visibility của workbench.
  Product cũ không có nguồn, không có lịch sử giá và không có yêu cầu sẽ bị ẩn;
  sản phẩm đang được yêu cầu nhưng chưa có Formula vẫn được giữ để cảnh báo President.

  Workbench hỗ trợ cùng bộ lọc nghiệp vụ với executive sample-request pricing overview:
  `searchType`, `sampleStatuses`, `status`, `fromDate`, `toDate`, `customerId`, `productId`,
  `saleEmployeeId`, `categoryId`, `color` và `additiveCode`. `searchType` nhận `All`, `Quotation`,
  `Customer`, `SampleRequest`, `Product` hoặc `Formula`; nếu không truyền, backend tự suy ra từ prefix
  `BBG`, `KH_`, `TP_`, `TL`, `VU`, còn keyword khác dùng `All`. Có thể truyền nhiều status bằng cách lặp
  `sampleStatuses`, ví dụ `sampleStatuses=New&sampleStatuses=InProgress`; `status` là alias một giá trị và
  được gộp với mảng. Khoảng ngày lọc theo `SampleRequest.CreatedDate`, gồm trọn cả `fromDate` và `toDate`.
  Các filter `sampleStatuses/status/date/customerId/saleEmployeeId` phải cùng khớp trên ít nhất một Sample
  Request active mà người gọi được phép xem; `productId/categoryId/color/additiveCode` lọc trực tiếp Product.
  Kết quả vẫn product-centric, nên một Product chỉ xuất hiện một lần dù có nhiều Sample Request khớp.
  Ví dụ:
  `GET /api/v1/crm/quotations/product-pricing-workbench?view=All&currency=VND&customerId={id}&sampleStatuses=InProgress&fromDate=2026-09-01&toDate=2026-09-30&pageNumber=1&pageSize=15`.

  Với version `Approved` được tạo từ policy có `priceValidityDays`, response summary trả thêm
  `priceConfirmedAt` (mốc duyệt version), `priceExpiresAt` (= `priceConfirmedAt + priceValidityDays`),
  `remainingValidityDays`, `overdueDays` và `isPriceExpired`. Các field này chỉ áp dụng cho giá chuẩn đã duyệt;
  `null` nghĩa là chưa có giá chuẩn hoặc policy không đặt thời hạn. Ngày hết hạn vẫn còn hiệu lực có
  `remainingValidityDays = 0`; chỉ khi qua ngày đó thì `isPriceExpired = true` và `overdueDays` mới có giá trị.
  Sale không nhận các mốc ngày/version nội bộ này theo visibility rule hiện có.
- `GET /api/v1/crm/quotations/products/{productId}/pricing-workbench?currency=VND`: dữ liệu drawer gồm nguồn
  đang dùng, NVL và giá mới nhất, chênh lệch với snapshot, Draft/Approved, tiers hiển thị, lịch sử version và
  các báo giá đang chờ. Có thể truyền thêm `sourceType=Formula&sourceId={formulaId}` để preview nguồn do FE
  chọn từ Formula lookup trước khi tạo Draft. Preview vẫn trả nguồn thuộc đúng Product/công ty khi nguồn chưa
  đủ điều kiện, với `selectedSource.isEligible = false`, để màn hình không mất toàn bộ dữ liệu chi tiết. Các
  command tạo/cập nhật phiên bản giá luôn validate lại eligibility và vẫn từ chối nguồn không đủ điều kiện.
  Với Formula legacy chưa có `Formula.CompanyId`, company scope được xác định qua Product liên kết; dữ liệu của
  Product thuộc công ty khác không được trả về.

  Với `SaleUser`, drawer áp dụng cùng customer visibility như list và từ chối product không có giá chuẩn Approved.
  Response trả giá bán tiêu chuẩn cùng `summary.publisherNote` của version Approved,
  `selectedSource` rút gọn gồm `sourceType`, `sourceId`,
  `externalId`, `name` và danh sách tiers chỉ đọc. Tier của Sale chỉ có khoảng khối lượng, đơn giá, cờ cần nhập
  thủ công/cờ đã lưu và thứ tự; `marginVsMaterialPercent`/`marginVsCostPercent` luôn `null`. Chi phí, margin tổng,
  NVL, version Draft/Approved, lịch sử và báo giá liên quan vẫn bị trả `null` hoặc danh sách rỗng. Sale không được
  truyền `sourceType/sourceId` để preview nguồn khác và không có quyền mutation bảng giá.

  Drawer luôn trả trực tiếp `manufacturingCost`, `standardSellingPrice` và `profitMarginRate` là ba giá trị
  hiệu lực giống `summary`. Cả ba cùng lấy từ version `Draft`, nếu không có thì version `Approved`; chỉ khi
  chưa có version DB nào mới lấy từ nguồn realtime và luật giá. Vì vậy khi chỉ có `approvedPricing`, ba field
  ngoài cùng phải trùng các giá trị tương ứng của object đó. `selectedSource.pricing` là preview realtime để
  so sánh, không được ghi đè ba giá trị đã persist. FE không được bind input từ `draftPricing`/`approvedPricing`
  vì hai object đó hợp lệ khi null.

  `selectedSource.pricingProfile` luôn cho biết nguồn đang dùng rule `Powder` hay `Compound`. Khi một hoặc
  nhiều NVL chưa có giá hoặc có giá bằng 0, backend dùng 0 cho các dòng đó và vẫn trả `selectedSource.pricing`,
  chi phí sản xuất, giá bán tiêu chuẩn cùng tiers theo policy. `isCurrentMaterialCostComplete = false` và
  `missingMaterialPriceCount > 0` là cảnh báo để FE hiển thị, không chặn lưu hoặc duyệt bảng giá.
  Mỗi phần tử `selectedSource.materials[]` trả thêm `categoryId` snapshot từ dòng Formula/MFG Formula để FE
  có thể phân nhóm hoặc mở lookup theo đúng category đã dùng trong công thức.
- `GET /api/v1/crm/quotations/product-pricing-versions?productId={id}&currency=VND`: xem lịch sử version.
- `GET /api/v1/crm/quotations/products/{productId}/pricing-sources?currency=VND`: lấy Formula/MFG Formula đủ điều kiện;
  chỉ President/Developer được gọi. Khi backend cần tự chọn một nguồn fallback (chưa có version giá hoặc tính giá
  realtime), mọi nguồn đã đủ điều kiện được xếp theo `UpdatedDate` mới nhất; không ưu tiên Formula `Approved`
  hơn Formula `SampleSent` hoặc `Completed` mới hơn.
- `POST /api/v1/crm/quotations/product-pricing-versions`: nguồn phải hợp lệ và có policy `Published` đúng
  company/profile/currency. Backend tự tải material cost realtime, bỏ qua `materialCostSnapshot` và
  `calculatedAt` từ request, rồi tạo toàn bộ tier theo policy. Request có thể gửi `note` để lưu ghi chú
  nội bộ và `publisherNote` để lưu ghi chú công khai cho Sale. Màn President gửi `approveImmediately=true`
  để tạo và duyệt version trong cùng một lần ghi.
- `PUT /api/v1/crm/quotations/product-pricing-versions/{id}`: sửa giá và tiers của một version `Draft`;
  không được đổi nguồn hoặc policy. Có thể cập nhật `note` và `publisherNote`; không gửi hoặc gửi chuỗi rỗng
  thì field tương ứng sẽ là `null`. Backend luôn dùng đúng policy FK của Draft, không tự chuyển sang policy mới.
- `POST /api/v1/crm/quotations/product-pricing-versions/{id}/approve`: duyệt version và chuyển version `Approved`
  trước đó của cùng `Product + Currency` sang `Superseded`. Backend tải lại material cost realtime và tính lần
  cuối bằng policy FK trước khi lưu snapshot/tiers và phát notification. Request có thể gửi `publisherNote` để
  cập nhật ghi chú công khai ngay lúc duyệt; không gửi/`null` thì giữ giá trị trên Draft, chuỗi trắng thì xóa.

Khi POST/PUT/approve không thể dùng nguồn giá đã chọn, API trả message tiếng Việt theo nguyên nhân thực tế trong
phạm vi sản phẩm và công ty hiện tại: công thức hoặc sản phẩm đã ngừng hoạt động, công thức chưa đạt trạng thái
được phép, công thức sản xuất chưa đến ngày hiệu lực/đã hết hiệu lực, hoặc chưa có phiên bản được phát hành.
Nếu không tìm thấy nguồn trong phạm vi hiện tại, API chỉ trả lỗi không tìm thấy nguồn phù hợp, không tiết lộ dữ liệu
của công ty khác.

Draft có `FormulaPricingPolicyId = null`, policy đã `Superseded`, inactive, chưa hiệu lực hoặc không còn khớp
company/profile/currency là read-only. PUT/approve trả HTTP `409 Conflict` với yêu cầu tạo/rebase thành version
mới. Publish policy mới không sửa bất kỳ snapshot hoặc version `Approved` cũ nào.

Chỉ `President` và `Developer` được xem lịch sử đầy đủ, tạo, sửa hoặc duyệt bảng giá. Endpoint
`GET /products/{productId}/pricing?currency=VND` cho Sale đọc các tier giá bán, `approvedPricing.publisherNote`
và metadata nguồn/duyệt. Endpoint trả `realtimePriceComparison` cùng contract với quotation detail
và workbench; contract không trả manufacturing cost hoặc margin. Cost NVL tuyệt đối trong object so sánh
chỉ hiển thị khi current user có `pricing.material-cost.view`. Field
`canApplyToQuotation` true khi bộ `priceTiers` mặc định có ít nhất một
tier và tất cả tier đều có `unitPrice`; nguồn có thể là `ApprovedPricingVersion` hoặc
`SystemCalculated`. Giá `0` là hợp lệ, chỉ `null` mới được xem là thiếu giá.

Khi sản phẩm chưa có Formula đủ điều kiện hoặc chưa có Formula, endpoint vẫn trả
`pricingAvailability`, `warningCode`, `canUseManualCustomerPrice` và
`manualPriceTierTemplates`. Các template luôn lấy từ `FormulaPricingPolicy` đang publish;
FE không được hard-code hay tự thay đổi min/max/inclusive/sortOrder. Nếu được phép nhập giá
khẩn, `priceTiers` được khởi tạo từ các template với giá `0`, FE gửi
  `priceMode = 50` (`ManualAuthorized`). Note dòng là tùy chọn; nếu có, FE nên dùng để ghi căn cứ/người cho phép.
Giá này chỉ được snapshot vào báo giá, không tạo `ProductPricingVersion` và không gắn giả
vào Formula. Lưu giá thủ công (`ManualAuthorized`) không yêu cầu policy Published và không
đối chiếu khoảng khối lượng với policy. Policy cung cấp template gợi ý; request vẫn phải
đáp ứng validation price tiers và company/customer scope hiện hành. Giá thủ công không được
tham chiếu `ProductPricingVersionId`.

Khi đổi khách hàng trên báo giá, dòng tham chiếu mẫu nội bộ VietAus (`KH_VIETAUS`)
được giữ lại nếu mẫu và khách nội bộ cùng công ty hiện tại. Dòng tham chiếu mẫu riêng
của khách hàng khác hoặc mẫu khác công ty vẫn chặn thao tác đổi khách hàng.

### Giá chuẩn quy đổi theo NVL realtime

Ba response `GET /products/{productId}/pricing`, `GET /{quotationId}` tại `lines[]` và
`GET /product-pricing-workbench` tại `items[]` dùng chung `realtimePriceComparison`:

```json
{
  "currency": "VND",
  "approvedStandardPrice": 120000,
  "realtimeAdjustedStandardPrice": 130000,
  "standardPriceDifference": 10000,
  "standardPriceDifferencePercent": 8.3333,
  "realtimeAdjustedPriceFormula": "(88000 + 16000) / (1 - 0.2) = 130000 VND",
  "approvedMaterialCostSnapshot": 80000,
  "realtimeMaterialCost": 88000,
  "materialCostDifference": 8000,
  "materialCostDifferencePercent": 10,
  "movementStatus": "Increased",
  "isMaterialCostComplete": true,
  "isIncreaseWarning": true,
  "warningThresholdPercent": 5,
  "calculatedAt": "2026-09-16T10:30:00"
}
```

Backend lấy `manufacturingCost` và `profitMarginRate` đã lưu trên bản `Approved`, rồi tính
`realtimeAdjustedStandardPrice = (realtimeMaterialCost + approvedManufacturingCost) /
(1 - profitMarginRate / 100)`, sau đó làm tròn theo rule giá tính của hệ thống. Do đó giá tham chiếu
giữ nguyên chi phí sản xuất và biên lợi nhuận trên giá bán đã duyệt; chỉ phần NVL được cập nhật realtime
từ đúng Formula/VA. Đây là read-model, không tự động persist giá mới.
`movementStatus` là `Increased`, `Decreased`, `Unchanged` hoặc `Unknown`.
`realtimeAdjustedPriceFormula` là chuỗi chỉ dùng để hiển thị tooltip, giải thích trực tiếp các đầu vào
và kết quả của giá realtime; FE không parse chuỗi này để tính toán. Field là `null` khi user không đồng thời
có quyền xem chi phí NVL, chi phí sản xuất và margin. Trong chuỗi display, margin được đổi sẵn từ phần trăm
sang hệ số thập phân, ví dụ `1,2838%` được hiển thị là `0.012838`.
`isIncreaseWarning` chỉ true khi NVL tăng ít nhất `MaterialCostChangeThresholdPercent`.

Nếu thiếu snapshot NVL/chi phí sản xuất, không suy được margin hợp lệ từ bản Approved, hoặc thiếu giá realtime,
object vẫn giữ
`approvedStandardPrice` nhưng các giá trị tính toán là `null`, `movementStatus = Unknown`,
`isMaterialCostComplete = false` và không cảnh báo. Nếu chưa có version Approved có giá dương,
toàn bộ `realtimePriceComparison` là `null`.

Ví dụ tạo Draft mới từ Formula:

```json
{
  "productId": "00000000-0000-0000-0000-000000000000",
  "sourceType": "Formula",
  "sourceId": "00000000-0000-0000-0000-000000000000",
  "currency": "VND",
  "approveImmediately": true,
  "manufacturingCost": 20000,
  "standardSellingPrice": 140000,
  "profitMarginRate": 27.2727,
  "publisherNote": "Áp dụng cho đơn từ 100 kg",
  "changedField": "StandardSellingPrice",
  "priceTiers": [
    {
      "quantityRangeLabel": "> 5 tấn",
      "minQuantity": 5000,
      "maxQuantity": null,
      "minInclusive": false,
      "maxInclusive": true,
      "unitPrice": 135000,
      "sortOrder": 5
    }
  ]
}
```

`priceTiers` chỉ cần chứa tier President chỉnh hoặc tier policy yêu cầu nhập thủ công. Label, range,
inclusive flags và sort order phải đúng policy; backend tự bổ sung các tier hệ thống còn lại. Gửi tier ngoài
policy hoặc sửa khoảng khối lượng bị từ chối. `priceTiers = []` chỉ hợp lệ khi policy không có tier manual.

Response ghi thành công trả snapshot đã persist, ví dụ rút gọn:

```json
{
  "productPricingVersionId": "00000000-0000-0000-0000-000000000000",
  "formulaPricingPolicyId": "00000000-0000-0000-0000-000000000000",
  "formulaPricingPolicyVersion": 3,
  "hasManualTierAdjustment": true,
  "sourceFormulaId": "00000000-0000-0000-0000-000000000000",
  "formulaExternalIdSnapshot": "VU260800001",
  "materialCostSnapshot": 90000,
  "manufacturingCost": 20000,
  "standardSellingPrice": 140000,
  "profitMarginRate": 27.2727,
  "calculatedAt": "2026-08-21T10:00:00+07:00",
  "status": "Approved",
  "priceTiers": [
    {
      "quantityRangeLabel": "> 5 tấn",
      "minQuantity": 5000,
      "maxQuantity": null,
      "unitPrice": 135000,
      "sortOrder": 5
    }
  ]
}
```

`materialCostSnapshot` và `calculatedAt` trong response là dữ liệu server vừa tính/lưu, không phải giá request
được echo lại. Version được approve luôn trả toàn bộ tier policy đã persist.

Chọn một nguồn khác phải gọi `POST` để tạo version mới. Luồng President chuẩn dùng một nút `Lưu giá` và gửi
`approveImmediately=true`: backend kiểm tra nguồn/tiers, tạo version `Approved`, chuyển Approved cũ thành
`Superseded`, chuyển Draft cũ thành `Cancelled` và phát notification cho Sale trong cùng nghiệp vụ. Cặp API
Draft + approve riêng vẫn được giữ để tương thích các màn cũ hoặc quy trình cần lưu nháp thật.

Workbench luôn tính `currentMaterialCost` từ đơn giá NVL mới nhất. Nếu đang có Draft/Approved, nguồn công thức
đã lưu được giữ nguyên để so sánh với `storedMaterialCostSnapshot`; backend không tự chuyển sang công thức khác
khi trạng thái công thức cũ thay đổi. Nguồn cũ khi không còn hợp lệ được trả với `sourceIsEligible = false` để FE
cảnh báo và buộc President chọn nguồn mới trước lần duyệt tiếp theo. Nếu chưa có version, backend ưu tiên Formula
`Approved`, sau đó ưu tiên công thức có cờ khách hàng chọn và ngày cập nhật mới nhất.

Khi chưa có version nhưng có nguồn đủ điều kiện, workbench trả `pricingStatus = Draft`,
`isSystemCalculatedDraft = true` và cả hai version id đều null. Đây chỉ là nháp tính realtime của hệ thống,
không phải bản ghi DB. Sau khi President lưu với `approveImmediately=true`, response và lần GET tiếp theo trả
`pricingStatus = Approved`, `isSystemCalculatedDraft = false` và có `approvedPricingVersionId`.

`sourceIsEligible` chỉ nói Formula/MFG Formula còn hợp lệ để làm nguồn kỹ thuật. Nó **không** có nghĩa là đã đủ
giá NVL hoặc giá đã sẵn sàng gửi khách. Workbench bổ sung `pricingHealthStatus` để FE hiển thị tình trạng định giá
cho người dùng thay vì suy luận từ nhiều field rời rạc:

| `pricingHealthStatus` | Ý nghĩa | `requiresPricingAction` |
|---|---|---|
| `Ready` | Có giá NVL đầy đủ, giá chuẩn còn trong hạn rà soát và không có chênh lệch chi phí vượt ngưỡng. | `false` |
| `AwaitingApproval` | Hệ thống tính được giá nhưng chưa có ProductPricingVersion `Approved`. | `true` |
| `MissingMaterialPrice` | Có ít nhất một NVL chưa có giá hoặc có giá bằng 0. Giá vẫn được tính/lưu/duyệt với dòng đó bằng 0; status chỉ dùng để cảnh báo và vẫn trả hạn rà soát nếu đã có giá Approved. | `false` |
| `MaterialCostChanged` | Chi phí NVL realtime lệch snapshot đã lưu vượt ngưỡng cấu hình. | `true` |
| `CostingStale` | Snapshot chi phí/giá đã lưu quá số ngày cho phép. | `true` |
| `RepricingRequired` | Giá chuẩn đã duyệt quá hạn rà soát. | `true` |
| `NoEligibleSource`, `SourceNoLongerEligible`, `PricingPolicyMissing` | Không có nguồn kỹ thuật hợp lệ, nguồn cũ không còn hợp lệ, hoặc chưa có policy giá áp dụng. | `true` |

`standardPriceState` độc lập với cảnh báo nguồn kỹ thuật/policy: khi vẫn còn `ProductPricingVersion`
`Approved` có giá, trạng thái là `Active` (hoặc `PendingReapproval` khi đến hạn rà soát/có Formula mới
được xác nhận). Vì vậy card có thể đồng thời báo **Đã có giá chuẩn** và cảnh báo
`SourceNoLongerEligible`/`NoEligibleSource`/`PricingPolicyMissing`; các cảnh báo này yêu cầu xử lý trước
lần duyệt giá tiếp theo, không xóa hoặc phủ nhận giá chuẩn đã duyệt.

Thứ tự ưu tiên khi backend resolve status là: không có nguồn/policy, thiếu giá NVL, chi phí biến động vượt ngưỡng,
giá chuẩn đến hạn rà soát, snapshot chi phí cũ, chờ duyệt, rồi mới `Ready`. Vì vậy Formula có thể trả
`sourceIsEligible = true` đồng thời `pricingHealthStatus = MissingMaterialPrice`; hai field không mâu thuẫn.

`pricingReviewDueDate` là ngày cần rà soát lại giá chuẩn President đã duyệt. FE không tự tính ngày hoặc ngưỡng.
Ngưỡng dùng config `Features:Quotations` (có thể thay đổi theo môi trường, giá trị `0` tắt rule tương ứng):

```json
{
  "Features": {
    "Quotations": {
      "CostingStaleAfterDays": 14,
      "ApprovedPricingReviewAfterDays": 30,
      "MaterialCostChangeThresholdPercent": 5
    }
  }
}
```

### 6.1. Cách đọc response Product Pricing Workbench

Ví dụ rút gọn khi Product chưa từng có `ProductPricingVersion`, nhưng đã có Formula hợp lệ và đủ giá NVL:

```json
{
  "summary": {
    "canOpenPricingDetail": true,
    "canManagePricing": true,
    "productCode": "TO21088D",
    "pricingStatus": "Draft",
    "isSystemCalculatedDraft": true,
    "pricingHealthStatus": "AwaitingApproval",
    "requiresPricingAction": true,
    "pricingReviewDueDate": null,
    "sourceExternalId": "VU260700083",
    "sourceName": "F001",
    "sourceStatus": "SampleSent",
    "sourceIsEligible": true,
    "sourceIsCustomerSelected": true,
    "currentMaterialCost": 260000,
    "isCurrentMaterialCostComplete": true,
    "missingMaterialPriceCount": 0,
    "storedMaterialCostSnapshot": null,
    "manufacturingCost": 10000,
    "usedDefaultManufacturingCost": false,
    "standardSellingPrice": 270000,
    "profitMarginRate": 0,
    "draftPricingVersionId": null,
    "approvedPricingVersionId": null,
    "pricingUpdatedDate": "2026-07-25T08:30:12.259251"
  },
  "manufacturingCost": 10000,
  "standardSellingPrice": 270000,
  "profitMarginRate": 0,
  "draftPricing": null,
  "approvedPricing": null,
  "displayPriceTiers": [
    {
      "quantityRangeLabel": "< 50 kg",
      "unitPrice": 320000,
      "requiresManualPrice": false,
      "isStored": false
    }
  ],
  "pricingHistory": [],
  "relatedQuotations": []
}
```

Ý nghĩa nghiệp vụ:

| Field/nhóm field | Ý nghĩa và nguồn dữ liệu |
|---|---|
| `canOpenPricingDetail` | Cho phép FE mở drawer. Đây không đồng nghĩa với quyền sửa. |
| `canManagePricing` | Cho phép đổi nguồn, nhập và lưu/duyệt giá. President/Developer là nhóm có quyền đầy đủ hiện tại. |
| `pricingStatus = Draft` + `isSystemCalculatedDraft = true` | Nháp ảo do hệ thống tính realtime; chưa có record `ProductPricingVersion`. Không được hiểu `Draft` một mình là đã lưu DB. |
| `pricingHealthStatus`/`requiresPricingAction`/`pricingReviewDueDate` | Tình trạng sẵn sàng dùng giá theo rule backend. Dùng để hiện cảnh báo “Thiếu giá NVL”, “Giá thành đã thay đổi”, “Giá thành cũ” hoặc “Cần báo giá lại”; không thay thế `sourceIsEligible`. |
| `draftPricingVersionId`/`approvedPricingVersionId` | Id record đã persist. Cả hai `null` trong ví dụ xác nhận chưa có version DB. |
| `source*` | Nguồn kỹ thuật được chọn để tính giá. Ví dụ dùng Formula `VU260700083 - F001`; `sourceIsEligible` cho biết còn đủ điều kiện định giá, `sourceIsCustomerSelected` là cờ công thức khách hàng chọn. |
| `currentMaterialCost` | Tổng realtime `SUM(material.quantity * latestUnitPrice)`. Không đọc từ snapshot cũ của Formula/ProductPricingVersion. |
| `isCurrentMaterialCostComplete`/`missingMaterialPriceCount` | Cảnh báo số NVL chưa có giá hoặc có giá bằng 0. Các dòng này được tính với đơn giá 0; cost/pricing/tier vẫn được trả và cảnh báo không chặn lưu/duyệt. |
| `storedMaterialCostSnapshot` | Chi phí NVL đã lưu trong Draft/Approved gần nhất. `null` nghĩa là chưa có version để so sánh. |
| `materialCostDifference*` | Chỉ có khi đồng thời có current cost và stored snapshot; dùng so sánh biến động giá NVL, không phải lợi nhuận. |
| `manufacturingCost` | Chi phí sản xuất đã persist: ưu tiên version `Draft`, sau đó version `Approved`; chỉ khi chưa có version nào mới fallback sang realtime. `usedDefaultManufacturingCost` cho biết preview realtime đang dùng mức mặc định của policy hay override. |
| `standardSellingPrice` | Giá bán tiêu chuẩn đã persist: ưu tiên version `Draft`, sau đó version `Approved`; chỉ khi chưa có version nào mới fallback sang giá realtime. |
| `realtimeStandardSellingPrice` | Giá bán do engine tính lại từ NVL, manufacturing cost và pricing policy hiện tại. Chỉ President/Developer nhận field này. |
| `standardSellingPriceDifference` / `standardSellingPriceDifferencePercent` | Realtime trừ giá chuẩn đã lưu và phần trăm trên giá đã lưu. Hai field là `null` nếu chưa có giá lưu hoặc giá lưu `<= 0`. |
| `hasRealtimePriceComparison` | `true` khi đồng thời có giá chuẩn đã lưu lớn hơn 0 và giá realtime để FE hiển thị chênh lệch. Sale luôn nhận `false`. |
| `profitMarginRate` | Tỷ lệ lợi nhuận đã persist theo cùng version với `manufacturingCost` và `standardSellingPrice`: `Draft` trước, `Approved` sau, rồi mới fallback sang realtime. Giá trị realtime (nếu có) nằm trong `selectedSource.pricing.profitMarginRate`. |
| Ba field giá ở top-level | Là giá canonical để FE bind vào ba input trong drawer; chúng phải giống `summary` và phải cùng đến từ một version `Draft` hoặc `Approved` khi version đó tồn tại. Không bind từ `draftPricing`/`approvedPricing` vì hai object có thể `null`. |
| `selectedSource` | Chi tiết nguồn đang preview/dùng: profile, NVL, giá mới nhất, tooltip nguồn/ngày giá và kết quả `FormulaPriceCalculator`. `selectedSource.materialCostSnapshot` hiện là snapshot ứng viên bằng realtime cost để phục vụ flow lưu, không chứng minh đã persist; muốn biết đã lưu phải xem version id/object. |
| `draftPricing`/`approvedPricing` | Bản ghi DB mới nhất theo từng trạng thái. `null` nghĩa là không có version tương ứng. |
| `displayPriceTiers` | Tier dùng để hiển thị. `isStored = true` là tier từ `ProductPricingTier`; `false` là tier hệ thống gợi ý. `requiresManualPrice = true` cùng `unitPrice = null` nghĩa là President phải nhập thủ công. |
| `pricingHistory` | Các version đã lưu trước đó. Danh sách rỗng nghĩa là chưa có lịch sử, không phải lỗi tải dữ liệu. |
| `relatedQuotations` | Các báo giá đang chờ định giá liên quan đến Product. Danh sách rỗng tương ứng `waitingQuotationCount = 0`. |
| `pricingUpdatedDate` | Ưu tiên ngày của version đã lưu; nếu chưa có version thì fallback về ngày cập nhật nguồn Formula/MFG Formula. Vì vậy không luôn là ngày President lưu giá. |

Các mốc để FE phân biệt nguồn dữ liệu:

```text
Nháp hệ thống, chưa lưu:
pricingStatus = Draft
isSystemCalculatedDraft = true
draftPricingVersionId = null
approvedPricingVersionId = null
displayPriceTiers[].isStored = false

Draft đã lưu:
isSystemCalculatedDraft = false
draftPricingVersionId != null
draftPricing != null

Giá đã duyệt:
pricingStatus = Approved
approvedPricingVersionId != null
approvedPricing != null
```

Đối với quyền hạn chế như Sale, các field cost/margin/material/history có thể bị `null` hoặc trả danh sách rỗng
do visibility rule. FE phải dùng `canOpenPricingDetail` và `canManagePricing` để quyết định mở drawer/read-only,
không suy quyền từ việc một field tình cờ có giá trị.

`POST` và `PUT` nhận thêm `changedField` dạng string enum:

```text
ManufacturingCost
StandardSellingPrice
ProfitMarginRate
```

Backend là nguồn tính giá chính thức. `MaterialCostSnapshot` và `CalculatedAt` trong request được giữ để tương
thích client cũ nhưng không được tin khi ghi: backend lấy chi phí NVL realtime từ `sourceType + sourceId` và dùng
thời gian server. Quy tắc chuẩn hóa:

- Material cost, cost base, standard selling price và tier hệ thống được làm tròn theo
  `roundingRule + roundingIncrement` của policy đã gắn.
- Giá do người dùng nhập và lưu được giữ phần thập phân tối đa theo precision hiện có; backend không ép về số nguyên.
- `ProductPricingTier.UnitPrice` và `QuotationLinePriceTier.UnitPrice` cho phép bằng `0`, chỉ giá âm bị từ chối.

```text
costBase = materialCostRealtime + manufacturingCost

changedField = ManufacturingCost:
    giữ profitMarginRate hiện tại, tính lại standardSellingPrice

changedField = StandardSellingPrice:
    profitMarginRate = (standardSellingPrice - costBase) / standardSellingPrice * 100

changedField = ProfitMarginRate:
    standardSellingPrice = costBase / (1 - profitMarginRate / 100)
```

`ProfitMarginRate` là profit margin trên giá bán/doanh thu trong toàn bộ pricing flow, không phải markup trên
cost. Giá trị hợp lệ từ `0` (inclusive) đến dưới `100` (exclusive). Dữ liệu markup cũ trong
`ProductPricingVersions` và `FormulaPricingPolicies` được chuyển đổi một lần bằng migration
`20260912_ConvertPricingMarkupToProfitMargin.sql`.

`changedField` tạm thời nullable để tương thích client cũ. Với `PUT`, nếu không gửi thì backend suy luận từ field
khác dữ liệu đang lưu; khi không phân biệt được, `StandardSellingPrice` được ưu tiên làm giá trị chính. Client mới
phải gửi `changedField` rõ ràng. Response của `POST`/`PUT` trả lại toàn bộ giá đã được backend chuẩn hóa và FE phải
thay state đang hiển thị bằng response đó.

Khi approve, backend lấy lại material cost realtime lần cuối, giữ nguyên `StandardSellingPrice` President đã chốt,
tính lại `ProfitMarginRate`, ghi `MaterialCostSnapshot`/`CalculatedAt` rồi mới chuyển version sang `Approved`.
Tier hệ thống được dựng từ policy; tier thủ công đã lưu được giữ nguyên. FE không phải và không được tự tạo
template tier ngoài policy.

## 7. Quy tắc giá theo khối lượng của dòng sản phẩm


`PriceMode` không còn quyết định cách tính, kiểm tra gửi hay cách in báo giá. Field này vẫn được lưu/trả lại để
phục vụ mục đích khác ở tương lai. Create/replace bắt buộc FE gửi `priceTiers` với ít nhất một tier active;
backend lưu đúng các tier Sale nhập sau khi kiểm tra khoảng khối lượng. Giá chuẩn và tổng tiền của line độc lập
với tier gửi khách.

Refresh price nhận `quotationLineId + productPricingVersionId`, sau đó cũng sao chép snapshot từ backend.
Đổi currency bị từ chối khi báo giá đã có snapshot để tránh trộn hai loại tiền tệ.

`mark-sent` nhận Draft/PendingApproval/Approved và yêu cầu giá chuẩn Approved còn hiệu lực cho mọi sản phẩm.
Line không bắt buộc liên kết trực tiếp ProductPricingVersionId; backend chọn giá chuẩn hợp lệ để đối chiếu.
Mọi line phải có tier active giá không âm; thấp hơn chuẩn phải chờ BGĐ theo mục 12. PDF từ chối line active thiếu tier.

Mỗi line có từ 1 đến 100 price tiers. Backend vẫn yêu cầu đúng một tier khớp với `quantity` để bảo đảm bảng giá
không bị hở hoặc mâu thuẫn, nhưng tier khớp không được snapshot vào `QuotationLine.UnitPrice` và không dùng tính
`LineTotal`.

Quy tắc price tier:

- Label bắt buộc, tối đa 50 ký tự.
- Min/max không âm.
- `sortOrder` không âm và không trùng.
- Các khoảng không được chồng lấn.
- Phải có đúng một khoảng khớp quantity.
- Hai khoảng chung biên không được cùng bao gồm điểm biên đó.

## 7. Quy tắc tính tiền

### Dòng sản phẩm

```text
gross = quantity * unitPrice
lineDiscount = gross * discountPercent / 100
lineTotal = gross - lineDiscount
```

`lineTotal` chưa bao gồm VAT.

### Toàn báo giá

```text
subTotal = tổng gross của các dòng
discountAmount = tổng chiết khấu các dòng
taxableAmount = max(0, subTotal - discountAmount)
taxAmount = taxableAmount * taxPercent / 100
totalAmount = taxableAmount + taxAmount
```

VAT chỉ nằm ở header `Quotation.TaxPercent`, không nằm trên từng line.

Các totals được làm tròn 6 chữ số thập phân theo schema hiện tại.

## 8. Snapshot nghĩa là gì?

Báo giá phải giữ đúng dữ liệu tại thời điểm lập/gửi.

Vì vậy:

- Line lưu snapshot mã, tên, đơn vị và giá sản phẩm.
- Price tiers được lưu riêng trên Quotation.
- Giá NVL hoặc Formula thay đổi sau này không tự sửa báo giá cũ.
- Muốn đổi giá báo giá Draft phải gọi `refresh-prices` rõ ràng.
- Báo giá đã `Sent` không được tự thay giá.

Giới hạn hiện tại: `QuotationLine` chưa snapshot `FormulaId` và `FormulaExternalId`; endpoint pricing options chủ yếu cung cấp dữ liệu để FE tham khảo và chọn giá.

## 9. Bảo mật và multi-tenant

Toàn controller có `[Authorize]`.

Mọi handler user-facing phải:

- Lọc theo company hiện tại.
- Áp dụng `CustomerVisibilityService`.
- Chống truy cập báo giá của customer ngoài scope dù biết `quotationId`.
- Kiểm tra product active và cùng company.
- Kiểm tra contact thuộc đúng customer.
- Kiểm tra Sample Request cùng company/customer/product.

Backend tự lấy từ current user:

- `CompanyId`.
- `SaleEmployeeId`.
- `CreatedBy`, `UpdatedBy`.

FE không được gửi hoặc thay đổi các field này.

## 10. Kiểu response hiện tại

Các endpoint hiện chưa hoàn toàn đồng nhất:

- `POST /quotations`: `201 Created`, body là `OperationResult<QuotationCreateResultDto>`.
- `PATCH /quotations/{id}`: `200 OK`, body là `QuotationTotalsDto`.
- `PUT /lines`: `200 OK`, body là `OperationResult<QuotationTotalsDto>`.
- `POST /refresh-prices`: `200 OK`, body là `OperationResult<QuotationTotalsDto>`.
- `POST /mark-sent`: `204 No Content`.
- `GET /quotations/{id}/pdf`: raw `application/pdf`.
- Các GET thành công: body là `result.Data`.
- `QuotationTotalsDto` của mutation thành công có `updatedDate` mới để FE gửi lại ở `expectedUpdatedDate` cho lần lưu tiếp theo.

FE cần normalize đúng từng response; không giả định mọi endpoint đều có cùng wrapper.

## 11. Bảng dữ liệu chính

- `Customer.Quotations`.
- `Customer.QuotationLines`.
- `Customer.QuotationLinePriceTiers`.
- `Customer.QuotationStatusHistories`.

## 12. Xác nhận gửi báo giá và giá thấp hơn chuẩn

BGĐ có thể [từ chối gửi với lý do](SEND_REJECTION.md): trạng thái riêng 100, Sale chỉnh giá/gửi lại,
PDF khóa đến khi Sent. Giữ nguyên giá khách và snapshot yêu cầu cũ; không dùng trạng thái khách từ chối (60).

Sau khi duyệt giá chuẩn, báo giá đang chờ xác nhận (90) có thể được worker tự đánh dấu Đã gửi nếu
tất cả giá khách không thấp hơn chuẩn hiện hành và yêu cầu thương mại còn nguyên.
Xem [điều kiện, snapshot, retry và thông báo](AUTO_SEND_AFTER_PRICING_APPROVAL.md).

`POST /api/v1/crm/quotations/{quotationId}/mark-sent` giữ response thành công `204 No Content`.
FE tải lại quotation/thread sau mutation để biết trạng thái cuối cùng.

```json
{
  "expectedUpdatedDate": "2026-10-17T10:00:00.123456",
  "interactionType": "Quotation",
  "note": "Khách hàng chiến lược, đề nghị áp dụng giá ưu đãi"
}
```

`interactionType` chỉ nhận `Quotation` (mặc định). `note` là lý do từ DTO, tối đa 4000 ký tự sau trim;
chỉ bắt buộc khi có giá khách thấp hơn chuẩn. Không lưu lý do vào Quotation, line hoặc status history;
lý do chỉ nằm trong `InternalMessage.Body`. Note trên header/line đã có không bị thay đổi.

Backend dùng helper `QuotationSendPriceComparison`, tách biệt với `pricing-comparison` realtime của Sale.
Chọn ProductPricingVersion active, Approved, cùng company/product và currency VND, còn hiệu lực tại lúc mark-sent;
quy đổi giá chuẩn sang tiền tệ báo giá bằng tỷ giá snapshot trước khi so sánh với giá khách.
ưu tiên ngày duyệt gần nhất, rồi version lớn nhất. Ngày duyệt fallback UpdatedDate/CreatedDate theo rule hiện có.
Hiệu lực: `approvedAt <= now < approvedAt + ApprovedPricingReviewAfterDays`; cấu hình <= 0 bỏ hạn cuối.
Thiếu giá chuẩn còn hiệu lực, không có tier active, giá/khoảng chuẩn không hợp lệ hoặc các tier chuẩn
chồng lấn tại phần đối chiếu thì trả lỗi và không tạo yêu cầu. Khoảng hở/ngoài bảng dùng fallback bên dưới.

So `CustomerUnitPrice = UnitPrice + CommissionAmount` theo toàn bộ khoảng khối lượng active, kể cả
MinInclusive/MaxInclusive, từng điểm biên và khoảng không có cận trên. Không ghép bằng label/sortOrder và không
làm tròn khối lượng hoặc mặc định bước 25 kg. Chuẩn 300–600 và khách 350–600 dùng phần giao 350–600.

- Nếu khoảng khách có phần giao dài dương với một hoặc nhiều tier chuẩn: chọn tier có phần giao dài nhất;
  bằng nhau lấy giá cao hơn. Khoảng giao không có cận được xem là vô hạn. Dùng giá tier được chọn cho toàn
  tier khách (`comparisonBasis=ApprovedTier`), kể cả điểm chạm biên hoặc phần hở còn lại trong tier khách đó.
- Nếu không có phần giao dài dương: xét từng điểm biên/phần hở/ngoài bảng theo các quy tắc sau.
- Điểm được đúng một tier chuẩn bao phủ: dùng `ProductPricingTier.UnitPrice` của tier đó.
- Phần hở giữa hai mốc chuẩn: dùng giá cao hơn của hai mốc liền kề (`AdjacentTierFallback`).
- Phần vượt mốc cuối: dùng giá của tier chuẩn active có cận trên lớn nhất theo khối lượng
  (`LastApprovedTierFallback`), không dùng giá cao nhất toàn bảng và không dựa vào sortOrder.
  Nếu nhiều tier có cùng cận cuối thì lấy giá cao hơn, giống FE. Điểm biên vẫn xét inclusive/exclusive;
  nếu điểm cuối không được tier nào bao phủ thì áp dụng fallback mốc cuối.
- Phần trước toàn bộ bảng: giữ giá cao nhất trong tất cả tier chuẩn active của phiên bản được chọn
  (`HighestApprovedTierFallback`).
- Khi không có phần giao dài dương, mức tham chiếu là giá cao nhất trong các phần fallback/điểm biên.
  Chỉ giá khách thấp hơn mức tham chiếu mới cần lý do và BGĐ xác nhận. Giá bằng/cao hơn được gửi trực tiếp
  nếu các điều kiện khác hợp lệ. Giá khách luôn gồm hoa hồng; BE làm tròn từng khoản đến 6 chữ số trước khi cộng.

Ví dụ chuẩn 1025–3000 = 29800, 3025–6000 = 29400, 6025–10000 = 29000:
khách 3000–4000 dùng 29400 (phần giao dài nhất), khoảng hở 6000–6025 dùng 29400,
khách 10025–20000 hoặc >=20000 dùng 29000; khách >=7000 cũng dùng 29000 theo rule phần giao dài nhất.
Giá ngoài bảng 29500 được gửi trực tiếp nếu không có line khác thấp hơn, vì cao hơn giá mốc cuối 29000.
Với chuẩn 30200/29800/29400 tương ứng các khoảng trên, khách >=20000 giá 29000 thấp hơn 400 (1,3605%).
Fallback chỉ là căn cứ kiểm soát gửi: không tạo/sửa tier chuẩn, không đổi ProductPricingVersion hoặc giá khách.

Chênh lệch = giá khách - mức đối chiếu; phần trăm = chênh lệch / mức đối chiếu * 100,
làm tròn 4 chữ số AwayFromZero. Mức đối chiếu 0 cho phần trăm null (không xác định); không coi thiếu giá là 0.

- Không có giá thấp hơn: chuyển Sent, ghi SentDate/history, tạo CustomerInteraction và reference,
  action message trong conversation báo giá, publish QuotationSent như luồng cũ.
- Có giá thấp hơn: chuyển `PendingSendConfirmation = 90`, chưa ghi SentDate/interaction đã gửi.
  Tạo action message khẩn trong đúng conversation RelatedType=Quotation/RelatedId=quotationId hiện có;
  Body chứa lý do và đối chiếu. PayloadJson lưu snapshot giá/khoảng/version/ngày duyệt tại thời điểm yêu cầu,
  không lưu lý do. Publish `QuotationSendConfirmationRequested = 56`, topicCode
  `crm.quotation.send_confirmation.requested`, category quotation, event group approval, severity Warning.
  Target là President active cùng công ty; NotificationService vẫn áp dụng cơ chế Developer theo dõi hiện có,
  Developer có capability xác nhận nhưng vẫn chịu scope/token/validation. Không có BGĐ active thì fail, không tạo yêu cầu.
- Gọi lại khi đang chờ hoặc Sent không tạo thêm yêu cầu/tin nhắn/interaction. ExpectedUpdatedDate sai vẫn trả
  xung đột theo contract hiện có. Đọc notification không xác nhận yêu cầu và không bỏ cờ khẩn của tin nhắn.

Khi chờ xác nhận gửi, full line replacement/refresh/request/withdraw và PATCH header riêng vẫn bị khóa.
PUT save hoặc PUT customer-price-tiers được phép sửa giá khách theo luồng thay yêu cầu ở mục 12.0.1; save cũng
cho sửa header trong whitelist hiện hành; dữ liệu thương mại đổi phải thay/vô hiệu hóa yêu cầu cũ.
Lưu lại không đổi dữ liệu thương mại giữ nguyên yêu cầu/token, không đối chiếu lại vì chuẩn đổi.
Pricing approval reconciliation chỉ cập nhật PendingApproval; expiry chỉ xử lý Approved; đồng bộ snapshot chỉ Draft.
Yêu cầu đang chờ giữ bản đối chiếu ban đầu. BGĐ xác nhận giá khách và điều kiện thương mại đã đề nghị;
không chạy lại helper trên chuẩn hiện tại. Chuẩn thay version/giá/hạn hoặc comparison rule mới không tự chặn.
BE kiểm tra fingerprint thương mại mới hoặc token legacy cùng identity/pending/quyền/concurrency.
Chi tiết tương thích yêu cầu cũ và mã lỗi: [CONFIRM_SENT_API.md](CONFIRM_SENT_API.md).

### Metadata đối chiếu và hiệu lực cho FE

Quotation detail và pricing preview trả `approvedPricing.validFrom`, `validUntil`, `evaluatedAt`,
`isEffectiveForSending`, bên cạnh `productPricingVersionId`, `version`, `status`, `currency` và `priceTiers`.
`validUntil=null` nghĩa là cấu hình không đặt hạn cuối; mốc hết hạn là exclusive. Reader ưu tiên phiên bản
còn hiệu lực theo cùng thứ tự ngày duyệt/version/id của mark-sent; nếu không có thì vẫn trả bản lịch sử để
hiển thị với `isEffectiveForSending=false`. `hasApprovedPricingAvailable` chỉ nói có bản Approved, không chứng
minh còn hạn. FE kiểm tra currency tham chiếu là VND, quy đổi theo tỷ giá báo giá; backend kiểm tra hiệu lực lúc
mark-sent/yêu cầu mới hoặc đối chiếu lại sau sửa thương mại. Xác nhận đề nghị cũ không yêu cầu chuẩn hiện tại còn hạn.
Cờ hiệu lực không thay thế validation dữ liệu tier (giá âm, khoảng chồng lấn vẫn bị từ chối).

Message payload mới có `comparisonRuleVersion=3`, `pricingEvaluatedAt`; mỗi phần tử `comparison` thêm:
`customerPriceTierId`, `customerMinQuantity/customerMaxQuantity`, `customerMinInclusive/customerMaxInclusive`,
`referenceUnitPrice` (giá mốc giao dài nhất; không có giao dài dương thì cao nhất của các phần fallback), `referenceDifferenceAmount`, `isBelowReference`,
`currency`, `standardVersion`, `standardValidUntil`. `standardApprovedAt` là ngày hiệu lực đã resolve fallback.
Các field `minQuantity/maxQuantity/minInclusive/maxInclusive` vẫn mô tả đoạn đối chiếu, không thay bằng khoảng
khách gốc. Khi chọn được mốc giao dài nhất, `standardUnitPrice` của các đoạn dùng cùng giá mốc được chọn;
không có giao dài dương thì giữ giá đối chiếu từng điểm/phần fallback. `differenceAmount/differencePercent`
và `comparisonBasis` tương ứng với giá tham chiếu đó. FE dùng `referenceUnitPrice/isBelowReference` khi hiển thị quyết định cho toàn tier khách,
không dùng `standardSellingPrice` chung. Backend làm tròn từng unitPrice/commission và giá chuẩn đến 6 chữ số
AwayFromZero theo precision lưu trữ trước khi so; phần trăm vẫn 4 chữ số. Không làm tròn theo cách hiển thị VND.

Ví dụ bảng chuẩn trên: 3500–4000 → 29400; 3000–4000 → 29400; 3000–3025 → 29800;
6001–6024 → 29400; >10000 → 29800. Giá khách 500000 không cần duyệt giá thấp.

### 12.0.1. Sửa giá khách trước khi gửi, kể cả PendingSendConfirmation=90

`PUT /{quotationId}/save` và `PUT /{quotationId}/customer-price-tiers` cho phép sửa giá khách ở status 0/10/20/90.
Status Sent=30 và các trạng thái sau gửi vẫn không được sửa. Quyền CRM/current company/customer visibility giữ
nguyên, không cấp thêm role/capability. Tier builder vẫn kiểm tra giá/hoa hồng không âm, range và overlap,
sortOrder, tối thiểu một tier active. Có thể sửa UnitPrice, CommissionAmount, Min/MaxQuantity, inclusive flags,
IsActive và line Note; không nhận field status/company từ FE. `lines` thay toàn bộ dòng vẫn chỉ Draft.

Save ở status 0/10/20 giữ trạng thái hiện tại và không tự yêu cầu gửi; mark-sent vẫn đối chiếu và yêu cầu lý do
nếu cần như mục 12. Save ở status 90 xử lý toàn bộ form theo một transaction:

| Giá sau lưu ở status 90 | Status sau lưu | Yêu cầu cũ |
|---|---|---|
| Có bất kỳ phần khoảng thấp hơn mức đối chiếu | 90 PendingSendConfirmation | superseded; tạo yêu cầu mới với snapshot và lý do mới |
| Mọi giá bằng/cao hơn mức đối chiếu | 20 Approved | superseded; không còn yêu cầu duyệt giá thấp |
| Thiếu lý do khi vẫn thấp, dữ liệu không hợp lệ hoặc conflict | Không thay đổi | rollback; yêu cầu cũ còn nguyên |

Lưu không tự chuyển Sent và không ghi SentDate/tương tác đã gửi. Sau khi status=20, Sale gọi mark-sent riêng khi
thực sự xác nhận gửi. Giá chuẩn được kiểm tra lại bằng helper/fallback/hiệu lực hiện có, không dùng HasDifference realtime.

Request save ví dụ:

```json
{
  "expectedUpdatedDate": "2026-10-17T10:00:00.123456",
  "sendConfirmationNote": "Đề nghị mức chiết khấu mới theo khối lượng",
  "customerPriceLines": [
    {
      "quotationLineId": "<lineId>", "note": "Ghi chú dòng báo giá",
      "priceTiers": [
        { "quantityRangeLabel": "350-500 kg", "minQuantity": 350, "maxQuantity": 500,
          "minInclusive": true, "maxInclusive": true, "unitPrice": 75, "commissionAmount": 10,
          "sortOrder": 0, "isActive": true },
        { "quantityRangeLabel": "Không áp dụng", "minQuantity": 600, "maxQuantity": 700,
          "unitPrice": 1, "commissionAmount": 0, "sortOrder": 1, "isActive": false }
      ]
    }
  ]
}
```

Endpoint customer-price-tiers nhận cùng `sendConfirmationNote` ở top level, collection vẫn tên `lines`.
`sendConfirmationNote` chỉ bắt buộc khi lưu từ status 90 mà giá mới còn thấp hơn chuẩn; tối đa 4000 ký tự sau trim,
chỉ lưu trong Body tin nhắn yêu cầu mới. Không tự tái sử dụng lý do cũ; không ghi lý do vào header/line/history.
`customerPriceLines[].note` vẫn là ghi chú dòng bình thường, độc lập với lý do xác nhận. Mỗi lần save từ status 90
được xem là một bản cần đối chiếu mới, kể cả khi form echo dữ liệu cũ; nếu vẫn cần duyệt, phải gửi lý do mới.

Response 200 của hai endpoint bổ sung các field sau (các totals cũ vẫn giữ):

```json
{
  "status": 90,
  "requiresSendConfirmation": true,
  "sendConfirmationMessageId": "<newMessageId>",
  "updatedDate": "2026-10-17T10:00:00.123458",
  "subTotal": 100000,
  "totalAmount": 100000
}
```

Khi không cần duyệt nữa: status=20, requiresSendConfirmation=false, sendConfirmationMessageId=null.
Ở save từ 0/10/20, status giữ nguyên, requiresSendConfirmation=false, messageId=null. Field status của những
mutation totals khác chưa cung cấp metadata có thể null: FE tải detail, không diễn giải null thành Draft.
`updatedDate` là token persist mới, tăng theo độ chính xác microsecond kể cả khi clock trùng/lùi; FE giữ nguyên chuỗi.

Mọi request message cũ chuyển payload.status=superseded, isUrgent=false, thêm supersededAt/supersededBy;
Body/snapshot cũ giữ nguyên. Notification tương ứng chuyển Info và không còn khẩn; không xóa lịch sử.
Giá còn thấp tạo request/notification khẩn mới trong cùng conversation. Giá không còn thấp tạo system message và
notification QuotationMessageCreated để các client reload. Không tạo bảng/cột/migration.

Confirm-sent kiểm tra requestMessageId, pending state và token đúng snapshot. Dùng requestId cũ với token mới
vẫn bị từ chối, kể cả khi quotation đã Sent. GET messages chỉ trả canConfirmSent=true khi payload.pending và token
khớp quotation hiện tại. FE không được giữ nút duyệt của request superseded hoặc coi superseded là confirmed.

FE sau lưu phải thay token bằng response.updatedDate, reload quotation detail, messages và notification feed;
chuyển nút/readonly theo status mới. Status 90 vẫn cho sửa giá nhưng chỉ BGĐ có quyền xác nhận request mới.
Hiển thị lý do xác nhận riêng với ghi chú line/header. Nếu backend trả thiếu sendConfirmationNote, giữ draft và
retry bằng token ban đầu sau khi nhập lý do (lần lưu lỗi đã rollback). HTTP 409 phải reload/đối chiếu dữ liệu,
không tự ghi đè. Khi nhận QuotationSendConfirmationRequested hoặc QuotationMessageCreated, tải lại thread/detail.

### FE: hiển thị hành động và gọi xác nhận

GET messages của thread trả `canConfirmSent` theo permission người đang xem và trạng thái quotation hiện tại.
Không persist quyền người xem trong payload dùng chung. FE chỉ hiện nút khi canConfirmSent=true và payload.status=pending.
`payloadJson` vẫn là chuỗi JSON như contract tin nhắn hiện có, ví dụ sau khi parse:

```json
{
  "contentType": "QuotationSendConfirmation",
  "actionType": "quotation.confirm-sent",
  "quotationId": "<quotationId>",
  "requestMessageId": "<messageId>",
  "conversationId": "<conversationId>",
  "status": "pending",
  "isUrgent": true,
  "expectedUpdatedDate": "2026-10-17T10:00:00.123456",
  "confirmedBy": null,
  "confirmedAt": null,
  "comparison": [
    {
      "quotationLineId": "<lineId>", "productCode": "P1",
      "standardPricingVersionId": "<versionId>", "standardApprovedAt": "2026-10-16T09:00:00",
      "minQuantity": 350, "maxQuantity": 600, "minInclusive": true, "maxInclusive": true,
      "standardUnitPrice": 100, "customerUnitPrice": 90, "differenceAmount": -10, "differencePercent": -10,
      "comparisonBasis": "ApprovedTier"
    }
  ]
}
```

Min/max là phần khoảng khách được đối chiếu (phần giao, phần hở hoặc phần ngoài bảng); max=null là không có cận trên.
`standardUnitPrice` là mức đối chiếu từ quy tắc trên; FE dùng `comparisonBasis` để phân biệt giá thuộc tier đã duyệt
và giá tham chiếu fallback, không gọi phần ngoài bảng là tier đã được BGĐ duyệt. Payload cũ thiếu field này được
hiểu là ApprovedTier khi hiển thị lịch sử. Rule hiện hành là `comparisonRuleVersion = 3`.
Phiên bản chuẩn hoặc comparison rule mới không tự hủy yêu cầu duyệt mức giá khách. Yêu cầu version 0/1/2
vẫn có thể xác nhận nếu còn pending hiện hành và dữ liệu thương mại không đổi; không dựng lại snapshot cũ.
Chi tiết dấu thương mại, legacy token và mã lỗi: [Confirm-sent contract](CONFIRM_SENT_API.md).
Tất cả giá cùng tiền tệ quotation, không kèm cost/margin.
Body của yêu cầu mới giải thích căn cứ fallback bằng tiếng Việt; FE hiện có vẫn đọc được body mà không cần đổi API.

`POST /api/v1/crm/quotations/{quotationId}/confirm-sent`:

```json
{
  "requestMessageId": "<messageId của yêu cầu đang chờ>",
  "expectedUpdatedDate": "2026-10-17T10:00:00.123456"
}
```

Capability riêng `crm.quotation.send.confirm` cho President và Developer; Sale/Leader/anonymous không được duyệt.
Developer có capability này kể cả token explicit thiếu claim; vẫn giữ scope/token/validation nghiệp vụ.
Endpoint giữ Authorize, company/customer visibility, kiểm tra message đúng conversation/quotation, pending,
và token khớp bản đang chờ. Thành công 204: chuyển Sent, ghi ngày/người xác nhận vào history/payload,
tạo tương tác gửi và QuotationSent; yêu cầu chuyển confirmed, IsUrgent=false. Notification yêu cầu được cập nhật
confirmed/Success, không xóa tin nhắn/lịch sử. FE tải lại thread/detail sau khi xác nhận hoặc nhận notification mới.
Tin nhắn xác nhận không được sửa/xóa bằng API tin nhắn thông thường để không thay lý do hoặc làm kẹt yêu cầu.
Toàn bộ quotation/message/notification/outbox trong một transaction; lỗi rollback, không lưu trạng thái dở dang.

Không thêm schema/migration và không gửi email/PDF ra ngoài. Baseline seed/rollback permission hiện có được bổ sung
claim mới; chưa chạy SQL lên database. Môi trường dùng token explicit phải cấp claim rồi login/refresh token;
President với token explicit thiếu claim vẫn bị từ chối. Token cũ không explicit dùng fallback role tập trung.

## 12.1. Yêu cầu báo giá nội bộ

`POST /api/v1/crm/quotations/{quotationId}/request` nhận:

```json
{
  "message": "Vui lòng kiểm tra và cung cấp giá cho báo giá này."
}
```

Nội dung yêu cầu (`message`) là bắt buộc và dài tối đa 5.000 ký tự sau khi bỏ khoảng trắng ở hai đầu.
Hội thoại và lịch sử báo giá lưu toàn bộ nội dung. Thông báo hiển thị tối đa 2.000 ký tự, tính cả tên người gửi và tên khách hàng.

Endpoint chỉ áp dụng cho báo giá `Draft` mà người gọi được phép xem. Mỗi lần gọi tạo một action message mới và
publish notification `QuotationRequested`; endpoint không đổi trạng thái báo giá và không gửi email ra ngoài.
`isUrgent` mặc định là `true` khi FE không gửi field này: message được đánh dấu gấp và notification có severity
`Warning`. FE vẫn có thể gửi rõ `"isUrgent": false` để tạo yêu cầu thường với severity `Info`.

Yêu cầu nội bộ được phép gửi khi một hoặc nhiều line chưa có giá. Báo giá vẫn giữ trạng thái `Draft` để quản lý
bổ sung giá và Sale tiếp tục chỉnh sửa.

Backend tìm hoặc tạo conversation theo đúng khóa:

```text
CompanyId = current company
RelatedType = Quotation
RelatedId = quotationId
```

Vì vậy các lần yêu cầu tiếp theo của cùng báo giá đều nằm trong một conversation, nhưng có `messageId` và
`notificationId` mới. Người nhận gồm leader active của sale group chứa `quotation.SaleEmployeeId` cùng
President/Developer active trong công ty, loại người thao tác hiện tại.

Khi Notification Hub đọc InternalMail conversation có `RelatedType = Quotation`, cả API list và detail trả
`quotationInfo` gồm `quotationCode`, mã/tên khách hàng và `saleEmployeeId`/`saleName` lấy từ
`Quotation.SaleEmployee`. FE dùng object này để hiển thị đồng bộ sidebar/header, không suy Sale từ người gửi
message cuối. Ô tìm kiếm inbox cũng tìm không phân biệt hoa/thường theo mã/tên khách hàng và tên Sale của báo giá,
trong company hiện tại và chỉ với báo giá active.

Response trả `quotationId`, `conversationId`, `messageId`, `notificationId`, `requestedAt`. FE dùng
`conversationId` và `messageId` để mở đúng cuộc trao đổi và đúng vị trí message.

Payload message không chứa route của FE. Thay vào đó payload chứa action nghiệp vụ:

```json
{
  "action": {
    "code": "Quotation.OpenPricingOptions",
    "parameters": {
      "quotationId": "quotation-guid",
      "quotationExternalId": "BBG260700001"
    }
  }
}
```

FE ánh xạ `action.code` sang route phù hợp với từng client. Web gọi
`GET /api/v1/crm/quotations/{quotationId}/pricing-workspace` để lấy toàn bộ dữ liệu màn hình định giá trong một
request. `Notification.Link` để trống; backend không phụ thuộc cấu trúc route của FE.

Khi một `ProductPricingVersion` được approve, backend publish `QuotationPricingApproved` riêng cho từng báo giá
`Draft` active cùng company, currency và có line thuộc sản phẩm vừa duyệt. Người nhận là Sale phụ trách báo giá,
phải active, cùng company và khác người duyệt. Notification không tạo InternalMail message mới và không tự áp dụng
giá; payload chỉ chứa quotation/product/version cùng `action.code = Quotation.Open` để Sale mở báo giá rồi chủ động
gọi `refresh-prices`. Nếu báo giá đã có InternalMail conversation active theo khóa `CompanyId + RelatedType=Quotation
+ RelatedId=quotationId`, notification được gắn `conversationId` của thread đó để Notification Hub gom chung. Nếu
chưa có thread, backend không tạo conversation hoặc message chỉ để phát notification; notification vẫn hiển thị độc lập.

## 13. Quy tắc notification và InternalMail cho báo giá

Mọi notification, trao đổi nội bộ hoặc sự kiện nghiệp vụ liên quan trực tiếp đến một báo giá phải đi theo cùng một contract để FE gom về mục **Báo giá** trong Notification Hub.

Sự kiện Formula được Lab xác nhận và có giá tham khảo dùng topic `SampleRequestReferencePriceAvailable`
(`plm.sample_request.reference_price.available`, category `sample_request`, event group `quotation`) để xuất hiện
trong mục **Báo giá** của nhóm Sample Request. Sự kiện này vẫn dùng aggregate và conversation của Sample Request vì tại thời điểm phát có thể chưa có
Quotation; link mở màn hình tra cứu giá sản phẩm theo mã màu. Topic cũ `SampleRequestFormulaApproved` được giữ nguyên
mapping lịch sử và không còn được publish cho sự kiện mới.

### 13.1. Category code, event group và topicCode

- Tất cả notification của báo giá phải có `categoryCode = quotation`.
- Mỗi topic phải có `eventGroupCode` đúng mục đích, ví dụ `request`, `status`, `message`.
- `TopicNotifications` là enum legacy/backend có thể đang lưu dạng số trong database. Khi cần topic mới, chỉ append ở cuối enum với explicit numeric value kế tiếp; không chèn vào giữa, không đổi số, không xóa và không rename topic cũ.
- Mỗi sự kiện nghiệp vụ riêng phải có topic riêng. Không dùng topic chung chung như `*.updated` nếu event có nghĩa rõ như requested, sent, completed, approved, rejected hoặc message created.
- Mọi mapping topic sang `topicCode`, `categoryCode`, `eventGroupCode` và `aggregateType` phải nằm trong `HRM.Domain/Enums/Notifications/NotificationTopicCatalog.cs`; không tạo switch mapping riêng trong handler/service.
- `topicCode` của báo giá dùng namespace `crm.quotation...`, ví dụ:
  - `crm.quotation.sent`
  - `crm.quotation.requested`
  - `crm.quotation.completed`
  - `crm.quotation.approved`
  - `crm.quotation.rejected`
  - `crm.quotation.message.created`

Khi tạo topic báo giá mới, checklist bắt buộc:

1. Kiểm tra số lớn nhất hiện có trong `HRM.Domain/Enums/Notifications/TopicNotifications.cs`.
2. Append enum mới ở cuối với explicit numeric value kế tiếp.
3. Thêm definition vào `NotificationTopicCatalog` với `categoryCode = quotation`, event group phù hợp và `aggregateType = Quotation`.
4. Publish qua `INotificationService.PublishAsync`, không gọi SignalR/Web Push trực tiếp.
5. Set `AggregateId`, `AggregateCode`, `ConversationId`, `MessageId` trên `PublishNotificationRequest` khi có.
6. Cập nhật README này và `HRM.Application/Features/Notifications/README.md` nếu đổi topic/payload/recipient rule.
7. Build và kiểm tra API feed/detail/unread-summary trả đúng các presentation code và context.

Topic yêu cầu báo giá hiện đã được sử dụng:

```csharp
QuotationRequested = 36
```

Ví dụ topic có thể append trong tương lai:

```csharp
QuotationCompleted = 37,
QuotationApproved = 38,
QuotationRejected = 39
```

Ví dụ catalog:

```csharp
TopicNotifications.QuotationCompleted =>
    Quotation("crm.quotation.completed"),
```

### 13.2. Payload tối thiểu

Payload notification của báo giá chỉ là metadata để FE điều hướng/gom thread, không phải nguồn dữ liệu nghiệp vụ chính.

Payload nên dùng camelCase và chứa tối thiểu:

```json
{
  "contentType": "QuotationCompleted",
  "relatedType": "Quotation",
  "relatedId": "quotation-guid",
  "relatedExternalId": "BBG260700001",
  "conversationId": "conversation-guid",
  "messageId": "message-guid",
  "isUrgent": false
}
```

Quy tắc:

- `relatedType` phải là `Quotation` cho mọi event thuộc báo giá.
- `relatedId` là `QuotationId`.
- `relatedExternalId` là mã báo giá như `BBG260700001`.
- Nếu notification đại diện cho một InternalMail thread hoặc message, payload phải có `conversationId` và `messageId` để FE gom feed với conversation thành một dòng.
- Không đưa dữ liệu nhạy cảm, token, cookie, secret, thông tin cross-company hoặc toàn bộ nội dung báo giá vào payload.
- FE muốn xem chi tiết báo giá phải gọi API báo giá/detail đúng quyền; không đọc dữ liệu nghiệp vụ chính từ payload.

### 13.3. Conversation báo giá

Mọi trao đổi gắn với một báo giá phải dùng hoặc tái sử dụng một `InternalConversation` active có:

```text
RelatedType = Quotation
RelatedId = quotationId
RelatedExternalId = quotationExternalId
```

Tiêu đề conversation được đồng bộ theo các mã sản phẩm snapshot đang có trên báo giá:

```text
Báo giá BBG260800001 - TP4909
Báo giá BBG260800001 - TP4909, LL5911
Báo giá BBG260800001 - TP4909, LL5911, WT31004, TL31255
```

Backend ghi đầy đủ các mã theo `SortOrder` và loại mã trùng không phân biệt hoa thường. Việc rút gọn
tiêu đề để hiển thị, ví dụ chỉ hiện một số mã rồi thêm `+N`, thuộc trách nhiệm của FE và không làm thay đổi
subject đang lưu. Khi `PUT /quotations/{quotationId}/lines` thay danh sách dòng, backend chỉ đồng bộ
`InternalConversation.Subject` nếu conversation đã tồn tại; không tự tạo conversation, không sửa body message,
notification hoặc payload lịch sử. Khi `/request` hoặc `/mark-sent` tạo hay tái sử dụng conversation, subject
cũng được dựng lại từ snapshot line hiện tại.

Khi Lab đổi `Product.ColourCode` qua PATCH Sample Request, backend tự đồng bộ mã mới vào
`ProductExternalIdSnapshot` của mọi line thuộc báo giá `Draft` đang tham chiếu sản phẩm đó và dựng lại subject
conversation. Báo giá được cập nhật `UpdatedDate` để FE đang giữ dữ liệu cũ phải tải lại trước khi ghi tiếp.
Báo giá không còn ở `Draft`, body message, message reference, notification và payload lịch sử không bị thay đổi.

FE ở Notification Hub mục Báo giá sẽ lấy dữ liệu từ hai nguồn:

```http
GET /api/v1/notifications/feed?categoryCode=quotation
GET /api/v1/internal-mail/conversations?relatedType=Quotation&archived=false
```

Sau đó FE gom theo `conversationId` nếu payload notification có trường này. Vì vậy mọi event báo giá có trao đổi thread nên đi qua cùng conversation báo giá, không tạo conversation rời rạc nếu cùng một `quotationId`.

### 13.4. Publish notification từ nghiệp vụ báo giá

FE không được gọi API notification để tự tạo thông báo báo giá. Notification phải là side effect của command nghiệp vụ trong backend, ví dụ:

- `mark-sent`: tái sử dụng conversation báo giá, tạo action message; giá thấp hơn chuẩn publish
  `QuotationSendConfirmationRequested`, còn lại publish `QuotationSent` theo mục 12.
- Yêu cầu báo giá: command nghiệp vụ tạo request/message, publish `QuotationRequested`.
- Hoàn thành báo giá: command nghiệp vụ cập nhật trạng thái hoặc message, publish `QuotationCompleted`.
- Duyệt/từ chối báo giá: command nghiệp vụ cập nhật trạng thái hoặc message, publish `QuotationApproved`/`QuotationRejected`.
- Reply trong conversation báo giá: API InternalMail publish `QuotationMessageCreated`.

Recipient phải được resolve trong backend theo rule nghiệp vụ của từng action, ví dụ leader của sale group, President/Developer,
Lab/Sale/participant liên quan. Không lấy danh sách recipient tùy ý từ FE nếu rule cần kiểm soát quyền.

Với báo giá, không dùng role `Leader` global để gửi thông báo vì role này có thể thuộc nhiều phòng ban. Khi cần gửi cho leader sale,
dùng `ISaleGroupRecipientResolver`:

- Leader sale = employee active có `MemberInGroup.IsAdmin = true` trong group sale `CMR` hoặc `CMR.*`.
- Group sale liên quan được lấy từ `quotation.SaleEmployeeId`.
- `President` và `Developer` vẫn là recipient global cùng công ty nếu action cần báo cho cấp quản lý toàn hệ thống.
- Người thao tác hiện tại phải được loại khỏi danh sách nhận notification.

`QuotationSent` và `QuotationRequested` hiện resolve recipient theo rule:

```text
sale group leaders của quotation.SaleEmployeeId
+ President/Developer active cùng company
- sender employee
```

### 13.5. Quy tắc gom hiển thị trên FE

Để tất cả nội dung thuộc một báo giá nằm trong mục Báo giá:

- `categoryCode` backend trả về phải là `quotation`.
- `topicCode` bắt đầu bằng `crm.quotation`.
- Conversation phải có `RelatedType = Quotation`.
- Payload notification có `relatedType = Quotation`.
- Nếu có conversation, payload có `conversationId` để FE gom Notification và InternalMail thành một dòng.

Nếu một notification thuộc báo giá bị hiển thị ở mục khác, kiểm tra theo thứ tự:

1. Topic đó đã có mapping trong `NotificationTopicCatalog` chưa.
2. Mapping có `categoryCode = quotation` và đúng `eventGroupCode` chưa.
3. Handler có publish đúng `TopicNotifications.<QuotationEvent>` chưa.
4. Payload có `relatedType = Quotation`, `relatedId`, `relatedExternalId`, `conversationId` chưa.
5. Conversation có `RelatedType = Quotation` và `RelatedId = quotationId` chưa.

## 14. Contract đọc giá thống nhất

Các API Workbench list/drawer, Quotation Pricing Workspace, Product Pricing Options,
`GET /products/{productId}/pricing`, pricing comparison và PLM Formula detail dùng cùng
`FormulaPricingEngine` và cùng canonical source result. Mapper chỉ map response, không gọi calculator.

Mọi request realtime phải truyền currency. Resolver lấy policy `Published`, active, đúng
`companyId + Product.FormulaPricingProfile + currency` và đã tới `EffectiveFrom`; không suy profile từ
mã sản phẩm/`Additive`, không fallback `VND`, policy hoặc tier hard-code. Cùng product/source/currency sẽ trả
cùng standard selling price và suggested tiers ở list, drawer, workspace và PLM.

Khi không resolve được policy, source trả `pricing = null` và `pricingStatus = PricingPolicyMissing`.
Khi thiếu giá material, source trả `pricing = null` và `pricingStatus = MaterialPriceMissing`.
Policy id/version được trả cùng kết quả để client biết chính xác cấu hình đã dùng.

Visibility theo capability từ `IPricingVisibilityService`:

- Sale chỉ thấy product đã có Sample Request hoặc Quotation active thuộc customer trong `CustomerVisibilityService`
  của họ (khách được phân công/claim, hoặc thuộc group do họ dẫn), đồng thời phải có `ProductPricingVersion`
  trạng thái `Approved` với `StandardSellingPrice > 0`. Product chưa duyệt, chỉ có Draft hoặc chỉ có giá realtime
  không xuất hiện trong Product Pricing Workbench. Sale nhận metadata nguồn, standard selling price, tiers và
  `relatedCustomers`; khi đồng thời tồn tại Draft và Approved, response của Sale chỉ lấy version Approved, không
  dùng Draft/realtime làm giá fallback. Mỗi related customer chỉ gồm
  mã/tên khách hàng, số chứng từ liên quan và ngày liên quan gần nhất; `healthSummary` luôn là `null`.
- President/Developer thấy toàn bộ product active cùng company và nhận thêm `healthSummary`, material completeness,
  cost, margin, material/supplier details và history.
- Quotation Pricing Workspace và Pricing Queue yêu cầu capability `pricing.manage`; mặc định President/Developer/ACCUser
  có quyền này.
- Quotation detail giữ nguyên snapshot nếu đã có; line chưa có snapshot được bổ sung tier gợi ý realtime chỉ để
  hiển thị/nhập liệu với `isSnapshot = false`. PDF tiếp tục chỉ đọc snapshot đã lưu.

## 15. Snapshot bất biến và loại bỏ pricing legacy

- Create/replace/refresh chỉ áp dụng `ProductPricingVersion` active, `Approved`, đúng
  company/product và currency VND; quy đổi theo tỷ giá báo giá rồi clone tiers vào `QuotationLinePriceTiers`.
- Quotation detail không cập nhật lại snapshot cũ. Chỉ khi line chưa có tier, response mới kèm tier hệ thống
  `isSnapshot = false` để Sale nhập liệu; thao tác GET không ghi database. Nội dung `mark-sent` và PDF chỉ đọc snapshot.
- Publish policy hoặc approve ProductPricingVersion mới không cập nhật Quotation đã có
  snapshot. Muốn đổi giá phải refresh rõ ràng khi Quotation còn `Draft`.
- `FormulaPricingEngine` là nơi duy nhất tính giá; calculator thuần chỉ nhận policy definition
  lấy từ DB. Workbench, workspace, resolver và options không giữ luật tính riêng.
- Currency là input bắt buộc của policy, pricing version và API realtime; backend không tự
  suy currency của giá chuẩn từ tiền tệ báo giá. Luồng báo giá truyền VND khi resolve nguồn chuẩn,
  giữ currency báo giá để tra lịch sử khách hàng và quy đổi snapshot/giá đối chiếu.
- `PATCH /api/v1/plm/formulas/{formulaId}/pricing` đã deprecated và trả `410 Gone` với mã
  `PatchFormulaPricingDeprecated`. Flow ghi chính là ProductPricingVersion.
- `Formula.TotalPrice`, `Formula.ProductionPrice`, `Formula.PresidentPrice` và các field legacy
  vẫn được giữ để đọc dữ liệu lịch sử; không bị xóa và không còn là nguồn/fallback cho giá mới.
- Repo không thêm migration trong phase này.

### Tổ chức source pricing

Pricing Policy tuân theo một use case mỗi folder và một type chính mỗi file:

```text
Commands/
  CreateFormulaPricingPolicy/
    CreateFormulaPricingPolicyCommand.cs
    CreateFormulaPricingPolicyCommandHandler.cs
  UpdateFormulaPricingPolicy/
    UpdateFormulaPricingPolicyCommand.cs
    UpdateFormulaPricingPolicyCommandHandler.cs
  PublishFormulaPricingPolicy/
    PublishFormulaPricingPolicyCommand.cs
    PublishFormulaPricingPolicyCommandHandler.cs
Queries/
  GetFormulaPricingPolicies/
    GetFormulaPricingPoliciesQuery.cs
    GetFormulaPricingPoliciesQueryHandler.cs
  PreviewFormulaPricingPolicy/
    PreviewFormulaPricingPolicyQuery.cs
    PreviewFormulaPricingPolicyQueryHandler.cs
```

Các request/response của Pricing Policy và ProductPricingVersion cũng được tách thành file
theo đúng tên type trong `Dtos/`; không gom command, handler hoặc nhiều DTO pricing vào một file chung.

## Xóa mềm báo giá nháp

`DELETE /api/v1/crm/quotations/{quotationId}?expectedUpdatedDate=<token>` trả `204 No Content` khi thành công.
Token bắt buộc là nguyên chuỗi `updatedDate` của GET detail; riêng dữ liệu cũ chưa cập nhật (`updatedDate=null`),
dùng nguyên chuỗi `createdDate`. Không dùng thời gian máy hoặc tự đổi timezone.

- Chỉ `Draft=0` chưa có `SentDate`. PendingApproval/Approved cần thu hồi yêu cầu định giá trước;
  PendingSendConfirmation cần thu hồi xác nhận gửi trước. Báo giá đã gửi hoặc sau gửi không được xóa.
- `[Authorize]`, current company và customer visibility áp dụng giống mutation sửa báo giá:
  Sale trong scope khách hàng của mình, leader trong scope nhóm, full-view trong company hiện tại.
  Developer vẫn phải qua company/scope và điều kiện trạng thái; FE không cấp thêm quyền cho API.
- Chỉ đặt `Quotation.IsActive=false`, ghi `UpdatedBy/UpdatedDate`; giữ status, dòng/tier giá khách,
  snapshot, terms, status history và hội thoại. Không xóa/đổi bảng giá chuẩn và không phát yêu cầu định giá mới.
  List/detail hiện hành loại báo giá inactive; hội thoại lịch sử được giữ, mở báo giá đã xóa không còn trả detail.
- Khóa mutation theo quotation, transaction và EF concurrency token bảo vệ đua với sửa/gửi/xóa khác.
  Token cũ hoặc DB concurrency trả `409` theo conflict contract hiện có. Thiếu token, sai trạng thái,
  không tồn tại/inactive/ngoài scope trả `400` với `OperationResult { success:false, message }`;
  không phân biệt bản ghi ngoài scope với không tồn tại. Chưa đăng nhập trả `401`.
- FE menu từng dòng có Xóa báo giá; ngoài Draft disable kèm lý do và hướng thu hồi.
  Dialog tải detail mới và hiển thị mã/khách trước xác nhận. Cancel không mutation.
  Sau 409 phải tải lại và xác nhận lại, không tự retry. Lỗi mạng báo kết quả chưa rõ và khóa xóa
  đến khi kiểm tra lại; nếu đã xóa mà mất response, tải lại danh sách sẽ bỏ dòng đó.
  Sau thành công tải lại list, giữ filter/sort.

Ví dụ: `DELETE /api/v1/crm/quotations/{quotationId}?expectedUpdatedDate=2026-11-03T10%3A00%3A00.123456`
(token minh họa định dạng, tích hợp phải lấy từ GET thật).

## 16. Giới hạn hiện tại

Chưa có:

- Submit/approve.
- Accept/reject.
- Cancel/restore.
- Revise/version mới.
- API tự gửi email.
- Tự lưu và gửi bản PDF cố định khi `mark-sent`.

Repo hiện chưa chứa migration cho các cột/bảng báo giá mới. Database chạy API phải được đồng bộ schema tương ứng trước khi sử dụng chức năng price tiers.

## 17. Cảnh báo giá chuẩn hết hiệu lực

`QuotationPricingExpiryReminderWorker` quét mỗi giờ các quotation `Approved` chưa gửi có line đang tham chiếu một
`ProductPricingVersion` `Approved` quá `Features:Quotations:ApprovedPricingReviewAfterDays`. Mốc hết hạn dùng
`ApprovedAt`, fallback `UpdatedDate`, rồi `CreatedDate`, đúng với `pricingReviewDueDate` của Product Pricing
Workbench. Đặt số ngày cấu hình bằng `0` để tắt hoàn toàn rule này.

Khi đến hạn, backend giữ snapshot cũ, chuyển `Approved -> PendingApproval`, ghi status history.
`mark-sent` chỉ cho tiếp tục khi có giá chuẩn Approved còn hiệu lực để đối chiếu theo mục 12. Backend tạo action message trong đúng
`InternalConversation` có `RelatedType = Quotation` và publish
`TopicNotifications.QuotationPricingExpired = 50` qua `INotificationService`. Topic trả về
`topicCode = crm.quotation.pricing.expired`, `categoryCode = quotation`, `eventGroupCode = pricing-alert`,
severity `Warning`; vì đi qua notification service nên inbox state, SignalR và Web Push outbox dùng luồng chuẩn.

Payload có `contentType = QuotationPricingExpired`, `relatedId`, `relatedExternalId`, `conversationId`, `messageId`,
`productId`, `productCode`, `productPricingVersionId`, `pricingReviewDueDate`, `quotationStatus = PendingApproval` và
`action.code = Quotation.OpenPricingWorkspace`. FE ánh xạ action parameters sang pricing workspace của client;
backend không hard-code route UI. Người nhận là sale phụ trách báo giá, leader sale group, President và Developer
active trong cùng company.

Mỗi cặp `QuotationId + ProductPricingVersionId` chỉ gửi một lần. Dấu chống lặp nằm trong `PayloadJson` JSONB của
message/notification đã có, không thêm bảng/cột/migration. Nếu message lưu thành công nhưng publish notification
bị lỗi, worker lần sau chỉ publish notification còn thiếu thay vì tạo thêm message.

Cùng worker này cũng reconcile tối đa 100 báo giá `PendingApproval` mỗi lượt. Khi President/Developer duyệt version
mới, handler vẫn reconcile ngay; worker chỉ là lớp phục hồi eventual consistency.
## 16.1. Cấu trúc mới trong `Services/`

Phần code nghiệp vụ trong `HRM.Application/Features/CRM/Quotations/Services` đã được gom theo nhóm để dễ bảo trì:

- `Builders/`: tạo/đóng gói đối tượng trong flow báo giá.
- `Mappers/`: chuyển đổi, ánh xạ model nội bộ.
- `Queries/`: đọc dữ liệu, đọc nguồn giá, chọn source.
- `Resolvers/`: xác định chiến lược/nguồn giá áp dụng.
- `Rules/`: quy tắc nghiệp vụ và điều kiện kiểm tra thuần.
- `Services/`: orchestration hoặc use case có side effect nhẹ.
- `Validation/`: validator nghiệp vụ.
- `Models/`: DTO/read-model nội bộ.

Mỗi file đều giữ nguyên namespace `HRM.Application.Features.CRM.Quotations.Services` để tránh đổi hành vi cross file.


### Thu hồi yêu cầu xác nhận gửi và phục hồi form

`POST /api/v1/crm/quotations/{quotationId}/withdraw-send-confirmation` nhận
`{ "expectedUpdatedDate": "2026-10-19T09:00:00.123456", "reason": "Cần yêu cầu giá lại" }`.
Chỉ nhận `PendingSendConfirmation=90`; reason sau trim bắt buộc, tối đa 500 ký tự, token bắt buộc.
Record phải active, cùng company và customer trong write visibility như luồng lưu.
Endpoint không yêu cầu quyền xác nhận của BGĐ: người có quyền sửa báo giá trong scope được thu hồi yêu cầu chưa gửi.
Không kiểm tra bảng chuẩn để tránh mắc kẹt khi chuẩn hết hạn/thiếu hoặc pending message đã mất.

Trong cùng quotation lock/transaction: chuyển về Draft, tăng token theo precision microsecond,
đánh dấu mọi pending request đọc được là superseded, bỏ urgency và cập nhật notification liên quan.
Giữ nguyên giá/hoa hồng/range/tier ID và comparison/body lịch sử; không ghi SentDate/interaction gửi.
Ghi status history với lý do; system message thông báo thu hồi qua QuotationMessageCreated (không tạo topic mới).
Người nhận active cùng company gồm nhóm xác nhận hiện hành, Sale và người yêu cầu cũ; actor được silent.

200 trả trực tiếp `QuotationTotalsDto` gồm `status=0`, `updatedDate`, totals và `sendConfirmationMessageId=null`.
400 cho input/scope/status không hợp lệ; 409 cho token/DB conflict. Không retry tự động khi kết quả mạng chưa rõ.
Confirm request cũ sau thu hồi bị chặn bởi status/token; confirm đồng thời thu hồi chỉ cho một transition hợp lệ.

`comparisonRuleVersion=3` giữ quy tắc vùng giao dài nhất và dùng giá mốc cuối cho phần vượt bảng, đồng bộ FE.
Yêu cầu phiên bản 0/1/2 không bị chặn chỉ vì khác version. Xác nhận chấp nhận giá khách/điều kiện đã đề nghị;
chuẩn hiện tại thay đổi không làm mất hiệu lực. Dữ liệu thương mại đổi phải qua luồng đối chiếu lại/request mới.
Không backfill comparison lịch sử bằng giá hiện tại. Contract đầy đủ: [CONFIRM_SENT_API.md](CONFIRM_SENT_API.md).

FE lưu status 90 bằng atomic save, gửi `sendConfirmationNote` khi giá mới còn thấp hơn chuẩn.
`standardPriceReview` là cảnh báo rà soát độc lập, không dùng làm điều kiện cấm gửi khi chuẩn còn hiệu lực.
Metadata `approvedPricing.isEffectiveForSending/validFrom/validUntil/evaluatedAt` dùng cho preview; BE kiểm tra cuối cùng.
Khi realtime đến lúc form dirty hoặc mutation đang chạy, FE giữ bản nhập và yêu cầu tải canonical có xác nhận.

Ma trận kiểm thử và giới hạn kiểm chứng: [WORKFLOW_RECOVERY_TEST_MATRIX.md](WORKFLOW_RECOVERY_TEST_MATRIX.md).


## Tìm kiếm gợi ý cho trang danh sách

Báo giá: mã báo giá, mã/tên KH, người liên hệ, ColorCode, tên sản phẩm. Bảng giá/lựa chọn giá: ColorCode, tên sản phẩm, VU, TP, mã/tên KH. Chính sách giá dùng tên chính sách trên toàn bộ danh sách có quyền đã tải.

Contract tùy chọn `searchSelections`/`suggestionKeyword`, OR/AND badge, giới hạn 10 và hướng dẫn thêm field: [Searching](../../../Commons/Searching/README.md). Không mở rộng quyền hoặc áp dụng tự động cho lookup.

## Nguồn Sample Request cùng nhóm khách
Được dùng mẫu của khách cùng nhóm active/cùng công ty khi lập hoặc sửa báo giá. QuotationLineBuilder dùng CustomerSampleSharingService đã đăng ký DI để resolve lại owner theo khách nhận, không tin eligibility từ FE; ScopeSampleRequests kiểm tra sample active và ProductId đúng line. Không đổi khách đứng báo giá, snapshot giá/currency, approved pricing, giá theo khách, terms, công nợ hoặc quyền. Tắt cờ giữ phạm vi khách sở hữu/nội bộ cũ. Không mở hồ sơ Sample Request; khi gửi, đồng bộ ngày mẫu vẫn chỉ áp mẫu đúng khách đứng báo giá, không sửa mẫu của owner khác. Không thêm schema/migration.
## Theo dõi báo giá dành cho IMS

`GET /api/v1/crm/quotations/tracking` trả danh sách phân trang, tối đa 25 hồ sơ mỗi
trang. `GET /api/v1/crm/quotations/{quotationId}/tracking` trả cùng bộ trường đầu
phiếu và các dòng tên TP, số lượng. Hai API yêu cầu quyền `crm.quotation.tracking.view`
và ngữ cảnh nhân viên/công ty. Danh sách và chi tiết giới hạn trong công ty hiện tại,
loại khách nội bộ và khách đã ngừng hoạt động.

Đầu phiếu gồm mã, tên khách, ngày báo giá và trạng thái theo dõi. Các bước xử lý
nội bộ được gộp vào `InProgress`. API theo dõi không đọc đơn giá, khoản tiền,
điều khoản, công thức hoặc tệp. Các API báo giá đầy đủ, PDF và thao tác yêu cầu tài
khoản không mang hạn chế IMS. Với token explicit, quyền theo dõi cần được cấp
qua role claim và nạp lại khi login hoặc refresh.
