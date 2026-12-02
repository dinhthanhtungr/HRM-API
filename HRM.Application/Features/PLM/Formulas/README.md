# Giá công thức

Lookup `/api/v1/plm/formulas/lookup` giữ company/active/source/status scope.
Khi client chỉ định ngữ cảnh Product/SampleRequest nhưng không resolve được Product,
trả trang rỗng; không bỏ điều kiện ngữ cảnh để tìm trên toàn công ty.

Danh sách VU phát triển và chi tiết trả LastDeliveryKind cho VU SampleSent,
lấy lần giao thực tế mới nhất cùng company còn active. Chip Đạt giữ trạng thái
SampleSent; FE hiện “Đã gửi chip”, không đưa VU về Approved hoặc tự hoàn thành.
Không có Trial đã gửi thì LastDeliveryKind=null, không suy từ kế hoạch/số kg yêu cầu.

Chi tiết VU trả `isCompositionEditable` là điều kiện vòng đời, không thay quyền sửa.
VU SampleSent chỉ có Trial gửi chip (kg=0) được sửa NVL/định lượng mà giữ nhãn
Đã gửi chip. Kiểm tra toàn bộ lần gửi active cùng company, không chỉ lần gần nhất:
đã gửi kg, thiếu dữ liệu loại gửi, Completed hoặc Cancelled vẫn khóa. Không có bằng
chứng gửi chip thì không mở khóa SampleSent. PUT cập nhật kiểm tra lại lịch sử tại BE;
FE kết hợp flag với quyền hiện tại và trạng thái list/detail, không suy quyền từ nhãn.
Giữ Trial và snapshot lúc gửi; lần sửa lưu FormulaVersion mới trong cùng transaction.
Nếu VU đang là nguồn giá chuẩn đã duyệt, thay NVL vẫn đi qua yêu cầu duyệt giá lại.
Không đổi schema, không mở khóa đổi Product/mã/tên hay restore VU đã gửi.

Lookup item có thể trả NVL nội bộ -N/-B dự kiến (isProcessingPreview=true). GET không ghi DB;
chỉ khi lưu VU mới resolve reference sang Product thật, tạo/dùng lại hồ sơ SemiFinished và công thức mặc định.
Create/update lưu cả bộ dữ liệu và FormulaVersion trong transaction; lỗi rollback. Quyền/scope/khóa công thức giữ nguyên.

Sau khách từ chối giá, Lab chỉnh NVL/định lượng VU Approved đang là nguồn giá chuẩn rồi
Lưu dùng lại QueueMaterialChangeAsync: lưu sự kiện xác nhận công thức và outbox yêu cầu
BGD duyệt lại. Composition không đổi không gửi trùng; không cần thêm thao tác hoàn thành.
Theo dõi mẫu chờ BGD khi có sự kiện xác nhận mới mà giá Approved vẫn là bản cũ.
BGD cũng có thể điều chỉnh giá trực tiếp mà không chờ Lab thay thành phần.

Mẫu kg Failed được Lab làm lại trên cùng yêu cầu: sửa/xác nhận công thức cũ hoặc công thức
khác rồi gửi Trial tiếp theo. Chỉ cho gửi lại VU từng gửi kg khi Trial mới nhất đúng hồ sơ,
đúng VU là Failed; lịch sử Trial cũ giữ nguyên. Luồng duyệt giá khi chỉnh/xác nhận không đổi.

Luồng Formula gắn Sample Request tuân thủ [quy trình mẫu và theo dõi giá](../SampleRequests/docs/workflow/WORKFLOW.md).
Contract phân nhánh được mô tả tại [legacy/chip/kg](../SampleRequests/docs/workflow/CHIP_SAMPLE_FLOW.md).
Chip có phản hồi thực sự mở Formula Rework; kg đã gửi luôn khóa thành phần. VU Completed không dùng để gửi lại và yêu cầu gửi mới không mở lại VU đã chốt.
Khi Sale tạo kế hoạch gửi mới, VU từng gửi trước kế hoạch đó không còn là ứng viên; Lab tạo/nhân bản và xác nhận VU khác. Chip rồi kg trong cùng kế hoạch vẫn dùng được cùng VU. Làm lại Không đạt không có kế hoạch gửi mới giữ cơ chế hiện có. UpdatedDate hiện có làm concurrency token, không thêm migration.
POST/PUT công thức Draft không tự tạo Trial. Xác nhận công thức và gửi là hai thao tác riêng. Gửi kg hiện hành không chờ khách đồng ý giá;
hồ sơ cũ giữ nguyên, không bắt xác nhận lại.
Gửi mẫu dùng Draft phù hợp hoặc tạo Trial tiếp theo, chuyển thẳng WaitingCustomerFeedback;
không tạo nút Sale nhận mẫu. Sample Request không tự gắn FormulaId khi gửi; kg hiện hành chỉ chọn/gắn khi Sale xác nhận Complete sau cả giá và mẫu đạt đúng VU. Chip/legacy theo contract riêng.

Status/status-transition so sánh expectedUpdatedDate theo độ chính xác microsecond của PostgreSQL,
để timestamp trả về từ lần ghi trước không gây lỗi concurrency giả do phần tick dưới microsecond.
Thay đổi từ một microsecond trở lên vẫn bị từ chối khi client dùng timestamp cũ.

## Xác nhận công thức cho công việc Lab

GET chi tiết VU và nhóm VU phát triển bổ sung `lastDeliveryKind` (ColorChip/TrialSample/
Unknown hoặc null) từ lần gửi active có SentDate gần nhất, cùng company; không suy từ
kg yêu cầu của TP. Danh sách dùng một truy vấn theo lô và lookup mới nhất từng VU.
Field chỉ dùng hiển thị Đã gửi chip/Đã gửi mẫu; trạng thái kỹ thuật SampleSent và luồng
phản hồi không đổi. Công thức chưa có chứng từ gửi không được suy thành đã gửi chip.

Khi xác nhận Approved, BE luôn xác định TP trước mọi thay đổi. Có `sampleRequestId`
thì kiểm tra đúng company, Product, active, không hủy và visibility của người gọi.
Không gửi ID thì truy TP qua Product của VU trong cùng scope: đúng một TP mới tự dùng;
không có hoặc nhiều hơn một TP trả lỗi, yêu cầu mở/chọn đúng TP. Không chọn TP mới nhất
hoặc phát thông báo cho tất cả TP cùng Product. Sự kiện/job dùng ID đã được BE xác định,
lưu cùng snapshot, nên không còn nhánh Approved thành công mà bỏ job vì thiếu ID.

Khôi phục phiên bản chỉ khôi phục nội dung/NVL/giá, luôn đặt trạng thái hiện tại và
snapshot mới về Draft, xóa CheckBy/CheckDate/SentBy/SentDate hiện hành. Snapshot nguồn
và lịch sử Trial/thông báo giữ nguyên. Restore không phát tin xác nhận; Lab xác nhận lại
qua luồng trên. Công việc Draft không dùng phản hồi giá/lần xác nhận cũ để bỏ qua Lab.
Không mở khóa restore trên VU đã gửi/Completed/Cancelled vốn bị chặn sửa thành phần.

