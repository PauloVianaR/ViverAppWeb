using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using MySql.Data.MySqlClient;
using ViverApp.Api.Features.Identity;
using ViverApp.Api.Features.Calendar;
using ViverApp.Api.Features.ClinicAdministration;
using ViverApp.Api.Features.ManagerExperience;
using ViverApp.Api.Features.PatientScheduling;
using ViverApp.Api.Features.Notifications;
using ViverApp.Api.Infrastructure.Persistence.Generated;
using ViverApp.Api.Infrastructure.Persistence.Generated.Entities;
using Xunit;

namespace ViverApp.PatientScheduling.Tests;

public sealed class PatientSchedulingConcurrencyTests
{
    [Theory]
    [InlineData("manager")]
    [InlineData("administrator")]
    public async Task PayLaterCreatesConfirmedDebtAndInsuranceRemovesIt(string role)
    {
        var configuration = LoadConfiguration();
        var fixture = await CreateFixtureAsync(configuration);
        ulong actorId = 0;
        try
        {
            await using var database = CreateContext(configuration);
            var actor = NewAccount(role, "QA Gestão Pagamento Posterior", $"deferred-{Guid.NewGuid():N}@phase32.example.test", fixture.UtcNow.UtcDateTime);
            database.Accounts.Add(actor); await database.SaveChangesAsync(); actorId = actor.Id;
            var scheduling = new PatientSchedulingService(database, new NullAuditWriter(), new FixedTimeProvider(fixture.UtcNow));
            var key = Guid.NewGuid().ToString("N");
            var request = new ManagerAppointmentCreateRequest(fixture.PatientId, fixture.DoctorId, fixture.AppointmentTypeId,
                "online", fixture.LocalDate, new TimeOnly(10, 0), "Observação preservada", PointDiscountKindCode: "percent", PointDiscountValue: 10, PayLater: true);
            var created = await scheduling.CreateForManagerAsync(actor.Id, key, request, default);
            Assert.Equal("confirmed", created.Response.StatusCode);
            Assert.True(created.Response.PaymentDeferred);
            Assert.True(created.Response.RequiresPayment);
            Assert.Equal(100, created.Response.BasePriceAmount);
            Assert.Equal(90, created.Response.PriceAmount);
            Assert.Equal("Observação preservada", created.Response.PatientNotes);
            Assert.False(await database.Payments.AnyAsync(p => p.AppointmentId == created.Response.Id));
            Assert.False(await database.CashMovements.AnyAsync(m => m.AppointmentId == created.Response.Id));
            var room = new ViverApp.Api.Features.PatientExperience.TeleconsultationAccess(database,
                new FixedTimeProvider(created.Response.StartsAtUtc.AddMinutes(-5)));
            Assert.NotNull(await room.RequireAppointmentAsync(created.Response.Id, default));
            var replay = await scheduling.CreateForManagerAsync(actor.Id, key, request, default);
            Assert.True(replay.Replayed); Assert.Equal(created.Response.Id, replay.Response.Id);
            var manager = new ManagerExperienceService(database, null!, null!, null!, new FixedTimeProvider(fixture.UtcNow));
            var filtered = await manager.AgendaAsync(null, null, null, null, null, fixture.DoctorId,
                created.Response.AppointmentNumber, null, null, null, null, "date_asc", 1, 1, default, pendingPayment: true);
            Assert.Single(filtered.Page.Items); Assert.Equal(1, filtered.Counters.PendingPayment);
            Assert.True(filtered.Page.Items[0].PendingPayment);
            Assert.True(filtered.Page.Items[0].CanConfirmPayment);
            var identity = new ClaimsIdentity([new(ClaimTypes.NameIdentifier, actor.Id.ToString()), new(ClaimTypes.Role, role)], "test");
            var accessor = new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) } };
            var identityAudit = new IdentityAuditWriter(database, accessor, IdentitySecurityOptions.Load(configuration, true));
            var controller = new BookingWorkspaceController(database, manager, identityAudit, new FixedTimeProvider(fixture.UtcNow), scheduling)
            { ControllerContext = new ControllerContext { HttpContext = accessor.HttpContext } };
            var metadata = await controller.Metadata(created.Response.Id, default);
            await controller.Update(created.Response.Id, new("insurance", metadata.SpecialtyId, metadata.RowVersion), default);
            var updated = await database.Appointments.AsNoTracking().SingleAsync(a => a.Id == created.Response.Id);
            Assert.False(updated.PaymentDeferred); Assert.False(updated.RequiresPayment);
            Assert.Equal(0, updated.PriceAmount); Assert.Equal("confirmed", updated.StatusCode);
            var excluded = await manager.AgendaAsync(null, null, null, null, null, fixture.DoctorId,
                created.Response.AppointmentNumber, null, null, null, null, "date_asc", 1, 1, default, pendingPayment: true);
            Assert.Empty(excluded.Page.Items); Assert.Empty(excluded.Sources.PendingPayment);
            var invalid = await Assert.ThrowsAsync<SchedulingRuleException>(() => scheduling.CreateForManagerAsync(actor.Id,
                Guid.NewGuid().ToString("N"), request with { LocalStartsAt = new TimeOnly(11, 0), BillingFormCode = "insurance", PointDiscountKindCode = null, PointDiscountValue = null }, default));
            Assert.Equal(400, invalid.StatusCode);
        }
        finally
        {
            if (actorId != 0)
            {
                await using var database = CreateContext(configuration);
                await database.IdempotencyRecords.Where(r => r.ScopeCode == $"appointment.manager-create:{actorId}").ExecuteDeleteAsync();
            }
            await DeleteFixtureAsync(configuration, fixture);
            if (actorId != 0) { await using var database = CreateContext(configuration); await database.Accounts.Where(a => a.Id == actorId).ExecuteDeleteAsync(); }
        }
    }

    [Fact]
    public async Task ProfessionalCannotAuthorizePayLaterEvenCallingTheServiceDirectly()
    {
        var configuration = LoadConfiguration(); var fixture = await CreateFixtureAsync(configuration);
        try
        {
            await using var database = CreateContext(configuration);
            var service = new PatientSchedulingService(database, new NullAuditWriter(), new FixedTimeProvider(fixture.UtcNow));
            var error = await Assert.ThrowsAsync<SchedulingRuleException>(() => service.CreateForManagerAsync(fixture.DoctorId,
                Guid.NewGuid().ToString("N"), new(fixture.PatientId, fixture.DoctorId, fixture.AppointmentTypeId,
                    "online", fixture.LocalDate, new TimeOnly(10, 0), null, PayLater: true), default));
            Assert.Equal(403, error.StatusCode);
            Assert.False(await database.Appointments.AnyAsync(a => a.PatientAccountId == fixture.PatientId));
        }
        finally { await DeleteFixtureAsync(configuration, fixture); }
    }

    [Fact]
    public async Task SpecialtyFilter_UsesSnapshotAndFiltersPagesCountersAndOwnership()
    {
        var configuration = LoadConfiguration();
        var fixture = await CreateFixtureAsync(configuration, true);
        try
        {
            await using var database = CreateContext(configuration);
            var clock = new FixedTimeProvider(fixture.UtcNow);
            var scheduling = new PatientSchedulingService(database, new NullAuditWriter(), clock);
            var created = await scheduling.CreateForDoctorAsync(fixture.DoctorId, Guid.NewGuid().ToString("N"),
                new DoctorAppointmentCreateRequest(fixture.PatientId, fixture.AppointmentTypeId, "online",
                    fixture.LocalDate, new TimeOnly(10, 0), null), default);
            var alternate = await database.Specialties.Select(x => x.Id).Where(id =>
                id != database.AppointmentTypes.Where(t => t.Id == fixture.AppointmentTypeId).Select(t => t.SpecialtyId).First()).FirstAsync();
            await database.Appointments.Where(x => x.Id == created.Response.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.SpecialtyId, (uint?)alternate));
            var manager = new ManagerExperienceService(database, null!, null!, null!, clock);
            var included = await manager.AgendaAsync(fixture.LocalDate, fixture.LocalDate,
                null, null, null, fixture.DoctorId, null, null, null, null, null, "date_asc", 1, 20, default, alternate);
            Assert.Single(included.Page.Items);
            Assert.Equal(created.Response.Id, included.Page.Items[0].Id);
            Assert.Single(included.Sources.Total);
            Assert.Equal(1, included.Counters.Total);
            var excluded = await manager.AgendaAsync(fixture.LocalDate, fixture.LocalDate,
                null, null, null, fixture.DoctorId, null, null, null, null, null, "date_asc", 1, 20, default, uint.MaxValue);
            Assert.Empty(excluded.Page.Items);
            Assert.Empty(excluded.Sources.Total);
            Assert.Equal(0, excluded.Counters.Total);
            var doctor = new ViverApp.Api.Features.DoctorExperience.DoctorExperienceService(database, null!, null!, null!, clock);
            var own = await doctor.AgendaAsync(fixture.DoctorId, fixture.LocalDate, fixture.LocalDate,
                null, null, null, null, null, 1, 20, default, alternate);
            Assert.Single(own.Page.Items);
            Assert.Single(own.Sources.Online);
            var none = await doctor.AgendaAsync(fixture.DoctorId, fixture.LocalDate, fixture.LocalDate,
                null, null, null, null, null, 1, 20, default, uint.MaxValue);
            Assert.Empty(none.Sources.Total);
            Assert.Empty(none.Sources.Online);
            Assert.Empty(none.Sources.InPerson);
            var patient = new ViverApp.Api.Features.PatientExperience.PatientExperienceService(database, scheduling, null!, clock, configuration);
            var patientPage = await patient.AgendaAsync(fixture.PatientId, 1, 20, "all", null, null,
                fixture.LocalDate.ToDateTime(TimeOnly.MinValue), fixture.LocalDate.ToDateTime(TimeOnly.MinValue),
                null, null, null, default, alternate);
            Assert.Single(patientPage.Items);
            Assert.Equal(created.Response.Id, patientPage.Items[0].Appointment.Id);
            var patientEmpty = await patient.AgendaAsync(fixture.PatientId, 1, 20, "all", null, null,
                null, null, null, null, null, default, uint.MaxValue);
            Assert.Empty(patientEmpty.Items);
        }
        finally
        {
            await using var database = CreateContext(configuration);
            await database.IdempotencyRecords.Where(x => x.ScopeCode == $"appointment.doctor-create:{fixture.DoctorId}").ExecuteDeleteAsync();
            await DeleteFixtureAsync(configuration, fixture);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkspaceBillingChange_IsAtomicAndPreservesCatalog(bool free)
    {
        var configuration = LoadConfiguration();
        var fixture = await CreateFixtureAsync(configuration, free);
        try
        {
            await using var database = CreateContext(configuration);
            var service = new PatientSchedulingService(database, new NullAuditWriter(), new FixedTimeProvider(fixture.UtcNow));
            var created = await service.CreateForDoctorAsync(fixture.DoctorId, Guid.NewGuid().ToString("N"),
                new DoctorAppointmentCreateRequest(fixture.PatientId, fixture.AppointmentTypeId, "online",
                    fixture.LocalDate, new TimeOnly(10, 0), null), default);
            database.ChangeTracker.Clear();
            var http = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, fixture.DoctorId.ToString()),
                new Claim(ClaimTypes.Role, ViverAppRoles.Doctor)], "test"))
            };
            var audit = new IdentityAuditWriter(database, new HttpContextAccessor { HttpContext = http }, IdentitySecurityOptions.Load(configuration));
            var controller = new BookingWorkspaceController(database, null!, audit, new FixedTimeProvider(fixture.UtcNow), service)
            { ControllerContext = new ControllerContext { HttpContext = http } };
            var initial = await controller.Metadata(created.Response.Id, default);
            Assert.NotNull(initial.SpecialtyId);
            Assert.Equal(await database.Specialties.Where(x => x.Id == initial.SpecialtyId)
                .Select(x => x.Name).SingleAsync(), initial.SpecialtyName);
            var deniedSpecialty = await Assert.ThrowsAsync<ViverApp.Api.Features.AdministratorExperience.AdministratorRuleException>(
                () => controller.Update(created.Response.Id, new("insurance", initial.SpecialtyId + 1, initial.RowVersion), default));
            Assert.Equal(409, deniedSpecialty.StatusCode);
            Assert.Contains("especialidade", deniedSpecialty.Message);
            var unchanged = await controller.Metadata(created.Response.Id, default);
            Assert.Equal(initial, unchanged);
            var insurance = await controller.Update(created.Response.Id, new("insurance", initial.SpecialtyId, initial.RowVersion), default);
            var item = await database.Appointments.AsNoTracking().SingleAsync(x => x.Id == created.Response.Id);
            Assert.False(item.RequiresPayment);
            Assert.Equal("confirmed", item.StatusCode);
            Assert.Equal(0m, item.PriceAmount);
            await controller.Update(item.Id, new("private", insurance.SpecialtyId, insurance.RowVersion), default);
            item = await database.Appointments.AsNoTracking().SingleAsync(x => x.Id == item.Id);
            Assert.Equal(!free, item.RequiresPayment);
            Assert.Equal(free ? "confirmed" : "pending", item.StatusCode);
            Assert.Equal(free ? 0m : 100m, item.PriceAmount);
            var stale = await Assert.ThrowsAsync<ViverApp.Api.Features.AdministratorExperience.AdministratorRuleException>(
                () => controller.Update(item.Id, new("insurance", item.SpecialtyId, initial.RowVersion), default));
            Assert.Equal(409, stale.StatusCode);
            http.User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, fixture.PatientId.ToString()),
                new Claim(ClaimTypes.Role, ViverAppRoles.Doctor)], "test"));
            var denied = await Assert.ThrowsAsync<ViverApp.Api.Features.AdministratorExperience.AdministratorRuleException>(
                () => controller.Metadata(item.Id, default));
            Assert.Equal(404, denied.StatusCode);
        }
        finally
        {
            await using var database = CreateContext(configuration);
            await database.IdempotencyRecords.Where(x => x.ScopeCode == $"appointment.doctor-create:{fixture.DoctorId}").ExecuteDeleteAsync();
            await DeleteFixtureAsync(configuration, fixture);
        }
    }

    [Theory]
    [InlineData(false, "private", ViverAppRoles.Doctor, true)]
    [InlineData(false, "insurance", ViverAppRoles.Doctor, false)]
    [InlineData(true, "private", ViverAppRoles.Doctor, false)]
    [InlineData(true, "insurance", ViverAppRoles.Doctor, false)]
    [InlineData(false, "insurance", ViverAppRoles.Psychologist, false)]
    public async Task StaffBooking_PersistsBillingFormAndSpecialty_WithoutChangingCatalog(
        bool free, string form, string role, bool charged)
    {
        var configuration = LoadConfiguration();
        var fixture = await CreateFixtureAsync(configuration, free, role);
        try
        {
            await using var database = CreateContext(configuration);
            var specialty = await database.Specialties.AsNoTracking().FirstAsync(x => x.IsActive && x.NormalizedName == "OFTALMOLOGIA");
            var service = new PatientSchedulingService(database, new NullAuditWriter(), new FixedTimeProvider(fixture.UtcNow));
            var result = await service.CreateForDoctorAsync(fixture.DoctorId, Guid.NewGuid().ToString("N"),
                new DoctorAppointmentCreateRequest(fixture.PatientId, fixture.AppointmentTypeId, "online",
                    fixture.LocalDate, new TimeOnly(10, 0), null, BillingFormCode: form, SpecialtyId: specialty.Id), default);
            var item = await database.Appointments.AsNoTracking().SingleAsync(x => x.Id == result.Response.Id);
            Assert.Equal(form, item.BillingFormCode);
            Assert.Equal(specialty.Id, item.SpecialtyId);
            Assert.Equal(charged, item.RequiresPayment);
            Assert.Equal(charged ? "pending" : "confirmed", item.StatusCode);
            Assert.Equal(charged ? 100m : 0m, item.PriceAmount);
            var catalog = await database.AppointmentTypes.AsNoTracking().SingleAsync(x => x.Id == fixture.AppointmentTypeId);
            Assert.Equal(!free, catalog.RequiresPayment);
            Assert.Equal(free ? 0m : 100m, catalog.PriceAmount);
        }
        finally
        {
            await using var database = CreateContext(configuration);
            await database.IdempotencyRecords.Where(x => x.ScopeCode == $"appointment.doctor-create:{fixture.DoctorId}").ExecuteDeleteAsync();
            await DeleteFixtureAsync(configuration, fixture);
        }
    }

    [Fact]
    public async Task PendingAppointment_CanOnlyShorten_WithOwnershipVersionAndFinancialPreservation()
    {
        var configuration = LoadConfiguration();
        var fixture = await CreateFixtureAsync(configuration);
        try
        {
            await using var database = CreateContext(configuration);
            var clock = new FixedTimeProvider(fixture.UtcNow);
            var scheduling = new PatientSchedulingService(database, new NullAuditWriter(), clock);
            var created = await scheduling.CreateForDoctorAsync(fixture.DoctorId, Guid.NewGuid().ToString("N"),
                new DoctorAppointmentCreateRequest(fixture.PatientId, fixture.AppointmentTypeId, "online",
                    fixture.LocalDate, new TimeOnly(10, 0), null), default);
            database.ChangeTracker.Clear();
            var http = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([
                    new Claim(ClaimTypes.NameIdentifier, fixture.DoctorId.ToString()),
                    new Claim(ClaimTypes.Role, ViverAppRoles.Doctor)], "test"))
            };
            var audit = new IdentityAuditWriter(database, new HttpContextAccessor { HttpContext = http }, IdentitySecurityOptions.Load(configuration));
            var controller = new AppointmentWorkspaceOperationsController(database, null!, audit, clock)
            { ControllerContext = new ControllerContext { HttpContext = http } };
            var id = created.Response.Id;
            var before = await database.Appointments.AsNoTracking().SingleAsync(a => a.Id == id);
            var invalid = await Assert.ThrowsAsync<ViverApp.Api.Features.AdministratorExperience.AdministratorRuleException>(() =>
                controller.ShortenDuration(id, new(30, before.RowVersion), default));
            Assert.Equal(400, invalid.StatusCode);
            await controller.ShortenDuration(id, new(15, before.RowVersion), default);
            var after = await database.Appointments.AsNoTracking().SingleAsync(a => a.Id == id);
            Assert.Equal(15, (after.EndsAtUtc - after.StartsAtUtc).TotalMinutes);
            Assert.Equal(before.StartsAtUtc, after.StartsAtUtc);
            Assert.Equal(before.PriceAmount, after.PriceAmount);
            Assert.Equal(before.AppointmentNumber, after.AppointmentNumber);
            Assert.Equal("pending", after.StatusCode);
            Assert.Equal(before.RowVersion + 1, after.RowVersion);
            Assert.Single(await database.AppointmentServiceItems.Where(a => a.AppointmentId == id).ToArrayAsync());
            var stale = await Assert.ThrowsAsync<ViverApp.Api.Features.AdministratorExperience.AdministratorRuleException>(() =>
                controller.ShortenDuration(id, new(10, before.RowVersion), default));
            Assert.Equal(409, stale.StatusCode);
            http.User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, fixture.PatientId.ToString()),
                new Claim(ClaimTypes.Role, ViverAppRoles.Doctor)], "test"));
            var denied = await Assert.ThrowsAsync<ViverApp.Api.Features.AdministratorExperience.AdministratorRuleException>(() =>
                controller.ShortenDuration(id, new(10, after.RowVersion), default));
            Assert.Equal(404, denied.StatusCode);
            http.User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, fixture.DoctorId.ToString()),
                new Claim(ClaimTypes.Role, ViverAppRoles.Doctor)], "test"));
            var workspace = new BookingWorkspaceController(database, null!, audit, clock, scheduling)
            { ControllerContext = new ControllerContext { HttpContext = http } };
            var metadata = await workspace.Metadata(id, default);
            var confirmed = await workspace.Update(id, new("insurance", metadata.SpecialtyId, metadata.RowVersion), default);
            var blocked = await Assert.ThrowsAsync<ViverApp.Api.Features.AdministratorExperience.AdministratorRuleException>(() =>
                controller.ShortenDuration(id, new(10, confirmed.RowVersion), default));
            Assert.Equal(409, blocked.StatusCode);
            // Slot discovery and actual rescheduling preserve a reduced single-service duration.
            var reducedSlots = await scheduling.GetAvailableSlotsAsync(fixture.PatientId, fixture.DoctorId,
                fixture.AppointmentTypeId, "online", fixture.LocalDate, 1, default, null, 15);
            var slot = reducedSlots.First(s => s.StartsAt >= new TimeOnly(11, 0));
            var moved = await scheduling.RescheduleForDoctorAsync(fixture.DoctorId, id, Guid.NewGuid().ToString("N"),
                new AppointmentRescheduleRequest(slot.Date, slot.StartsAt, "Teste de duração reduzida", confirmed.RowVersion), default);
            Assert.Equal(15, (moved.Response.EndsAtUtc - moved.Response.StartsAtUtc).TotalMinutes);
        }
        finally
        {
            await using var database = CreateContext(configuration);
            await database.IdempotencyRecords.Where(x => x.ScopeCode == $"appointment.doctor-create:{fixture.DoctorId}"
                || x.ScopeCode == $"appointment.doctor-move:{fixture.DoctorId}").ExecuteDeleteAsync();
            await database.AppointmentRescheduleHistories.Where(x => x.ActorAccountId == fixture.DoctorId).ExecuteDeleteAsync();
            await DeleteFixtureAsync(configuration, fixture);
        }
    }

    [Theory]
    [InlineData(false, 7, 40)]
    [InlineData(true, 7, 0)]
    public async Task SameDayBooking_RespectsConfiguredElapsedPolicy(bool allowElapsed, int hour, int minute)
    {
        var configuration = LoadConfiguration();
        var fixture = await CreateFixtureAsync(configuration);
        try
        {
            await using var database = CreateContext(configuration);
            await using var transaction = await database.Database.BeginTransactionAsync();
            // October 12 is an annual holiday in the real catalog; use a normal Sunday/Monday.
            var date = new DateOnly(2026, 10, 18);
            var timezone = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
            var localNow = DateTime.SpecifyKind(date.ToDateTime(new TimeOnly(7, 30)), DateTimeKind.Unspecified);
            var clock = new FixedTimeProvider(new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localNow, timezone)));
            foreach (var setting in await database.ApplicationSettings.Where(s =>
                s.SettingKey == "appointments.minimum_lead_minutes" || s.SettingKey == "appointments.slot_interval_minutes").ToArrayAsync())
                setting.ValueJson = "10";
            var elapsed = await database.ApplicationSettings.SingleAsync(s => s.SettingKey == "appointments.allow_elapsed_same_day_booking");
            elapsed.ValueJson = allowElapsed ? "true" : "false";
            var hours = await database.ProfessionalWeeklyHours.SingleAsync(h => h.ProfessionalAccountId == fixture.DoctorId);
            hours.DayOfWeek = (byte)date.DayOfWeek;
            hours.StartTime = TimeSpan.FromHours(7);
            hours.EndTime = TimeSpan.FromHours(12);
            hours.ValidFrom = hours.ValidUntil = date.ToDateTime(TimeOnly.MinValue);
            var type = await database.AppointmentTypes.SingleAsync(t => t.Id == fixture.AppointmentTypeId);
            type.ModalityCode = "both";
            database.ClinicWeeklyHours.Add(new ClinicWeeklyHour
            {
                DayOfWeek = (byte)date.DayOfWeek,
                StartTime = TimeSpan.FromHours(7),
                EndTime = TimeSpan.FromHours(12),
                IsActive = true,
                CreatedAtUtc = fixture.UtcNow.UtcDateTime,
                UpdatedAtUtc = fixture.UtcNow.UtcDateTime,
                RowVersion = 1
            });
            await database.SaveChangesAsync();
            var service = new PatientSchedulingService(database, new NullAuditWriter(), clock);
            var slots = await service.GetAvailableSlotsAsync(fixture.PatientId, fixture.DoctorId,
                fixture.AppointmentTypeId, "in_person", date, 1, CancellationToken.None);
            Assert.Equal(new TimeOnly(hour, minute), slots[0].StartsAt);
            if (!allowElapsed)
                Assert.All(slots, slot => Assert.True(slot.StartsAtUtc >= clock.GetUtcNow().UtcDateTime.AddMinutes(10)));
            var plan = await new CalendarDayPlanService(database).GetAsync(fixture.DoctorId, ViverAppRoles.Doctor, date, null, default);
            Assert.Equal(allowElapsed, plan.AllowElapsedSameDayBooking);
            var previousDay = await Assert.ThrowsAsync<SchedulingRuleException>(() => service.GetAvailableSlotsAsync(
                fixture.PatientId, fixture.DoctorId, fixture.AppointmentTypeId, "in_person", date.AddDays(-1), 1, default));
            Assert.Equal(400, previousDay.StatusCode);
            Assert.DoesNotContain(slots, s => s.StartsAt < new TimeOnly(7, 0) || s.EndsAt > new TimeOnly(12, 0));
            // The new flag only relaxes today's clock, not a future-day lead policy.
            var tomorrow = date.AddDays(1);
            (await database.ApplicationSettings.SingleAsync(s => s.SettingKey == "appointments.minimum_lead_minutes")).ValueJson = "1440";
            database.ProfessionalWeeklyHours.Add(new ProfessionalWeeklyHour
            {
                ProfessionalAccountId = fixture.DoctorId,
                DayOfWeek = (byte)tomorrow.DayOfWeek,
                StartTime = TimeSpan.FromHours(7),
                EndTime = TimeSpan.FromHours(12),
                ModalityCode = "both",
                IsActive = true,
                CreatedAtUtc = fixture.UtcNow.UtcDateTime,
                UpdatedAtUtc = fixture.UtcNow.UtcDateTime,
                RowVersion = 1,
            });
            database.ClinicWeeklyHours.Add(new ClinicWeeklyHour
            {
                DayOfWeek = (byte)tomorrow.DayOfWeek,
                StartTime = TimeSpan.FromHours(7),
                EndTime = TimeSpan.FromHours(12),
                IsActive = true,
                CreatedAtUtc = fixture.UtcNow.UtcDateTime,
                UpdatedAtUtc = fixture.UtcNow.UtcDateTime,
                RowVersion = 1,
            });
            await database.SaveChangesAsync();
            var tomorrowSlots = await service.GetAvailableSlotsAsync(fixture.PatientId, fixture.DoctorId,
                fixture.AppointmentTypeId, "in_person", tomorrow, 1, default);
            Assert.Equal(new TimeOnly(7, 30), tomorrowSlots[0].StartsAt);
            Assert.All(tomorrowSlots, slot => Assert.True(slot.StartsAtUtc >= clock.GetUtcNow().UtcDateTime.AddDays(1)));
            await transaction.RollbackAsync();
        }
        finally { await DeleteFixtureAsync(configuration, fixture); }
    }

    [Fact]
    public async Task PointDiscount_AppliesAfterPremium_AndRespectsConfiguredMaximum()
    {
        var configuration = LoadConfiguration();
        var fixture = await CreateFixtureAsync(configuration);
        ulong managerId = 0;
        uint planId = 0;
        try
        {
            await using (var database = CreateContext(configuration))
            {
                var now = fixture.UtcNow.UtcDateTime;
                var marker = Guid.NewGuid().ToString("N");
                var manager = NewAccount(ViverAppRoles.Manager, $"Gestor {marker}",
                    $"manager-{marker}@example.test", now);
                var plan = new PremiumPlan
                {
                    Name = $"Plano Teste {marker}",
                    AppointmentDiscountPercent = 10,
                    PriceAmount = 0,
                    IsActive = true,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now,
                    RowVersion = 1,
                };
                database.Accounts.Add(manager);
                database.PremiumPlans.Add(plan);
                await database.SaveChangesAsync();
                managerId = manager.Id; planId = plan.Id;
                database.PremiumMemberships.Add(new PremiumMembership
                {
                    AccountId = fixture.PatientId,
                    PremiumPlanId = plan.Id,
                    StatusCode = "active",
                    StartsAtUtc = now.AddDays(-1),
                    EndsAtUtc = now.AddDays(30),
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now,
                    RowVersion = 1,
                });
                await database.SaveChangesAsync();
            }
            await using (var database = CreateContext(configuration))
            {
                var scheduling = new PatientSchedulingService(database, new NullAuditWriter(),
                    new FixedTimeProvider(fixture.UtcNow));
                var created = await scheduling.CreateForManagerAsync(managerId,
                    $"discount-{Guid.NewGuid():N}",
                    new ManagerAppointmentCreateRequest(fixture.PatientId, fixture.DoctorId,
                        fixture.AppointmentTypeId, "online", fixture.LocalDate, new TimeOnly(10, 0),
                        null, null, "percent", 20m, SurchargeKindCode: "percent", SurchargeValue: 10m), CancellationToken.None);
                Assert.Equal(100m, created.Response.BasePriceAmount);
                Assert.Equal(10m, created.Response.PremiumDiscountPercent);
                Assert.Equal(18m, created.Response.PointDiscountAmount);
                Assert.Equal(9m, created.Response.SurchargeAmount);
                Assert.Equal(81m, created.Response.PriceAmount);
                var persisted = await database.Appointments.SingleAsync(x => x.Id == created.Response.Id);
                Assert.Equal(managerId, persisted.PointDiscountByAccountId);
                var replaced = await scheduling.ApplySurchargeForManagementAsync(managerId, persisted.Id,
                    new AppointmentSurchargeRequest("amount", 12m, persisted.RowVersion), default);
                Assert.Equal(84m, replaced.PriceAmount);
                var reducedDiscount = await scheduling.ApplyPointDiscountForManagerAsync(managerId, persisted.Id,
                    new AppointmentPointDiscountRequest("amount", 14m, replaced.RowVersion), default);
                Assert.Equal(88m, reducedDiscount.PriceAmount);
                Assert.Equal(12m, reducedDiscount.SurchargeAmount);
                await Assert.ThrowsAsync<SchedulingRuleException>(() => scheduling.ApplySurchargeForManagementAsync(managerId,
                    persisted.Id, new AppointmentSurchargeRequest("amount", 28m, reducedDiscount.RowVersion), default));
                var clearedSurcharge = await scheduling.ApplySurchargeForManagementAsync(managerId, persisted.Id,
                    new AppointmentSurchargeRequest("none", 0m, reducedDiscount.RowVersion), default);
                Assert.Equal(76m, clearedSurcharge.PriceAmount);
                var pending = await scheduling.CreateForManagerAsync(managerId,
                    $"discount-after-reversal-{Guid.NewGuid():N}",
                    new ManagerAppointmentCreateRequest(fixture.PatientId, fixture.DoctorId,
                        fixture.AppointmentTypeId, "online", fixture.LocalDate, new TimeOnly(11, 0),
                        null), CancellationToken.None);
                var pendingEntity = await database.Appointments.SingleAsync(x => x.Id == pending.Response.Id);
                var reversed = new Payment
                {
                    AppointmentId = pendingEntity.Id,
                    AppointmentRequiresPayment = true,
                    ProviderReferenceAppointmentId = pendingEntity.Id,
                    ProviderCode = "internal",
                    StatusCode = "reversed",
                    Amount = pendingEntity.PriceAmount,
                    CurrencyCode = "BRL",
                    IdempotencyKey = Guid.NewGuid(),
                    MethodCode = "cash",
                    ReversalReason = "Lançamento cancelado para teste",
                    ReversalRequestedAtUtc = fixture.UtcNow.UtcDateTime,
                    ReversedByAccountId = managerId,
                    CreatedAtUtc = fixture.UtcNow.UtcDateTime,
                    UpdatedAtUtc = fixture.UtcNow.UtcDateTime,
                    RowVersion = 1,
                };
                database.Payments.Add(reversed);
                await database.SaveChangesAsync();
                pendingEntity.CurrentPaymentId = reversed.Id;
                pendingEntity.RowVersion++;
                await database.SaveChangesAsync();
                var applied = await scheduling.ApplyPointDiscountForManagerAsync(managerId,
                    pendingEntity.Id, new AppointmentPointDiscountRequest("percent", 10m,
                        pendingEntity.RowVersion), CancellationToken.None);
                Assert.Equal(9m, applied.PointDiscountAmount);
                var changed = await scheduling.ApplyPointDiscountForManagerAsync(managerId, pendingEntity.Id,
                    new AppointmentPointDiscountRequest("amount", 15m, applied.RowVersion), default);
                Assert.Equal(75m, changed.PriceAmount); // 100 - Premium 10% - new discount 15
                Assert.Equal(15m, changed.PointDiscountAmount);
                var removed = await scheduling.ApplyPointDiscountForManagerAsync(managerId, pendingEntity.Id,
                    new AppointmentPointDiscountRequest("none", 0m, changed.RowVersion), default);
                Assert.Equal(90m, removed.PriceAmount);
                Assert.Null(removed.PointDiscountKindCode);
                Assert.Equal(0m, removed.PointDiscountAmount);

                Assert.Equal(81m, applied.PriceAmount);
                await Assert.ThrowsAsync<SchedulingRuleException>(() => scheduling.CreateForManagerAsync(
                    managerId, $"excess-{Guid.NewGuid():N}",
                    new ManagerAppointmentCreateRequest(fixture.PatientId, fixture.DoctorId,
                        fixture.AppointmentTypeId, "online", fixture.LocalDate, new TimeOnly(11, 0),
                        null, null, "percent", 31m), CancellationToken.None));
            }
        }
        finally
        {
            await using (var database = CreateContext(configuration))
            {
                await database.PremiumMemberships.Where(x => x.AccountId == fixture.PatientId)
                    .ExecuteDeleteAsync();
                if (planId != 0) await database.PremiumPlans.Where(x => x.Id == planId).ExecuteDeleteAsync();
            }
            await DeleteFixtureAsync(configuration, fixture);
            if (managerId != 0)
            {
                await using var database = CreateContext(configuration);
                await database.Accounts.Where(x => x.Id == managerId).ExecuteDeleteAsync();
            }
        }
    }

    [Fact]
    public async Task StaffSingleServiceUsesCustomDurationWhenEnabledAndRetainsItForRescheduling()
    {
        var configuration = LoadConfiguration();
        var fixture = await CreateFixtureAsync(configuration);
        const string settingKey = "appointments.allow_single_service_duration";
        string? previousSetting = null;
        try
        {
            await using var db = CreateContext(configuration);
            var settings = db.ApplicationSettings.Where(s => s.SettingKey == settingKey);
            previousSetting = await settings.Select(s => s.ValueJson).SingleAsync();
            var scheduling = new PatientSchedulingService(db, new NullAuditWriter(), new FixedTimeProvider(fixture.UtcNow));
            var request = new ManagerAppointmentCreateRequest(fixture.PatientId, fixture.DoctorId, fixture.AppointmentTypeId,
                "online", fixture.LocalDate, new TimeOnly(10, 0), null, DurationMinutes: 2);
            await settings.ExecuteUpdateAsync(s => s.SetProperty(x => x.ValueJson, "false"));
            await Assert.ThrowsAsync<SchedulingRuleException>(() => scheduling.CreateForManagerAsync(fixture.DoctorId, Guid.NewGuid().ToString("N"), request, default));
            await settings.ExecuteUpdateAsync(s => s.SetProperty(x => x.ValueJson, "true"));
            await Assert.ThrowsAsync<SchedulingRuleException>(() => scheduling.GetAvailableSlotsAsync(fixture.PatientId,
                fixture.DoctorId, fixture.AppointmentTypeId, "online", fixture.LocalDate, 1, default, durationMinutes: 1, staffBooking: true));
            var slots = await scheduling.GetAvailableSlotsAsync(fixture.PatientId, fixture.DoctorId, fixture.AppointmentTypeId,
                "online", fixture.LocalDate, 1, default, durationMinutes: 2, staffBooking: true);
            Assert.Contains(slots, s => s.StartsAt == new TimeOnly(10, 0) && s.EndsAt == new TimeOnly(10, 2));
            var booking = await scheduling.CreateForManagerAsync(fixture.DoctorId, Guid.NewGuid().ToString("N"), request, default);
            Assert.Equal(TimeSpan.FromMinutes(2), booking.Response.EndsAtUtc - booking.Response.StartsAtUtc);
            Assert.StartsWith("Dra. Médico ", booking.Response.DoctorName);
            await settings.ExecuteUpdateAsync(s => s.SetProperty(x => x.ValueJson, "false"));
            var reschedule = await scheduling.GetAvailableSlotsAsync(fixture.PatientId, fixture.DoctorId, fixture.AppointmentTypeId,
                "online", fixture.LocalDate, 1, default, reschedulingAppointmentId: booking.Response.Id);
            Assert.Contains(reschedule, s => s.StartsAt == new TimeOnly(10, 0) && s.EndsAt == new TimeOnly(10, 2));
        }
        finally
        {
            if (previousSetting is not null)
            {
                await using var db = CreateContext(configuration);
                await db.ApplicationSettings.Where(s => s.SettingKey == settingKey)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.ValueJson, previousSetting));
            }
            await DeleteFixtureAsync(configuration, fixture);
        }
    }

    [Theory]
    [InlineData("patient")]
    [InlineData("doctor")]
    [InlineData("psychologist")]
    [InlineData("manager")]
    [InlineData("administrator")]
    public async Task FourCategories_PreserveCompositionAcrossCreationReplayAvailabilityAndReschedule(string role)
    {
        var configuration = LoadConfiguration();
        var fixture = await CreateFixtureAsync(configuration, professionalRole: role == "psychologist" ? role : "doctor");
        uint[] extraIds = []; ulong staffId = 0;
        try
        {
            await using var database = CreateContext(configuration);
            var now = fixture.UtcNow.UtcDateTime;
            var primary = await database.AppointmentTypes.AsNoTracking().SingleAsync(t => t.Id == fixture.AppointmentTypeId);
            var extras = new[] { ("examination", 10, 20m), ("surgery", 15, 30m), ("procedure", 5, 0m) }
                .Select(x => new AppointmentType
                {
                    Name = $"QA33 {x.Item1} {Guid.NewGuid():N}",
                    CategoryCode = x.Item1,
                    SpecialtyId = primary.SpecialtyId,
                    ModalityCode = "online",
                    DurationMinutes = (ushort)x.Item2,
                    PriceAmount = x.Item3,
                    RequiresPayment = x.Item3 > 0,
                    IsActive = true,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now,
                    RowVersion = 1,
                }).ToArray();
            database.AppointmentTypes.AddRange(extras); await database.SaveChangesAsync(); extraIds = extras.Select(t => t.Id).ToArray();
            if (role is "manager" or "administrator")
            {
                var staff = NewAccount(role, "QA33 Equipe", $"qa33-{Guid.NewGuid():N}@example.test", now);
                database.Accounts.Add(staff); await database.SaveChangesAsync(); staffId = staff.Id;
            }
            var service = new PatientSchedulingService(database, new NullAuditWriter(), new FixedTimeProvider(fixture.UtcNow));
            var professionals = await service.SearchProfessionalsAsync(1, 50, null, null, primary.Id, "online", default, extraIds);
            Assert.Contains(professionals.Items, p => p.AccountId == fixture.DoctorId);
            var slots = await service.GetAvailableSlotsAsync(fixture.PatientId, fixture.DoctorId, primary.Id, "online", fixture.LocalDate, 1, default, extraIds);
            Assert.Contains(slots, s => s.StartsAt == new TimeOnly(9, 0) && s.EndsAt == new TimeOnly(10, 0));
            var key = $"qa33-{Guid.NewGuid():N}";
            Task<(AppointmentResponse Response, bool Replayed)> Create() => role switch
            {
                "patient" => service.CreateAsync(fixture.PatientId, key, new(fixture.DoctorId, primary.Id, "online", fixture.LocalDate, new(9, 0), "QA33", extraIds), default),
                "doctor" or "psychologist" => service.CreateForDoctorAsync(fixture.DoctorId, key, new(fixture.PatientId, primary.Id, "online", fixture.LocalDate, new(9, 0), "QA33", extraIds), default),
                _ => service.CreateForManagerAsync(staffId, key, new(fixture.PatientId, fixture.DoctorId, primary.Id, "online", fixture.LocalDate, new(9, 0), "QA33", extraIds), default),
            };
            var created = await Create();
            Assert.False(created.Replayed); Assert.Equal(150m, created.Response.PriceAmount);
            Assert.Equal(60, (created.Response.EndsAtUtc - created.Response.StartsAtUtc).TotalMinutes);
            Assert.Equal(AppointmentCategoryPolicy.Codes, created.Response.Services.Select(s => s.CategoryCode));
            Assert.True((await Create()).Replayed);
            foreach (var code in AppointmentCategoryPolicy.Codes)
                Assert.True(await AppointmentCategoryPolicy.Filter(database.Appointments.Where(a => a.Id == created.Response.Id), code).AnyAsync());
            slots = await service.GetAvailableSlotsAsync(fixture.PatientId, fixture.DoctorId, primary.Id, "online", fixture.LocalDate, 1, default, extraIds);
            Assert.DoesNotContain(slots, s => s.StartsAt == new TimeOnly(9, 0));
            var request = new AppointmentRescheduleRequest(fixture.LocalDate, new(8, 0), "QA33 reagendamento", created.Response.RowVersion);
            var moved = role switch
            {
                "patient" => await service.RescheduleAsync(fixture.PatientId, created.Response.Id, $"qa33-{Guid.NewGuid():N}", request, default),
                "doctor" or "psychologist" => await service.RescheduleForDoctorAsync(fixture.DoctorId, created.Response.Id, $"qa33-{Guid.NewGuid():N}", request, default),
                _ => await service.RescheduleForManagerAsync(staffId, created.Response.Id, $"qa33-{Guid.NewGuid():N}", request, default),
            };
            Assert.Equal(created.Response.Id, moved.Response.Id); Assert.Equal(4, moved.Response.Services.Count);
            Assert.Equal(150m, moved.Response.PriceAmount); Assert.Equal(60, (moved.Response.EndsAtUtc - moved.Response.StartsAtUtc).TotalMinutes);
            var invalid = await Assert.ThrowsAnyAsync<Exception>(() => service.GetAvailableSlotsAsync(fixture.PatientId, fixture.DoctorId,
                primary.Id, "online", fixture.LocalDate, 1, default, [primary.Id]));
            Assert.Contains("duas vezes", invalid.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (staffId != 0)
            {
                await using var cleanup = CreateContext(configuration);
                await cleanup.IdempotencyRecords.Where(r => r.ScopeCode.EndsWith($":{staffId}")).ExecuteDeleteAsync();
            }
            await DeleteFixtureAsync(configuration, fixture);
            await using var cleanupTypes = CreateContext(configuration);
            await cleanupTypes.AppointmentTypes.Where(t => extraIds.Contains(t.Id)).ExecuteDeleteAsync();
            if (staffId != 0) await cleanupTypes.Accounts.Where(a => a.Id == staffId).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task CombinedServices_SumDurationAndPrice_AndAcceptMixedBaseCategories()
    {
        var configuration = LoadConfiguration();
        var fixture = await CreateFixtureAsync(configuration);
        uint examinationId = 0, procedureId = 0;
        ulong managerId = 0;
        try
        {
            await using (var database = CreateContext(configuration))
            {
                var now = fixture.UtcNow.UtcDateTime;
                var marker = Guid.NewGuid().ToString("N");
                var second = new AppointmentType
                {
                    Name = $"Consulta adicional {marker}",
                    Description = "Tipo de atendimento exclusivo do teste.",
                    CategoryCode = "consultation",
                    ModalityCode = "online",
                    DurationMinutes = 20,
                    PriceAmount = 75m,
                    RequiresPayment = true,
                    IsActive = true,
                    DisplayOrder = 0,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now,
                    RowVersion = 1,
                };
                var different = new AppointmentType
                {
                    Name = $"Exame adicional {marker}",
                    Description = "Tipo de atendimento exclusivo do teste.",
                    CategoryCode = "examination",
                    ModalityCode = "online",
                    DurationMinutes = 20,
                    PriceAmount = 80m,
                    RequiresPayment = true,
                    IsActive = true,
                    DisplayOrder = 0,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now,
                    RowVersion = 1,
                };
                database.AppointmentTypes.AddRange(second, different);
                await database.SaveChangesAsync();
                examinationId = second.Id; procedureId = different.Id;
                var manager = NewAccount(ViverAppRoles.Manager, "Gestora serviços combinados",
                    $"manager-{marker}@example.test", now);
                database.Accounts.Add(manager);
                await database.SaveChangesAsync();
                managerId = manager.Id;
                database.ProfessionalServices.AddRange(
                    new ProfessionalService
                    {
                        ProfessionalAccountId = fixture.DoctorId,
                        AppointmentTypeId = second.Id,
                        IsActive = true,
                        CreatedAtUtc = now,
                        UpdatedAtUtc = now,
                        RowVersion = 1
                    },
                    new ProfessionalService
                    {
                        ProfessionalAccountId = fixture.DoctorId,
                        AppointmentTypeId = different.Id,
                        IsActive = true,
                        CreatedAtUtc = now,
                        UpdatedAtUtc = now,
                        RowVersion = 1
                    });
                await database.SaveChangesAsync();
            }
            await using (var database = CreateContext(configuration))
            {
                var service = new PatientSchedulingService(database, new NullAuditWriter(),
                    new FixedTimeProvider(fixture.UtcNow));
                var professionals = await service.SearchProfessionalsAsync(1, 20, null, null,
                    fixture.AppointmentTypeId, "online", CancellationToken.None, [examinationId]);
                Assert.Contains(professionals.Items, item => item.AccountId == fixture.DoctorId);
                var slots = await service.GetAvailableSlotsAsync(fixture.PatientId, fixture.DoctorId,
                    fixture.AppointmentTypeId, "online", fixture.LocalDate, 1, CancellationToken.None,
                    [examinationId]);
                Assert.Contains(slots, slot => slot.StartsAt == new TimeOnly(10, 0)
                    && slot.EndsAt == new TimeOnly(10, 50));
                var created = await service.CreateAsync(fixture.PatientId, $"combined-{Guid.NewGuid():N}",
                    new AppointmentCreateRequest(fixture.DoctorId, fixture.AppointmentTypeId,
                        "online", fixture.LocalDate, new TimeOnly(10, 0), null, [examinationId]),
                    CancellationToken.None);
                Assert.Equal(175m, created.Response.PriceAmount);
                Assert.Equal(2, created.Response.Services.Count);
                Assert.Equal(50, (created.Response.EndsAtUtc - created.Response.StartsAtUtc).TotalMinutes);
                Assert.Equal(2, await database.AppointmentServiceItems.CountAsync(
                    item => item.AppointmentId == created.Response.Id));
                var managerSlots = await service.GetAvailableSlotsAsync(fixture.PatientId,
                    fixture.DoctorId, fixture.AppointmentTypeId, "online", fixture.LocalDate, 1,
                    CancellationToken.None, [examinationId], 40);
                Assert.Contains(managerSlots, item => item.StartsAt == new TimeOnly(11, 0)
                    && item.EndsAt == new TimeOnly(11, 40));
                var invalidSingleDuration = await Assert.ThrowsAnyAsync<Exception>(() =>
                    service.GetAvailableSlotsAsync(fixture.PatientId, fixture.DoctorId,
                        fixture.AppointmentTypeId, "online", fixture.LocalDate, 1,
                        CancellationToken.None, null, 40));
                Assert.Contains("único serviço", invalidSingleDuration.Message, StringComparison.OrdinalIgnoreCase);
                var managed = await service.CreateForManagerAsync(managerId,
                    $"manager-combined-{Guid.NewGuid():N}",
                    new ManagerAppointmentCreateRequest(fixture.PatientId, fixture.DoctorId,
                        fixture.AppointmentTypeId, "online", fixture.LocalDate, new TimeOnly(11, 0),
                        null, [examinationId], DurationMinutes: 40), CancellationToken.None);
                Assert.Equal(175m, managed.Response.PriceAmount);
                Assert.Equal(40, (managed.Response.EndsAtUtc - managed.Response.StartsAtUtc).TotalMinutes);
            }
            var mixed = await AttemptCreateAsync(configuration, fixture.PatientId,
                $"mixed-category-{Guid.NewGuid():N}",
                new AppointmentCreateRequest(fixture.DoctorId, fixture.AppointmentTypeId,
                    "online", fixture.LocalDate, new TimeOnly(8, 0), null, [procedureId]),
                fixture.UtcNow, CancellationToken.None);
            Assert.NotNull(mixed.Response);
            Assert.Equal(180m, mixed.Response.PriceAmount);
            Assert.Equal(new[] { "consultation", "examination" }, mixed.Response.Services.Select(s => s.CategoryCode));
        }
        finally
        {
            if (managerId != 0)
            {
                await using var cleanup = CreateContext(configuration);
                await cleanup.IdempotencyRecords.Where(item => item.ScopeCode == $"appointment.manager-create:{managerId}")
                    .ExecuteDeleteAsync();
            }
            await DeleteFixtureAsync(configuration, fixture);
            await using var database = CreateContext(configuration);
            await database.AppointmentTypes.Where(item => item.Id == examinationId || item.Id == procedureId)
                .ExecuteDeleteAsync();
            if (managerId != 0)
                await database.Accounts.Where(item => item.Id == managerId).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task ReminderJob_QueuesOneEmailIdempotently_WithoutContactingProvider()
    {
        var configuration = LoadConfiguration();
        var fixture = await CreateFixtureAsync(configuration, free: true);
        ulong appointmentId = 0;
        try
        {
            var request = new AppointmentCreateRequest(fixture.DoctorId, fixture.AppointmentTypeId,
                "online", fixture.LocalDate, new TimeOnly(10, 0), null);
            var attempt = await AttemptCreateAsync(configuration, fixture.PatientId,
                $"reminder-{Guid.NewGuid():N}", request, fixture.UtcNow, CancellationToken.None);
            var appointment = Assert.IsType<AppointmentResponse>(attempt.Response);
            appointmentId = appointment.Id;
            await using (var database = CreateContext(configuration))
            {
                var patient = await database.Accounts.SingleAsync(item => item.Id == fixture.PatientId);
                patient.PortalAccessEnabled = true;
                patient.RowVersion++;
                database.AccountConsents.Add(new AccountConsent
                {
                    AccountId = fixture.PatientId,
                    TermsVersion = "test",
                    PrivacyVersion = "test",
                    SourceCode = "local",
                    AcceptedAtUtc = fixture.UtcNow.UtcDateTime,
                });
                database.ScheduledJobs.Add(new ScheduledJob
                {
                    JobKey = $"appointment_reminder:{appointment.Id}:{appointment.StartsAtUtc.Ticks}",
                    JobTypeCode = "appointment_reminder",
                    AppointmentId = appointment.Id,
                    DueAtUtc = fixture.UtcNow.UtcDateTime,
                    StatusCode = "pending",
                    AttemptCount = 0,
                    MaxAttempts = 5,
                    NextAttemptAtUtc = fixture.UtcNow.UtcDateTime,
                    CreatedAtUtc = fixture.UtcNow.UtcDateTime,
                });
                await database.SaveChangesAsync();
            }
            ulong jobId;
            await using (var database = CreateContext(configuration))
            {
                var scheduler = new ReminderScheduler(database, new FixedTimeProvider(fixture.UtcNow));
                var claimed = await scheduler.ClaimAsync("scheduler-test", CancellationToken.None);
                jobId = Assert.IsType<ScheduledJob>(claimed).Id;
                await scheduler.ProcessAsync(jobId, "scheduler-test", CancellationToken.None);
                await scheduler.ProcessAsync(jobId, "scheduler-test", CancellationToken.None);
            }
            await using (var database = CreateContext(configuration))
            {
                var job = await database.ScheduledJobs.AsNoTracking().SingleAsync(item => item.Id == jobId);
                Assert.Equal("succeeded", job.StatusCode);
                var messages = await database.OutboxMessages.AsNoTracking()
                    .Where(item => item.AccountId == fixture.PatientId
                        && item.TemplateKey == "appointment.reminder").ToArrayAsync();
                Assert.Single(messages);
                Assert.Equal("email", messages[0].ChannelCode);
                Assert.DoesNotContain("@example.test", messages[0].PayloadJson, StringComparison.Ordinal);
            }
        }
        finally
        {
            await using (var database = CreateContext(configuration))
            {
                await database.OutboxMessages.Where(item => item.AccountId == fixture.PatientId)
                    .ExecuteDeleteAsync();
                if (appointmentId != 0)
                    await database.ScheduledJobs.Where(item => item.AppointmentId == appointmentId)
                        .ExecuteDeleteAsync();
            }
            await DeleteFixtureAsync(configuration, fixture);
        }
    }

    [Fact]
    public async Task VariableMode_UsesOnlyIntervalsRegisteredForTheDate()
    {
        var configuration = LoadConfiguration();
        var fixture = await CreateFixtureAsync(configuration);
        try
        {
            await using var database = CreateContext(configuration);
            var now = fixture.UtcNow.UtcDateTime;
            var preference = await database.ProfessionalPreferences.SingleOrDefaultAsync(x => x.ProfessionalAccountId == fixture.DoctorId);
            if (preference is null)
            {
                preference = new ProfessionalPreference
                {
                    ProfessionalAccountId = fixture.DoctorId,
                    EmailEnabled = true,
                    SmsEnabled = true,
                    OnlineEnabled = true,
                    MaxOnlineDaily = 8,
                    MaxInPersonDaily = 16,
                    AvailabilityMode = "variable",
                    UpdatedAtUtc = now,
                    RowVersion = 1,
                };
                database.ProfessionalPreferences.Add(preference);
            }
            else { preference.AvailabilityMode = "variable"; preference.RowVersion++; }
            database.ProfessionalVariableHours.Add(new ProfessionalVariableHour
            {
                ProfessionalAccountId = fixture.DoctorId,
                AvailableDate = fixture.LocalDate.ToDateTime(TimeOnly.MinValue),
                StartTime = TimeSpan.FromHours(13),
                EndTime = TimeSpan.FromHours(14),
                ModalityCode = "online",
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
                RowVersion = 1,
            });
            await database.SaveChangesAsync();
            var service = new PatientSchedulingService(database, new NullAuditWriter(), new FixedTimeProvider(fixture.UtcNow));
            var slots = await service.GetAvailableSlotsAsync(fixture.PatientId, fixture.DoctorId,
                fixture.AppointmentTypeId, "online", fixture.LocalDate, 1, CancellationToken.None);
            Assert.Contains(slots, x => x.StartsAt == new TimeOnly(13, 0));
            Assert.DoesNotContain(slots, x => x.StartsAt == new TimeOnly(10, 0));
            var availableDates = await service.GetAvailableDatesAsync(fixture.PatientId, fixture.DoctorId,
                fixture.AppointmentTypeId, "online", fixture.LocalDate, 3, CancellationToken.None);
            Assert.Equal([fixture.LocalDate], availableDates);
        }
        finally
        {
            await DeleteFixtureAsync(configuration, fixture);
        }
    }

    [Fact]
    public async Task ProfessionalSelection_UsesSpecialtiesInsteadOfLegacyLinks()
    {
        var configuration = LoadConfiguration();
        var fixture = await CreateFixtureAsync(configuration);
        try
        {
            await using (var database = CreateContext(configuration))
            {
                await database.ProfessionalWeeklyHours
                    .Where(item => item.ProfessionalAccountId == fixture.DoctorId)
                    .ExecuteDeleteAsync();
                var service = new PatientSchedulingService(database, new NullAuditWriter(), new FixedTimeProvider(fixture.UtcNow));
                var linked = await service.SearchProfessionalsAsync(1, 20, null, null,
                    fixture.AppointmentTypeId, "online", CancellationToken.None);
                Assert.Contains(linked.Items, item => item.AccountId == fixture.DoctorId);

                await database.ProfessionalSpecialties.Where(item => item.ProfessionalAccountId == fixture.DoctorId).ExecuteDeleteAsync();
            }

            await using (var verification = CreateContext(configuration))
            {
                var service = new PatientSchedulingService(verification, new NullAuditWriter(), new FixedTimeProvider(fixture.UtcNow));
                var unlinked = await service.SearchProfessionalsAsync(1, 20, null, null,
                    fixture.AppointmentTypeId, "online", CancellationToken.None);
                Assert.DoesNotContain(unlinked.Items, item => item.AccountId == fixture.DoctorId);
            }

            var attempt = await AttemptCreateAsync(configuration, fixture.PatientId,
                $"schedule-{Guid.NewGuid():N}",
                new AppointmentCreateRequest(fixture.DoctorId, fixture.AppointmentTypeId,
                    "online", fixture.LocalDate, new TimeOnly(10, 0), null),
                fixture.UtcNow,
                CancellationToken.None);
            Assert.Null(attempt.Response);
            Assert.Contains("especialidade", attempt.Error, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await DeleteFixtureAsync(configuration, fixture);
        }
    }

    [Fact]
    public async Task PsychologistFreeAppointment_IsConfirmedWithoutPaymentAndCalendarRespectsOwnership()
    {
        var configuration = LoadConfiguration();
        var fixture = await CreateFixtureAsync(configuration, free: true, professionalRole: ViverAppRoles.Psychologist);
        try
        {
            var request = new AppointmentCreateRequest(fixture.DoctorId, fixture.AppointmentTypeId,
                "online", fixture.LocalDate, new TimeOnly(10, 0), null);
            var result = await AttemptCreateAsync(configuration, fixture.PatientId,
                $"schedule-{Guid.NewGuid():N}", request, fixture.UtcNow, CancellationToken.None);
            var created = Assert.IsType<AppointmentResponse>(result.Response);
            Assert.Equal("confirmed", created.StatusCode);
            Assert.False(created.RequiresPayment);
            Assert.Equal(0, created.PriceAmount);

            await using var database = CreateContext(configuration);
            Assert.False(await database.Payments.AnyAsync(item => item.AppointmentId == created.Id));
            var calendar = new CalendarService(database);
            var patientDay = await calendar.GetAsync(fixture.PatientId, ViverAppRoles.Patient,
                "day", fixture.LocalDate, null, CancellationToken.None);
            Assert.Contains(patientDay.Items, item => item.Id == created.Id);
            var professionalYear = await calendar.GetAsync(fixture.DoctorId, ViverAppRoles.Psychologist,
                "year", fixture.LocalDate, null, CancellationToken.None);
            Assert.Contains(professionalYear.Days, item => item.Date == fixture.LocalDate && item.Count >= 1);
            var crossProfessional = await Assert.ThrowsAsync<CalendarRuleException>(() =>
                calendar.GetAsync(fixture.DoctorId, ViverAppRoles.Psychologist, "day",
                    fixture.LocalDate, fixture.PatientId, CancellationToken.None));
            Assert.Equal(403, crossProfessional.StatusCode);
            var dayPlan = new CalendarDayPlanService(database);
            var plan = await dayPlan.GetAsync(fixture.DoctorId, ViverAppRoles.Psychologist,
                fixture.LocalDate, null, CancellationToken.None);
            Assert.InRange(plan.IntervalMinutes, 5, 120);
            Assert.NotEmpty(plan.Windows);
            Assert.DoesNotContain(fixture.LocalDate, plan.UnavailableDays);
            var wrongProfessional = await Assert.ThrowsAsync<CalendarRuleException>(() =>
                dayPlan.GetAsync(fixture.DoctorId, ViverAppRoles.Psychologist,
                    fixture.LocalDate, fixture.PatientId, CancellationToken.None));
            Assert.Equal(403, wrongProfessional.StatusCode);
            var patientDenied = await Assert.ThrowsAsync<CalendarRuleException>(() =>
                dayPlan.GetAsync(fixture.PatientId, ViverAppRoles.Patient,
                    fixture.LocalDate, fixture.DoctorId, CancellationToken.None));
            Assert.Equal(403, patientDenied.StatusCode);
        }
        finally
        {
            await DeleteFixtureAsync(configuration, fixture);
        }
    }

    [Fact]
    public async Task RecurringBlock_CanBeEditedAndDoesNotOverrideVariableAvailability()
    {
        var configuration = LoadConfiguration();
        var fixture = await CreateFixtureAsync(configuration, free: true);
        await using var database = CreateContext(configuration);
        var actor = NewAccount(ViverAppRoles.Manager, "Gestor de teste de exceções",
            $"recurring-block-{Guid.NewGuid():N}@example.test", fixture.UtcNow.UtcDateTime);
        var holiday = new Holiday
        {
            HolidayDate = fixture.LocalDate.AddDays(14).ToDateTime(TimeOnly.MinValue),
            Name = $"Feriado sintético {Guid.NewGuid():N}",
            CreatedAtUtc = fixture.UtcNow.UtcDateTime,
            UpdatedAtUtc = fixture.UtcNow.UtcDateTime,
            RowVersion = 1,
        };
        try
        {
            database.Accounts.Add(actor);
            database.Holidays.Add(holiday);
            var weekly = await database.ProfessionalWeeklyHours.SingleAsync(x => x.ProfessionalAccountId == fixture.DoctorId);
            weekly.ValidUntil = holiday.HolidayDate;
            var preference = new ProfessionalPreference
            {
                ProfessionalAccountId = fixture.DoctorId,
                AvailabilityMode = "recurring",
                OnlineEnabled = true,
                MaxOnlineDaily = 8,
                MaxInPersonDaily = 16,
                UpdatedAtUtc = fixture.UtcNow.UtcDateTime,
                RowVersion = 1,
            };
            database.ProfessionalPreferences.Add(preference);
            database.ProfessionalVariableHours.Add(new ProfessionalVariableHour
            {
                ProfessionalAccountId = fixture.DoctorId,
                AvailableDate = fixture.LocalDate.ToDateTime(TimeOnly.MinValue),
                StartTime = TimeSpan.FromHours(8),
                EndTime = TimeSpan.FromHours(12),
                ModalityCode = "online",
                CreatedAtUtc = fixture.UtcNow.UtcDateTime,
                UpdatedAtUtc = fixture.UtcNow.UtcDateTime,
                RowVersion = 1,
            });
            await database.SaveChangesAsync();
            var clock = new FixedTimeProvider(fixture.UtcNow);
            var principal = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, actor.Id.ToString()),
                 new Claim(ClaimTypes.Role, ViverAppRoles.Manager)], "Test"));
            var http = new DefaultHttpContext { User = principal };
            var audit = new IdentityAuditWriter(database, new HttpContextAccessor { HttpContext = http },
                IdentitySecurityOptions.Load(configuration));
            var controller = new ProfessionalAvailabilityPlanController(database, audit, clock)
            {
                ControllerContext = new ControllerContext { HttpContext = http },
            };
            var scheduling = new PatientSchedulingService(database, new NullAuditWriter(), clock);
            var date = fixture.LocalDate;
            const string modality = "online";
            Task<IReadOnlyList<AvailableSlotResponse>> SlotsAsync() =>
                scheduling.GetAvailableSlotsAsync(fixture.PatientId, fixture.DoctorId, fixture.AppointmentTypeId, modality, date, 1, default);
            static RecurringAvailabilityExceptions Read(ActionResult<RecurringAvailabilityExceptions> result) =>
                Assert.IsType<RecurringAvailabilityExceptions>(Assert.IsType<OkObjectResult>(result.Result).Value);
            async Task<IReadOnlyList<DateOnly>> EligibleDatesAsync()
            {
                var response = await controller.RecurringExceptionCalendar(fixture.DoctorId, new(date.Year, date.Month, 1), default);
                return Assert.IsType<RecurringAvailabilityExceptionCalendar>(Assert.IsType<OkObjectResult>(response.Result).Value).EligibleDates;
            }

            Assert.Equal(new[] { date, date.AddDays(7) }, await EligibleDatesAsync());
            var invalidBatch = await controller.AddRecurringExceptions(fixture.DoctorId, new([date, date.AddDays(14)]), default);
            Assert.Equal(409, Assert.IsType<ObjectResult>(invalidBatch.Result).StatusCode);
            Assert.Empty(Read(await controller.RecurringExceptions(fixture.DoctorId, default)).Items);

            Assert.NotEmpty(await SlotsAsync());
            var request = new AppointmentCreateRequest(fixture.DoctorId, fixture.AppointmentTypeId, modality,
                date, new TimeOnly(10, 0), null);
            var booking = await AttemptCreateAsync(configuration, fixture.PatientId, $"recurring-conflict-{Guid.NewGuid():N}",
                request, fixture.UtcNow, default);
            var appointment = Assert.IsType<AppointmentResponse>(booking.Response);
            Assert.Equal(409, Assert.IsType<ObjectResult>((await controller.AddRecurringException(fixture.DoctorId, new(date, 0), default)).Result).StatusCode);
            Assert.DoesNotContain(date, await EligibleDatesAsync());
            var bookedEntity = await database.Appointments.SingleAsync(x => x.Id == appointment.Id);
            bookedEntity.StatusCode = "no_show";
            bookedEntity.NoShowRecordedAtUtc = fixture.UtcNow.UtcDateTime;
            bookedEntity.NoShowRecordedByAccountId = actor.Id;
            await database.SaveChangesAsync();
            Assert.DoesNotContain(date, await EligibleDatesAsync());
            bookedEntity.StatusCode = "completed";
            bookedEntity.CompletedAtUtc = fixture.UtcNow.UtcDateTime;
            bookedEntity.CompletedByAccountId = fixture.DoctorId;
            bookedEntity.NoShowRecordedAtUtc = null;
            bookedEntity.NoShowRecordedByAccountId = null;
            await database.SaveChangesAsync();
            Assert.Contains(date, await EligibleDatesAsync());
            bookedEntity.StatusCode = "confirmed";
            bookedEntity.CompletedAtUtc = null;
            bookedEntity.CompletedByAccountId = null;
            await database.SaveChangesAsync();
            await CancelAsync(configuration, fixture, appointment);
            Assert.Contains(date, await EligibleDatesAsync());

            var blocks = Read(await controller.AddRecurringExceptions(fixture.DoctorId, new([date, date.AddDays(7)]), default)).Items;
            Assert.Equal(new[] { date, date.AddDays(7) }, blocks.Select(item => item.Date));
            Assert.Empty(await EligibleDatesAsync());
            var first = blocks[0];
            Assert.Empty(await SlotsAsync());
            var dayPlan = await new CalendarDayPlanService(database).GetAsync(actor.Id, ViverAppRoles.Manager, date, fixture.DoctorId, default);
            Assert.Contains(date, dayPlan.UnavailableDays);
            Assert.Equal(409, Assert.IsType<ObjectResult>((await controller.AddRecurringException(fixture.DoctorId, new(date, 0), default)).Result).StatusCode);

            await controller.RemoveRecurringException(fixture.DoctorId, blocks[1].Id, blocks[1].RowVersion, default);
            var edited = Assert.Single(Read(await controller.UpdateRecurringException(fixture.DoctorId, first.Id,
                new(date.AddDays(7), first.RowVersion), default)).Items);
            Assert.Equal(date.AddDays(7), edited.Date);
            Assert.NotEmpty(await SlotsAsync());
            Assert.Empty(Read(await controller.RemoveRecurringException(fixture.DoctorId, edited.Id, edited.RowVersion, default)).Items);

            await controller.AddRecurringException(fixture.DoctorId, new(date, 0), default);
            Assert.IsType<OkObjectResult>((await controller.ChangeMode(fixture.DoctorId, new("variable", preference.RowVersion), default)).Result);
            Assert.NotEmpty(await SlotsAsync());
            var booked = await AttemptCreateAsync(configuration, fixture.PatientId, $"recurring-block-{Guid.NewGuid():N}",
                request, fixture.UtcNow, default);
            Assert.NotNull(booked.Response);
            Assert.Equal(409, Assert.IsType<ObjectResult>((await controller.ChangeMode(fixture.DoctorId,
                new("recurring", preference.RowVersion), default)).Result).StatusCode);
        }
        finally
        {
            await DeleteFixtureAsync(configuration, fixture);
            if (holiday.Id > 0) await database.Holidays.Where(x => x.Id == holiday.Id).ExecuteDeleteAsync();
            if (actor.Id > 0)
            {
                await using var cleanup = CreateContext(configuration);
                await cleanup.Accounts.Where(x => x.Id == actor.Id).ExecuteDeleteAsync();
            }
        }
    }

    [Theory]
    [InlineData("completed")]
    [InlineData("canceled")]
    [InlineData("no_show")]
    public async Task Calendar_ShowsCompletedOnlyInDay_AndOmitsCanceledAndNoShow(string status)
    {
        var configuration = LoadConfiguration();
        var fixture = await CreateFixtureAsync(configuration, free: true, professionalRole: ViverAppRoles.Psychologist);
        try
        {
            var attempt = await AttemptCreateAsync(configuration, fixture.PatientId,
                $"calendar-{Guid.NewGuid():N}",
                new AppointmentCreateRequest(fixture.DoctorId, fixture.AppointmentTypeId,
                    "online", fixture.LocalDate, new TimeOnly(10, 0), null),
                fixture.UtcNow, CancellationToken.None);
            var created = Assert.IsType<AppointmentResponse>(attempt.Response);

            await using var database = CreateContext(configuration);
            var preference = await database.ProfessionalPreferences.SingleOrDefaultAsync(x => x.ProfessionalAccountId == fixture.DoctorId);
            if (preference is null)
            {
                database.ProfessionalPreferences.Add(new ProfessionalPreference
                {
                    ProfessionalAccountId = fixture.DoctorId,
                    EmailEnabled = true,
                    SmsEnabled = true,
                    OnlineEnabled = true,
                    MaxOnlineDaily = 8,
                    MaxInPersonDaily = 16,
                    AvailabilityMode = "recurring",
                    UpdatedAtUtc = fixture.UtcNow.UtcDateTime,
                    RowVersion = 1,
                });
                await database.SaveChangesAsync();
            }
            var http = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, fixture.DoctorId.ToString()),
                     new Claim(ClaimTypes.Role, ViverAppRoles.Psychologist)], "Test")),
            };
            var audit = new IdentityAuditWriter(database, new HttpContextAccessor { HttpContext = http },
                IdentitySecurityOptions.Load(configuration));
            var availability = new ProfessionalAvailabilityPlanController(database, audit,
                new FixedTimeProvider(fixture.UtcNow))
            {
                ControllerContext = new ControllerContext { HttpContext = http },
            };
            async Task<VariableAvailabilityPlan> PlanAsync()
            {
                var response = await availability.Get(fixture.DoctorId, fixture.LocalDate,
                    fixture.LocalDate, CancellationToken.None);
                return Assert.IsType<VariableAvailabilityPlan>(Assert.IsType<OkObjectResult>(response.Result).Value);
            }
            Assert.Contains(fixture.LocalDate, (await PlanAsync()).BookedDates);
            var appointment = await database.Appointments.SingleAsync(x => x.Id == created.Id);
            appointment.StatusCode = status;
            if (status == "completed")
            {
                appointment.CompletedByAccountId = fixture.DoctorId;
                appointment.CompletedAtUtc = fixture.UtcNow.UtcDateTime;
            }
            else if (status == "no_show")
            {
                appointment.NoShowRecordedByAccountId = fixture.DoctorId;
                appointment.NoShowRecordedAtUtc = fixture.UtcNow.UtcDateTime;
            }
            else
            {
                appointment.CanceledByAccountId = fixture.PatientId;
                appointment.CanceledAtUtc = fixture.UtcNow.UtcDateTime;
                appointment.CancellationReason = "Cancelamento sintético do teste de agenda";
            }
            appointment.RowVersion++;
            await database.SaveChangesAsync();
            Assert.DoesNotContain(fixture.LocalDate, (await PlanAsync()).BookedDates);
            var calendar = new CalendarService(database);
            foreach (var view in new[] { "day", "week", "month", "year" })
            {
                foreach (var role in new[] { ViverAppRoles.Patient, ViverAppRoles.Psychologist,
                    ViverAppRoles.Manager, ViverAppRoles.Administrator })
                {
                    var actor = role == ViverAppRoles.Patient ? fixture.PatientId : fixture.DoctorId;
                    var filter = role is ViverAppRoles.Manager or ViverAppRoles.Administrator
                        ? fixture.DoctorId : (ulong?)null;
                    var result = await calendar.GetAsync(actor, role, view, fixture.LocalDate,
                        filter, CancellationToken.None);
                    if (status == "completed" && view == "day")
                        Assert.Contains(result.Items, item => item.Id == created.Id && item.StatusCode == "completed");
                    else
                        Assert.DoesNotContain(result.Items, item => item.Id == created.Id);
                    Assert.DoesNotContain(result.Days, item => item.Date == fixture.LocalDate && item.Count > 0);
                }
            }
        }
        finally
        {
            await DeleteFixtureAsync(configuration, fixture);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RescheduleUpdatesSameAppointment_PreservesStatusAndAddsHistory(bool paid)
    {
        var configuration = LoadConfiguration();
        await DeleteStaleFixturesAsync(configuration);
        var fixture = await CreateFixtureAsync(configuration);
        try
        {
            var createRequest = new AppointmentCreateRequest(
                fixture.DoctorId,
                fixture.AppointmentTypeId,
                "online",
                fixture.LocalDate,
                new TimeOnly(10, 0),
                null);
            var createdAttempt = await AttemptCreateAsync(
                configuration,
                fixture.PatientId,
                $"schedule-{Guid.NewGuid():N}",
                createRequest,
                fixture.UtcNow,
                CancellationToken.None);
            var created = Assert.IsType<AppointmentResponse>(createdAttempt.Response);
            if (paid)
            {
                await using var db = CreateContext(configuration);
                db.Payments.Add(new() { AppointmentId = created.Id, AppointmentRequiresPayment = true, ProviderReferenceAppointmentId = created.Id, ProviderCode = "pagbank", StatusCode = "paid", Amount = created.PriceAmount, CurrencyCode = "BRL", CreatedAtUtc = fixture.UtcNow.UtcDateTime, UpdatedAtUtc = fixture.UtcNow.UtcDateTime, RowVersion = 1 });
                var appointment = await db.Appointments.SingleAsync(x => x.Id == created.Id);
                appointment.StatusCode = "confirmed";
                appointment.RowVersion++;
                await db.SaveChangesAsync();
                db.ChangeTracker.Clear();
                created = await new PatientSchedulingService(db, new NullAuditWriter(), new FixedTimeProvider(fixture.UtcNow))
                    .GetAppointmentAsync(fixture.PatientId, created.Id, CancellationToken.None);
            }

            var firstRescheduled = await RescheduleAsync(
                configuration,
                fixture,
                created,
                new TimeOnly(11, 0));
            var rescheduled = await RescheduleAsync(
                configuration,
                fixture,
                firstRescheduled,
                new TimeOnly(11, 30));
            Assert.Equal(created.Id, rescheduled.Id);
            Assert.Null(rescheduled.RescheduledFromAppointmentId);
            Assert.True(created.AppointmentNumber >= 100);
            Assert.Equal(created.AppointmentNumber, rescheduled.AppointmentNumber);
            Assert.Equal(paid ? "confirmed" : "pending", rescheduled.StatusCode);
            Assert.Equal(2, rescheduled.RescheduleHistory.Count);
            Assert.Equal(created.StartsAtUtc, rescheduled.RescheduleHistory[0].PreviousStartsAtUtc);
            Assert.Equal(firstRescheduled.StartsAtUtc, rescheduled.RescheduleHistory[1].PreviousStartsAtUtc);
            Assert.Equal(rescheduled.StartsAtUtc, rescheduled.RescheduleHistory[1].NewStartsAtUtc);
            if (paid)
            {
                await using var db = CreateContext(configuration);
                var payment = await db.Payments.SingleAsync(x => x.AppointmentId == rescheduled.Id);
                Assert.Equal(created.Id, payment.ProviderReferenceAppointmentId);
                Assert.Equal("paid", payment.StatusCode);
                Assert.Equal(created.PriceAmount, payment.Amount);
            }

            var canceled = await CancelAsync(configuration, fixture, rescheduled);
            Assert.Equal("canceled", canceled.StatusCode);
            Assert.Equal("Mudança de disponibilidade", canceled.CancellationReason);

            await using var verification = CreateContext(configuration);
            var original = await verification.Appointments.AsNoTracking().SingleAsync(item => item.Id == created.Id);
            Assert.Equal("canceled", original.StatusCode);
            Assert.False(await verification.Appointments.AnyAsync(item => item.RescheduledFromAppointmentId == created.Id));
            Assert.Equal(2, await verification.AppointmentRescheduleHistories.CountAsync(item => item.AppointmentId == created.Id));
            Assert.Equal(2, await verification.AppointmentStatusHistories.CountAsync(item => item.AppointmentId == created.Id));
        }
        finally
        {
            await DeleteFixtureAsync(configuration, fixture);
        }
    }

    [Fact]
    public async Task ConcurrentRequests_ReserveTheSlotOnlyOnce_AndReplayIsIdempotent()
    {
        var configuration = LoadConfiguration();
        await DeleteStaleFixturesAsync(configuration);
        var fixture = await CreateFixtureAsync(configuration);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var request = new AppointmentCreateRequest(
                fixture.DoctorId,
                fixture.AppointmentTypeId,
                "online",
                fixture.LocalDate,
                new TimeOnly(10, 0),
                "Teste concorrente");
            var firstKey = $"schedule-{Guid.NewGuid():N}";
            var secondKey = $"schedule-{Guid.NewGuid():N}";
            var attempts = await Task.WhenAll(
                AttemptCreateAsync(configuration, fixture.PatientId, firstKey, request, fixture.UtcNow, timeout.Token),
                AttemptCreateAsync(configuration, fixture.PatientId, secondKey, request, fixture.UtcNow, timeout.Token));

            var success = Assert.Single(attempts, item => item.Response is not null);
            var rejection = Assert.Single(attempts, item => item.Error is not null);
            Assert.Contains("não está mais disponível", rejection.Error, StringComparison.OrdinalIgnoreCase);

            var replay = await AttemptCreateAsync(
                configuration,
                fixture.PatientId,
                success.Key,
                request,
                fixture.UtcNow,
                timeout.Token);
            Assert.Null(replay.Error);
            Assert.True(replay.Replayed);
            Assert.Equal(success.Response!.Id, replay.Response!.Id);
            Assert.Equal(success.Response.AppointmentNumber, replay.Response.AppointmentNumber);
            Assert.True(success.Response.AppointmentNumber >= 100);

            await using var verification = CreateContext(configuration);
            Assert.Equal(1, await verification.Appointments.CountAsync(
                item => item.PatientAccountId == fixture.PatientId
                    && item.ProfessionalAccountId == fixture.DoctorId
                    && item.StartsAtUtc == success.Response.StartsAtUtc,
                timeout.Token));
            Assert.Equal(1, await verification.AppointmentStatusHistories.CountAsync(
                item => item.AppointmentId == success.Response.Id && item.ToStatusCode == "pending",
                timeout.Token));
        }
        finally
        {
            await DeleteFixtureAsync(configuration, fixture);
        }
    }


    [Theory]
    [InlineData("doctor")]
    [InlineData("psychologist")]
    [InlineData("manager")]
    [InlineData("administrator")]
    public async Task OperationalReview_VersionsAreSeparateFromPatientReviewAndOwned(string role)
    {
        var configuration = LoadConfiguration();
        var fixture = await CreateFixtureAsync(configuration, true, role == "psychologist" ? role : ViverAppRoles.Doctor);
        ulong extraActor = 0;
        try
        {
            await using var database = CreateContext(configuration);
            var clock = new FixedTimeProvider(fixture.UtcNow);
            var scheduling = new PatientSchedulingService(database, new NullAuditWriter(), clock);
            var created = await scheduling.CreateForDoctorAsync(fixture.DoctorId, Guid.NewGuid().ToString("N"),
                new DoctorAppointmentCreateRequest(fixture.PatientId, fixture.AppointmentTypeId, "online", fixture.LocalDate, new(10, 0), null), default);
            var actor = fixture.DoctorId;
            if (role is "manager" or "administrator")
            {
                var account = NewAccount(role, "QA avaliação operacional", Guid.NewGuid().ToString("N") + "@review.example.test", fixture.UtcNow.UtcDateTime);
                database.Accounts.Add(account); await database.SaveChangesAsync(); actor = extraActor = account.Id;
            }
            var http = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier,actor.ToString()),new Claim(ClaimTypes.Role,role)], "test"))
            };
            var audit = new IdentityAuditWriter(database, new HttpContextAccessor { HttpContext = http }, IdentitySecurityOptions.Load(configuration));
            var controller = new AppointmentWorkspaceOperationsController(database, null!, audit, clock)
            { ControllerContext = new ControllerContext { HttpContext = http } };
            var blocked = await Assert.ThrowsAsync<ViverApp.Api.Features.AdministratorExperience.AdministratorRuleException>(
                () => controller.SaveReview(created.Response.Id, new(5, "Antes da conclusão", 0), default));
            Assert.Equal(409, blocked.StatusCode);
            await database.Appointments.Where(x => x.Id == created.Response.Id).ExecuteUpdateAsync(update => update.SetProperty(x => x.StatusCode, "completed").SetProperty(x => x.CompletedByAccountId, (ulong?)actor).SetProperty(x => x.CompletedAtUtc, (DateTime?)fixture.UtcNow.UtcDateTime));
            database.ChangeTracker.Clear();
            var first = await controller.SaveReview(created.Response.Id, new(3, "Primeiro feedback", 0), default);
            var second = await controller.SaveReview(created.Response.Id, new(5, "Segundo feedback", first.RowVersion), default);
            Assert.Equal(2, second.Versions.Count);
            Assert.Equal("Segundo feedback", second.Feedback);
            Assert.Equal("Primeiro feedback", second.Versions[1].Feedback);
            Assert.Equal(role, second.Versions[0].EditorRole);
            var stale = await Assert.ThrowsAsync<ViverApp.Api.Features.AdministratorExperience.AdministratorRuleException>(
                () => controller.SaveReview(created.Response.Id, new(4, "Versão desatualizada", first.RowVersion), default));
            Assert.Equal(409, stale.StatusCode);
            Assert.False(await database.AppointmentReviews.AnyAsync(x => x.AppointmentId == created.Response.Id));
            http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,fixture.PatientId.ToString()),
                new Claim(ClaimTypes.Role,"doctor")], "test"));
            var denied = await Assert.ThrowsAsync<ViverApp.Api.Features.AdministratorExperience.AdministratorRuleException>(
                () => controller.Review(created.Response.Id, default));
            Assert.Equal(404, denied.StatusCode);
        }
        finally
        {
            await DeleteFixtureAsync(configuration, fixture);
            if (extraActor != 0) { await using var database = CreateContext(configuration); await database.Accounts.Where(x => x.Id == extraActor).ExecuteDeleteAsync(); }
        }
    }

    private static async Task<Attempt> AttemptCreateAsync(
        IConfiguration configuration,
        ulong patientId,
        string key,
        AppointmentCreateRequest request,
        DateTimeOffset utcNow,
        CancellationToken cancellationToken)
    {
        await using var database = CreateContext(configuration);
        var service = new PatientSchedulingService(database, new NullAuditWriter(), new FixedTimeProvider(utcNow));
        try
        {
            var result = await service.CreateAsync(patientId, key, request, cancellationToken);
            return new Attempt(key, result.Response, result.Replayed, null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new Attempt(key, null, false, exception.Message);
        }
    }

    private static async Task<AppointmentResponse> RescheduleAsync(
        IConfiguration configuration,
        Fixture fixture,
        AppointmentResponse original,
        TimeOnly newTime)
    {
        await using var database = CreateContext(configuration);
        var service = new PatientSchedulingService(database, new NullAuditWriter(), new FixedTimeProvider(fixture.UtcNow));
        var result = await service.RescheduleAsync(
            fixture.PatientId,
            original.Id,
            $"reschedule-{Guid.NewGuid():N}",
            new AppointmentRescheduleRequest(fixture.LocalDate, newTime, "Solicitação do paciente", original.RowVersion),
            CancellationToken.None);
        return result.Response;
    }

    private static async Task<AppointmentResponse> CancelAsync(
        IConfiguration configuration,
        Fixture fixture,
        AppointmentResponse appointment)
    {
        await using var database = CreateContext(configuration);
        var service = new PatientSchedulingService(database, new NullAuditWriter(), new FixedTimeProvider(fixture.UtcNow));
        return await service.CancelAsync(
            fixture.PatientId,
            appointment.Id,
            new AppointmentCancelRequest("Mudança de disponibilidade", appointment.RowVersion),
            CancellationToken.None);
    }

    private static async Task<Fixture> CreateFixtureAsync(IConfiguration configuration, bool free = false,
        string professionalRole = ViverAppRoles.Doctor)
    {
        await using var database = CreateContext(configuration);
        var utcNow = new DateTimeOffset(2026, 9, 3, 12, 0, 0, TimeSpan.Zero);
        var localDate = new DateOnly(2026, 9, 10);
        var now = utcNow.UtcDateTime;
        var marker = Guid.NewGuid().ToString("N");
        var patient = NewAccount(ViverAppRoles.Patient, $"Paciente {marker}", $"patient-{marker}@example.test", now);
        var doctor = NewAccount(professionalRole, $"Médico {marker}", $"doctor-{marker}@example.test", now);
        database.Accounts.AddRange(patient, doctor);
        await database.SaveChangesAsync();
        doctor.ProfessionalProfile = new ProfessionalProfile
        {
            AccountId = doctor.Id,
            LicenseStateCode = "SP",
            LicenseTypeCode = professionalRole == ViverAppRoles.Psychologist ? "CRP" : "CRM",
            LicenseNumber = marker[..12],
            ProfessionalTitle = professionalRole == ViverAppRoles.Psychologist ? "Psic." : "Dra.",
            DefaultAppointmentDurationMinutes = 30,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            RowVersion = 1,
        };
        var appointmentType = new AppointmentType
        {
            Name = $"Consulta {marker}",
            Description = "Tipo de atendimento exclusivo do teste.",
            ModalityCode = "online",
            DurationMinutes = 30,
            PriceAmount = free ? 0 : 100,
            RequiresPayment = !free,
            IsActive = true,
            DisplayOrder = 0,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            RowVersion = 1,
        };
        database.AppointmentTypes.Add(appointmentType);
        database.ProfessionalWeeklyHours.Add(new ProfessionalWeeklyHour
        {
            ProfessionalAccountId = doctor.Id,
            DayOfWeek = (byte)localDate.DayOfWeek,
            StartTime = TimeSpan.FromHours(8),
            EndTime = TimeSpan.FromHours(12),
            ValidFrom = localDate.ToDateTime(TimeOnly.MinValue),
            ValidUntil = localDate.ToDateTime(TimeOnly.MinValue),
            IsActive = true,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            RowVersion = 1,
        });
        await database.SaveChangesAsync();
        database.ProfessionalServices.Add(new ProfessionalService
        {
            ProfessionalAccountId = doctor.Id,
            AppointmentTypeId = appointmentType.Id,
            IsActive = true,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            RowVersion = 1,
        });
        await database.SaveChangesAsync();
        database.ProfessionalSpecialties.Add(new ProfessionalSpecialty { ProfessionalAccountId = doctor.Id, SpecialtyId = appointmentType.SpecialtyId, IsPrimary = true });
        await database.SaveChangesAsync();
        return new Fixture(patient.Id, doctor.Id, appointmentType.Id, localDate, utcNow);
    }

    private static Account NewAccount(string role, string name, string email, DateTime now) => new()
    {
        RoleCode = role,
        StatusCode = "active",
        FullName = name,
        Email = email,
        NormalizedEmail = email.ToUpperInvariant(),
        EmailVerified = true,
        PhoneVerified = false,
        SecurityStamp = RandomNumberGenerator.GetBytes(32),
        FailedLoginCount = 0,
        CreatedAtUtc = now,
        UpdatedAtUtc = now,
        RowVersion = 1,
    };

    private static async Task DeleteFixtureAsync(IConfiguration configuration, Fixture fixture)
    {
        await using var database = CreateContext(configuration);
        var appointmentIds = await database.Appointments
            .Where(item => item.PatientAccountId == fixture.PatientId || item.ProfessionalAccountId == fixture.DoctorId)
            .Select(item => item.Id)
            .ToArrayAsync();
        await database.IdempotencyRecords.Where(item => item.ScopeCode.EndsWith($":{fixture.PatientId}"))
            .ExecuteDeleteAsync();
        await database.Appointments.Where(item => appointmentIds.Contains(item.Id)).ExecuteUpdateAsync(update => update.SetProperty(item => item.CurrentPaymentId, (ulong?)null));
        await database.Payments.Where(item => appointmentIds.Contains(item.AppointmentId)).ExecuteDeleteAsync();
        await database.AppointmentStatusHistories.Where(item => appointmentIds.Contains(item.AppointmentId))
            .ExecuteDeleteAsync();
        await database.AppointmentServiceItems.Where(item => appointmentIds.Contains(item.AppointmentId))
            .ExecuteDeleteAsync();
        await database.Appointments
            .Where(item => appointmentIds.Contains(item.Id) && item.RescheduledFromAppointmentId != null)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.RescheduledFromAppointmentId, (ulong?)null));
        await database.Appointments.Where(item => appointmentIds.Contains(item.Id)).ExecuteDeleteAsync();
        await database.ProfessionalWeeklyHours.Where(item => item.ProfessionalAccountId == fixture.DoctorId).ExecuteDeleteAsync();
        await database.ProfessionalProfiles.Where(item => item.AccountId == fixture.DoctorId).ExecuteDeleteAsync();
        await database.AppointmentTypes.Where(item => item.Id == fixture.AppointmentTypeId).ExecuteDeleteAsync();
        await database.Accounts.Where(item => item.Id == fixture.PatientId || item.Id == fixture.DoctorId).ExecuteDeleteAsync();
    }

    private static async Task DeleteStaleFixturesAsync(IConfiguration configuration)
    {
        await using var database = CreateContext(configuration);
        var accountIds = await database.Accounts
            .Where(item => item.Email != null
                && (item.Email.StartsWith("patient-") || item.Email.StartsWith("doctor-"))
                && item.Email.EndsWith("@example.test")
                && (item.FullName.StartsWith("Paciente ") || item.FullName.StartsWith("Médico ")))
            .Select(item => item.Id)
            .ToArrayAsync();
        if (accountIds.Length == 0)
        {
            return;
        }

        var appointmentIds = await database.Appointments
            .Where(item => accountIds.Contains(item.PatientAccountId) || accountIds.Contains(item.ProfessionalAccountId))
            .Select(item => item.Id)
            .ToArrayAsync();
        var scopes = accountIds
            .SelectMany(id => new[] { $"appointment.create:{id}", $"appointment.move:{id}" })
            .ToArray();
        await database.IdempotencyRecords
            .Where(item => scopes.Contains(item.ScopeCode))
            .ExecuteDeleteAsync();
        await database.AppointmentStatusHistories.Where(item => appointmentIds.Contains(item.AppointmentId))
            .ExecuteDeleteAsync();
        await database.AppointmentServiceItems.Where(item => appointmentIds.Contains(item.AppointmentId))
            .ExecuteDeleteAsync();
        await database.Appointments
            .Where(item => appointmentIds.Contains(item.Id) && item.RescheduledFromAppointmentId != null)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.RescheduledFromAppointmentId, (ulong?)null));
        await database.Appointments.Where(item => appointmentIds.Contains(item.Id)).ExecuteDeleteAsync();
        await database.ProfessionalWeeklyHours.Where(item => accountIds.Contains(item.ProfessionalAccountId)).ExecuteDeleteAsync();
        await database.ProfessionalProfiles.Where(item => accountIds.Contains(item.AccountId)).ExecuteDeleteAsync();
        await database.AppointmentTypes
            .Where(item => item.Description == "Tipo de atendimento exclusivo do teste.")
            .ExecuteDeleteAsync();
        await database.Accounts.Where(item => accountIds.Contains(item.Id)).ExecuteDeleteAsync();
    }

    private static IConfiguration LoadConfiguration() => new ConfigurationBuilder()
        .AddUserSecrets(typeof(PatientSchedulingConcurrencyTests).Assembly, optional: false)
        .Build();

    private static ViverAppDbContext CreateContext(IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("LocalConnection")
            ?? throw new InvalidOperationException("LocalConnection não configurada para os testes.");
        var builder = new MySqlConnectionStringBuilder(connectionString);
        if (!string.Equals(builder.Database, "viverappweb", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("O teste recusou um database diferente de viverappweb.");
        }

        return new ViverAppDbContext(new DbContextOptionsBuilder<ViverAppDbContext>()
            .UseMySQL(builder.ConnectionString)
            .Options);
    }

    private sealed record Fixture(
        ulong PatientId,
        ulong DoctorId,
        uint AppointmentTypeId,
        DateOnly LocalDate,
        DateTimeOffset UtcNow);

    private sealed record Attempt(string Key, AppointmentResponse? Response, bool Replayed, string? Error);

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class NullAuditWriter : IPatientSchedulingAuditWriter
    {
        public Task WriteAsync(
            string eventCode,
            ulong actorAccountId,
            ulong appointmentId,
            IReadOnlyDictionary<string, string>? safeData,
            CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
