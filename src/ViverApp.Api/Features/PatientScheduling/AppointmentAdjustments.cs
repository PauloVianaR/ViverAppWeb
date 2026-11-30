using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ViverApp.Api.Infrastructure.Persistence.Generated;
using ViverApp.Api.Infrastructure.Persistence.Generated.Entities;

namespace ViverApp.Api.Features.PatientScheduling;

internal static class AppointmentAdjustments
{
    public const string SurchargeLimitKey = "appointments.surcharge_max_percent";
    public const string SingleDurationKey = "appointments.allow_single_service_duration";

    public static async Task<bool> AllowsSingleDurationAsync(ViverAppDbContext database, CancellationToken ct) =>
        (await database.ApplicationSettings.AsNoTracking().Where(x => x.SettingKey == SingleDurationKey)
            .Select(x => x.ValueJson).SingleOrDefaultAsync(ct))?.Trim() == "true";

    public static async Task<decimal> SurchargeLimitAsync(ViverAppDbContext database, CancellationToken ct)
    {
        var value = await database.ApplicationSettings.AsNoTracking().Where(x => x.SettingKey == SurchargeLimitKey)
            .Select(x => x.ValueJson).SingleOrDefaultAsync(ct);
        return decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var limit) && limit is >= 0 and <= 100 ? limit : 30m;
    }

    public static void ApplySurcharge(Appointment appointment, string? kind, decimal? value, decimal limit)
    {
        if (!appointment.RequiresPayment)
            throw new SchedulingRuleException(400, "O acréscimo exige um atendimento com cobrança.");
        var premiumPrice = appointment.PriceAmount + appointment.PointDiscountAmount - appointment.SurchargeAmount;
        if (kind == "none" && value == 0)
        {
            appointment.PriceAmount -= appointment.SurchargeAmount;
            appointment.SurchargeKindCode = null;
            appointment.SurchargeValue = 0;
            appointment.SurchargeAmount = 0;
            return;
        }

        if (kind is not ("percent" or "amount") || value is not > 0 or > 99999999
            || decimal.Round(value.Value, 2) != value || premiumPrice <= 0)
            throw new SchedulingRuleException(400, "Informe um acréscimo positivo em reais ou porcentagem, com até duas casas decimais.");

        var amount = kind == "percent" ? Round(premiumPrice * value.Value / 100m) : value.Value;
        if (amount <= 0 || (kind == "percent" && value > limit) || amount > Round(premiumPrice * limit / 100m))
            throw new SchedulingRuleException(400, $"O acréscimo deve respeitar o limite de {limit:0.##}% do valor após o Premium.");

        var total = premiumPrice - appointment.PointDiscountAmount + amount;
        if (total > 99999999999.99m)
            throw new SchedulingRuleException(400, "O valor final ultrapassa o máximo permitido para o atendimento.");
        appointment.SurchargeKindCode = kind;
        appointment.SurchargeValue = value.Value;
        appointment.SurchargeAmount = amount;
        appointment.PriceAmount = total;
    }

    private static decimal Round(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
