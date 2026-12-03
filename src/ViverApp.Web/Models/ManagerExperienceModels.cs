using System.Text.Json.Serialization;

namespace ViverApp.Web;

public sealed record ManagerHomeData(ManagerProfileData Profile, ManagerHomeCounters Counters, ManagerHomeSources Sources, IReadOnlyList<ManagerAppointment> Today);
public sealed record ManagerHomeCounters(int Today, int Doctors, int Paid, int PendingPayment, int Online, int InPerson);
public sealed record ManagerHomeSources(IReadOnlyList<ulong> Today, IReadOnlyList<string> Doctors, IReadOnlyList<ulong> Paid,
    IReadOnlyList<ulong> PendingPayment, IReadOnlyList<ulong> Online, IReadOnlyList<ulong> InPerson);
public sealed record ManagerProfileData(ulong AccountId, string FullName, string? Email, string? Phone, string? TaxId,
    bool EmailVerified, bool PhoneVerified, bool EmailEnabled, bool SmsEnabled, ulong AccountRowVersion, ulong PreferenceRowVersion);
public sealed record ManagerDoctor(ulong AccountId, string FullName, string LicenseLabel);
public sealed record ManagerProfessionalWeeklyHour(ulong Id, byte DayOfWeek, TimeSpan StartTime, TimeSpan EndTime,
    DateOnly? ValidFrom, DateOnly? ValidUntil, bool IsActive, ulong RowVersion, string ModalityCode);
public sealed record ManagerCapabilities(bool AppointmentTypesEnabled, bool DoctorSchedulesEnabled, bool ProfessionalServicesEnabled,
    bool PremiumManagementEnabled, bool MedicalRecordWriteEnabled, bool CashReopeningEnabled,
    bool CashCumulativeTotalsEnabled, bool PointDiscountsEnabled = true, decimal PointDiscountMaxPercent = 30, bool AppointmentProceduresEnabled = true);
public sealed record ManagerService(uint Id, string Name, string? Description, string CategoryCode, string ModalityCode, ushort DurationMinutes, decimal BasePrice, bool RequiresPayment, uint SpecialtyId = 0);
public sealed record ManagerAppointmentCreate(
    [property: JsonPropertyName("patientAccountId")] ulong PatientAccountId,
    [property: JsonPropertyName("professionalAccountId")] ulong ProfessionalAccountId,
    [property: JsonPropertyName("appointmentTypeId")] uint AppointmentTypeId,
    [property: JsonPropertyName("modalityCode")] string ModalityCode,
    [property: JsonPropertyName("localDate")] DateOnly LocalDate,
    [property: JsonPropertyName("localStartsAt")] TimeOnly LocalStartsAt,
    [property: JsonPropertyName("patientNotes")] string? PatientNotes,
    IReadOnlyList<uint>? AdditionalAppointmentTypeIds = null,
    string? PointDiscountKindCode = null, decimal? PointDiscountValue = null,
    int? DurationMinutes = null, string BillingFormCode = "private", uint? SpecialtyId = null, bool PayLater = false,
    string? SurchargeKindCode = null, decimal? SurchargeValue = null);
public sealed record ManagerReportMetadata(bool Exists, string? StatusCode, uint VersionCount, DateTime? PublishedAtUtc);
public sealed record ManagerPaymentMetadata(ulong? Id, string StatusCode, string? MethodCode, DateTime? PaidAtUtc,
    string? CardLastFour, string? AuthorizationReference, ulong RowVersion);
public sealed record ManagerProcedurePayment(ulong Id, ulong RowVersion, string? Services, decimal Amount);
public sealed record ManagerProcedureFinancialGroup(ulong PaymentId, IReadOnlyList<string> Services, decimal BaseAmount,
    decimal NetBaseAmount, decimal DiscountAmount, decimal SurchargeAmount, decimal Total);
