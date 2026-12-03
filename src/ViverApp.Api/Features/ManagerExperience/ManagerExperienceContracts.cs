using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using ViverApp.Api.Features.PatientScheduling;

namespace ViverApp.Api.Features.ManagerExperience;

public sealed record ManagerHomeResponse(ManagerProfileResponse Profile, ManagerHomeCounters Counters,
    ManagerHomeSources Sources, IReadOnlyList<ManagerAppointmentResponse> Today);
public sealed record ManagerHomeCounters(int Today, int Doctors, int Paid, int PendingPayment, int Online, int InPerson);
public sealed record ManagerHomeSources(IReadOnlyList<ulong> Today, IReadOnlyList<string> Doctors,
    IReadOnlyList<ulong> Paid, IReadOnlyList<ulong> PendingPayment, IReadOnlyList<ulong> Online,
    IReadOnlyList<ulong> InPerson);
public sealed record ManagerProfileResponse(ulong AccountId, string FullName, string? Email, string? Phone, string? TaxId,
    bool EmailVerified, bool PhoneVerified, bool EmailEnabled, bool SmsEnabled, ulong AccountRowVersion, ulong PreferenceRowVersion);
public sealed record ManagerDoctorOption(ulong AccountId, string FullName, string LicenseLabel);
public sealed record ManagerCapabilitiesResponse(bool AppointmentTypesEnabled, bool DoctorSchedulesEnabled, bool ProfessionalServicesEnabled,
    bool PremiumManagementEnabled, bool MedicalRecordWriteEnabled, bool CashReopeningEnabled,
    bool CashCumulativeTotalsEnabled, bool PointDiscountsEnabled, decimal PointDiscountMaxPercent, bool AppointmentProceduresEnabled = true);
public sealed record ManagerServiceOption(uint Id, string Name, string? Description, string CategoryCode, string ModalityCode,
    ushort DurationMinutes, decimal BasePrice, bool RequiresPayment, uint SpecialtyId = 0);
public sealed record ManagerReportMetadata(bool Exists, string? StatusCode, uint VersionCount, DateTime? PublishedAtUtc);
public sealed record ManagerPaymentMetadata(ulong? Id, string StatusCode, string? MethodCode, DateTime? PaidAtUtc,
    string? CardLastFour, string? AuthorizationReference, ulong RowVersion);
public sealed record ManagerProcedurePayment(ulong Id, ulong RowVersion, string? Services, decimal Amount);
public sealed record ManagerProcedureFinancialGroup(ulong PaymentId, IReadOnlyList<string> Services, decimal BaseAmount,
    decimal NetBaseAmount, decimal DiscountAmount, decimal SurchargeAmount, decimal Total);
public sealed record ManagerAppointmentResponse(ulong Id, ulong AppointmentNumber, ulong PatientAccountId, string PatientName, string? PatientPhone,
    ulong ProfessionalAccountId, string DoctorName, uint AppointmentTypeId, string Service, string CategoryCode, string StatusCode,
    string ModalityCode, DateTime StartsAtUtc, DateTime EndsAtUtc, decimal PriceAmount, decimal BasePriceAmount, decimal DiscountPercent, bool RequiresPayment,
    string PaymentLocation, string? PatientNotes, string? CancellationReason, ulong? RescheduledFromAppointmentId,
    ulong? RescheduledToAppointmentId, byte? Rating, string? ReviewComment, ManagerPaymentMetadata Payment,
    ManagerReportMetadata Report, int AttachmentCount, DateTime? ArrivedAtUtc, DateOnly? ArrivalBusinessDate,
    uint? ArrivalQueueNumber, IReadOnlyList<AppointmentRescheduleHistoryResponse> RescheduleHistory,
    bool CanRegisterArrival, bool CanCancelArrival, bool CanCancel, bool CanReschedule, bool CanComplete,
    bool CanReopen, bool CanCancelPayment, bool CanConfirmPayment, ulong RowVersion)
{
    public IReadOnlyList<AppointmentServiceResponse> Services { get; init; } = [];
    public IReadOnlyList<ManagerProcedurePayment> ProcedurePayments { get; init; } = [];
    public IReadOnlyList<ManagerProcedureFinancialGroup> ProcedureFinancialGroups { get; init; } = [];
    public string? PointDiscountKindCode { get; init; }
    public decimal? PointDiscountValue { get; init; }
    public decimal PointDiscountAmount { get; init; }
    public string? SurchargeKindCode { get; init; }
    public decimal? SurchargeValue { get; init; }
    public decimal SurchargeAmount { get; init; }
    public bool PaymentDeferred { get; init; }
    public bool CanMarkNoShow { get; init; }
    public bool PendingPayment { get; init; }
}
public sealed record ManagerAgendaCounters(int Total, int Online, int InPerson, int Rescheduled, int Paid, int PendingPayment);
public sealed record ManagerAgendaSources(IReadOnlyList<ulong> Total, IReadOnlyList<ulong> Online,
    IReadOnlyList<ulong> InPerson, IReadOnlyList<ulong> Rescheduled, IReadOnlyList<ulong> Paid,
    IReadOnlyList<ulong> PendingPayment);
