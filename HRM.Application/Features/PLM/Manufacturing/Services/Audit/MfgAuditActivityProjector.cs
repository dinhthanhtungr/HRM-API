using System.Text.Json;
using HRM.Application.Features.PLM.Manufacturing.Dtos;
using HRM.Application.Features.PLM.Manufacturing.Services.Formulas;
using HRM.Domain.Entities.ManufacturingSchema;

namespace HRM.Application.Features.PLM.Manufacturing.Services.Audit;

internal static class MfgAuditActivityProjector
{
    internal static MfgAuditActivityDto Project(IReadOnlyList<MfgAuditLog> logs, string? employeeName,
        IReadOnlyDictionary<Guid, string> formulaCodes, bool detail)
    {
        var ordered = logs.OrderBy(x => x.PerformedAtUtc).ThenBy(x => x.Id).ToArray();
        var last = ordered[^1];
        var transitions = ordered.Where(x => x.Action != "PdfGenerated" && x.EntityType != nameof(ProductionSelectVersion))
            .GroupBy(x => (x.EntityType, x.RecordId)).Select(g =>
            {
                var entries = g.ToArray();
                var before = State(entries[0], true);
                var after = State(entries[0], false);
                foreach (var row in entries.Skip(1))
                {
                    if (row.Action == "Deleted") after = null;
                    else { after ??= []; foreach (var pair in State(row, false) ?? []) after[pair.Key] = pair.Value; }
                }
                return new Transition(entries[^1], before, after);
            }).ToList();

        // A replaced EF row is one business edit only when the complete old identity is known and unambiguous.
        var removed = transitions.Where(x => x.IsMaterial && Active(x.Before) && !Active(x.After)).ToArray();
        var added = transitions.Where(x => x.IsMaterial && !Active(x.Before) && Active(x.After)).ToArray();
        foreach (var old in removed)
        {
            if (!KnownMaterial(old.Before)) continue;
            var key = Identity(old.Before!);
            var candidates = added.Where(x => KnownMaterial(x.After) && Identity(x.After!) == key).ToArray();
            if (candidates.Length != 1 || removed.Count(x => KnownMaterial(x.Before) && Identity(x.Before!) == key) != 1) continue;
            var next = candidates[0];
            transitions.Remove(old); transitions.Remove(next);
            transitions.Add(new Transition(next.Row, old.Before, next.After));
        }

        var changes = transitions.SelectMany((x, index) => Changes(x)
            .Select(change => change with { Group = "g" + index })).ToList();
        var orderStatuses = changes.Where(x => x.Target == nameof(MfgProductionOrder) && x.Field == "Status").ToArray();
        changes.RemoveAll(x => x.Kind == "initial" && x.Field == "Status" && x.After is { ValueKind: JsonValueKind.String } status && status.GetString() == "New");
        changes = changes.Where(x => !(x.Target is "SchedualMfg" or "MfgOperationSchedule"
            && x.Kind == "initial" && x.Field == "Status" && orderStatuses.Any(order => Same(order.After, x.After)))).ToList();
        var selections = ordered.Where(x => x.EntityType == nameof(ProductionSelectVersion)).ToArray();
        var opened = selections.LastOrDefault(x => x.Action == "Created");
        var closed = selections.LastOrDefault(x => Value(State(x, false), "ValidTo") is { ValueKind: not JsonValueKind.Null });
        if (opened?.ManufacturingFormulaId is { } selected && selected != closed?.ManufacturingFormulaId)
            changes.Insert(0, new(closed?.ManufacturingFormulaId is null ? "selected" : "changed", nameof(ManufacturingFormula), "FormulaSelection",
                Code(closed?.ManufacturingFormulaId, formulaCodes), Code(selected, formulaCodes),
                closed?.ManufacturingFormulaId is { } oldId && formulaCodes.ContainsKey(oldId), formulaCodes.ContainsKey(selected), null, null, "selection"));

        var pdf = ordered.LastOrDefault(x => x.Action == "PdfGenerated");
        var intent = pdf is null ? null : Text(Properties(pdf.Metadata), "Intent");
        var kind = pdf is not null ? intent?.ToLowerInvariant() switch { "print" => "pdf-print", "download" => "pdf-download", "view" => "pdf-view", _ => "pdf-generated" }
            : opened is not null ? "formula-selected"
            : ordered.Any(x => x.EntityType == nameof(MfgProductionOrder) && x.Action == "Created") ? "created"
            : ordered.Any(x => x.EntityType.StartsWith("ManufacturingFormulaAdjustment", StringComparison.Ordinal)) ? "adjustment-changed"
            : ordered.Any(x => x.EntityType is nameof(ManufacturingFormulaMaterial) or nameof(ManufacturingFormula)) ? "formula-changed"
            : ordered.Any(x => (x.EntityType is "SchedualMfg" or "MfgOperationSchedule") && x.Action == "Created") ? "schedule-created"
            : ordered.Any(x => x.EntityType is "SchedualMfg" or "MfgOperationSchedule") ? "schedule-changed" : "changed";
        var formulaId = ordered.LastOrDefault(x => x.ManufacturingFormulaId.HasValue)?.ManufacturingFormulaId;
        var formulaCode = pdf is null ? null : Text(Properties(pdf.Metadata), "Va");
        if (formulaCode is null && formulaId.HasValue) formulaCodes.TryGetValue(formulaId.Value, out formulaCode);
        var more = changes.Count > 2 || changes.Any(x => Long(x.Before) || Long(x.After));
        var visible = detail ? changes.ToArray() : changes.Take(2).Select(x => x with { Before = Shorten(x.Before), After = Shorten(x.After) }).ToArray();
        return new(last.Id, last.PerformedAtUtc, string.IsNullOrWhiteSpace(employeeName) ? null : employeeName.Trim(),
            last.PerformedBy is null && string.IsNullOrWhiteSpace(last.ActorAccountSnapshot), kind, formulaCode,
            changes.Count, pdf is null ? 0 : changes.Count(x => x.Field == "LotNo"), visible, !detail && more);
    }

