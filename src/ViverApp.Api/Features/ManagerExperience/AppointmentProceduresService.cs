using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using ViverApp.Api.Features.CashManagement;
using ViverApp.Api.Features.Identity;
using ViverApp.Api.Features.ClinicAdministration;
using ViverApp.Api.Features.PatientScheduling;
using ViverApp.Api.Infrastructure.Persistence.Generated;
using ViverApp.Api.Infrastructure.Persistence.Generated.Entities;

namespace ViverApp.Api.Features.ManagerExperience;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProcedurePriceAdjustment(
    [param: Required, RegularExpression("^(percent|amount)$")] string KindCode,
    [param: Range(typeof(decimal), "0.01", "99999999", ParseLimitsInInvariantCulture = true, ConvertValueInInvariantCulture = true)] decimal Value);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AppointmentProcedureQuoteRequest(
    [param: Required, MaxLength(20)] IReadOnlyList<uint> ServiceIds,
    [param: Range(1, long.MaxValue)] ulong RowVersion,
    [param: MaxLength(byte.MaxValue)][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<uint>? RemoveServiceIds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ProcedurePriceAdjustment? Discount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ProcedurePriceAdjustment? Surcharge = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AppointmentProcedureAddRequest(
    [param: Required, MaxLength(20)] IReadOnlyList<uint> ServiceIds,
    [param: Range(1, long.MaxValue)] ulong RowVersion,
    [param: MaxLength(10)] IReadOnlyList<ManagerPaymentAllocationRequest>? Allocations = null,
    [param: MaxLength(byte.MaxValue)][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<uint>? RemoveServiceIds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ProcedurePriceAdjustment? Discount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ProcedurePriceAdjustment? Surcharge = null);

public sealed record AppointmentProcedureOption(uint Id, string Name, string CategoryCode, decimal Price,
    bool IsSelected = false, bool CanToggle = true);
public sealed record AppointmentProcedureOptions(ulong RowVersion, IReadOnlyList<AppointmentProcedureOption> Items,
    bool CanCollectComplementaryPayment, bool DiscountAllowed, decimal DiscountMaxPercent, decimal SurchargeMaxPercent);
public sealed record AppointmentProcedureQuote(decimal Total, decimal DueNow, decimal ComplementaryBaseAmount,
    decimal DiscountAmount, decimal SurchargeAmount);
public sealed record AppointmentProcedureResult(ulong RowVersion, decimal Total, ulong? PaymentId);

public sealed class AppointmentProceduresService(ViverAppDbContext database, CashManagementService cash,
    IdentityAuditWriter audit, TimeProvider clock)
{
    public const string ManagerSettingKey = "manager.appointment_procedures_enabled";

    public async Task<AppointmentProcedureOptions> OptionsAsync(ulong actor, ulong id, CancellationToken ct)
    {
        var role = await RequireAccessAsync(actor, ct);
        var appointment = await FindAsync(id, false, ct);
        RequireEligible(appointment);
        var chargeable = appointment.BillingFormCode == "private";
        var existing = await ItemsAsync(appointment.Id, ct);
        var primaryPayment = await PrimaryPaymentStatusAsync(appointment.Id, ct);
        var legacyDeferred = IsLegacyDeferred(appointment, existing, primaryPayment);
        var items = existing.Select(x => new AppointmentProcedureOption(x.AppointmentTypeId, x.NameSnapshot, x.CategoryCode,
            chargeable && x.RequiresPayment ? x.BasePriceAmount : 0, IsSelected: true,
            CanToggle: CanRemoveProcedure(appointment, x, primaryPayment, legacyDeferred))).ToList();
        if (existing.Length == 0)
        {
            var original = await database.AppointmentTypes.AsNoTracking().SingleAsync(x => x.Id == appointment.AppointmentTypeId, ct);
            items.Add(new(original.Id, original.Name, original.CategoryCode, appointment.PriceAmount, IsSelected: true, CanToggle: false));
        }

        var available = await EligibleServices(appointment).OrderBy(x => x.Name).ThenBy(x => x.Id)
            .Select(x => new AppointmentProcedureOption(x.Id, x.Name, x.CategoryCode,
                chargeable && x.RequiresPayment ? x.PriceAmount : 0, false, true))
            .ToArrayAsync(ct);
        items.AddRange(available);
        return new(appointment.RowVersion, items, primaryPayment == "paid" || IsStandalone(appointment, existing, primaryPayment),
            await AllowsDiscountAsync(role, ct), await DiscountLimitAsync(ct),
            await AppointmentAdjustments.SurchargeLimitAsync(database, ct));
    }

    public async Task<AppointmentProcedureQuote> QuoteAsync(ulong actor, ulong id, AppointmentProcedureQuoteRequest request, CancellationToken ct)
    {
        var role = await RequireAccessAsync(actor, ct);
        var appointment = await FindAsync(id, false, ct);
        var plan = await PrepareAsync(appointment, request.RowVersion, request.ServiceIds, request.RemoveServiceIds,
            role, request.Discount, request.Surcharge, ct);
        return new(plan.Total, plan.DueNow, plan.ComplementaryBase, plan.ComplementaryDiscount, plan.ComplementarySurcharge);
    }

    public async Task<AppointmentProcedureResult> AddAsync(ulong actor, ulong id, string key,
        AppointmentProcedureAddRequest request, CancellationToken ct)
    {
        var role = await RequireAccessAsync(actor, ct);
        ManagerExperienceService.ValidateIdempotency(key);
        var scope = $"appointment.procedures:{actor}";
        var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { id, request }));
        await using var transaction = database.Database.CurrentTransaction is null
            ? await database.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
        var appointment = await FindAsync(id, true, ct);
        var prior = await database.IdempotencyRecords.AsNoTracking().SingleOrDefaultAsync(x => x.ScopeCode == scope && x.IdempotencyKey == key, ct);
        if (prior is not null)
        {
            if (!CryptographicOperations.FixedTimeEquals(prior.RequestHash, hash))
                throw ManagerExperienceService.Conflict("A chave de idempotência já foi usada com outros dados.");
            var replay = JsonSerializer.Deserialize<AppointmentProcedureResult>(prior.ResponseBodyJson!)
                ?? throw ManagerExperienceService.Conflict("Resposta idempotente inválida.");
            if (transaction is not null) await transaction.CommitAsync(ct);
            return replay;
        }

        var plan = await PrepareAsync(appointment, request.RowVersion, request.ServiceIds, request.RemoveServiceIds,
            role, request.Discount, request.Surcharge, ct);
        var portions = request.Allocations ?? [];
        if (plan.DueNow > 0)
        {
            ManagerExperienceService.ValidatePaymentAllocations(portions);
            if (portions.Count == 0 || portions.Any(p => p.Amount <= 0 || decimal.Round(p.Amount, 2) != p.Amount)
                || portions.Sum(p => p.Amount) != plan.DueNow)
                throw ManagerExperienceService.Invalid("A soma das formas de pagamento deve ser igual ao valor adicional.");
        }
        else if (portions.Count > 0)
            throw ManagerExperienceService.Invalid("Esta alteração não exige registro de pagamento.");

        var now = clock.GetUtcNow().UtcDateTime;
        var deferred = plan.RequiresPayment && appointment.PaymentDeferred && !(plan.Standalone && plan.DueNow > 0);
        var status = !plan.RequiresPayment && appointment.RequiresPayment && appointment.StatusCode == "pending"
            ? "confirmed" : appointment.StatusCode;
        var location = deferred ? "clinic" : appointment.PaymentLocationCode;
        var rowVersion = appointment.RowVersion + 1;

        // RequiresPayment participa de uma chave alternativa do EF usada pelos pagamentos.
        // A alteração é atômica e só promove para cobrança quando não existe pagamento anterior.
        var updated = await database.Database.ExecuteSqlInterpolatedAsync($@"UPDATE appointments SET
            base_price_amount={plan.BasePrice}, price_amount={plan.Total}, requires_payment={plan.RequiresPayment}, specialty_id={appointment.SpecialtyId},
            discount_percent={plan.PremiumPercent}, point_discount_amount={plan.PointDiscount}, surcharge_amount={plan.Surcharge},
            point_discount_kind_code={(plan.PointDiscount == 0 ? null : appointment.PointDiscountKindCode)},
            point_discount_value={(plan.PointDiscount == 0 ? 0 : appointment.PointDiscountValue)},
            point_discount_by_account_id={(plan.PointDiscount == 0 ? null : appointment.PointDiscountByAccountId)},
            point_discount_at_utc={(plan.PointDiscount == 0 ? null : appointment.PointDiscountAtUtc)},
            surcharge_kind_code={(plan.Surcharge == 0 ? null : appointment.SurchargeKindCode)},
            surcharge_value={(plan.Surcharge == 0 ? 0 : appointment.SurchargeValue)},
            status_code={status}, payment_deferred={deferred}, payment_location_code={location}, updated_at_utc={now}, row_version={rowVersion}
            WHERE id={id} AND row_version={request.RowVersion}", ct);
        if (updated != 1) throw ManagerExperienceService.Conflict("O atendimento foi alterado por outra sessão.");

        if (status != appointment.StatusCode)
            database.AppointmentStatusHistories.Add(new AppointmentStatusHistory
            {
                AppointmentId = id,
                ActorAccountId = actor,
                FromStatusCode = appointment.StatusCode,
                ToStatusCode = status,
                Reason = "Remoção dos procedimentos com cobrança",
                OccurredAtUtc = now,
                StartsAtUtc = appointment.StartsAtUtc,
                EndsAtUtc = appointment.EndsAtUtc,
            });

        if (plan.RemovedItemIds.Length > 0)
            await database.AppointmentServiceItems.Where(x => x.AppointmentId == id && x.AppointmentTypeId != appointment.AppointmentTypeId
                && plan.RemovedItemIds.Contains(x.Id)).ExecuteDeleteAsync(ct);

        var ordinal = await NextOrdinalAsync(id, plan.Services.Length, ct);
        if (ordinal == 0)
        {
            var original = await database.AppointmentTypes.AsNoTracking().SingleAsync(x => x.Id == appointment.AppointmentTypeId, ct);
            database.AppointmentServiceItems.Add(Snapshot(id, ++ordinal, original, appointment.BasePriceAmount ?? appointment.PriceAmount, appointment.RequiresPayment));
        }

        var addedItems = new List<AppointmentServiceItem>(plan.Services.Length);
        foreach (var service in plan.Services)
            addedItems.Add(Snapshot(id, ++ordinal, service, service.PriceAmount, service.RequiresPayment, addedAfterBooking: true));
        database.AppointmentServiceItems.AddRange(addedItems);

        Payment? payment = null;
        if (plan.DueNow > 0)
        {
            var first = portions[0];
            payment = new Payment
            {
                AppointmentId = id,
                AppointmentRequiresPayment = plan.Standalone ? null : true,
                ProviderCode = "internal",
                StatusCode = "paid",
                IsSupplemental = true,
                SupplementalServices = string.Join(" · ", plan.Services
                    .Where(x => !plan.Standalone || x.RequiresPayment).Select(x => x.Name)),
                SupplementalBaseAmount = plan.ComplementaryBase,
                SupplementalDiscountKindCode = request.Discount?.KindCode,
                SupplementalDiscountValue = request.Discount?.Value ?? 0,
                SupplementalDiscountAmount = plan.ComplementaryDiscount,
                SupplementalSurchargeKindCode = request.Surcharge?.KindCode,
                SupplementalSurchargeValue = request.Surcharge?.Value ?? 0,
                SupplementalSurchargeAmount = plan.ComplementarySurcharge,
                Amount = plan.DueNow,
                CurrencyCode = "BRL",
                IdempotencyKey = ManagerExperienceService.GuidFromKey($"{scope}:{key}"),
                MethodCode = portions.Count == 1 ? first.MethodCode : "mixed",
                CardLastFour = portions.Count == 1 ? first.CardLastFour : null,
                AuthorizationReference = portions.Count == 1 ? first.AuthorizationReference?.Trim() : null,
                ConfirmedByAccountId = actor,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
                PaidAtUtc = now,
                RowVersion = 1,
            };
            database.Payments.Add(payment);
            await database.SaveChangesAsync(ct);
            AllocateComplement(addedItems, payment.Id, plan);
            if (plan.Standalone)
            {
                await database.Appointments.Where(x => x.Id == id)
                    .ExecuteUpdateAsync(set => set.SetProperty(x => x.CurrentPaymentId, (ulong?)payment.Id), ct);
            }
            await cash.RecordPaymentReceivedAsync(payment, actor, now, ct,
                portions.Select(x => (x.MethodCode, x.Amount, x.CardLastFour, x.AuthorizationReference?.Trim())).ToArray());
            database.PaymentEvents.Add(new PaymentEvent
            {
                PaymentId = payment.Id,
                SourceCode = "manual",
                ProviderStatusCode = payment.MethodCode,
                NormalizedStatusCode = "paid",
                EventFingerprint = hash,
                ProviderOccurredAtUtc = now,
                OccurredAtUtc = now,
                WasApplied = true,
            });
        }

        var response = new AppointmentProcedureResult(rowVersion, plan.Total, payment?.Id);
        database.IdempotencyRecords.Add(new IdempotencyRecord
        {
            ScopeCode = scope,
            IdempotencyKey = key,
            RequestHash = hash,
            ResponseStatusCode = 200,
            ResponseBodyJson = JsonSerializer.Serialize(response),
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddHours(24),
        });
        await database.SaveChangesAsync(ct);
        await audit.WriteAsync("appointment.procedures.edited", actor, "appointment", id.ToString(CultureInfo.InvariantCulture),
            new Dictionary<string, string>
            {
                ["serviceIds"] = string.Join(",", request.ServiceIds),
                ["removedServiceIds"] = string.Join(",", request.RemoveServiceIds ?? []),
                ["addedAmount"] = (plan.Total - appointment.PriceAmount).ToString(CultureInfo.InvariantCulture),
                ["supplementalPaymentId"] = payment?.Id.ToString(CultureInfo.InvariantCulture) ?? "none",
                ["supplementalDiscount"] = plan.ComplementaryDiscount.ToString(CultureInfo.InvariantCulture),
                ["supplementalSurcharge"] = plan.ComplementarySurcharge.ToString(CultureInfo.InvariantCulture),
            }, ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return response;
    }

    private async Task<string> RequireAccessAsync(ulong actor, CancellationToken ct)
    {
        var role = await database.Accounts.AsNoTracking().Where(x => x.Id == actor && x.StatusCode == "active")
            .Select(x => x.RoleCode).SingleOrDefaultAsync(ct);
        if (role == ViverAppRoles.Administrator) return role;
        if (role == ViverAppRoles.Manager)
        {
            var setting = await database.ApplicationSettings.AsNoTracking()
                .Where(x => x.SettingKey == ManagerSettingKey && !x.IsSecret).Select(x => x.ValueJson).SingleOrDefaultAsync(ct);
            if (setting is null || ManagerFeatureGateFilter.TryReadBoolean(setting, out var enabled) && enabled) return role;
        }
        throw ManagerExperienceService.Forbidden("Sua conta não tem permissão para editar procedimentos.");
    }

    private async Task<Appointment> FindAsync(ulong id, bool lockForWrite, CancellationToken ct)
    {
        var appointment = lockForWrite
            ? await database.Appointments.FromSqlInterpolated($"SELECT * FROM appointments WHERE id = {id} FOR UPDATE")
                .AsNoTracking().SingleOrDefaultAsync(ct)
            : await database.Appointments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (appointment is null) throw ManagerExperienceService.Missing();
        appointment.SpecialtyId ??= await database.AppointmentTypes.AsNoTracking()
            .Where(x => x.Id == appointment.AppointmentTypeId).Select(x => (uint?)x.SpecialtyId).SingleOrDefaultAsync(ct);
        return appointment;
    }

    private static void RequireEligible(Appointment appointment)
    {
        if (appointment.StatusCode is "completed" or "canceled" || appointment.SpecialtyId is null)
            throw ManagerExperienceService.Conflict("Somente atendimentos com especialidade que ainda não foram concluídos ou cancelados aceitam procedimentos.");
    }

    private IQueryable<AppointmentType> EligibleServices(Appointment appointment) => database.AppointmentTypes.AsNoTracking()
        .Where(x => x.IsActive && x.SpecialtyId == appointment.SpecialtyId && x.Id != appointment.AppointmentTypeId
            && !x.AppointmentServiceItems.Any(y => y.AppointmentId == appointment.Id));

    private async Task<ProcedurePlan> PrepareAsync(Appointment appointment, ulong version, IReadOnlyList<uint> ids,
        IReadOnlyList<uint>? removeIds, string role, ProcedurePriceAdjustment? discountRequest,
        ProcedurePriceAdjustment? surchargeRequest, CancellationToken ct)
    {
        RequireEligible(appointment);
        if (appointment.RowVersion != version)
            throw ManagerExperienceService.Conflict("O atendimento foi alterado. Reabra a edição de procedimentos.");
        var removals = removeIds ?? [];
        if (ids.Count == 0 && removals.Count == 0 || ids.Count > 20 || removals.Count > byte.MaxValue
            || ids.Count != ids.Distinct().Count() || removals.Count != removals.Distinct().Count() || ids.Intersect(removals).Any())
            throw ManagerExperienceService.Invalid("Informe uma alteração com serviços distintos e no máximo vinte inclusões por vez.");

        var existing = await ItemsAsync(appointment.Id, ct);
        var removed = existing.Where(x => removals.Contains(x.AppointmentTypeId) && x.AppointmentTypeId != appointment.AppointmentTypeId).ToArray();
        if (removed.Length != removals.Count)
            throw ManagerExperienceService.Invalid("O procedimento base ou um serviço que não está no atendimento não pode ser removido.");
        var activePayment = await PrimaryPaymentStatusAsync(appointment.Id, ct);
        var legacyDeferred = IsLegacyDeferred(appointment, existing, activePayment);
        if (removed.Any(x => !CanRemoveProcedure(appointment, x, activePayment, legacyDeferred)))
            throw ManagerExperienceService.Conflict("Procedimentos cobrados só podem ser retirados pelo cancelamento do pagamento.");

        var services = await EligibleServices(appointment).Where(x => ids.Contains(x.Id))
            .OrderBy(x => x.Name).ThenBy(x => x.Id).ToArrayAsync(ct);
        if (services.Length != ids.Count)
            throw ManagerExperienceService.Invalid("Selecione serviços ativos da especialidade que ainda não estejam no atendimento.");
        if (Math.Max(1, existing.Length) - removed.Length + services.Length > byte.MaxValue)
            throw ManagerExperienceService.Conflict("O atendimento atingiu o limite de serviços.");

        var remainingCharge = existing.Length == 0 ? appointment.RequiresPayment
            : existing.Any(x => x.RequiresPayment && !removals.Contains(x.AppointmentTypeId));
        var requiresPayment = appointment.BillingFormCode == "private" && (remainingCharge || services.Any(x => x.RequiresPayment));
        if (!requiresPayment && appointment.RequiresPayment
            && await database.Payments.AnyAsync(x => x.AppointmentId == appointment.Id && x.AppointmentRequiresPayment == true, ct))
            throw ManagerExperienceService.Conflict("O atendimento possui histórico de pagamento e deve manter um item com cobrança.");
        var oldBase = appointment.BasePriceAmount ?? appointment.PriceAmount;
        var newBase = oldBase - removed.Where(x => x.RequiresPayment).Sum(x => x.BasePriceAmount)
            + services.Where(x => x.RequiresPayment).Sum(x => x.PriceAmount);
        if (newBase != oldBase && activePayment is ("pending" or "authorized" or "reversal_pending"))
            throw ManagerExperienceService.Conflict("Aguarde concluir ou cancelar a cobrança em andamento para alterar o valor deste atendimento.");

        var premiumPercent = requiresPayment ? appointment.DiscountPercent : 0;
        if (requiresPayment && !appointment.RequiresPayment)
        {
            var now = clock.GetUtcNow().UtcDateTime;
            premiumPercent = await database.PremiumMemberships.AsNoTracking()
                .Where(x => x.AccountId == appointment.PatientAccountId && x.StatusCode == "active" && x.PremiumPlan.IsActive
                    && x.StartsAtUtc <= now && (x.EndsAtUtc == null || x.EndsAtUtc > now))
                .Select(x => (decimal?)x.PremiumPlan.AppointmentDiscountPercent).MaxAsync(ct) ?? 0;
        }

        var standalone = IsStandalone(appointment, existing, activePayment);
        var addsCharge = services.Any(x => x.RequiresPayment && x.PriceAmount > 0);
        if (addsCharge && !standalone && !appointment.RequiresPayment && appointment.BillingFormCode == "private"
            && appointment.StatusCode != "pending")
            throw ManagerExperienceService.Conflict("Este estado do atendimento não permite iniciar a cobrança de procedimentos.");
        var complementary = requiresPayment && (activePayment == "paid" || standalone && addsCharge);
        var complementaryBase = 0m;
        var complementaryDiscount = 0m;
        var complementarySurcharge = 0m;
        var due = 0m;
        decimal discount, surcharge, total;
        if (complementary)
        {
            // Os valores já liquidados, inclusive os ajustes originais, permanecem congelados.
            complementaryBase = PatientExperience.PatientExperienceService.DiscountedPrice(
                services.Where(x => x.RequiresPayment).Sum(x => x.PriceAmount), premiumPercent);
            if (discountRequest is not null && !await AllowsDiscountAsync(role, ct))
                throw ManagerExperienceService.Forbidden("Descontos pelo gestor estão desabilitados.");
            complementaryDiscount = CalculateAdjustment(discountRequest, complementaryBase,
                discountRequest is null ? 0 : await DiscountLimitAsync(ct), isDiscount: true);
            complementarySurcharge = CalculateAdjustment(surchargeRequest, complementaryBase,
                surchargeRequest is null ? 0 : await AppointmentAdjustments.SurchargeLimitAsync(database, ct), isDiscount: false);
            due = complementaryBase - complementaryDiscount + complementarySurcharge;
            discount = appointment.PointDiscountAmount;
            surcharge = appointment.SurchargeAmount;
            total = appointment.PriceAmount + due;
        }
        else
        {
            if (discountRequest is not null || surchargeRequest is not null)
                throw ManagerExperienceService.Invalid("Desconto ou acréscimo complementar exige novos serviços com pagamento imediato.");

            // Após estorno do pagamento principal, os serviços previamente agrupados mantêm
            // os seus ajustes. Somente a parte original pode ser recalculada ou alterada.
            var groups = existing.Where(x => x.SupplementalNetBaseAmount.HasValue).ToArray();
            var retained = groups.Where(x => !removals.Contains(x.AppointmentTypeId)).ToArray();
            var oldOriginalBase = oldBase - groups.Sum(x => x.BasePriceAmount);
            var originalBase = newBase - retained.Sum(x => x.BasePriceAmount);
            var originalChanged = oldOriginalBase != originalBase;
            var premiumPrice = PatientExperience.PatientExperienceService.DiscountedPrice(originalBase, premiumPercent);
            discount = !requiresPayment ? 0 : !originalChanged ? appointment.PointDiscountAmount
                : appointment.PointDiscountKindCode == "percent" ? Round(premiumPrice * appointment.PointDiscountValue / 100m)
                : Math.Min(appointment.PointDiscountAmount, premiumPrice);
            surcharge = !requiresPayment ? 0 : originalChanged && appointment.SurchargeKindCode == "percent"
                ? Round(premiumPrice * appointment.SurchargeValue / 100m) : appointment.SurchargeAmount;
            total = !requiresPayment ? 0 : !originalChanged && groups.Length == retained.Length ? appointment.PriceAmount
                : Math.Max(0, premiumPrice - discount + surcharge) + retained.Sum(ComplementaryItemTotal);
        }
        if (standalone && addsCharge)
        {
            if (existing.Any(x => x.RequiresPayment && x.SupplementalPaymentId is null && !removals.Contains(x.AppointmentTypeId)))
                throw ManagerExperienceService.Conflict("Retire os procedimentos com cobrança pendente antes de registrar um novo pagamento.");
            var settled = await database.Payments.Where(x => x.AppointmentId == appointment.Id && x.IsSupplemental
                && x.AppointmentRequiresPayment == null && x.StatusCode == "paid").SumAsync(x => x.Amount, ct);
            if (legacyDeferred && settled == 0)
            {
                // Os serviços anteriormente pendentes foram removidos: o complemento substitui
                // essa cobrança legada e não herda os ajustes de uma cobrança que não ocorreu.
                discount = surcharge = 0;
                total = due;
            }
            else if (settled != appointment.PriceAmount)
                throw ManagerExperienceService.Conflict("Os pagamentos complementares anteriores não correspondem ao valor registrado.");
            if (due <= 0)
                throw ManagerExperienceService.Conflict("O novo procedimento não gerou um valor que possa ser cobrado.");
        }
        if (newBase is < 0 or > 99999999999.99m || total > 99999999999.99m)
            throw ManagerExperienceService.Invalid("O valor final ultrapassa o máximo permitido para o atendimento.");
        if (due < 0)
            throw ManagerExperienceService.Conflict("O preço já registrado não permite calcular o complemento. Revise a cobrança atual.");
        return new(services, removed.Select(x => x.Id).ToArray(), newBase, total, due, requiresPayment,
            premiumPercent, discount, surcharge, standalone, complementaryBase, complementaryDiscount, complementarySurcharge);
    }

    private Task<AppointmentServiceItem[]> ItemsAsync(ulong id, CancellationToken ct) =>
        database.AppointmentServiceItems.AsNoTracking().Where(x => x.AppointmentId == id).OrderBy(x => x.Ordinal).ToArrayAsync(ct);

    private Task<string?> PrimaryPaymentStatusAsync(ulong id, CancellationToken ct) =>
        database.Payments.AsNoTracking().Where(x => x.ActiveAppointmentId == id)
            .Select(x => (string?)x.StatusCode).SingleOrDefaultAsync(ct);

    private static bool BaseIsFree(Appointment appointment, AppointmentServiceItem[] items) =>
        items.Length == 0 ? !appointment.RequiresPayment : items.All(x => x.IsAddedAfterBooking || !x.RequiresPayment);

    private static bool IsStandalone(Appointment appointment, AppointmentServiceItem[] items, string? primaryPayment) =>
        primaryPayment is null && appointment.BillingFormCode == "private"
        && (appointment.StatusCode is "confirmed" or "arrived"
            || appointment.CurrentPaymentId.HasValue && appointment.StatusCode is "in_progress" or "no_show")
        && BaseIsFree(appointment, items);

    private static bool IsLegacyDeferred(Appointment appointment, AppointmentServiceItem[] items, string? primaryPayment) =>
        appointment.PaymentDeferred && appointment.CurrentPaymentId is null && primaryPayment is null && BaseIsFree(appointment, items);

    private static bool CanRemoveProcedure(Appointment appointment, AppointmentServiceItem item, string? primaryPayment, bool legacyDeferred) =>
        item.AppointmentTypeId != appointment.AppointmentTypeId
        && (!item.RequiresPayment || item.IsAddedAfterBooking && (appointment.BillingFormCode == "insurance"
            || primaryPayment != "paid" && (appointment.StatusCode == "pending" || item.SupplementalPaymentId is null && legacyDeferred)));

    private async Task<bool> AllowsDiscountAsync(string role, CancellationToken ct)
    {
        if (role == ViverAppRoles.Administrator) return true;
        var value = await database.ApplicationSettings.AsNoTracking().Where(x => x.SettingKey == "manager.point_discounts_enabled" && !x.IsSecret)
            .Select(x => x.ValueJson).SingleOrDefaultAsync(ct);
        return value is null || ManagerFeatureGateFilter.TryReadBoolean(value, out var enabled) && enabled;
    }

    private async Task<decimal> DiscountLimitAsync(CancellationToken ct)
    {
        var value = await database.ApplicationSettings.AsNoTracking().Where(x => x.SettingKey == "appointments.point_discount_max_percent" && !x.IsSecret)
            .Select(x => x.ValueJson).SingleOrDefaultAsync(ct);
        return decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var limit) && limit is >= 0 and <= 100 ? limit : 30m;
    }

    private static decimal CalculateAdjustment(ProcedurePriceAdjustment? request, decimal basis, decimal limit, bool isDiscount)
    {
        if (request is null) return 0;
        var label = isDiscount ? "desconto" : "acréscimo";
        if (basis <= 0 || request.KindCode is not ("percent" or "amount") || request.Value is <= 0 or > 99999999
            || Round(request.Value) != request.Value)
            throw ManagerExperienceService.Invalid($"Informe um {label} complementar válido em reais ou porcentagem.");
        var amount = request.KindCode == "percent" ? Round(basis * request.Value / 100m) : request.Value;
        if (amount <= 0 || request.KindCode == "percent" && request.Value > limit
            || amount > Round(basis * limit / 100m) || isDiscount && amount >= basis)
            throw ManagerExperienceService.Invalid($"O {label} complementar deve respeitar o limite de {limit:0.##}% do valor dos novos serviços após o Premium.");
        return amount;
    }

    private static decimal ComplementaryItemTotal(AppointmentServiceItem item) =>
        item.SupplementalNetBaseAmount!.Value - item.SupplementalDiscountAmount + item.SupplementalSurchargeAmount;

    private static void AllocateComplement(List<AppointmentServiceItem> addedItems, ulong paymentId, ProcedurePlan plan)
    {
        var charged = addedItems.Where(x => x.RequiresPayment).ToArray();
        var rawTotal = charged.Sum(x => x.BasePriceAmount);
        decimal raw = 0, priorBase = 0, priorDiscount = 0, priorSurcharge = 0;
        foreach (var item in charged)
        {
            raw += item.BasePriceAmount;
            var cumulativeBase = Round(plan.ComplementaryBase * raw / rawTotal);
            var cumulativeDiscount = Round(plan.ComplementaryDiscount * cumulativeBase / plan.ComplementaryBase);
            var cumulativeSurcharge = Round(plan.ComplementarySurcharge * cumulativeBase / plan.ComplementaryBase);
            item.SupplementalPaymentId = paymentId;
            item.SupplementalNetBaseAmount = cumulativeBase - priorBase;
            item.SupplementalDiscountAmount = cumulativeDiscount - priorDiscount;
            item.SupplementalSurchargeAmount = cumulativeSurcharge - priorSurcharge;
            priorBase = cumulativeBase;
            priorDiscount = cumulativeDiscount;
            priorSurcharge = cumulativeSurcharge;
        }
    }

    private async Task<byte> NextOrdinalAsync(ulong id, int newCount, CancellationToken ct)
    {
        var ordinal = await database.AppointmentServiceItems.Where(x => x.AppointmentId == id).MaxAsync(x => (byte?)x.Ordinal, ct) ?? 0;
        if (ordinal + newCount <= byte.MaxValue) return ordinal;

        var items = await database.AppointmentServiceItems.Where(x => x.AppointmentId == id).OrderBy(x => x.Ordinal).ToArrayAsync(ct);
        // Atualiza em ordem crescente para manter a chave única dos ordinais.
        ordinal = 0;
        foreach (var item in items)
        {
            ordinal++;
            if (item.Ordinal == ordinal) continue;
            item.Ordinal = ordinal;
            await database.SaveChangesAsync(ct);
        }
        return ordinal;
    }

    private static AppointmentServiceItem Snapshot(ulong id, byte ordinal, AppointmentType service, decimal price, bool requiresPayment,
        bool addedAfterBooking = false) => new()
        {
            AppointmentId = id,
            AppointmentTypeId = service.Id,
            Ordinal = ordinal,
            NameSnapshot = service.Name,
            CategoryCode = service.CategoryCode,
            DurationMinutes = service.DurationMinutes,
            BasePriceAmount = price,
            RequiresPayment = requiresPayment,
            IsAddedAfterBooking = addedAfterBooking,
        };

    private static decimal Round(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);

    private sealed record ProcedurePlan(AppointmentType[] Services, ulong[] RemovedItemIds, decimal BasePrice, decimal Total, decimal DueNow,
        bool RequiresPayment, decimal PremiumPercent, decimal PointDiscount, decimal Surcharge, bool Standalone,
        decimal ComplementaryBase, decimal ComplementaryDiscount, decimal ComplementarySurcharge);
}