public sealed record ManagerAgendaResponse(ManagerAgendaCounters Counters, ManagerAgendaSources Sources,
    SchedulingPage<ManagerAppointmentResponse> Page);
public sealed record ManagerPatientAddressResponse(string? PostalCode, string? Street, string? Number, string? Complement,
    string? District, string? City, string? StateCode);
public sealed record ManagerPatientResponse(ulong AccountId, string FullName, string? PreferredName, string? TaxId, string? Email,
    string? Phone, bool EmailVerified, bool PhoneVerified, DateOnly? BirthDate, ManagerPatientAddressResponse? Address,
    string StatusCode, bool PortalAccessEnabled, bool IsPremium, string PremiumStatus, ulong? PremiumRequestId,
    ulong? PremiumMembershipId, ulong? PremiumMembershipRowVersion, Guid? PremiumProofDocumentId, string? PremiumProofName, decimal PremiumDiscountPercent,
    int AppointmentCount, DateTime? LastAppointmentAtUtc, DateTime? NextAppointmentAtUtc, ulong RowVersion,
    string? AdministrativeNotes = null);
public sealed record ManagerPatientCounters(int Total, int Premium, int Active, int Blocked, int PremiumPending);
public sealed record ManagerPatientSources(IReadOnlyList<string> Total, IReadOnlyList<string> Premium,
    IReadOnlyList<string> Active, IReadOnlyList<string> Blocked, IReadOnlyList<string> PremiumPending);
public sealed record ManagerPatientsResponse(ManagerPatientCounters Counters, ManagerPatientSources Sources,
    SchedulingPage<ManagerPatientResponse> Page);
public sealed record ManagerPremiumRequestResponse(ulong Id, ulong PatientAccountId, string PatientName, string PlanName,
    decimal DiscountPercent, string StatusCode, Guid? ProofDocumentId, string? ProofName, uint? ProofSizeBytes,
    string? ReviewNotes, string? RejectionReason, DateTime CreatedAtUtc, DateTime? ReviewedAtUtc, ulong RowVersion);
