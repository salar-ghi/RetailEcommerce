namespace Application.Interfaces;

public interface IProductUrlImportService
{
    Task<ImportProductFromUrlResponseDto> ImportFromUrlAsync(
        ImportProductFromUrlRequestDto request,
        CancellationToken cancellationToken = default);

    Task<SavedImageResult> UploadMediaFromUrlAsync(
        UploadMediaFromUrlRequestDto request,
        CancellationToken cancellationToken = default);

    Task<UploadMediaBatchFromUrlsResponseDto> UploadMediaBatchFromUrlsAsync(
        UploadMediaBatchFromUrlsRequestDto request,
        CancellationToken cancellationToken = default);

    string BuildCacheKey(string normalizedUrl);
}
