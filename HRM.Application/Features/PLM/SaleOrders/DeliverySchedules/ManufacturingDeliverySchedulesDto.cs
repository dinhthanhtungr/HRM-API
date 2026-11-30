namespace HRM.Application.Features.PLM.SaleOrders.DeliverySchedules;

public sealed record ManufacturingDeliverySchedulesDto(Guid MfgId, string ExternalId,
    DateOnly? ProductionExpectedDate, IReadOnlyList<ManufacturingDeliveryScheduleDetailDto> Details);

public sealed record ManufacturingDeliveryScheduleDetailDto(Guid OrderId, Guid DetailId,
    string OrderExternalId, string? ProductCode, string Revision, DeliveryDateSummaryDto DeliveryDates);