public sealed record ManagerPaymentResponse(ulong Id, ulong AppointmentId, string StatusCode, decimal Amount,
    string MethodCode, DateTime PaidAtUtc, string? CardLastFour, string? AuthorizationReference, ulong RowVersion)
{
    public IReadOnlyList<ManagerPaymentAllocationRequest> Allocations { get; init; } = [];
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ManagerProfileUpdateRequest([param: Required, StringLength(200, MinimumLength = 3)] string FullName,
    bool EmailEnabled, bool SmsEnabled, [param: Range(1, long.MaxValue)] ulong AccountRowVersion,
    [param: Range(1, long.MaxValue)] ulong PreferenceRowVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ManagerPatientCreateRequest(
    [param: Required, StringLength(200, MinimumLength = 3)] string FullName,
    [param: StringLength(120)] string? PreferredName,
    [param: RegularExpression("^[0-9]{11}$")] string? TaxId,
    DateOnly BirthDate,
    [param: EmailAddress, StringLength(254)] string? Email,
    [param: StringLength(20)] string? PhoneE164,
    ManagerPatientAddressRequest? Address,
    bool SendOnboarding,
    [param: StringLength(2000)] string? AdministrativeNotes = null) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(FullName) || FullName.Trim().Length is < 3 or > 200)
            yield return new ValidationResult("O nome deve ter entre 3 e 200 caracteres.", [nameof(FullName)]);
        if (!string.IsNullOrWhiteSpace(Email) && !new EmailAddressAttribute().IsValid(Email))
            yield return new ValidationResult("O e-mail é inválido.", [nameof(Email)]);
        if (SendOnboarding && string.IsNullOrWhiteSpace(Email) && string.IsNullOrWhiteSpace(PhoneE164))
            yield return new ValidationResult("Informe e-mail ou telefone para enviar o onboarding.", [nameof(Email), nameof(PhoneE164)]);
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ManagerPatientUpdateRequest([param: Required, StringLength(200, MinimumLength = 3)] string FullName,
    [param: StringLength(120)] string? PreferredName,
    [param: RegularExpression("^[0-9]{11}$")] string? TaxId,
    [param: EmailAddress, StringLength(254)] string? Email,
    [param: StringLength(20)] string? PhoneE164,
    DateOnly? BirthDate, ManagerPatientAddressRequest? Address,
    [param: Range(1, long.MaxValue)] ulong RowVersion,
    [param: StringLength(2000)] string? AdministrativeNotes = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ManagerPatientAddressRequest(
    [param: RegularExpression("^[0-9]{8}$")] string? PostalCode,
    [param: StringLength(200, MinimumLength = 2)] string? Street,
    [param: StringLength(20, MinimumLength = 1)] string? Number,
    [param: StringLength(100)] string? Complement,
    [param: StringLength(100, MinimumLength = 2)] string? District,
    [param: StringLength(100, MinimumLength = 2)] string? City,
    [param: RegularExpression("^[A-Za-z]{2}$")] string? StateCode);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ManagerAppointmentCreateRequest([param: Range(1, long.MaxValue)] ulong PatientAccountId,
    [param: Range(1, long.MaxValue)] ulong ProfessionalAccountId, [param: Range(1, int.MaxValue)] uint AppointmentTypeId,
    [param: Required, RegularExpression("^(in_person|online)$")] string ModalityCode, DateOnly LocalDate,
    TimeOnly LocalStartsAt, [param: StringLength(1000)] string? PatientNotes,
    IReadOnlyList<uint>? AdditionalAppointmentTypeIds = null,
    string? PointDiscountKindCode = null, decimal? PointDiscountValue = null,
    [param: Range(2, 720)] int? DurationMinutes = null,
    [param: RegularExpression("^(private|insurance)$")] string BillingFormCode = "private",
    [param: Range(1, int.MaxValue)] uint? SpecialtyId = null,
    bool PayLater = false,
    [param: RegularExpression("^(percent|amount)$")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SurchargeKindCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? SurchargeValue = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ManagerPremiumDecisionRequest(bool Approve, [param: StringLength(1000)] string? Notes,
    [param: StringLength(1000)] string? RejectionReason, [param: Range(1, long.MaxValue)] ulong RowVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ManagerPremiumCancelRequest([param: Required, StringLength(1000, MinimumLength = 5)] string Reason,
    [param: Range(1, long.MaxValue)] ulong RowVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ManagerPaymentConfirmRequest([param: Required, RegularExpression("^(credit_card|debit_card|pix|cash)$")] string MethodCode,
    DateTime PaidAtUtc, [param: RegularExpression("^[0-9]{4}$")] string? CardLastFour,
    [param: StringLength(100), RegularExpression("^[A-Za-z0-9][A-Za-z0-9 ._/-]{0,99}$")]
    string? AuthorizationReference, [param: Range(1, long.MaxValue)] ulong AppointmentRowVersion,
    IReadOnlyList<ManagerPaymentAllocationRequest>? Allocations = null) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (MethodCode is not ("credit_card" or "debit_card" or "pix" or "cash"))
            yield return new ValidationResult("A forma de pagamento é inválida.", [nameof(MethodCode)]);
        if (CardLastFour is not null && (CardLastFour.Length != 4 || CardLastFour.Any(x => !char.IsAsciiDigit(x))))
            yield return new ValidationResult("Informe exatamente os quatro últimos dígitos.", [nameof(CardLastFour)]);
        if (AppointmentRowVersion == 0)
            yield return new ValidationResult("A versão do atendimento é obrigatória.", [nameof(AppointmentRowVersion)]);
    }
}

public sealed record ManagerPaymentAllocationRequest(
    [param: Required, RegularExpression("^(credit_card|debit_card|pix|cash)$")] string MethodCode,
    [param: Range(typeof(decimal), "0.01", "99999999",
        ParseLimitsInInvariantCulture = true, ConvertValueInInvariantCulture = true)] decimal Amount,
    [param: RegularExpression("^[0-9]{4}$")] string? CardLastFour,
    [param: StringLength(100)] string? AuthorizationReference);
