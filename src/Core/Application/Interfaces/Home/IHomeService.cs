namespace Application.Interfaces;

public interface IHomeService
{
    Task<HomeIndexDto> BuildHomeIndexAsync(string device, CancellationToken ct = default);

    async Task<(HomeIndexDto Desktop, HomeIndexDto Mobile)> BuildHomeSnapshotsAsync(CancellationToken ct = default)
    {
        var desktop = await BuildHomeIndexAsync("desktop", ct);
        var mobile = await BuildHomeIndexAsync("mobile", ct);
        return (desktop, mobile);
    }
}