PATCH status/POST status-transition chỉ xác nhận `Approved` từ `Draft` hoặc `Approved`.
Không đưa công thức đã gửi/kết thúc/hủy về Approved để vượt khóa sửa thành phần; lần làm lại
dùng công thức mới hoặc sao chép. Công thức Approved vẫn được sửa bình thường theo quyền hiện có.

PATCH status `Approved` có `sampleRequestId` cho phép hồ sơ còn mở hoặc đã `Completed` để Lab
xác nhận công thức cải tiến; hồ sơ `Cancelled` vẫn bị chặn. Việc xác nhận không mở lại hồ sơ,
không thay FormulaId khách đã chọn, không tạo Trial và không cho gửi mẫu trên hồ sơ đã hoàn thành.
Backend kiểm tra đúng company,
customer visibility và Product trước khi lưu. Sự kiện `LabFormulaConfirmed` liên kết chính
xác Sample Request–Formula, lưu cùng snapshot để báo cáo Lab không phụ thuộc notification
gửi thành công. Không đổi Sample Request thành Completed. Chi tiết nguồn dữ liệu cũ và
quy tắc mở lại việc nằm tại [Công việc Lab](../SampleRequests/docs/work/LAB_WORK.md).

ACCUser được xem chi tiết công thức, NVL, giá, phiên bản, BOM và export như President. ViewFormulaDetail dùng ProductTechnicalViewers; quyền sửa vẫn dùng ProductTechnicalEditors/FormulaManagers hiện có. Dữ liệu và reference vẫn được scope theo công ty; claim kỹ thuật mới cần seed rồi login/refresh với token dùng permission DB.

## So sánh hai công thức

```http
POST /api/v1/plm/formulas/compare
```

Endpoint so sánh tùy ý hai Formula active trong công ty hiện tại. Request:

```json
{
  "baseFormulaId": "00000000-0000-0000-0000-000000000001",
  "comparedFormulaId": "00000000-0000-0000-0000-000000000002",
  "currency": "VND"
}
```

`baseFormulaId` là công thức mốc; mọi chênh lệch được tính theo `compared - base`. Hai id phải khác nhau.
`currency` mặc định là `VND`. Endpoint yêu cầu đồng thời quyền xem chi tiết, vật tư và giá Formula, đồng thời
luôn lọc Formula active theo `CurrentUser.CompanyId` và Product active cùng công ty.

Response trả metadata `baseFormula`/`comparedFormula`, `summary` và toàn bộ `items` hợp nhất. Các dòng được ghép theo
`ItemType` đã normalize (`MaterialFailure -> Material`, `ProductFailure -> Product`) cùng item id; dữ liệu cũ mất id
mới fallback sang mã snapshot. Dòng trùng item trong cùng công thức được cộng định lượng và giữ toàn bộ
`formulaMaterialIds`. Tên/mã hiển thị dùng `FormulaItemDisplayResolver`: ưu tiên dữ liệu Material/Product hiện tại,
snapshot chỉ là fallback.

```json
{
  "currency": "VND",
  "baseFormula": {
    "formulaId": "00000000-0000-0000-0000-000000000001",
    "productId": "00000000-0000-0000-0000-000000000010",
    "externalId": "VU260900001",
    "name": "Công thức gốc",
    "status": "Approved",
    "stepOfProduct": 2
  },
  "comparedFormula": {
    "formulaId": "00000000-0000-0000-0000-000000000002",
    "productId": "00000000-0000-0000-0000-000000000010",
    "externalId": "VU260900002",
    "name": "Công thức đối chiếu",
    "status": "Draft",
    "stepOfProduct": 2
  },
  "summary": {
    "priceBasis": "CurrentResolvedPrice",
    "calculatedAt": "2026-09-22T08:00:00Z",
    "baseFormulaMaterialCost": 71702,
    "comparedFormulaMaterialCost": 74980,
    "differenceAmount": 3278,
    "differencePercent": 4.5717,
    "comparisonStatus": "Increased",
    "baseItemCount": 7,
    "comparedItemCount": 8,
    "matchedItemCount": 6,
    "addedToComparedCount": 2,
    "removedFromComparedCount": 1,
    "quantityChangedCount": 3,
    "unchangedCount": 3,
    "missingPriceCount": 0,
    "unitMismatchCount": 0,
    "canCompare": true,
    "unavailableReason": null
  },
  "items": [
    {
      "itemType": "Material",
      "materialId": "00000000-0000-0000-0000-000000000020",
      "productId": null,
      "itemCode": "NVL_NH_158",
      "itemName": "Hạt nhựa PP MI cao",
      "categoryId": "00000000-0000-0000-0000-000000000030",
      "unit": "Kg",
      "currentPrice": {
        "unitPrice": 37037,
        "priceSource": "PurchaseOrder",
        "priceDate": "2026-09-20T08:00:00Z",
        "calculation": null
      },
      "baseFormula": {
        "formulaMaterialIds": ["00000000-0000-0000-0000-000000000040"],
        "isPresent": true,
        "quantity": 0.7,
        "amount": 25926
      },
      "comparedFormula": {
        "formulaMaterialIds": ["00000000-0000-0000-0000-000000000050"],
        "isPresent": true,
        "quantity": 0.75,
        "amount": 27778
      },
      "quantityDifference": 0.05,
      "amountDifference": 1852,
      "differencePercent": 7.1434,
      "status": "QuantityChanged"
    }
  ]
}
```

Giá được resolve một lần cho cả hai công thức bằng cùng nguồn giá hiện tại. API không dùng `Formula.TotalPrice` hay
`FormulaMaterial.UnitPrice/TotalPrice` đã lưu để so sánh, nên kết quả phản ánh việc thêm/bớt item và thay đổi định
lượng thay vì trộn biến động giá lịch sử. `amountDifference` và `differenceAmount` luôn là bên đối chiếu trừ bên mốc.

Status dòng là `Unchanged`, `QuantityChanged`, `AddedToComparedFormula`, `RemovedFromComparedFormula`,
`MissingCurrentPrice` hoặc `UnitMismatch`. Khi thiếu giá hiện tại hoặc đơn vị không tương thích, `canCompare=false`,
các tổng và chênh lệch tiền là `null`; `unavailableReason` cho biết nguyên nhân. Danh sách `items` vẫn được trả để FE
hiển thị khác biệt thành phần. Endpoint chỉ preview, không ghi dữ liệu và không tạo Pricing Version.

## Trạng thái mua NVL trong chi tiết Formula

`GET /api/v1/plm/formulas/{formulaId}` trả trạng thái mua trên từng phần tử `materials[]` bằng contract lồng dùng chung:

```json
{
  "itemType": "Material",
  "purchaseAvailability": {
    "status": "Unavailable",
    "isPurchaseAvailable": false,
    "reason": "Nhà cung cấp ngừng sản xuất",
    "effectiveFrom": "2026-09-15T08:00:00",
    "expectedAvailableDate": null
  }
}
```

Material chưa có bản ghi trạng thái được chuẩn hóa thành `Available` và vẫn có object. Dòng Product trả
`purchaseAvailability = null`. Các field phẳng cũ đã bị loại bỏ; FE dùng `purchaseAvailability` làm nguồn canonical.

## Chi tiết công thức sản xuất

```http
GET /api/v1/plm/manufacturing-formulas/{manufacturingFormulaId}/materials
```

