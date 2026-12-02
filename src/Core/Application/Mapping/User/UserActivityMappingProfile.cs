namespace Application.Mapping;

public class UserActivityMappingProfile : IRegister
{
    public void Register(TypeAdapterConfig config)
    {
        config.NewConfig<UserActivity, UserActivityDto>();
        config.NewConfig<TrackUserActivityDto, UserActivity>();
        config.NewConfig<DailyFunnelMetric, DailyFunnelMetricDto>();
        config.NewConfig<DailyProductMetric, DailyProductMetricDto>();
        config.NewConfig<DailyCampaignMetric, DailyCampaignMetricDto>();
        config.NewConfig<DailySearchMetric, DailySearchMetricDto>();
        config.NewConfig<DailyBannerMetric, DailyBannerMetricDto>();
        config.NewConfig<DailyWebVital, DailyWebVitalDto>();
        config.NewConfig<DailyFilterGapMetric, DailyFilterGapMetricDto>();
        config.NewConfig<BehaviorGoal, BehaviorGoalDto>()
            .Map(dest => dest.CreatedAt, src => src.CreatedAtUtc);
    }
}
