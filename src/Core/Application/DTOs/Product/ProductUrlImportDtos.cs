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

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FetchStrategy { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NormalizedImportedProductDto? NormalizedProduct { get; init; }
}

public sealed record NormalizedImportedProductDto
{
    public string? ExternalProductId { get; init; }
    public string? SelectedVariantId { get; init; }
    public string? TitleFa { get; init; }
    public string? TitleEn { get; init; }
    public ImportedBrandDto? Brand { get; init; }
    public ImportedCategoryDto? Category { get; init; }
    public IReadOnlyList<ImportedBreadcrumbDto> Breadcrumbs { get; init; } = Array.Empty<ImportedBreadcrumbDto>();
    public IReadOnlyList<ImportedVariantDto> Variants { get; init; } = Array.Empty<ImportedVariantDto>();
    public ImportedVariantDto? SelectedVariant { get; init; }
    public IReadOnlyList<ImportedSpecificationGroupDto> Specifications { get; init; } = Array.Empty<ImportedSpecificationGroupDto>();
    public string? Description { get; init; }
    public string? ShortReview { get; init; }
    public ImportedExpertReviewsDto? ExpertReviews { get; init; }
    public ImportedDimensionsDto? Dimensions { get; init; }
    public string? MainImageUrl { get; init; }
    public IReadOnlyList<string> GalleryImages { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> ReviewImageUrls { get; init; } = Array.Empty<string>();
}

public sealed record ImportedBrandDto
{
    public string? Id { get; init; }
    public string? Code { get; init; }
    public string? TitleFa { get; init; }
    public string? TitleEn { get; init; }
    public string? Name { get; init; }
    public string? LogoUrl { get; init; }
}

public sealed record ImportedCategoryDto
{
    public string? Id { get; init; }
    public string? Code { get; init; }
    public string? TitleFa { get; init; }
    public string? TitleEn { get; init; }
    public string? Title { get; init; }
}

public sealed record ImportedBreadcrumbDto
{
    public string Title { get; init; } = string.Empty;
    public string? Url { get; init; }
}

public sealed record ImportedVariantDto
{
    public string Id { get; init; } = string.Empty;
    public string? ColorTitle { get; init; }
    public string? ColorHex { get; init; }
    public string? SizeTitle { get; init; }
    public string? Warranty { get; init; }
    public string? SellerName { get; init; }
    public string? Status { get; init; }
    public decimal? SellingPrice { get; init; }
    public decimal? RrpPrice { get; init; }
    public int? DiscountPercent { get; init; }
    public string? PriceCurrency { get; init; }
    public bool IsDefault { get; init; }
    public bool IsSelected { get; init; }
}

public sealed record ImportedSpecificationGroupDto
{
    public string Title { get; init; } = string.Empty;
    public IReadOnlyList<ImportedSpecificationItemDto> Attributes { get; init; } = Array.Empty<ImportedSpecificationItemDto>();
}

public sealed record ImportedSpecificationItemDto
{
    public string Title { get; init; } = string.Empty;
    public IReadOnlyList<string> Values { get; init; } = Array.Empty<string>();
}

public sealed record ImportedExpertReviewsDto
{
    public string? Description { get; init; }
    public string? ShortReview { get; init; }
    public IReadOnlyList<string> Advantages { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Disadvantages { get; init; } = Array.Empty<string>();
    public IReadOnlyList<ImportedReviewSectionDto> Sections { get; init; } = Array.Empty<ImportedReviewSectionDto>();
}

public sealed record ImportedReviewSectionDto
{
    public string? Title { get; init; }
    public string? Template { get; init; }
    public string? Text { get; init; }
    public IReadOnlyList<string> ImageUrls { get; init; } = Array.Empty<string>();
}

public sealed record ImportedDimensionsDto
{
    public decimal? Length { get; init; }
    public decimal? Width { get; init; }
    public decimal? Height { get; init; }
    public decimal? Weight { get; init; }
    public string? DimensionUnit { get; init; }
    public string? WeightUnit { get; init; }
    public string? RawDimensionsText { get; init; }
    public string? RawWeightText { get; init; }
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

public sealed record UploadMediaBatchFromUrlsRequestDto
{
    public List<string>? ImageUrls { get; init; }
    public List<string>? Urls { get; init; }
    public List<UploadMediaFromUrlRequestDto>? Items { get; init; }

    /// <summary>"product" | "product-introduction" | "brand" | "category" | "banner"</summary>
    public string EntityType { get; init; } = "product";

    /// <summary>"products" | "products/introduction" | "brands" | "categories" | "banners"</summary>
    public string Folder { get; init; } = "products";
}

public sealed record UploadMediaBatchFromUrlItemResultDto
{
    public string SourceUrl { get; init; } = string.Empty;
    public string CleanedUrl { get; init; } = string.Empty;
    public bool Success { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Url { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ThumbUrl { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; init; }
}

public sealed record UploadMediaBatchFromUrlsResponseDto
{
    public int TotalCount { get; init; }
    public int SucceededCount { get; init; }
    public int FailedCount { get; init; }
    public IReadOnlyList<UploadMediaBatchFromUrlItemResultDto> Items { get; init; } = Array.Empty<UploadMediaBatchFromUrlItemResultDto>();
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