Endpoint giữ URL tương thích cũ nhưng trả cùng contract `FormulaInformationDto` với API chi tiết Formula phát triển:
header công thức, `stepOfProduct`, giá realtime, pricing và danh sách `materials`. Không còn trả collection `items`.
`stepOfProduct` lấy từ `MfgProductionOrder` liên kết qua `ProductionSelectVersion`; backend ưu tiên lựa chọn hiện hành
(`ValidTo = null`, `ValidFrom` có giá trị), sau đó fallback về lần sử dụng gần nhất theo `ValidFrom`, ngày cập nhật lệnh
và id lệnh để kết quả luôn tất định. Nếu công thức chưa từng gắn với lệnh sản xuất thì `stepOfProduct = null`.

Product dùng cho pricing cũng ưu tiên lệnh sản xuất đã resolve ở trên, sau đó fallback về Product của M-BOM nguồn hoặc
Formula VU nguồn. Không resolve được Product thì `pricing = null` và `pricingStatus = ProductContextMissing`.
Các field giá chỉ có giá trị với user được phép xem giá công thức; nếu không có quyền thì field giá là `null`,
`supplierPrices` rỗng và `pricingStatus = Hidden`. Công thức không tồn tại, không active hoặc khác công ty trả `404`.

## Công thức sản xuất sinh từ M-BOM

`POST /api/v1/plm/manufacturing-boms/versions/{bomVersionId}/manufacturing-formulas` tạo một
`ManufacturingFormula` từ M-BOM `Released`, lưu `SourceBomVersionId` để truy vết và xuất hiện trong lookup với
`sourceType = FromBom`. Đây là action khởi tạo tường minh; các lần chỉnh sửa công thức sản xuất sau đó không ghi ngược
vào BOM master và không tự thay Product Standard Formula hoặc lựa chọn công thức của lệnh sản xuất.

## Xuất Excel danh sách NVL

```http
GET /api/v1/plm/formulas/{formulaId}/materials/excel
```

Endpoint tải tệp `.xlsx` gồm các NVL active trong Formula, với các cột `STT`, `Mã NVL`, `Tên NVL`,
`STD`, `Giá gần nhất`. `STD` lấy từ `FormulaMaterial.Quantity`; mã/tên là dữ liệu snapshot của dòng Formula để phản ánh đúng dữ liệu trong công thức;
giá gần nhất dùng nguồn mua hàng/nhà cung cấp hiện hành. NVL chưa có giá hợp lệ để trống cột giá.

Endpoint yêu cầu đồng thời `PLM.FormulaMaterials.View` và `PLM.FormulaPrices.View`; backend cũng kiểm tra
nhóm `FormulaMaterialViewers` và `FormulaPriceViewers`, nên không đủ một trong hai quyền không thể tải file.

## API ghi công thức

Khi Lab chuyển một Formula sang `Approved` lần đầu và request có `sampleRequestId`, backend gửi message `SampleRequestPriceQuoteRequested` trong conversation của Sample Request với title **Yêu cầu xác nhận lại giá chuẩn**. President active cùng company được thêm vào conversation để xử lý giá; notification Báo giá được gửi tới mọi participant active của conversation. Participant đã mute vẫn xem được thread/Hub nhưng không nhận realtime/Web Push. Payload chứa Formula vừa xác nhận và action `Executive.OpenProductPricingReview`; link mở Executive Pricing Review đúng Product/Sample Request/VU. Đây là trigger của luồng rà soát giá chuẩn, không phải yêu cầu báo giá của Sale; Sale không thể tạo hoặc xóa trạng thái `PendingReapproval` bằng message yêu cầu báo giá.

Yêu cầu Lab đã lưu trong conversation còn đưa đúng Sample Request vào Executive Overview `view=NeedsPricing`,
kể cả chưa có giá chuẩn Approved. Khi bản giá Approved mới nhất của Product/currency được duyệt bằng hoặc
sau `SentAt` của message, yêu cầu đó hết chờ; Lab gửi yêu cầu mới sau lần duyệt sẽ chờ lại.
Chi tiết nguồn message và điều kiện lọc xem [Sample Request Pricing Overview](../../Executive/SampleRequestPricingOverview/README.md).

Các API ghi công thức nằm dưới:

```http
POST   /api/v1/plm/formulas
POST   /api/v1/plm/formulas/{sourceFormulaId}/clone
POST   /api/v1/plm/formulas/{formulaId}/requote-requests
PUT    /api/v1/plm/formulas/{formulaId}
PATCH  /api/v1/plm/formulas/{formulaId}/status
DELETE /api/v1/plm/formulas/{formulaId}
```

`POST /api/v1/plm/formulas/{sourceFormulaId}/clone` tạo một Formula `Draft` mới trong cùng company. Backend tự sinh
`externalId` và tên Formula mới, đặt `isSelect = false`, copy note, giá header và toàn bộ active material từ Formula nguồn.
Line number của bản copy luôn được tạo lại `1..N`; response trả `formulaId` mới để FE điều hướng thẳng sang màn hình sửa.
FE không cần gọi `item-lookup` cho từng dòng khi copy; lookup chỉ dùng nếu người dùng thêm/chọn item mới sau đó.

`POST /api/v1/plm/formulas/{formulaId}/requote-requests` gửi yêu cầu báo giá lại vào đúng conversation của
Sample Request đã chọn. Request body gồm `sampleRequestId`, `message` bắt buộc (tối đa 2000 ký tự) và `isUrgent`.
Formula và Sample Request phải cùng Product/cùng company. Message nằm trong thread Sample Request với type
`PriceQuoteRequest`; notification topic hiện có là `SampleRequestPriceQuoteRequested`
(`plm.sample_request.price_quote.requested`) và chỉ gửi President active cùng company, không gửi người tạo.
Link notification mở Product Pricing Options theo mã màu khi có. Payload notification chỉ có metadata message/thread;
không chứa cost, margin hoặc giá. Sample Request private/KH_VIETAUS tuân theo rule chung và không phát message/notification.

## Danh sách công thức khi lên đơn hàng

```http
GET /api/v1/plm/formulas?productId={productId}&customerId={customerId}&orderType={orderType}&isMerchadiseOrder=true
```

Khi `isMerchadiseOrder=true`, backend chỉ trả `formulaDevs`; `formulaSelects` và `formulaStandard` trả danh sách
rỗng vì đây là Manufacturing Formula, không phải loại Formula được lưu vào dòng Merchandise Order. FE phải gửi
`customerId` của đơn để backend áp đúng rule, không tự suy nội bộ ở client.

- Khi `isMerchadiseOrder=true`, Formula phải active, thuộc Product/công ty hiện tại và có `Formula.Status` là `SampleSent`
  hoặc `Completed`. Rule này áp dụng giống nhau cho cả bốn `orderType`; API không kiểm tra `SampleRequest.FormulaId`, Trial
  hay `BatchNo` để quyết định Formula có được chọn hay không.

Không có `customerId` hoặc `orderType`, endpoint vẫn giữ điều kiện tương thích cũ: chỉ `KH_VIETAUS` nhận Formula `SampleSent`;
client tạo đơn mới phải luôn gửi cả hai field để có kết quả chính xác.