    private static IEnumerable<MfgAuditChangeDto> Changes(Transition t)
    {
        var state = Active(t.After) ? t.After : t.Before;
        var target = t.IsMaterial
            ? Text(state, "MaterialExternalIdSnapshot") ?? Text(state, "ProductExternalIdSnapshot") ?? TargetType(t.Row.EntityType)
            : TargetType(t.Row.EntityType);
        var type = Value(state, "itemType") is { ValueKind: JsonValueKind.Number } item && item.TryGetInt32(out var number) ? number : (int?)null;
        var lot = Text(state, "LotNo");
        if (t.IsMaterial && Active(t.Before) != Active(t.After))
        {
            var adding = Active(t.After);
            var quantityField = t.Row.EntityType == nameof(ManufacturingFormulaAdjustmentItem) ? "DeltaQuantity" : "Quantity";
            yield return new(adding ? "added" : "removed", target, quantityField,
                adding ? null : Value(t.Before, quantityField), adding ? Value(t.After, quantityField) : null,
                adding || t.Before?.ContainsKey(quantityField) == true, !adding || t.After?.ContainsKey(quantityField) == true, type, lot);
            yield break;
        }
        if (t.IsMaterial && !Active(t.Before) && !Active(t.After)) yield break;
        if (t.IsMaterial && t.Before is not null && t.After is not null
            && new[] { "MaterialId", "ProductId" }.Any(key => t.Before.ContainsKey(key) && t.After.ContainsKey(key) && !Same(Value(t.Before, key), Value(t.After, key))))
        {
            var oldCode = Text(t.Before, "MaterialExternalIdSnapshot") ?? Text(t.Before, "ProductExternalIdSnapshot");
            var newCode = Text(t.After, "MaterialExternalIdSnapshot") ?? Text(t.After, "ProductExternalIdSnapshot");
            yield return new("changed", target, "Item", oldCode is null ? null : JsonSerializer.SerializeToElement(oldCode),
                newCode is null ? null : JsonSerializer.SerializeToElement(newCode), oldCode is not null, newCode is not null, type, lot);
        }
        foreach (var field in MfgAuditActivityFields.Visible.Where(x => x is not "IsActive" and not "ManufacturingFormulaId" and not "MaterialId" and not "ProductId"))
        {
            var before = Value(t.Before, field); var after = Value(t.After, field);
            if (field == "PlpuNote") { before = ManualPlpu(before); after = ManualPlpu(after); }
            if (Same(before, after)) continue;
            yield return new(t.Before is null ? "initial" : t.After is null ? "removed" : "changed", target, field,
                before, after, t.Before is null || t.Before.ContainsKey(field), t.After is null || t.After.ContainsKey(field), type, lot);
        }
    }

