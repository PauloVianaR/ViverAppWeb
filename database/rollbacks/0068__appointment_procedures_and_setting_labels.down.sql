-- A reversão estrutural é segura somente antes do primeiro pagamento complementar.
-- Se houver histórico financeiro, corrija por migration posterior.
CREATE TEMPORARY TABLE phase_37_rollback_guard (allowed INT NOT NULL CHECK (allowed = 1));
INSERT INTO phase_37_rollback_guard
SELECT IF(EXISTS (SELECT 1 FROM payments WHERE is_supplemental = 1), 0, 1);
DROP TEMPORARY TABLE phase_37_rollback_guard;

ALTER TABLE payments
    DROP CHECK ck_payments_supplemental,
    DROP INDEX ix_payments_appointment_supplemental,
    MODIFY COLUMN active_appointment_id BIGINT UNSIGNED GENERATED ALWAYS AS (
        CASE WHEN status_code IN ('pending', 'authorized', 'paid', 'reversal_pending')
            THEN appointment_id ELSE NULL END
    ) STORED,
    DROP COLUMN is_supplemental;
DELETE FROM application_settings WHERE setting_key = 'manager.appointment_procedures_enabled';
-- Preserva os rótulos corrigidos de configurações.