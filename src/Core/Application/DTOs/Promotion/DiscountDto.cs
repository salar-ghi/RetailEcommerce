using System.Text.Json;
using System.Text.Json.Serialization;

namespace Application.DTOs;

public class DiscountDto
{
    public int Id { get; set; }
    public string Type { get; set; }
    public decimal Value { get; set; }
}

[JsonConverter(typeof(DiscountScopeJsonConverter))]
public class DiscountScopeDto
{
    /// <summary>"all" | "order" | "products" | "categories" | "brands" | "users" | "roles"</summary>
    public string Type { get; set; } = "all";
    public List<long> ProductIds { get; set; } = new();
    public List<int> CategoryIds { get; set; } = new();
    public List<int> BrandIds { get; set; } = new();
    public List<string> UserIds { get; set; } = new();
    public List<int> RoleIds { get; set; } = new();
    public List<string> BranchIds { get; set; } = new();
    public bool IncludeSubcategories { get; set; } = true;
}

public sealed class DiscountScopeJsonConverter : JsonConverter<DiscountScopeDto>
{
    private static readonly JsonSerializerOptions InnerOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public override DiscountScopeDto Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return new DiscountScopeDto();
        }

        if (reader.TokenType == JsonTokenType.String)
        {
            return new DiscountScopeDto { Type = reader.GetString() ?? "all" };
        }

        if (reader.TokenType == JsonTokenType.StartObject)
        {
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            return new DiscountScopeDto
            {
                Type = ReadString(root, "type") ?? "all",
                ProductIds = ReadList<long>(root, "productIds"),
                CategoryIds = ReadList<int>(root, "categoryIds"),
                BrandIds = ReadList<int>(root, "brandIds"),
                UserIds = ReadList<string>(root, "userIds"),
                RoleIds = ReadList<int>(root, "roleIds"),
                BranchIds = ReadList<string>(root, "branchIds"),
                IncludeSubcategories = ReadBool(root, "includeSubcategories", true)
            };
        }

        throw new JsonException($"Unexpected token {reader.TokenType} when deserializing DiscountScopeDto.");
    }

    public override void Write(Utf8JsonWriter writer, DiscountScopeDto value, JsonSerializerOptions options)
    {
        value ??= new DiscountScopeDto();
        writer.WriteStartObject();
        writer.WriteString("type", value.Type ?? "all");
        WriteList(writer, "productIds", value.ProductIds ?? new(), options);
        WriteList(writer, "categoryIds", value.CategoryIds ?? new(), options);
        WriteList(writer, "brandIds", value.BrandIds ?? new(), options);
        WriteList(writer, "userIds", value.UserIds ?? new(), options);
        WriteList(writer, "roleIds", value.RoleIds ?? new(), options);
        WriteList(writer, "branchIds", value.BranchIds ?? new(), options);
        writer.WriteBoolean("includeSubcategories", value.IncludeSubcategories);
        writer.WriteEndObject();
    }

    private static string? ReadString(JsonElement obj, string name)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.String)
                return prop.Value.GetString();
        }
        return null;
    }

    private static bool ReadBool(JsonElement obj, string name, bool fallback)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase)
                && prop.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                return prop.Value.GetBoolean();
        }
        return fallback;
    }

    private static List<T> ReadList<T>(JsonElement obj, string name)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.Array)
                return JsonSerializer.Deserialize<List<T>>(prop.Value.GetRawText(), InnerOptions) ?? new List<T>();
        }
        return new List<T>();
    }

    private static void WriteList<T>(Utf8JsonWriter writer, string name, List<T> items, JsonSerializerOptions options)
    {
        writer.WritePropertyName(name);
        JsonSerializer.Serialize(writer, items, options);
    }
}

public sealed class ScopeLabelItemDto
{
    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
}

public sealed class DiscountScopeLabelsDto
{
    public List<ScopeLabelItemDto> Categories { get; set; } = new();
    public List<ScopeLabelItemDto> Brands { get; set; } = new();
    public List<ScopeLabelItemDto> Products { get; set; } = new();
    public List<ScopeLabelItemDto> Users { get; set; } = new();
    public List<ScopeLabelItemDto> Roles { get; set; } = new();
}

