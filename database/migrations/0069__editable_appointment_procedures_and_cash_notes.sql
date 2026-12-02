-- MySQL 8.0.41 / viverappweb. Preserva os recebimentos e o extrato append-only.
SET NAMES utf8mb4;

ALTER TABLE appointment_service_items
    ADD COLUMN is_added_after_booking TINYINT(1) NOT NULL DEFAULT 0,
    ADD CONSTRAINT ck_appointment_service_items_origin CHECK (is_added_after_booking IN (0, 1));

ALTER TABLE payments
    ADD COLUMN supplemental_services VARCHAR(2500) NULL,
    ADD CONSTRAINT ck_payments_supplemental_services CHECK (supplemental_services IS NULL OR is_supplemental = 1);

-- Recupera a origem dos procedimentos incluídos pela primeira versão da Fase 37.
CREATE TEMPORARY TABLE phase37_procedure_origin (
    item_id BIGINT UNSIGNED NOT NULL,
    payment_id BIGINT UNSIGNED NOT NULL,
    PRIMARY KEY (item_id, payment_id),
    KEY (payment_id)
);

INSERT IGNORE INTO phase37_procedure_origin (item_id, payment_id)
SELECT item.id,
       CASE WHEN JSON_UNQUOTE(JSON_EXTRACT(event.data_json, '$.supplementalPaymentId')) REGEXP '^[0-9]{1,20}$'
            THEN CAST(JSON_UNQUOTE(JSON_EXTRACT(event.data_json, '$.supplementalPaymentId')) AS UNSIGNED)
            ELSE 0 END
FROM audit_events AS event
JOIN appointment_service_items AS item
  ON event.entity_id = CAST(item.appointment_id AS CHAR CHARACTER SET ascii)
 AND FIND_IN_SET(CAST(item.appointment_type_id AS CHAR), JSON_UNQUOTE(JSON_EXTRACT(event.data_json, '$.serviceIds'))) > 0
WHERE event.entity_type = 'appointment'
  AND event.event_code = 'appointment.procedures.added'
  AND item.ordinal > 1;

START TRANSACTION;
UPDATE appointment_service_items AS item
JOIN phase37_procedure_origin AS origin ON origin.item_id = item.id
SET item.is_added_after_booking = 1;

SET @phase37_previous_group_concat_max_len = @@session.group_concat_max_len;
SET SESSION group_concat_max_len = 12000;
UPDATE payments AS payment
JOIN (
    SELECT origin.payment_id, item.appointment_id,
           GROUP_CONCAT(item.name_snapshot ORDER BY item.ordinal SEPARATOR ' · ') AS service_names
    FROM phase37_procedure_origin AS origin
    JOIN appointment_service_items AS item ON item.id = origin.item_id
    WHERE origin.payment_id > 0
    GROUP BY origin.payment_id, item.appointment_id
) AS snapshot ON snapshot.payment_id = payment.id AND snapshot.appointment_id = payment.appointment_id
SET payment.supplemental_services = snapshot.service_names
WHERE payment.is_supplemental = 1 AND payment.supplemental_services IS NULL;
SET SESSION group_concat_max_len = @phase37_previous_group_concat_max_len;
COMMIT;

DROP TEMPORARY TABLE phase37_procedure_origin;