Khi cờ không gửi hoặc bằng `false`, API giữ nguyên hành vi cũ và trả cả ba nhóm Formula. Tên query hiện tại
giữ nguyên `isMerchadiseOrder` để tương thích client đang dùng.

Mỗi phần tử trong `formulaDevs`, `formulaSelects` và `formulaStandard` có thêm `createdByName`: họ tên nhân viên
tạo Formula tương ứng. Field này là `null` khi bản ghi cũ không còn liên kết được với nhân viên tạo, không phải lỗi
và FE có thể hiển thị dấu `—`.

## Gửi mẫu và tạo Trial

Message `SampleRequestSampleSent` kèm `sampleReceiptAction` chứa Trial id để Sale xác nhận đã nhận mẫu ngay trong Notification Hub. Action xác nhận thuộc API Sample Request/Trial, chỉ cập nhật dữ liệu nhận mẫu và audit trên Trial; không thay đổi trạng thái Formula và không dùng ngày phản hồi khách hàng.

Lab gửi mẫu bằng endpoint trạng thái của Formula, không tạo `SampleRequestSampleTrial` độc lập từ FE:

```http
PATCH /api/v1/plm/formulas/{formulaId}/status
```

Khi `status = SampleSent`, FE gửi `sampleRequestId` để xác định đúng hồ sơ đang giao mẫu và `deliveredSampleQuantityKg` là khối lượng thực gửi, bắt buộc lớn hơn hoặc bằng 0.
`sampleRequestId` không thể tự suy ra từ Formula vì một Formula có thể xuất hiện trong nhiều ngữ cảnh Sample Request.

```json
{
  "status": "SampleSent",
  "sampleRequestId": "00000000-0000-0000-0000-000000000000",
  "deliveredSampleQuantityKg": 2.5,
  "expectedUpdatedDate": "2026-08-12T10:30:00"
}
```

Backend cho phép gửi Formula đang `Approved` hoặc gửi lại Formula đang `SampleSent`. Nếu Sample Request có Trial `Draft` active mới nhất chưa gắn Formula hoặc đang gắn đúng Formula được gửi, backend chuyển chính Draft đó thành lần gửi; nếu không có Draft phù hợp mới tạo Trial với `TrialNo = max + 1`. Backend snapshot `Formula.ExternalId` vào `BatchNo`, lưu `DeliveredSampleQuantityKg`, đặt `CustomerReplyStatus = WAITING`, tự gán `SentBy` là employee hiện tại, `SentDate` và `UpdatedDate` là thời điểm xử lý. Notification cho các participant liên quan có kèm khối lượng mẫu.
Endpoint này chỉ nhận trạng thái `Approved` hoặc `SampleSent`; không nhận `Completed`.
Formula chỉ được hoàn thành khi Sale ghi nhận Trial `Approved` qua action phản hồi khách.
Trong một lần lưu, backend đổi `Formula.Status = SampleSent`, đổi `SampleRequest.Status = SampleSent`, hoàn tất Draft phù hợp hoặc tạo Trial có
`TrialNo = max + 1`, đồng thời snapshot Formula/khách hàng/sản phẩm/mã màu. `SampleRequest.FormulaId` chưa được gán ở bước này;
nó chỉ được gán khi Sale ghi nhận khách đã chấp nhận một Trial. Sau khi lưu thành công, backend gửi message/notification
trong conversation hiện có của Sample Request.

## File liên quan của NVL trong công thức

```http
GET /api/v1/plm/formulas/{formulaId}/related-attachments
```

Endpoint này dùng cho vùng file bên dưới danh sách NVL của công thức đang chọn. Backend chỉ trả metadata của attachment thuộc các dòng công thức có `itemType = Material`; dòng `Product`, `MaterialFailure` và `ProductFailure` không được dùng để lấy file NVL.

Quyền truy cập dùng policy `PLM.FormulaMaterials.View`. Query luôn check `Formula.CompanyId`, `Formula.Product.CompanyId`, `Material.CompanyId`, `IsActive` của công thức/product/NVL/attachment. Nội dung file không trả trong response; FE dùng `contentUrl` hoặc `downloadUrl` do backend trả về để xem/tải khi người dùng bấm.

Response:

```json
{
  "formulaId": "00000000-0000-0000-0000-000000000000",
  "totalCount": 3,
  "groups": [
    {
      "sourceType": "Material",
      "sourceId": "00000000-0000-0000-0000-000000000000",
      "sourceExternalId": "NVL_NH_924",
      "sourceName": "Hạt nhựa HDPE 2400732",
      "attachments": [
        {
          "attachmentId": "00000000-0000-0000-0000-000000000000",
          "fileName": "TDS-HDPE.pdf",
          "sizeBytes": 125000,
          "contentType": "application/pdf",
          "isImage": false,
          "isPdf": true,
          "contentUrl": "/api/v1/plm/materials/{materialId}/attachments/{attachmentId}/content",
          "downloadUrl": "/api/v1/plm/materials/{materialId}/attachments/{attachmentId}/content?mode=download",
          "createdDate": "2026-08-07T10:30:00"
        }
      ]
    }
  ]
}
```

Nếu một NVL xuất hiện nhiều dòng trong cùng công thức, backend chỉ trả một group cho NVL đó. Nếu attachment bị lặp theo `attachmentId`, backend chỉ trả một lần. `totalCount` là số attachment unique trong toàn response. NVL không có attachment active sẽ không tạo group.

Tất cả endpoint ghi dùng policy `PLM.FormulaPricing.Update`, cùng nhóm quyền đang được phép chỉnh giá công thức.
Backend luôn khóa dữ liệu theo `CurrentUser.CompanyId`, yêu cầu current user có `EmployeeId`, và chỉ thao tác với
`Product`, `Formula`, `Material` đang active trong cùng công ty.

`POST` tạo công thức mới. Nếu FE không gửi `externalId`, backend sinh mã tháng theo prefix `VU`.
`PUT` là cập nhật full thông tin công thức và danh sách vật tư/sản phẩm trong công thức. Khi FE gửi `materials`,
backend soft-delete toàn bộ dòng material active cũ của công thức rồi tạo lại danh sách mới theo payload. Nếu FE không gửi
`materials`, backend giữ nguyên danh sách material hiện tại.

Payload tạo/cập nhật:

```json
{
  "externalId": null,
  "name": "Formula VU",
  "productId": "00000000-0000-0000-0000-000000000000",
  "note": "Ghi chú",
  "stepOfProduct": 7,
  "effectiveDate": "2026-07-28T00:00:00",
  "isSelect": false,
  "expectedUpdatedDate": "2026-07-28T10:30:00",
  "materials": [
    {
      "lineNo": 1,
      "itemId": "00000000-0000-0000-0000-000000000000",
      "itemType": "Material",
      "categoryId": null,
      "quantity": 1.25,
      "unitPrice": 50000,
      "unit": "kg"
    }
  ]
}
```

`stepOfProduct` là luồng công đoạn sản xuất của Formula, dùng enum số thống nhất với database và FE:
`0` Sang bao, `1` Đùn, `2` Trộn, `3` Trộn Recolor, `4` Nghiền, `5` Trộn → Đùn,
`6` Trộn → Đùn → Trộn Recolor, `7` Trộn → Nghiền → Đùn, `8` Trộn → Nghiền → Đùn → Trộn Recolor.
Giá trị `null` được chấp nhận khi Formula chưa xác định công đoạn. `POST` và `PUT` lưu trực tiếp
giá trị này; `GET /api/v1/plm/formulas/{formulaId}` cũng trả `stepOfProduct` dưới dạng số hoặc `null`.

