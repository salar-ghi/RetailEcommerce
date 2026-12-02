using Application.DTOs;
using Application.Interfaces;
using Domain.Entities;
using Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Services;

public sealed class BehaviorGoalService : IBehaviorGoalService
{
    private readonly IDbContextFactory<ActivityDbContext> _dbContextFactory;

    public BehaviorGoalService(IDbContextFactory<ActivityDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory;
    }

    public async Task<IReadOnlyList<BehaviorGoalDto>> GetGoalsAsync(
        string? userId = null,
        bool includeAll = false,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        var query = db.BehaviorGoals.AsNoTracking();
        if (!includeAll)
        {
            if (!string.IsNullOrWhiteSpace(userId))
            {
                var trimmed = userId.Trim();
                query = query.Where(g => g.UserId == null || g.UserId == "" || g.UserId == trimmed);
            }
            else
            {
                query = query.Where(g => g.UserId == null || g.UserId == "");
            }
        }

        return await query
            .OrderByDescending(g => g.CreatedAtUtc)
            .Select(g => new BehaviorGoalDto
            {
                Id = g.Id,
                Title = g.Title,
                MetricKey = g.MetricKey,
                TargetValue = g.TargetValue,
                Unit = g.Unit,
                Direction = g.Direction,
                Range = g.Range,
                TeamOwner = g.TeamOwner,
                UserId = g.UserId,
                Notes = g.Notes,
                CreatedAt = g.CreatedAtUtc
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<BehaviorGoalDto> CreateGoalAsync(
        CreateBehaviorGoalRequest request,
        string? createdByUserId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.Title))
            throw new ArgumentException("Goal title is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.MetricKey))
            throw new ArgumentException("Metric key is required.", nameof(request));

        var direction = string.Equals(request.Direction?.Trim(), "lower_better", StringComparison.OrdinalIgnoreCase)
            ? "lower_better"
            : "higher_better";

        var range = request.Range?.Trim().ToLowerInvariant() switch
        {
            "30d" => "30d",
            "90d" => "90d",
            _ => "7d"
        };

        var teamOwner = request.TeamOwner?.Trim().ToLowerInvariant() switch
        {
            "marketing" => "marketing",
            "seller" => "seller",
            _ => "product"
        };

        var now = DateTime.UtcNow;
        var entity = new BehaviorGoal
        {
            Id = $"goal-{Guid.NewGuid():N}",
            Title = Truncate(request.Title.Trim(), 200),
            MetricKey = Truncate(request.MetricKey.Trim(), 80),
            TargetValue = request.TargetValue,
            Unit = string.IsNullOrWhiteSpace(request.Unit) ? "%" : Truncate(request.Unit.Trim(), 20),
            Direction = direction,
            Range = range,
            TeamOwner = teamOwner,
            UserId = string.IsNullOrWhiteSpace(request.UserId) ? null : Truncate(request.UserId.Trim(), 150),
            Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : Truncate(request.Notes.Trim(), 500),
            CreatedByUserId = string.IsNullOrWhiteSpace(createdByUserId) ? null : Truncate(createdByUserId.Trim(), 150),
            CreatedAtUtc = now
        };

        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        await db.BehaviorGoals.AddAsync(entity, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        return new BehaviorGoalDto
        {
            Id = entity.Id,
            Title = entity.Title,
            MetricKey = entity.MetricKey,
            TargetValue = entity.TargetValue,
            Unit = entity.Unit,
            Direction = entity.Direction,
            Range = entity.Range,
            TeamOwner = entity.TeamOwner,
            UserId = entity.UserId,
            Notes = entity.Notes,
            CreatedAt = entity.CreatedAtUtc
        };
    }

    public async Task<bool> DeleteGoalAsync(string id, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id))
            return false;

        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.BehaviorGoals
            .AsTracking()
            .FirstOrDefaultAsync(g => g.Id == id.Trim(), cancellationToken);

        if (entity == null)
            return false;

        db.BehaviorGoals.Remove(entity);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
