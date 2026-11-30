using Domain.Enums;

namespace Infrastructure.Repositories;

public class BannerRepository : Repository<Banner, int>, IBannerRepository
{
    public BannerRepository(AppDbContext context) : base(context) { }

    public async Task<IEnumerable<Banner>> GetActiveBannersByPlacementAsync(BannerPageCode code)
    {
        var now = DateTime.UtcNow;
        return await _context.Banners
            .AsNoTracking()
            .Include(b => b.BannerPlacementMaps
                .Where(map => !map.IsDeleted && !map.Placement.IsDeleted))
                .ThenInclude(z => z.Placement)
            .Where(b => !b.IsDeleted && b.IsActive &&
                        b.BannerPlacementMaps.Any(p => !p.IsDeleted && !p.Placement.IsDeleted && p.Placement.Code == code) &&
                        (b.StartDate == null || b.StartDate <= now) &&
                        (b.EndDate == null || b.EndDate >= now))
            .OrderByDescending(b => b.Priority)
            .ThenByDescending(b => b.CreatedTime)
            .ToListAsync();
    }

    public async Task<IEnumerable<Banner>> GetAllActiveAsync()
    {
        var now = DateTime.UtcNow;
        return await _context.Banners
            .AsNoTracking()
            .Include(b => b.BannerPlacementMaps
                .Where(map => !map.IsDeleted && !map.Placement.IsDeleted))
                .ThenInclude(x => x.Placement)
            .Where(b => !b.IsDeleted && b.IsActive &&
                        (b.StartDate == null || b.StartDate <= now) &&
                        (b.EndDate == null || b.EndDate >= now))
            .OrderByDescending(b => b.Priority)
            .ToListAsync();
    }

    public async Task<IEnumerable<Banner>> GetAllWithPlacementsAsync()
    {
        return await _context.Banners
            .AsNoTracking()
            .Include(b => b.BannerPlacementMaps
                .Where(map => !map.IsDeleted && !map.Placement.IsDeleted))
                .ThenInclude(x => x.Placement)
            .Where(b => !b.IsDeleted)
            .OrderByDescending(b => b.Priority)
            .ToListAsync();
    }

    public async Task<Banner?> GetByIdWithPlacesAsync(int id)
    {
        return await _context.Banners
            .Include(b => b.BannerPlacementMaps
                .Where(map => !map.IsDeleted && !map.Placement.IsDeleted))
                .ThenInclude(z => z.Placement)
            .FirstOrDefaultAsync(b => b.Id == id && !b.IsDeleted);
    }

    public async Task<Banner?> GetByIdWithAllPlacementMapsAsync(int id)
    {
        return await _context.Banners
            .Include(b => b.BannerPlacementMaps)
                .ThenInclude(z => z.Placement)
            .FirstOrDefaultAsync(b => b.Id == id && !b.IsDeleted);
    }


    public async Task<bool> IsImageUrlUsedByAnotherBannerAsync(string imageUrl, int bannerId)
    {
        return await _context.Banners
            .AsNoTracking()
            .AnyAsync(b =>
                b.Id != bannerId &&
                !b.IsDeleted &&
                (b.ImageUrl == imageUrl || b.MobileImageUrl == imageUrl));
    }

    public async Task<IEnumerable<Banner>> SearchAsync(string? name, BannerType? type)
    {
        var query = _context.Banners
            .AsNoTracking()
            .Include(b => b.BannerPlacementMaps
                .Where(map => !map.IsDeleted && !map.Placement.IsDeleted))
                .ThenInclude(z => z.Placement)
            .Where(b => !b.IsDeleted);

        if (!string.IsNullOrEmpty(name))
            query = query.Where(b => b.Name.Contains(name));

        if (type.HasValue)
            query = query.Where(b => b.Type == type.Value);

        return await query.ToListAsync();
    }
}