`itemType` nhận các giá trị enum `Material`, `Product`, `MaterialFailure`, `ProductFailure`.
Với item material, `itemId` là `MaterialId`; với item product, `itemId` là `ProductId`.
Nếu không gửi `categoryId`, backend lấy category từ material/product được chọn. `unitPrice` không gửi thì mặc định `0`.
Khi có danh sách `materials`, `Formula.TotalPrice` được tính lại bằng tổng `quantity * unitPrice`.
`lineNo` trong response là thứ tự canonical do backend trả về. Khi ghi, FE chỉ gửi `materials[]`
theo thứ tự UI; backend không dùng `materials[].lineNo` từ request và đánh lại `1..N` theo vị trí mảng.

`PATCH /status` cho chuyển sang:

```text
Approved   -> Formula.Status = Approved, Formula.CheckBy/CheckDate = current employee/time.
SampleSent -> Formula.Status = SampleSent, Formula.SentBy/SentDate = current employee/time.
Completed  -> Formula.Status = Completed, Formula.IsSelect = true, SampleRequest.Status = Completed.
```

`PATCH /api/v1/plm/formulas/{formulaId}/status` cũng nhận `stepOfProduct` tùy chọn. Khi gửi
code hợp lệ, backend cập nhật công đoạn cùng lúc với status; khi không gửi field này, giá trị công đoạn
đang lưu không đổi. PATCH không hỗ trợ xóa công đoạn bằng `null`; dùng `PUT` với
`"stepOfProduct": null` nếu cần xóa.

Với `POST /status-transition`, FE có thể đặt `stepOfProduct` ở root hoặc trong `formulaUpdate`.
Nếu gửi ở cả hai vị trí, hai giá trị phải giống nhau.

Khi người dùng bấm đổi trạng thái trong lúc có thay đổi Formula chưa lưu, FE dùng:

```http
POST /api/v1/plm/formulas/{formulaId}/status-transition
```

Payload nhận toàn bộ field status như `PATCH /status`, thêm `formulaUpdate` tùy chọn có cùng contract
với `PUT /api/v1/plm/formulas/{formulaId}`. `expectedUpdatedDate` ở root là concurrency token canonical;
nếu `formulaUpdate.expectedUpdatedDate` được gửi thì phải giống root. Backend áp dụng `formulaUpdate`,
validate transition, tạo đúng một Formula Version và lưu Formula/material/status trong cùng một lần
`SaveChanges`. Nếu validation hoặc transition thất bại, không phần nào được lưu. Khi không có thay đổi
Formula, FE không gửi `formulaUpdate` và vẫn có thể dùng `PATCH /status` như cũ.

Khi `Approved` lần đầu được gọi kèm `sampleRequestId` hợp lệ cùng Product, backend gửi message/notification trong
conversation của Sample Request với topic `SampleRequestPriceQuoteRequested`
(`plm.sample_request.price_quote.requested`, category `sample_request`, event group `quotation`). Message yêu cầu
rà soát giá chuẩn và có link tới Executive Pricing Review đúng Product/Sample Request/Formula. President active
được thêm vào conversation; notification được tạo cho mọi participant active để mọi người liên quan đều thấy card
ở tab **Báo giá**. Participant đã mute conversation chỉ không nhận realtime/Web Push, không mất quyền xem thread
hoặc Hub. Payload không chứa material cost, giá sản xuất, giá bán hoặc margin; quyền mở Executive Pricing Review
vẫn được kiểm soát độc lập. Sample Request `private` hoặc khách `KH_VIETAUS` vẫn không tạo message/notification
theo rule chung.

`SampleSent` được chuyển khi công thức hiện đang ở trạng thái `Approved`, hoặc gửi lại khi công thức đã là `SampleSent`; backend từ chối chuyển thẳng từ `Draft`, `Cancelled` hoặc trạng thái khác sang `SampleSent`.
`Completed` chỉ được chuyển khi công thức hiện đang ở trạng thái `SampleSent`.

Thiết kế lifecycle mới của công thức dùng thêm ý nghĩa trạng thái:

```text
Draft / Approved              -> được chỉnh thông tin và material theo quyền.
SampleSent                    -> khóa material; các field header khác vẫn được chỉnh theo quyền.
Completed                     -> khóa material; các field header khác vẫn được chỉnh theo quyền; chỉ trạng thái này mới được dùng để lên đơn hàng.
Cancelled                     -> khóa material; các field header khác vẫn được chỉnh theo quyền.
PendingSaleConfirmation       -> công thức cải tiến đang chờ Sale xác nhận; vẫn được chỉnh material theo quyền.
Rejected                      -> công thức/yêu cầu cập nhật bị từ chối; vẫn được chỉnh material theo quyền.
```

Khi Sale chốt công thức, backend phải cập nhật cả `SampleRequest.Status = Completed` và `Formula.Status = Completed`, đồng thời gửi message trong cùng Sample Request conversation để báo cho Lab. Khi Lab yêu cầu cập nhật công thức sau khi Sample Request đã Completed, Formula mới chuyển sang `PendingSaleConfirmation`, còn Sample Request chuyển sang `FormulaUpdateRequested` cho đến khi Sale chấp nhận hoặc từ chối.

Payload:

```json
{
  "status": "SampleSent",
  "sampleRequestId": "00000000-0000-0000-0000-000000000000",
  "deliveredSampleQuantityKg": 2.5,
  "expectedUpdatedDate": "2026-07-28T10:30:00"
}
```

Khi chuyển sang `SampleSent`, backend chỉ đánh dấu công thức đã gửi mẫu (`Formula.Status = SampleSent`,
`SentBy/SentDate`). `SampleRequest.FormulaId` không được hiểu là công thức đã gửi mẫu, vì field này chỉ dùng cho công thức
khách hàng đã chọn/chốt. Liên kết lần gửi mẫu nên được lưu bằng `SampleRequestSampleTrial` để không làm sai nghĩa công thức
được chọn.
Luồng `MarkSampleRequestsAsSampleSentAsync` chỉ cập nhật trạng thái gửi mẫu, `SendBy/SendDate` và `UpdatedBy/UpdatedDate`
của Sample Request target; không set `SampleRequest.FormulaId`.

Khi chuyển sang `Completed`, đây mới là lúc Sale/chủ thể nghiệp vụ chọn công thức cuối cùng cho Sample Request. Backend
validate cùng company/product, gắn công thức được chọn vào Sample Request, chuyển `SampleRequest.Status = Completed`, set
công thức đó là selected formula của product, và tạo message InternalMail với topic `SampleRequestFormulaCompleted`
(`plm.sample_request.formula.completed`) có nội dung `Công thức ... đã hoàn thành, sẵn sàng cho báo giá.`

`DELETE` là xóa mềm: set `Formula.IsActive = false`, `Formula.IsSelect = false`, và set các `FormulaMaterial.IsActive`
đang active của công thức đó thành `false`. Không xóa cứng dữ liệu.

