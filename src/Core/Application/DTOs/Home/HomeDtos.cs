using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Application.Common;

namespace Application.DTOs;

public sealed record HomeIndexDto(
    IReadOnlyList<HomeBannerDto> HeroBanners,
    IReadOnlyList<HomeBannerDto> PromoBanners,
    IReadOnlyList<HomeProductCarouselDto> ProductCarousels,
    IReadOnlyList<HomeCategoryDto>? Categories = null,
    IReadOnlyList<HomeCategoryTreeNodeDto>? CategoryTree = null)
{
    public IReadOnlyList<HomeCategoryDto> Categories { get; init; } = Categories ?? Array.Empty<HomeCategoryDto>();
    public IReadOnlyList<HomeCategoryTreeNodeDto> CategoryTree { get; init; } = CategoryTree ?? Array.Empty<HomeCategoryTreeNodeDto>();
}

public sealed record HomeCategoryDto(
    int Id,
    string Name,
    string Slug,
    string? Image,
    string? ThumbnailUrl,
    int ProductCount);

public sealed record HomeCategoryTreeNodeDto(
    int Id,
    string Name,
    string Slug,
    int? ParentId,
    int TotalProductCount,
    IReadOnlyList<HomeCategoryTreeNodeDto>? Children = null)
{
    public IReadOnlyList<HomeCategoryTreeNodeDto> Children { get; init; } = Children ?? Array.Empty<HomeCategoryTreeNodeDto>();
}

public sealed record HomeBannerDto(
    int Id,
    string Title,
    string? Description,
    string Link,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ImageBase64,
    string? ImageUrl,
    string MimeType,
    string? Position,
    string? BackgroundColor,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MobileImageBase64 = null,
    string? MobileImageUrl = null,
    string? DesktopImageUrl = null,
    string? Device = null);

public sealed record HomeProductCarouselDto(
    int Id,
    string Title,
    string ViewAllLink,
    string Variant,
    IReadOnlyList<ProductCardDto> Products);

public sealed record HomeCacheEnvelope
{
    public HomeCacheEnvelope(HomeIndexDto payload, string eTag, DateTimeOffset refreshedAtUtc)
        : this(payload, eTag, refreshedAtUtc, null, null, null)
    {
    }

    [JsonConstructor]
    public HomeCacheEnvelope(
        HomeIndexDto payload,
        string eTag,
        DateTimeOffset refreshedAtUtc,
        byte[]? jsonBytes = null,
        byte[]? brotliBytes = null,
        byte[]? gzipBytes = null)
    {
        Payload = payload;
        ETag = eTag;
        RefreshedAtUtc = refreshedAtUtc;
        JsonBytes = jsonBytes ?? Array.Empty<byte>();
        BrotliBytes = brotliBytes ?? Array.Empty<byte>();
        GzipBytes = gzipBytes ?? Array.Empty<byte>();
    }

    public HomeIndexDto Payload { get; init; }
    public string ETag { get; init; }
    public DateTimeOffset RefreshedAtUtc { get; init; }

    [JsonIgnore]
    public byte[] JsonBytes { get; init; }

    [JsonIgnore]
    public byte[] BrotliBytes { get; init; }

    [JsonIgnore]
    public byte[] GzipBytes { get; init; }

    [JsonIgnore]
    public bool HasPreEncodedBytes =>
        JsonBytes is { Length: > 0 } &&
        BrotliBytes is { Length: > 0 } &&
        GzipBytes is { Length: > 0 };

    public static HomeCacheEnvelope Create(
        HomeIndexDto payload,
        DateTimeOffset refreshedAtUtc,
        string? existingETag = null)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(payload, ETagHelper.SerializerOptions);
        var eTag = string.IsNullOrWhiteSpace(existingETag)
            ? ETagHelper.ComputeETagFromBytes(jsonBytes)
            : existingETag;
        var brotliBytes = CompressBrotli(jsonBytes);
        var gzipBytes = CompressGzip(jsonBytes);

        return new HomeCacheEnvelope(payload, eTag, refreshedAtUtc, jsonBytes, brotliBytes, gzipBytes);
    }

    public HomeCacheEnvelope EnsureEncoded()
    {
        if (HasPreEncodedBytes)
        {
            return this;
        }

        return Create(Payload, RefreshedAtUtc, string.IsNullOrWhiteSpace(ETag) ? null : ETag);
    }

    private static byte[] CompressBrotli(byte[] source)
    {
        using var output = new MemoryStream(Math.Max(256, source.Length / 4));
        using (var brotli = new BrotliStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            brotli.Write(source, 0, source.Length);
        }

        return output.ToArray();
    }

    private static byte[] CompressGzip(byte[] source)
    {
        using var output = new MemoryStream(Math.Max(256, source.Length / 3));
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(source, 0, source.Length);
        }

        return output.ToArray();
    }
}
