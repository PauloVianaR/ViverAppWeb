-- Preserva a identificação de itens acrescentados e a observação financeira quando já houver uso.
CREATE TEMPORARY TABLE phase37_edit_rollback_guard (allowed INT NOT NULL CHECK (allowed = 1));
INSERT INTO phase37_edit_rollback_guard
SELECT IF(EXISTS (SELECT 1 FROM appointment_service_items WHERE is_added_after_booking = 1)
    OR EXISTS (SELECT 1 FROM payments WHERE supplemental_services IS NOT NULL), 0, 1);
DROP TEMPORARY TABLE phase37_edit_rollback_guard;

ALTER TABLE payments DROP CHECK ck_payments_supplemental_services, DROP COLUMN supplemental_services;
ALTER TABLE appointment_service_items DROP CHECK ck_appointment_service_items_origin, DROP COLUMN is_added_after_booking;