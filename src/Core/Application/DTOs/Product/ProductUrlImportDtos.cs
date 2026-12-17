using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Application.DTOs;

public sealed record ImportProductFromUrlRequestDto
{
    [Required, MaxLength(2048)]
    public string Url { get; init; } = default!;

    /// <summary>"digikala" | "torob" | "basalam" | "tecnolife" | "generic"</summary>
    public string? Platform { get; init; }

    /// <summary>e.g. "20481188" for dkp-20481188</summary>
    public string? ExternalProductId { get; init; }

    /// <summary>e.g. "73610868" from ?variant_id=73610868</summary>
    public string? ExternalVariantId { get; init; }

    /// <summary>Optional pre-fetched JSON payload provided by the client when remote edge blocks server requests (HTTP 403).</summary>
    public JsonElement? RawPayload { get; init; }

    /// <summary>Optional pre-fetched HTML/JSON text provided by the client as a fallback.</summary>
    public string? RawHtml { get; init; }
}

public sealed record ImportProductFromUrlResponseDto
{
    public string Platform { get; init; } = "generic";
    public string ContentType { get; init; } = "text/html";
    public object? RawPayload { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExternalProductId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExternalVariantId { get; init; }
}

public sealed record UploadMediaFromUrlRequestDto
{
    [Required, MaxLength(2048)]
    public string ImageUrl { get; init; } = default!;

    /// <summary>"product" | "brand" | "category" | "banner"</summary>
    [Required]
    public string EntityType { get; init; } = "product";

    /// <summary>"products" | "brands" | "categories" | "banners"</summary>
    public string Folder { get; init; } = "products";
}

public sealed record BulkSyncCategoryAttributesRequestDto
{
    public List<UpsertCategoryAttributeItemDto> Items { get; init; } = new();
}

public sealed record UpsertCategoryAttributeItemDto
{
    [Required, MaxLength(128)]
    public string Code { get; init; } = default!;

    [Required, MaxLength(200)]
    public string Name { get; init; } = default!;

    /// <summary>"String" | "Integer" | "Decimal" | "Boolean" | "Date" | "Select" | "MultiSelect"</summary>
    [Required]
    public string DataType { get; init; } = "String";

    public string? Unit { get; init; }
    public bool IsFilterable { get; init; } = true;
    public bool IsSearchable { get; init; } = true;
    public bool IsComparable { get; init; }
    public bool IsRequired { get; init; }
    public int SortOrder { get; init; }
    public List<string>? EnsureOptionValues { get; init; }
}

public sealed class ResolvedCategoryAttributeDto
{
    public int Id { get; set; }
    public int CategoryId { get; set; }
    public int AttributeDefinitionId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public AttributeDataType DataType { get; set; }
    public string? Unit { get; set; }
    public bool IsRequired { get; set; }
    public bool IsFilterable { get; set; } = true;
    public bool IsSearchable { get; set; } = true;
    public bool IsComparable { get; set; }
    public bool IsVisibleOnProductPage { get; set; } = true;
    public int SortOrder { get; set; }
    public bool IsInherited { get; set; }
    public List<AttributeOptionDto> Options { get; set; } = new();
    public List<int> AttributeOptionIds { get; set; } = new();
    public Dictionary<string, int> OptionIdsByValue { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public AttributeDefinitionDto AttributeDefinition { get; set; } = new();
}
