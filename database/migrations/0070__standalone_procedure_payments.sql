-- A cobrança principal continua vinculada a um atendimento com cobrança.
-- Recebimentos de procedimentos independem da cobrança base e preservam o histórico após o estorno.
ALTER TABLE payments
    DROP FOREIGN KEY fk_payments_chargeable_appointment,
    DROP CHECK ck_payments_chargeable_appointment,
    MODIFY COLUMN appointment_requires_payment TINYINT(1) NULL,
    ADD CONSTRAINT ck_payments_chargeable_appointment CHECK (
        (appointment_requires_payment IS NOT NULL AND appointment_requires_payment = 1)
        OR (appointment_requires_payment IS NULL AND is_supplemental = 1)
    );

ALTER TABLE payments
    ADD CONSTRAINT fk_payments_chargeable_appointment
        FOREIGN KEY (appointment_id, appointment_requires_payment)
        REFERENCES appointments (id, requires_payment) ON DELETE RESTRICT;

ALTER TABLE appointment_service_items
    ADD COLUMN supplemental_payment_id BIGINT UNSIGNED NULL,
    ADD KEY ix_appointment_service_items_supplemental (supplemental_payment_id),
    ADD CONSTRAINT ck_appointment_service_items_supplemental CHECK (
        supplemental_payment_id IS NULL OR (is_added_after_booking = 1 AND requires_payment = 1)
    ),
    ADD CONSTRAINT fk_appointment_service_items_supplemental
        FOREIGN KEY (supplemental_payment_id) REFERENCES payments (id) ON DELETE RESTRICT;