Response của các API ghi:

```json
{
  "formulaId": "00000000-0000-0000-0000-000000000000",
  "externalId": "VU260700001",
  "status": "Draft",
  "updatedSampleRequestCount": 0,
  "updatedDate": "2026-07-28T10:30:00"
}
```

## Chi phí NVL snapshot và realtime

API `GET /api/v1/crm/quotations/product-pricing-options` trả hai giá ở mỗi Formula:

- `materialCost`: snapshot đang lưu tại `Formula.TotalPrice`, có thể được Ban giám đốc điều chỉnh.
- `realtimeMaterialCost`: tổng `FormulaMaterial.Quantity * latestUnitPrice` tại thời điểm GET.

`isRealtimeMaterialCostComplete` chỉ là `true` khi công thức có ít nhất một item và mọi item đều có giá mới nhất hợp lệ.
Nếu thiếu ít nhất một giá, `realtimeMaterialCost` trả `null` và `missingMaterialPriceCount` cho biết số item thiếu giá.
Formula không có item cũng trả `realtimeMaterialCost = null` và trạng thái không đầy đủ.
Chi phí realtime được làm tròn 6 chữ số thập phân và không được lưu vào Formula.
Mọi phép tính giá dùng `realtimeMaterialCost`; `materialCost` snapshot không còn
là đầu vào của calculator.

Nếu công thức rỗng hoặc có item thiếu giá, `pricing` trả `null`. Backend không
fallback về `Formula.TotalPrice`.

`GET /api/v1/plm/formulas/{formulaId}` trả `totalPrice` bằng tổng `quantity * latestUnitPrice` của các dòng material/product
đang active trong công thức. Field này dùng cùng nguồn latest price với `materials[].price` và `materials[].priceTotal`,
không lấy từ snapshot `Formula.TotalPrice`.

`GET /api/v1/plm/formulas` cũng áp dụng `ApplicationRoleSets.PLM.FormulaPriceViewers`: user không thuộc nhóm này sẽ nhận
`price = null` trong các nhóm formula select/development/standard.

## Giá bán tiêu chuẩn và dữ liệu Formula legacy

Giá NVL (`totalPrice`/`realtimeMaterialCost`) trên API Formula detail/preview luôn được tính realtime từ
đơn giá NVL mới nhất. Ba chỉ số hiển thị định giá hiện hành là `manufacturingCost`,
`standardSellingPrice` và `profitMarginRate` lấy duy nhất từ `ProductPricingVersion` active, `Approved`
mới nhất theo company/product/currency. Nếu chưa có bản Approved, cả ba field là `null`; không fallback
sang giá policy, Formula hoặc giá realtime.

`FormulaPricingEngine` vẫn dùng policy Published đúng company/profile/currency để tính preview/tier và
so sánh chi phí. Block `pricing` là preview độc lập, không nhận bản giá Approved, vì giá đã duyệt có thể
nằm ngoài giới hạn preview của policy. Vì vậy lỗi preview không được làm API Formula detail thất bại hoặc
thay đổi ba card giá đã duyệt ở cấp ngoài.

`Formula.TotalPrice`, `Formula.ProductionPrice`, `Formula.PresidentPrice` và
`Formula.ProfitMarginPrice` được giữ nguyên để đọc dữ liệu lịch sử. Chúng không còn là nguồn giá
chính, không tham gia fallback và không bị flow pricing mới ghi đè.

## PATCH giá snapshot (deprecated)

```http
PATCH /api/v1/plm/formulas/{formulaId}/pricing
```

Endpoint được giữ để client cũ nhận lỗi có kiểm soát, nhưng không còn ghi Formula:

```json
{
  "manufacturingCost": 12000,
  "standardSellingPrice": 125000,
  "expectedUpdatedDate": "2026-07-23T10:30:00"
}
```

Response là HTTP `410 Gone`, operation failure có mã
`PatchFormulaPricingDeprecated`. Client phải chuyển sang API ProductPricingVersion để create/update
Draft và approve. Endpoint cũ không gọi material price service, calculator hoặc save DB.

## Response giá chuẩn từ backend

GET Formula trả pricing canonical từ engine. Khi thiếu policy trả `pricing = null` cùng
`PricingPolicyMissing`. Khi thiếu giá NVL hoặc giá bằng 0, engine dùng 0 để tiếp tục tính và vẫn trả
`pricing`; `MaterialPriceMissing` cùng `missingMaterialPriceCount` chỉ là cảnh báo.
`GET /api/v1/crm/quotations/product-pricing-options` cũng trả cùng cấu trúc `pricing` trong từng Formula,
do đó màn hình tra cứu và màn hình chỉnh sửa dùng chung một kết quả tính.

`pricing` gồm:

- `profile`: `Powder` hoặc `Compound`.
- `materialCost`: trong `pricing` là chi phí NVL realtime dùng để tính.
- `manufacturingCost`: chi phí sản xuất hiệu lực sau khi áp dụng giá mặc định.
- `usedDefaultManufacturingCost`: cho biết backend có dùng giá mặc định hay không.
- `costBase`: `materialCost + manufacturingCost`.
- `standardSellingPrice`.
- `profitMarginRate`.
- `suggestedPriceTiers`: các bậc giá, biên số lượng, tỷ suất so với NVL và `costBase`.

## Quy tắc tính giá dùng chung

PLM và CRM dùng cùng `FormulaPricingEngine`. Profile không còn được suy từ mã sản phẩm hoặc `Additive`;
engine chỉ dùng `Product.FormulaPricingProfile` đã cấu hình tường minh. Policy được resolve theo
`companyId + profile + currency`, phải ở trạng thái `Published`, active và đã tới `EffectiveFrom`.

Default manufacturing cost, default profit margin, cách làm tròn và toàn bộ tier/price offset đều lấy từ
policy DB. `FormulaPriceCalculator` là hàm thuần chỉ nhận `FormulaPricingPolicyDefinition`; calculator không
chứa profile tiers, currency hoặc default price. Tier có `priceOffset = null` trả `unitPrice = null` và
`requiresManualPrice = true`.

Không có policy phù hợp thì `pricing = null`, `pricingStatus = PricingPolicyMissing`; không fallback sang
luật hard-code. Thiếu ít nhất một giá material hoặc có giá bằng 0 thì `pricingStatus = MaterialPriceMissing`
để cảnh báo, nhưng `pricing` vẫn được tính với các dòng đó bằng 0 và không chặn lưu/duyệt.
Giá được chọn để lập báo giá vẫn phải lưu snapshot vào dòng/bậc giá báo giá.

## Ghi chú riêng cho API chi tiết công thức

`GET /api/v1/plm/formulas/{formulaId}` không nhận query `currency`; backend luôn dùng `VND` để resolve pricing policy và không trả `materialCost` snapshot. API này trả `updatedDate` là mốc concurrency canonical: FE giữ nguyên giá trị từ GET và gửi lại dưới tên `expectedUpdatedDate` khi ghi. Với Formula cũ chưa có `UpdatedDate`, API dùng `CreatedDate` làm mốc fallback. API này cũng trả `realtimeMaterialCost`,
`isRealtimeMaterialCostComplete`, `missingMaterialPriceCount`, `manufacturingCost`, `standardSellingPrice`,
`profitMarginRate`, policy id/version, `suggestedPriceTiers`, `pricingStatus` và `pricing`.

