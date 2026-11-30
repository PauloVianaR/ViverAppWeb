ALTER TABLE appointments
    ADD COLUMN surcharge_kind_code VARCHAR(10) CHARACTER SET ascii COLLATE ascii_bin NULL,
    ADD COLUMN surcharge_value DECIMAL(13,2) NOT NULL DEFAULT 0,
    ADD COLUMN surcharge_amount DECIMAL(13,2) NOT NULL DEFAULT 0,
    ADD CONSTRAINT ck_appointments_surcharge CHECK (
        (surcharge_kind_code IS NULL AND surcharge_value = 0 AND surcharge_amount = 0)
        OR (surcharge_kind_code IS NOT NULL AND surcharge_kind_code IN ('percent', 'amount')
            AND surcharge_value > 0 AND surcharge_amount > 0)
    );

INSERT INTO application_settings (setting_key, value_json, description, is_secret, updated_at_utc, row_version)
VALUES ('appointments.surcharge_max_percent', '30', 'Limite de acréscimo (% do valor após o desconto Premium).', 0, UTC_TIMESTAMP(6), 1),
       ('appointments.allow_single_service_duration', 'false', 'Permitir duração personalizada para um único serviço em novos agendamentos feitos pela equipe.', 0, UTC_TIMESTAMP(6), 1);