public sealed record ManagerAppointment(ulong Id, ulong AppointmentNumber, ulong PatientAccountId, string PatientName, string? PatientPhone,
    ulong ProfessionalAccountId, string DoctorName, uint AppointmentTypeId, string Service, string CategoryCode, string StatusCode,
    string ModalityCode, DateTime StartsAtUtc, DateTime EndsAtUtc, decimal PriceAmount, decimal BasePriceAmount, decimal DiscountPercent, bool RequiresPayment,
    string PaymentLocation, string? PatientNotes, string? CancellationReason, ulong? RescheduledFromAppointmentId,
    ulong? RescheduledToAppointmentId, byte? Rating, string? ReviewComment, ManagerPaymentMetadata Payment,
    ManagerReportMetadata Report, int AttachmentCount, DateTime? ArrivedAtUtc, DateOnly? ArrivalBusinessDate,
    uint? ArrivalQueueNumber, IReadOnlyList<WebAppointmentRescheduleHistory> RescheduleHistory,
    bool CanRegisterArrival, bool CanCancelArrival, bool CanCancel, bool CanReschedule, bool CanComplete,
    bool CanReopen, bool CanCancelPayment, bool CanConfirmPayment, ulong RowVersion)
{
    public IReadOnlyList<WebAppointmentService> Services { get; init; } = [];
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
public sealed record ManagerAgendaData(ManagerAgendaCounters Counters, ManagerAgendaSources Sources, WebPage<ManagerAppointment> Page);
public sealed record ManagerPatientAddress(string? PostalCode, string? Street, string? Number, string? Complement, string? District, string? City, string? StateCode);
public sealed record ManagerPatient(ulong AccountId, string FullName, string? PreferredName, string? TaxId, string? Email,
    string? Phone, bool EmailVerified, bool PhoneVerified, DateOnly? BirthDate, ManagerPatientAddress? Address,
    string StatusCode, bool PortalAccessEnabled, bool IsPremium, string PremiumStatus, ulong? PremiumRequestId,
    ulong? PremiumMembershipId, ulong? PremiumMembershipRowVersion, Guid? PremiumProofDocumentId, string? PremiumProofName, decimal PremiumDiscountPercent,
    int AppointmentCount, DateTime? LastAppointmentAtUtc, DateTime? NextAppointmentAtUtc, ulong RowVersion,
    string? AdministrativeNotes = null);
public sealed record ManagerPatientCounters(int Total, int Premium, int Active, int Blocked, int PremiumPending);
public sealed record ManagerPatientSources(IReadOnlyList<string> Total, IReadOnlyList<string> Premium,
    IReadOnlyList<string> Active, IReadOnlyList<string> Blocked, IReadOnlyList<string> PremiumPending);
public sealed record ManagerPatientsData(ManagerPatientCounters Counters, ManagerPatientSources Sources, WebPage<ManagerPatient> Page);
public sealed record ManagerPremiumRequest(ulong Id, ulong PatientAccountId, string PatientName, string PlanName,
    decimal DiscountPercent, string StatusCode, Guid? ProofDocumentId, string? ProofName, uint? ProofSizeBytes,
    string? ReviewNotes, string? RejectionReason, DateTime CreatedAtUtc, DateTime? ReviewedAtUtc, ulong RowVersion);
public sealed record ManagerPayment(ulong Id, ulong AppointmentId, string StatusCode, decimal Amount, string MethodCode,
    DateTime PaidAtUtc, string? CardLastFour, string? AuthorizationReference, ulong RowVersion);

public static class ManagerLabels
{
    public static string Status(string code) => PatientLabels.Status(code);
    public static string Category(string code) => PatientLabels.Category(code);
    public static string Modality(string code) => code == "online" ? "Online" : "Presencial";
    public static string Money(decimal value) => PatientLabels.Money(value);
    public static string Method(string? code) => code switch { "credit_card" => "Cartão de crédito", "debit_card" => "Cartão de débito", "pix" => "Pix", "cash" => "Dinheiro", "mixed" => "Pagamento misto (detalhes no caixa)", "pagbank_online" => "PagBank online", _ => "Não informado" };
}
