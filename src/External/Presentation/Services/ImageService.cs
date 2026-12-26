using System.Text.RegularExpressions;
using Infrastructure.Services;

namespace Presentation.Services;

public class ImageService
{
    private static readonly Regex DataUrlRegex = new(
        @"^data:(?<mime>image\/(jpeg|png|gif|webp));base64,(?<data>.+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly ImageSaveOptions CategoryImageOptions = new(
        MaxWidth: 600,
        MaxHeight: 600,
        GenerateThumbnail: true,
        ThumbnailMaxSize: 400,
        Quality: 78f);

    private readonly IWebHostEnvironment _env;
    private readonly IImageHelper _imageHelper;

    public ImageService(IWebHostEnvironment env, IImageHelper? imageHelper = null)
    {
        _env = env ?? throw new ArgumentNullException(nameof(env));
        _imageHelper = imageHelper ?? new ImageHelper(env);
    }

    public async Task<string?> SaveBase64Image(string? dataUrl, string subFolder)
    {
        if (string.IsNullOrWhiteSpace(dataUrl))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(subFolder))
        {
            throw new ArgumentException("Image subfolder is required.", nameof(subFolder));
        }

        var match = DataUrlRegex.Match(dataUrl.Trim());
        if (!match.Success)
        {
            throw new ArgumentException("Invalid image base64 format. Supported formats are jpeg, png, gif, and webp.", nameof(dataUrl));
        }

        var mimeType = match.Groups["mime"].Value.ToLowerInvariant();
        var base64 = match.Groups["data"].Value;

        byte[] imageBytes;
        try
        {
            imageBytes = Convert.FromBase64String(base64);
        }
        catch (FormatException exception)
        {
            throw new ArgumentException("Invalid base64 string.", nameof(dataUrl), exception);
        }

        if (imageBytes.Length == 0)
        {
            throw new ArgumentException("Invalid image data.", nameof(dataUrl));
        }

        var saved = await _imageHelper.SaveImageBytesAsync(
            imageBytes,
            mimeType,
            subFolder,
            "category",
            CategoryImageOptions);

        return saved.Url;
    }

    public Task<string?> GetImageBase64(string imageUrl)
    {
        return _imageHelper.GetImageBase64(imageUrl)!;
    }
}
