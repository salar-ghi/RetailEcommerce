namespace Application.Mapping;

public class PaymentMappingProfile : IRegister
{
    public void Register(TypeAdapterConfig config)
    {
        config.NewConfig<Payment, PaymentDto>()
            .Map(dest => dest.PaymentMethod, src => ToClientEnum(src.Method.ToString()))
            .Map(dest => dest.Method, src => ToClientEnum(src.Method.ToString()))
            .Map(dest => dest.Provider, src => ToClientEnum(src.Provider.ToString()))
            .Map(dest => dest.GatewayTxnId, src => src.TransactionId)
            .Map(dest => dest.Status, src => ToClientEnum(src.Status.ToString()));

        config.NewConfig<PaymentDto, Payment>()
            .Map(dest => dest.Method, src => Enum.Parse<PaymentMethod>(src.PaymentMethod, true))
            .Map(dest => dest.Provider, src => ParseProvider(src.Provider))
            .Map(dest => dest.Status, src => Enum.Parse<PaymentStatus>(src.Status, true));
    }

    private static PaymentProvider ParseProvider(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return PaymentProvider.None;
        var normalized = value.Replace("_", string.Empty).Replace("-", string.Empty);
        return Enum.TryParse<PaymentProvider>(normalized, true, out var parsed) ? parsed : PaymentProvider.None;
    }

    private static string ToClientEnum(string value) => string.Concat(value.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));
}