Nếu một dòng NVL/sản phẩm không có latest price hoặc latest price là `null`, dòng đó trả
`hasLatestPrice = false`, `latestUnitPrice = 0`, `latestTotalPrice = 0` để FE cảnh báo. Engine đánh dấu
material cost không đầy đủ nhưng vẫn tạo block `pricing` với dòng thiếu giá được tính bằng 0.

Các dòng `materials[]` của API chi tiết công thức trả thêm `hasLatestPrice`, `latestUnitPrice`, `latestTotalPrice`,
`latestPriceDate`, `latestPriceSource` và `supplierPrices`. User không thuộc `ApplicationRoleSets.PLM.FormulaPriceViewers`
không nhận các giá nhạy cảm; các field tổng giá/pricing trả `null` và `supplierPrices` rỗng.

## Ghi chú riêng cho luồng lưu

### Snapshot nhận diện item

Khi PUT/create Formula, backend xác thực `itemId` theo `itemType` và `CompanyId`, rồi tự lấy
`CategoryId`, tên, mã và đơn vị từ bản ghi Material/Product. FE có thể vẫn gửi các field
`categoryId`, `materialNameSnapshot`, `materialExternalIdSnapshot`, `unit` để tương thích contract cũ,
nhưng backend không dùng các giá trị đó để ghi đè snapshot. Với Product, mã snapshot là
`ColourCode`, fallback `Code`. Các API GET Formula dùng `FormulaItemDisplayResolver` để tải theo batch
dữ liệu Material/Product hiện tại, không tạo N+1 query. Material hiển thị tên/mã hiện tại; Product hiển thị
tên `[ColourCode] Name` và mã là `ExternalId` của Sample Request active mới nhất thuộc Product. Snapshot
chỉ là fallback cho dữ liệu cũ không còn quan hệ nguồn. Rule này cũng áp dụng cho API tra cứu giá Formula
trong CRM. Không dùng resolver cho FormulaVersion, `FormulaMaterialSnapshots`, export/PDF và chứng từ lịch sử,
vì các API đó phải hiển thị đúng snapshot tại thời điểm nghiệp vụ.

Màn hình FE có thể chỉ có một nút `Lưu`, nhưng backend vẫn tách contract lưu thành hai API:

- `PUT /api/v1/plm/formulas/{formulaId}` chỉ lưu thông tin công thức và material. API này không nhận và không ghi đè `manufacturingCost`, `standardSellingPrice`, `profitMarginRate` hoặc `materialCost` ở cấp Formula. Nếu FE gửi `materials`, snapshot NVL `Formula.TotalPrice` được tính lại từ tổng `materials[].quantity * materials[].unitPrice`. Nếu FE gửi `materials: []`, snapshot NVL về `0`. Nếu FE không gửi `materials`, backend giữ nguyên material và snapshot NVL cũ.
- `PATCH /api/v1/plm/formulas/{formulaId}/pricing` chỉ lưu giá sản xuất và giá bán tiêu chuẩn. API này không nhận `materialCost`; snapshot NVL chỉ đổi khi lưu material của công thức.

NVL không được thay đổi khi status hiện tại của Formula là `SampleSent`, `Completed` hoặc `Cancelled`. Rule này áp dụng
cho `PUT`, `PATCH /status` hoặc `POST /status-transition` có `formulaUpdate.materials`, và restore Formula Version.
Backend so sánh thành phần theo đúng thứ tự dòng, `itemType`, `itemId` và `quantity`. Nếu FE gửi lại danh sách giống
dữ liệu hiện tại thì backend xem là no-op, không tạo lại dòng NVL và vẫn lưu các field khác như `note`, `stepOfProduct`
hoặc status. Chỉ khi thành phần NVL thực sự khác backend mới trả lỗi và không lưu request. `materials: []` là thay đổi
nếu công thức đang có NVL; `materials: null` hoặc không gửi field luôn giữ nguyên NVL. FE vẫn nên khóa vùng NVL ở ba
status trên, nhưng không bắt buộc phải loại danh sách không đổi khỏi payload của form đầy đủ.

Vì vậy FE phải tách payload submit theo dirty state dù UI chỉ hiển thị một nút lưu.

## Phiên bản công thức phát triển

Mỗi phiên bản lưu snapshot header Formula, giá và toàn bộ `FormulaMaterial.IsActive = true`. `VersionNo` tăng độc lập trong từng Formula; version hiện hành có `EffectiveTo = null`, còn version trước được đóng tại thời điểm tạo version mới.

Snapshot được tạo tự động khi tạo Formula, thay đổi thật sự qua PUT/PATCH pricing, hoặc thực hiện action trạng thái. PUT/PATCH không tạo version mới nếu nội dung snapshot không đổi. Action trạng thái, lưu phiên bản thủ công và khôi phục luôn tạo version vì đây là các mốc nghiệp vụ. Formula, materials và snapshot dùng chung một lần `SaveChanges`, do đó commit hoặc rollback cùng nhau. Khóa mutation theo Formula cùng unique index `(FormulaId, VersionNo)` ngăn hai request đồng thời tạo dữ liệu trùng; conflict từ database được trả về để client reload.

```http
GET  /api/v1/plm/formulas/{formulaId}/versions
GET  /api/v1/plm/formulas/{formulaId}/versions/{versionNo}
POST /api/v1/plm/formulas/{formulaId}/versions
POST /api/v1/plm/formulas/{formulaId}/versions/{versionNo}/restore
```

Hai API GET yêu cầu `PLM.Formula.Detail.View` và luôn lọc `CurrentUser.CompanyId`. Header giá chỉ được trả cho `FormulaPriceViewers`; danh sách item chỉ được trả cho `FormulaMaterialViewers`, và giá từng item tiếp tục được ẩn nếu user không có quyền xem giá.

## Yêu cầu báo giá lại Formula

Endpoint tương thích hiện hữu:

```http
POST /api/v1/plm/formulas/{formulaId}/requote-requests
```

không còn tự triển khai recipient/message riêng. Handler chuyển tiếp sang
`RequestSampleRequestPriceQuoteCommand` với `formulaId` tường minh, vì vậy cùng dùng validation company/product,
conversation Sample Request, recipient President và topic `plm.sample_request.price_quote.requested` như endpoint
`POST /api/v1/plm/sample-requests/{sampleRequestId}/price-quote-requests`.

## Yêu cầu báo giá lại Formula

Endpoint tương thích hiện hữu:

```http
POST /api/v1/plm/formulas/{formulaId}/requote-requests
```

không còn tự triển khai recipient/message riêng. Handler chuyển tiếp sang
`RequestSampleRequestPriceQuoteCommand` với `formulaId` tường minh, vì vậy cùng dùng validation company/product,
conversation Sample Request, recipient President và topic `plm.sample_request.price_quote.requested` như endpoint
`POST /api/v1/plm/sample-requests/{sampleRequestId}/price-quote-requests`.