public class PromotionDiscountDto
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string DiscountType { get; set; } = "percentage";
    public decimal Amount { get; set; }
    public decimal? MaxDiscountAmount { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public decimal? MinimumOrder { get; set; }
    public int? MaxUsage { get; set; }
    public int? PerUserMaxUsage { get; set; }
    public int UsedCount { get; set; }
    public string Description { get; set; } = string.Empty;
    public bool IsActive { get; set; }
    public string Status { get; set; } = "active";
    public string Channel { get; set; } = "all";
    public bool IsStackable { get; set; }
    public int Priority { get; set; }
    public DiscountScopeDto Scope { get; set; } = new();
    public DiscountScopeLabelsDto ScopeLabels { get; set; } = new();
    public List<long> ProductIds { get; set; } = new();
    public List<int> CategoryIds { get; set; } = new();
    public List<int> BrandIds { get; set; } = new();
    public List<string> UserIds { get; set; } = new();
    public List<int> RoleIds { get; set; } = new();
    public List<string> BranchIds { get; set; } = new();
    public DateTime? CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public class CreateDiscountRequestDto
{
    public string Code { get; set; } = string.Empty;
    public string DiscountType { get; set; } = "percentage";
    public decimal Amount { get; set; }
    public decimal? MaxDiscountAmount { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public decimal? MinimumOrder { get; set; }
    public int? MaxUsage { get; set; }
    public int? PerUserMaxUsage { get; set; }
    public string Description { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public string Channel { get; set; } = "all";
    public bool IsStackable { get; set; } = false;
    public int Priority { get; set; } = 0;
    public DiscountScopeDto? Scope { get; set; }
    // Backward-compatible flat fields
    public List<long>? ProductIds { get; set; }
    public List<int>? CategoryIds { get; set; }
    public List<int>? BrandIds { get; set; }
    public List<string>? UserIds { get; set; }
    public List<int>? RoleIds { get; set; }
    public List<string>? BranchIds { get; set; }
}

public class UpdateDiscountRequestDto
{
    public string? Code { get; set; }
    public string? DiscountType { get; set; }
    public decimal? Amount { get; set; }
    public decimal? MaxDiscountAmount { get; set; }
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public decimal? MinimumOrder { get; set; }
    public int? MaxUsage { get; set; }
    public int? PerUserMaxUsage { get; set; }
    public string? Description { get; set; }
    public bool? IsActive { get; set; }
    public string? Channel { get; set; }
    public bool? IsStackable { get; set; }
    public int? Priority { get; set; }
    public DiscountScopeDto? Scope { get; set; }
    // Backward-compatible flat fields
    public List<long>? ProductIds { get; set; }
    public List<int>? CategoryIds { get; set; }
    public List<int>? BrandIds { get; set; }
    public List<string>? UserIds { get; set; }
    public List<int>? RoleIds { get; set; }
    public List<string>? BranchIds { get; set; }
}

public class DiscountCalculationRequestDto
{
    public string Code { get; set; } = string.Empty;
    public decimal OrderTotal { get; set; }
    public string? UserId { get; set; }
    public string? Channel { get; set; }
    public string? BranchId { get; set; }
    public bool IncludeSubcategories { get; set; } = true;
    public List<DiscountCalculationItemDto> Items { get; set; } = new();
}

public class DiscountCalculationItemDto
{
    public long ProductId { get; set; }
    // Client-sent CategoryId/BrandId/UnitPrice are intentionally ignored by the server rule engine.
    public int? CategoryId { get; set; }
    public int? BrandId { get; set; }
    public decimal Quantity { get; set; } = 1;
    public decimal UnitPrice { get; set; }
}

public class DiscountCalculationResultDto
{
    public int? PromotionId { get; set; }
    public int? DiscountId { get; set; }
    public string Code { get; set; } = string.Empty;
    public bool IsApplicable { get; set; }
    public string Message { get; set; } = string.Empty;
    public decimal Subtotal { get; set; }
    public decimal EligibleSubtotal { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal? MaxDiscountAmount { get; set; }
    public bool IsStackable { get; set; }
    public int Priority { get; set; }
    public decimal FinalTotal { get; set; }
    public List<DiscountCalculationLineDto> Lines { get; set; } = new();
}

public class DiscountCalculationLineDto
{
    public long ProductId { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal LineSubtotal { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal DiscountedUnitPrice { get; set; }
    public decimal FinalLineTotal { get; set; }
}

public sealed class ReserveDiscountRequestDto
{
    public string OrderId { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public OrderChannel Channel { get; set; } = OrderChannel.Online;
    public string? BranchId { get; set; }
    public bool IncludeSubcategories { get; set; } = true;
    public List<DiscountCalculationItemDto> Items { get; set; } = new();
}

public sealed class DiscountReservationResultDto
{
    public int PromotionId { get; set; }
    public int DiscountId { get; set; }
    public string Code { get; set; } = string.Empty;
    public decimal Subtotal { get; set; }
    public decimal EligibleSubtotal { get; set; }
    public decimal DiscountAmount { get; set; }
    public List<DiscountCalculationLineDto> Lines { get; set; } = new();
}
