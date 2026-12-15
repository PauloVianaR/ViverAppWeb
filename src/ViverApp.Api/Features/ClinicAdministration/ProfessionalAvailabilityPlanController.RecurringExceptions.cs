using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using ViverApp.Api.Features.Identity;
using ViverApp.Api.Infrastructure.Persistence.Generated.Entities;
using ViverApp.Security;

namespace ViverApp.Api.Features.ClinicAdministration;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RecurringAvailabilityExceptionRequest(DateOnly Date, ulong RowVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RecurringAvailabilityExceptionBatch(IReadOnlyList<DateOnly> Dates);

public sealed record RecurringAvailabilityExceptionDate(ulong Id, DateOnly Date, ulong RowVersion);
public sealed record RecurringAvailabilityExceptions(DateOnly Today, IReadOnlyList<RecurringAvailabilityExceptionDate> Items);
public sealed record RecurringAvailabilityExceptionCalendar(IReadOnlyList<DateOnly> EligibleDates);

public sealed partial class ProfessionalAvailabilityPlanController
{
    [HttpGet("recurring-exceptions")]
    [Authorize(Roles = ViverAppRoles.Administrator + "," + ViverAppRoles.Manager)]
    [ManagerFeatureGate("manager.professional_schedules_enabled")]
    public async Task<ActionResult<RecurringAvailabilityExceptions>> RecurringExceptions(ulong professionalId, CancellationToken ct)
    {
        if (await CheckRecurringModeAsync(professionalId, ct) is { } error) return error;

        var zone = await RecurringExceptionZoneAsync(ct);
        return Ok(await ReadRecurringExceptionsAsync(professionalId, ClinicToday(zone), ct));
    }

    [HttpGet("recurring-exceptions/calendar")]
    [Authorize(Roles = ViverAppRoles.Administrator + "," + ViverAppRoles.Manager)]
    [ManagerFeatureGate("manager.professional_schedules_enabled")]
    public async Task<ActionResult<RecurringAvailabilityExceptionCalendar>> RecurringExceptionCalendar(ulong professionalId,
        [FromQuery] DateOnly month, CancellationToken ct)
    {
        if (month.Day != 1 || month.Year == 9999)
            return Problem(statusCode: 400, title: "Informe o primeiro dia de um mês válido.");
        if (await CheckRecurringModeAsync(professionalId, ct) is { } error) return error;

        var zone = await RecurringExceptionZoneAsync(ct);
        var today = ClinicToday(zone);
        var dates = Enumerable.Range(0, DateTime.DaysInMonth(month.Year, month.Month)).Select(month.AddDays)
            .Where(date => date >= today).ToArray();
        var unavailable = await FindIneligibleRecurringDatesAsync(professionalId, dates, null, zone, ct);
        return Ok(new RecurringAvailabilityExceptionCalendar(dates.Where(date => !unavailable.ContainsKey(date)).ToArray()));
    }

    [HttpPost("recurring-exceptions")]
    [Authorize(Roles = ViverAppRoles.Administrator + "," + ViverAppRoles.Manager)]
    [EnableRateLimiting(SecurityPolicyNames.WriteRateLimit)]
    [ManagerFeatureGate("manager.professional_schedules_enabled")]
    public Task<ActionResult<RecurringAvailabilityExceptions>> AddRecurringException(ulong professionalId,
        RecurringAvailabilityExceptionRequest request, CancellationToken ct) =>
        ChangeRecurringExceptionAsync(professionalId, null, [request.Date], request.RowVersion, ct);

    [HttpPost("recurring-exceptions/batch")]
    [Authorize(Roles = ViverAppRoles.Administrator + "," + ViverAppRoles.Manager)]
    [EnableRateLimiting(SecurityPolicyNames.WriteRateLimit)]
    [ManagerFeatureGate("manager.professional_schedules_enabled")]
    public async Task<ActionResult<RecurringAvailabilityExceptions>> AddRecurringExceptions(ulong professionalId,
        RecurringAvailabilityExceptionBatch request, CancellationToken ct)
    {
        if (request.Dates is not { Count: >= 1 and <= 31 } || request.Dates.Distinct().Count() != request.Dates.Count)
            return Problem(statusCode: 400, title: "Selecione de 1 a 31 dias distintos para bloquear.");

        return await ChangeRecurringExceptionAsync(professionalId, null, request.Dates, 0, ct);
    }

    [HttpPut("recurring-exceptions/{id:long}")]
    [Authorize(Roles = ViverAppRoles.Administrator + "," + ViverAppRoles.Manager)]
    [EnableRateLimiting(SecurityPolicyNames.WriteRateLimit)]
    [ManagerFeatureGate("manager.professional_schedules_enabled")]
    public Task<ActionResult<RecurringAvailabilityExceptions>> UpdateRecurringException(ulong professionalId, ulong id,
        RecurringAvailabilityExceptionRequest request, CancellationToken ct) =>
        ChangeRecurringExceptionAsync(professionalId, id, [request.Date], request.RowVersion, ct);

    [HttpDelete("recurring-exceptions/{id:long}")]
    [Authorize(Roles = ViverAppRoles.Administrator + "," + ViverAppRoles.Manager)]
    [EnableRateLimiting(SecurityPolicyNames.WriteRateLimit)]
    [ManagerFeatureGate("manager.professional_schedules_enabled")]
    public Task<ActionResult<RecurringAvailabilityExceptions>> RemoveRecurringException(ulong professionalId, ulong id,
        [FromQuery] ulong rowVersion, CancellationToken ct) =>
        ChangeRecurringExceptionAsync(professionalId, id, [], rowVersion, ct);

    private async Task<ActionResult<RecurringAvailabilityExceptions>> ChangeRecurringExceptionAsync(
        ulong professionalId, ulong? id, IReadOnlyList<DateOnly> dates, ulong rowVersion, CancellationToken ct)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(ct);
        // Use o mesmo lock do agendamento para impedir que um horário seja reservado durante o bloqueio.
        var professional = await database.ProfessionalProfiles
            .FromSqlInterpolated($"SELECT * FROM professional_profiles WHERE account_id = {professionalId} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        if (professional is null) return NotFound();
        var preference = await LockedPreference(professionalId, ct);
        if (preference is null) return NotFound();
        if (preference.AvailabilityMode != "recurring")
            return ConflictResult("Ative o modo Recorrente semanal para gerenciar os bloqueios por data.");

        var zone = await RecurringExceptionZoneAsync(ct);
        var today = ClinicToday(zone);
        var entity = id.HasValue ? await database.ProfessionalAvailabilityExceptions.SingleOrDefaultAsync(x =>
            x.Id == id.Value && x.ProfessionalAccountId == professionalId && x.RecurringOnly, ct) : null;
        if (id.HasValue && entity is null) return NotFound();
        if (rowVersion != (entity?.RowVersion ?? 0))
            return ConflictResult("O bloqueio foi alterado em outra sessão. Recarregue as exceções e tente novamente.");

        var affected = new List<ProfessionalAvailabilityException>();
        var eventCode = "professional.availability.recurring_exception.removed";
        if (dates.Count > 0)
        {
            if (dates.Any(date => date < today || date == DateOnly.MaxValue))
                return Problem(statusCode: 400, title: "Informe uma data válida a partir de hoje.");
            var unavailable = await FindIneligibleRecurringDatesAsync(professionalId, dates, id, zone, ct);
            if (unavailable.Count > 0)
            {
                var conflict = unavailable.MinBy(item => item.Key);
                return ConflictResult($"Não é possível bloquear {conflict.Key:dd/MM/yyyy}. {conflict.Value}");
            }

            eventCode = entity is null ? "professional.availability.recurring_exception.created"
                : "professional.availability.recurring_exception.updated";
            var now = clock.GetUtcNow().UtcDateTime;
            foreach (var date in dates.Order())
            {
                var entry = entity ?? new ProfessionalAvailabilityException
                {
                    ProfessionalAccountId = professionalId,
                    RecurringOnly = true,
                    IsAvailable = false,
                    ModalityCode = "both",
                    CreatedAtUtc = now,
                };
                entry.ExceptionDate = date.ToDateTime(TimeOnly.MinValue);
                entry.UpdatedAtUtc = now;
                entry.RowVersion = rowVersion + 1;
                if (entity is null) database.ProfessionalAvailabilityExceptions.Add(entry);
                affected.Add(entry);
            }
        }
        else
        {
            database.ProfessionalAvailabilityExceptions.Remove(entity!);
            affected.Add(entity!);
        }

        await database.SaveChangesAsync(ct);
        foreach (var entry in affected)
        {
            var data = new Dictionary<string, string>
            {
                ["professionalId"] = professionalId.ToString(CultureInfo.InvariantCulture),
                ["date"] = entry.ExceptionDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            };
            await audit.WriteAsync(eventCode, Actor, "professional_availability_exception",
                entry.Id.ToString(CultureInfo.InvariantCulture), data, ct);
        }
        var result = await ReadRecurringExceptionsAsync(professionalId, today, ct);
        await transaction.CommitAsync(ct);
        return Ok(result);
    }

    private async Task<ActionResult?> CheckRecurringModeAsync(ulong professionalId, CancellationToken ct)
    {
        var mode = await database.ProfessionalPreferences.AsNoTracking().Where(x => x.ProfessionalAccountId == professionalId)
            .Select(x => x.AvailabilityMode).SingleOrDefaultAsync(ct);
        return mode switch
        {
            null => NotFound(),
            "recurring" => null,
            _ => ConflictResult("Ative o modo Recorrente semanal para gerenciar os bloqueios por data."),
        };
    }

    private async Task<Dictionary<DateOnly, string>> FindIneligibleRecurringDatesAsync(ulong professionalId,
        IReadOnlyList<DateOnly> dates, ulong? ignoredExceptionId, TimeZoneInfo zone, CancellationToken ct)
    {
        var unavailable = new Dictionary<DateOnly, string>();
        if (dates.Count == 0) return unavailable;

        var first = dates.Min().ToDateTime(TimeOnly.MinValue);
        var last = dates.Max().ToDateTime(TimeOnly.MinValue);
        var weekly = await database.ProfessionalWeeklyHours.AsNoTracking()
            .Where(x => x.ProfessionalAccountId == professionalId && x.IsActive
                && (x.ValidFrom == null || x.ValidFrom <= last) && (x.ValidUntil == null || x.ValidUntil >= first))
            .Select(x => new { x.DayOfWeek, x.ValidFrom, x.ValidUntil }).ToListAsync(ct);
        var holidays = await database.Holidays.AsNoTracking()
            .Where(x => x.IsAnnual || x.HolidayDate >= first && x.HolidayDate <= last)
            .Select(x => new { x.HolidayDate, x.IsAnnual }).ToListAsync(ct);
        var blocked = (await database.ProfessionalAvailabilityExceptions.AsNoTracking()
            .Where(x => x.ProfessionalAccountId == professionalId && x.ExceptionDate >= first && x.ExceptionDate <= last
                && x.Id != ignoredExceptionId && !x.IsAvailable && x.ModalityCode == "both"
                && x.StartTime == null && x.EndTime == null)
            .Select(x => x.ExceptionDate).ToListAsync(ct)).ToHashSet();

        var fromUtc = TimeZoneInfo.ConvertTimeToUtc(first, zone);
        var untilUtc = TimeZoneInfo.ConvertTimeToUtc(last.AddDays(1), zone);
        var appointments = await database.Appointments.AsNoTracking()
            .Where(x => x.ProfessionalAccountId == professionalId && x.StatusCode != "canceled" && x.StatusCode != "completed"
                && x.StartsAtUtc < untilUtc && x.EndsAtUtc > fromUtc)
            .Select(x => new { x.StartsAtUtc, x.EndsAtUtc }).ToListAsync(ct);
        var occupied = appointments.Select(x => (
            First: DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(x.StartsAtUtc, zone)),
            Last: DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(x.EndsAtUtc.AddTicks(-1), zone)))).ToArray();

        foreach (var date in dates)
        {
            var day = date.ToDateTime(TimeOnly.MinValue);
            if (!weekly.Any(x => x.DayOfWeek == (byte)date.DayOfWeek
                && (x.ValidFrom is null || x.ValidFrom <= day) && (x.ValidUntil is null || x.ValidUntil >= day)))
                unavailable.Add(date, "O dia não faz parte da grade semanal ativa do profissional.");
            else if (holidays.Any(x => x.HolidayDate == day
                || x.IsAnnual && x.HolidayDate.Month == date.Month && x.HolidayDate.Day == date.Day))
                unavailable.Add(date, "A data está cadastrada como feriado.");
            else if (blocked.Contains(day))
                unavailable.Add(date, "O profissional já possui um bloqueio de dia inteiro nessa data.");
            else if (occupied.Any(x => x.First <= date && x.Last >= date))
                unavailable.Add(date, "Há atendimentos registrados nessa data que ainda impedem o bloqueio.");
        }

        return unavailable;
    }

    private async Task<TimeZoneInfo> RecurringExceptionZoneAsync(CancellationToken ct)
    {
        var zoneName = await database.Clinics.AsNoTracking().Select(x => x.TimezoneName).SingleOrDefaultAsync(ct)
            ?? "America/Sao_Paulo";
        return TimeZoneInfo.FindSystemTimeZoneById(zoneName);
    }

    private DateOnly ClinicToday(TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime);

    private async Task<RecurringAvailabilityExceptions> ReadRecurringExceptionsAsync(ulong professionalId, DateOnly today, CancellationToken ct)
    {
        var first = today.ToDateTime(TimeOnly.MinValue);
        var exceptions = await database.ProfessionalAvailabilityExceptions.AsNoTracking()
            .Where(x => x.ProfessionalAccountId == professionalId && x.RecurringOnly && x.ExceptionDate >= first)
            .OrderBy(x => x.ExceptionDate).ToListAsync(ct);
        return new(today, exceptions.Select(x =>
            new RecurringAvailabilityExceptionDate(x.Id, DateOnly.FromDateTime(x.ExceptionDate), x.RowVersion)).ToArray());
    }
}