    private static Dictionary<string, JsonElement>? State(MfgAuditLog row, bool before)
    {
        if (before && row.Action == "Created" || !before && row.Action == "Deleted") return null;
        var metadata = Properties(row.Metadata);
        if (metadata.TryGetValue(before ? "BusinessBefore" : "BusinessAfter", out var snapshot) && snapshot.ValueKind == JsonValueKind.Object)
            return snapshot.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.Clone());
        var material = row.EntityType is nameof(ManufacturingFormulaMaterial) or nameof(ManufacturingFormulaAdjustmentItem);
        var state = metadata.Where(x => material && (x.Key is "MaterialExternalIdSnapshot" or "ProductExternalIdSnapshot"
            or "itemType" or "LotNo")).ToDictionary(x => x.Key, x => x.Value);
        var values = Properties(before ? row.OldValues : row.NewValues);
        // Legacy metadata identifies the CURRENT item. It cannot name the previous item of an ID replacement.
        if (before && (values.ContainsKey("MaterialId") || values.ContainsKey("ProductId")))
        {
            state.Remove("MaterialExternalIdSnapshot"); state.Remove("ProductExternalIdSnapshot");
        }
        foreach (var pair in values) state[pair.Key] = pair.Value;
        return state;
    }

    private static Dictionary<string, JsonElement> Properties(JsonDocument? doc) => doc?.RootElement.ValueKind == JsonValueKind.Object
        ? doc.RootElement.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.Clone()) : [];
    private static JsonElement? Value(Dictionary<string, JsonElement>? state, string key)
        => state is not null && state.TryGetValue(key, out var value) ? value : null;
    private static string? Text(Dictionary<string, JsonElement>? state, string key)
        => Value(state, key) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
    private static bool Active(Dictionary<string, JsonElement>? state)
        => state is not null && Value(state, "IsActive") is not { ValueKind: JsonValueKind.False };
    private static bool KnownMaterial(Dictionary<string, JsonElement>? state) => state is not null
        && state.ContainsKey("Quantity") && state.ContainsKey("itemType") && state.ContainsKey("CategoryId")
        && state.ContainsKey("LotNo") && (state.ContainsKey("MaterialId") || state.ContainsKey("ProductId"));
    private static string Identity(Dictionary<string, JsonElement> state) => string.Join("|",
        new[] { "MaterialId", "ProductId", "itemType", "CategoryId", "LotNo" }.Select(x => Value(state, x)?.ToString()));
    private static JsonElement? Code(Guid? id, IReadOnlyDictionary<Guid, string> codes)
        => id.HasValue && codes.TryGetValue(id.Value, out var code) ? JsonSerializer.SerializeToElement(code) : null;
    private static string TargetType(string type) => type is nameof(MfgProductionOrder) or nameof(ManufacturingFormula)
        or nameof(ManufacturingFormulaMaterial) or nameof(ManufacturingFormulaAdjustment) or nameof(ManufacturingFormulaAdjustmentBatch)
        or nameof(ManufacturingFormulaAdjustmentItem) or "SchedualMfg" or "MfgOperationSchedule" ? type : "ProductionInformation";
    private static bool Same(JsonElement? a, JsonElement? b)
    {
        static bool Empty(JsonElement? x) => !x.HasValue || x.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            || x.Value.ValueKind == JsonValueKind.String && string.IsNullOrEmpty(x.Value.GetString());
        if (Empty(a) && Empty(b)) return true;
        if (a is { ValueKind: JsonValueKind.Number } av && b is { ValueKind: JsonValueKind.Number } bv
            && av.TryGetDecimal(out var ad) && bv.TryGetDecimal(out var bd)) return ad == bd;
        return a?.ToString() == b?.ToString();
    }
    private static bool Long(JsonElement? value) => value is { ValueKind: JsonValueKind.String } element && element.GetString()!.Length > 120;
    private static JsonElement? ManualPlpu(JsonElement? value) => value is { ValueKind: JsonValueKind.String } text
        ? JsonSerializer.SerializeToElement(ManufacturingNoteRules.ManualPlpuNote(text.GetString())) : value;
    private static JsonElement? Shorten(JsonElement? value)
    {
        if (!Long(value)) return value;
        var text = value!.Value.GetString()!;
        var length = char.IsHighSurrogate(text[116]) ? 116 : 117;
        return JsonSerializer.SerializeToElement(text[..length] + "…");
    }
    private sealed record Transition(MfgAuditLog Row, Dictionary<string, JsonElement>? Before, Dictionary<string, JsonElement>? After)
    {
        public bool IsMaterial => Row.EntityType is nameof(ManufacturingFormulaMaterial) or nameof(ManufacturingFormulaAdjustmentItem);
    }
}
