using System.Text.Json;
using HRM.Application.Commons.Models;
using HRM.Application.Commons.Pagination;
using MediatR;

namespace HRM.Application.Features.PLM.Manufacturing.Queries.GetMfgAuditHistory;

public sealed record GetMfgAuditHistoryQuery(Guid OrderId, int PageNumber = 1, int PageSize = 25)
    : IRequest<OperationResult<PagedResult<MfgAuditHistoryDto>>>;

public sealed record MfgAuditHistoryDto(Guid Id, string Action, string EntityType, Guid RecordId,
    Guid? ManufacturingFormulaId, Guid? PerformedBy, string? ActorAccountSnapshot, DateTime PerformedAtUtc,
    Guid CorrelationId, JsonElement? OldValues, JsonElement? NewValues, JsonElement? Metadata);
