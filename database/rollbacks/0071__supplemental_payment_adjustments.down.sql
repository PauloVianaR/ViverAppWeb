ALTER TABLE appointment_service_items
    DROP CHECK ck_appointment_service_items_supplemental_adjustments,
    DROP COLUMN supplemental_net_base_amount,
    DROP COLUMN supplemental_discount_amount,
    DROP COLUMN supplemental_surcharge_amount;

ALTER TABLE payments
    DROP CHECK ck_payments_supplemental_adjustments,
    DROP COLUMN supplemental_base_amount,
    DROP COLUMN supplemental_discount_kind_code,
    DROP COLUMN supplemental_discount_value,
    DROP COLUMN supplemental_discount_amount,
    DROP COLUMN supplemental_surcharge_kind_code,
    DROP COLUMN supplemental_surcharge_value,
    DROP COLUMN supplemental_surcharge_amount;