POST lưu yêu cầu `PLM.Formula.Manage`; POST khôi phục yêu cầu đồng thời `PLM.Formula.Manage` và `PLM.FormulaPricing.Update` vì action này ghi lại cả giá snapshot. Current user phải có `EmployeeId`. Khôi phục không sửa version cũ: backend thay header/material active của Formula bằng snapshot đã chọn rồi tạo một version mới với `ChangeReason = Restored from version ...`. Do contract FormulaVersion không snapshot `ExternalId`, `ProductId`, `EffectiveDate`, `IsSelect` và các field audit trạng thái, thao tác restore giữ nguyên các field đó trên Formula hiện tại.
## Tình trạng mua hiện tại của NVL

`GET /api/v1/plm/formulas/{formulaId}` trả tình trạng mua hiện tại trên từng phần tử `materials` khi item là NVL:

```json
{
  "itemId": "00000000-0000-0000-0000-000000000000",
  "itemType": "Material",
  "purchaseStatus": "Unavailable",
  "isPurchaseAvailable": false,
  "purchaseStatusReason": "Nhà cung cấp ngừng sản xuất",
  "purchaseStatusEffectiveFrom": "2026-09-15T08:00:00",
  "expectedAvailableDate": null
}
```

Dữ liệu là trạng thái hiện tại từ `MaterialPurchaseAvailability`, không phải snapshot của version công thức. NVL
chưa có record được hiểu là `Available`; item Product trả các field trên là `null`. Công thức cũ vẫn hiển thị NVL
`Unavailable` để Lab biết dòng nào cần thay. Hiện check chặn NVL này khi ghi công thức đang được tắt tạm bằng
`EnforceMaterialPurchaseAvailabilityOnFormulaWrite = false`; đổi cờ thành `true` để bật lại.

## Tự yêu cầu xác nhận lại giá chuẩn khi Lab thay đổi NVL

`PUT /api/v1/plm/formulas/{formulaId}` và cập nhật `formulaUpdate.materials` qua API status dùng chung `FormulaPricingReviewService` với luồng xác nhận Formula lần đầu. Trigger chỉ chạy khi Formula trước khi lưu là `Approved`, vẫn giữ Product cũ, và bản giá chuẩn VND Approved active mới nhất có giá bán lớn hơn 0 và lấy chính Formula này làm nguồn (`SourceFormulaId`). Draft, công thức chưa có giá chuẩn hoặc công thức không phải nguồn của giá chuẩn hiện hành không tự gửi yêu cầu này.

Backend so sánh `itemType`, `itemId`, `quantity` ở độ chính xác 10 chữ số thập phân như khi lưu. Thêm/bớt/thay item hoặc thay định lượng là thay đổi; chỉ đổi thứ tự dòng, giá gửi từ client, tên/mã snapshot hoặc ghi chú không kích hoạt. Không gửi `materials` hoặc gửi `null` giữ nguyên NVL.

Lần lưu đủ điều kiện cập nhật `CheckBy`/`CheckDate` như một lần Lab xác nhận lại thành phần, cùng transaction với Formula và FormulaVersion. Giá chuẩn Approved và snapshot giá cũ được giữ nguyên. Vì bộ lọc Executive Sample Request Pricing Overview `view=NeedsPricing` so sánh `CheckDate` với lần Approved giá gần nhất, sản phẩm xuất hiện trong danh sách yêu cầu cập nhật giá chuẩn và có attention source `LabFormulaConfirmed` cho tới khi BGD duyệt giá mới. Không cần FE gọi thêm requote API sau khi lưu.

Trước khi lưu snapshot, backend ghi sự kiện `LabFormulaConfirmed` và workflow outbox cùng transaction. Worker gửi message **Yêu cầu xác nhận lại giá chuẩn** theo đúng topic, payload `LabConfirmed`, action `Executive.OpenProductPricingReview`, recipient và quy tắc mute của lần xác nhận đầu. Nội dung nêu Lab đã thay đổi NVL. API status dùng `sampleRequestId` nếu có; PUT ưu tiên Sample Request active cùng company/Product đang gắn Formula, rồi bản mới nhất của Product nếu chưa có liên kết. Mỗi lần thay đổi đủ điều kiện ghi một yêu cầu vào conversation đã chọn; vừa xác nhận vừa sửa NVL trong cùng action không tạo hai sự kiện/job. Sample Request nội bộ tiếp tục no-op theo `SampleRequestMessageRules`. Nếu không có Sample Request, dữ liệu vẫn lưu và response nêu không thể enqueue thông báo. Nếu thiếu President hoặc gửi lỗi, job được giữ để retry; FE xem trạng thái trên lịch sử sự kiện, không cần lưu lại công thức.

## Hoàn thành trực tiếp yêu cầu nội bộ KH_VIETAUS

Chỉ `Customer.ExternalId=KH_VIETAUS` **và** `SampleRequest.RequestType` được IsInternalRequestType nhận diện (Nội bộ/Noi_bo/Internal/private) mới dùng nhánh này. Điều kiện không phụ thuộc mốc 01/11; TP vẫn phải còn mở, đúng company/visibility và người thao tác có ManageSampleLabWorkflow, employee active. Nhận diện thuần dùng PLMInternalSampleRules; không đổi rule OR của ShouldSuppressMessages.

PATCH `/{formulaId}/status` và POST `/{formulaId}/status-transition` nhận thêm đích Completed có điều kiện: bắt buộc SampleRequestId tường minh, ExpectedUpdatedDate của VU và ExpectedRequestUpdatedDate khớp TP (null chỉ hợp lệ nếu TP lưu null). Chỉ Draft/Approved/Rework/SampleSent được hoàn thành, không sửa TP Completed/Cancelled/LabDeclined hoặc công thức đã đóng. Completed không được gửi lượng kg. Company/product/active, quyền, pause lịch sử và token đều được BE kiểm tra từ dữ liệu thật, không dựa vào cờ FE.

Trong một transaction: khóa Product để serialize lựa chọn VU, kiểm tra/khóa token TP và VU, lưu thay đổi công thức nếu có qua service hiện hành, gắn FormulaId cho **đúng một TP**, đổi TP và VU sang Completed, chọn IsSelect cho VU này theo quy tắc một công thức được chọn trên Product. Các VU khác của Product chỉ bỏ IsSelect theo quy tắc chọn hiện có; không đổi status hoặc FormulaId của TP khác. Ghi audit, FormulaVersion và RequestCompletedWithoutTrial; lỗi snapshot/save rollback toàn bộ. Retry cũ bị từ chối, không tạo thêm sự kiện.

Không tạo Trial/gửi chip/mẫu, không cần phản hồi giá/mẫu hoặc bước Complete của Sale, không xếp thông báo/phê duyệt giá cho nhánh nội bộ này. KH_VIETAUS nhưng loại ngoài nội bộ, hoặc Nội bộ nhưng khách khác, tiếp tục nhánh workflow thường và không được gọi Completed trực tiếp. Không migration, thêm cột/bảng hoặc backfill TP cũ.

FE FormulaWorkspace đổi hành động thành Hoàn thành; tạo mới có Tạo và hoàn thành. Lab card/table/drawer dùng stage InternalFormulaCompletion, mode InternalDirect và bước công thức, không đưa ra gửi mẫu/giá/phản hồi. RequestType lấy quickSummary của TP, khách lấy hero; BE vẫn xác thực điều kiện thật. Triển khai FE/BE cùng phiên bản để dùng đích Completed mới.
