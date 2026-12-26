namespace Application.Interfaces;

public interface IHomeService
{
    Task<HomeIndexDto> BuildHomeIndexAsync(string device, CancellationToken ct = default);
}
