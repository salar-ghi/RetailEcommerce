using Microsoft.AspNetCore.Http;

namespace Application.Helper;

public sealed record SavedImageResult(string Url, string? ThumbUrl = null);

public sealed record ImageSaveOptions(
    int? MaxWidth = null,
    int? MaxHeight = null,
    bool GenerateThumbnail = true,
    int ThumbnailMaxSize = 400,
    float Quality = 78f,
    float ThumbnailQuality = 75f);

public interface IImageHelper
{
    Task<string> SaveBase64Image(string dataUrl, string subFolder, string imagePrefix);
    Task<string> SaveBase64ImageIfChanged(string dataUrl, string? existingImageUrl, string subFolder, string imagePrefix);
    Task<SavedImageResult> SaveUploadedImageAsync(
        IFormFile file,
        string subFolder,
        string imagePrefix,
        ImageSaveOptions? options = null,
        CancellationToken cancellationToken = default);
    Task<SavedImageResult> SaveImageBytesAsync(
        byte[] imageBytes,
        string? mimeType,
        string subFolder,
        string imagePrefix,
        ImageSaveOptions? options = null);
    Task<SavedImageResult?> TrySaveLegacyBase64ImageAsync(
        string? base64OrDataUrl,
        string subFolder,
        string imagePrefix,
        ImageSaveOptions? options = null);
    bool IsBase64ImagePayload(string? value);
    string? NormalizeMediaPath(string? imageUrl);
    string? GetThumbnailUrl(string? imageUrl);
    Task<string?> EnsureThumbnailAsync(string? imageUrl, int maxSize = 400);
    Task DeleteImageAsync(string? imageUrl);
    Task<string> GetImageBase64(string imageUrl);
    Task<IReadOnlyDictionary<string, string>> GetImagesBase64Async(IEnumerable<string> imageUrls);
}
