using System;
using System.Collections.Generic;

namespace ViverApp.Api.Infrastructure.Persistence.Generated.Entities;

public partial class Payment
{
    public ulong Id { get; set; }

    public ulong AppointmentId { get; set; }

    public bool? AppointmentRequiresPayment { get; set; }

    public ulong? SupersedesPaymentId { get; set; }

    public string ProviderCode { get; set; } = null!;

    public string StatusCode { get; set; } = null!;

    public decimal Amount { get; set; }

    public string CurrencyCode { get; set; } = null!;

    public Guid IdempotencyKey { get; set; }

    public string? ProviderCheckoutId { get; set; }

    public string? CheckoutUrl { get; set; }

    public DateTime? CheckoutExpiresAtUtc { get; set; }

    public string? ProviderTransactionId { get; set; }

    public string? ProviderStatusCode { get; set; }

    public DateTime? ProviderEventAtUtc { get; set; }

    public DateTime? LastReconciledAtUtc { get; set; }

    public DateTime? NextReconciliationAtUtc { get; set; }

    public ushort ReconciliationAttemptCount { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    public DateTime? PaidAtUtc { get; set; }

    public DateTime? CanceledAtUtc { get; set; }

    public decimal? RefundAmount { get; set; }

    public DateTime? RefundedAtUtc { get; set; }

    public string? ReversalReason { get; set; }

    public DateTime? ReversalRequestedAtUtc { get; set; }

    public ulong? ReversedByAccountId { get; set; }

    public ulong? ActiveAppointmentId { get; set; }

    public ulong RowVersion { get; set; }

    public string? MethodCode { get; set; }

    public ulong? ProviderReferenceAppointmentId { get; set; }

    public ulong? ConfirmedByAccountId { get; set; }

    public string? CardLastFour { get; set; }

    public string? AuthorizationReference { get; set; }

    public bool IsSupplemental { get; set; }

    public string? SupplementalServices { get; set; }

    public decimal? SupplementalBaseAmount { get; set; }

    public string? SupplementalDiscountKindCode { get; set; }

    public decimal SupplementalDiscountValue { get; set; }

    public decimal SupplementalDiscountAmount { get; set; }

    public string? SupplementalSurchargeKindCode { get; set; }

    public decimal SupplementalSurchargeValue { get; set; }

    public decimal SupplementalSurchargeAmount { get; set; }

    public virtual Appointment? Appointment { get; set; }

    public virtual Appointment? Appointment1 { get; set; }

    public virtual Appointment AppointmentNavigation { get; set; } = null!;

    public virtual ICollection<AppointmentServiceItem> AppointmentServiceItems { get; set; } = new List<AppointmentServiceItem>();

    public virtual ICollection<CashMovement> CashMovements { get; set; } = new List<CashMovement>();

    public virtual Account? ConfirmedByAccount { get; set; }

    public virtual Payment? InverseSupersedesPayment { get; set; }

    public virtual ICollection<PaymentEvent> PaymentEvents { get; set; } = new List<PaymentEvent>();

    public virtual PaymentReversal? PaymentReversal { get; set; }

    public virtual Appointment? ProviderReferenceAppointment { get; set; }

    public virtual Account? ReversedByAccount { get; set; }

    public virtual Payment? SupersedesPayment { get; set; }
}
