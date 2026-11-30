DELETE FROM application_settings WHERE setting_key IN ('appointments.surcharge_max_percent', 'appointments.allow_single_service_duration');
ALTER TABLE appointments DROP CHECK ck_appointments_surcharge,
    DROP COLUMN surcharge_kind_code, DROP COLUMN surcharge_value, DROP COLUMN surcharge_amount;
