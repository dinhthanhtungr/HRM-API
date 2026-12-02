using System.Text.Json;
using System.Text.Json.Nodes;

namespace HRM.Application.Features.PLM.Manufacturing.Queries.GetMfgAuditHistory;

internal static class MfgAuditVisibility
{
    public static JsonElement? Mask(JsonDocument? document, bool canViewPrices)
    {
        if (document is null) return null;
        if (canViewPrices) return document.RootElement.Clone();
        var node = JsonNode.Parse(document.RootElement.GetRawText());
        RemovePrices(node);
        return JsonSerializer.SerializeToElement(node);
    }

    private static void RemovePrices(JsonNode? node)
    {
        if (node is JsonObject obj)
            foreach (var key in obj.Select(x => x.Key).ToArray())
            {
                if (key.Contains("Price", StringComparison.OrdinalIgnoreCase)
                    || key.Contains("Cost", StringComparison.OrdinalIgnoreCase)
                    || key.Contains("Margin", StringComparison.OrdinalIgnoreCase)) obj.Remove(key);
                else RemovePrices(obj[key]);
            }
        else if (node is JsonArray array)
            foreach (var child in array) RemovePrices(child);
    }
}
