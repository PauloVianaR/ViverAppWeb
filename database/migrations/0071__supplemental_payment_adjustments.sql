-- Cada cobrança complementar guarda os ajustes aplicados exclusivamente aos novos serviços.
ALTER TABLE payments
    ADD COLUMN supplemental_base_amount DECIMAL(13,2) NULL,
    ADD COLUMN supplemental_discount_kind_code VARCHAR(10) CHARACTER SET ascii COLLATE ascii_bin NULL,
    ADD COLUMN supplemental_discount_value DECIMAL(13,2) NOT NULL DEFAULT 0,
    ADD COLUMN supplemental_discount_amount DECIMAL(13,2) NOT NULL DEFAULT 0,
    ADD COLUMN supplemental_surcharge_kind_code VARCHAR(10) CHARACTER SET ascii COLLATE ascii_bin NULL,
    ADD COLUMN supplemental_surcharge_value DECIMAL(13,2) NOT NULL DEFAULT 0,
    ADD COLUMN supplemental_surcharge_amount DECIMAL(13,2) NOT NULL DEFAULT 0,
    ADD CONSTRAINT ck_payments_supplemental_adjustments CHECK (
        (supplemental_base_amount IS NULL AND supplemental_discount_kind_code IS NULL
            AND supplemental_discount_value = 0 AND supplemental_discount_amount = 0
            AND supplemental_surcharge_kind_code IS NULL AND supplemental_surcharge_value = 0
            AND supplemental_surcharge_amount = 0)
        OR (is_supplemental = 1 AND supplemental_base_amount IS NOT NULL
            AND supplemental_base_amount > 0
            AND ((supplemental_discount_kind_code IS NULL AND supplemental_discount_value = 0 AND supplemental_discount_amount = 0)
                OR (supplemental_discount_kind_code IS NOT NULL AND supplemental_discount_kind_code IN ('amount','percent')
                    AND supplemental_discount_value > 0 AND supplemental_discount_amount > 0))
            AND supplemental_discount_amount < supplemental_base_amount
            AND ((supplemental_surcharge_kind_code IS NULL AND supplemental_surcharge_value = 0 AND supplemental_surcharge_amount = 0)
                OR (supplemental_surcharge_kind_code IS NOT NULL AND supplemental_surcharge_kind_code IN ('amount','percent')
                    AND supplemental_surcharge_value > 0 AND supplemental_surcharge_amount > 0))
            AND amount = supplemental_base_amount - supplemental_discount_amount + supplemental_surcharge_amount)
    );

-- Rateio exato em centavos para preservar ajustes dos serviços mantidos após estorno ou edição.
ALTER TABLE appointment_service_items
    ADD COLUMN supplemental_net_base_amount DECIMAL(13,2) NULL,
    ADD COLUMN supplemental_discount_amount DECIMAL(13,2) NOT NULL DEFAULT 0,
    ADD COLUMN supplemental_surcharge_amount DECIMAL(13,2) NOT NULL DEFAULT 0,
    ADD CONSTRAINT ck_appointment_service_items_supplemental_adjustments CHECK (
        (supplemental_net_base_amount IS NULL AND supplemental_discount_amount = 0 AND supplemental_surcharge_amount = 0)
        OR (supplemental_payment_id IS NOT NULL AND supplemental_net_base_amount IS NOT NULL
            AND supplemental_net_base_amount >= 0 AND supplemental_discount_amount BETWEEN 0 AND supplemental_net_base_amount
            AND supplemental_surcharge_amount >= 0)
    );
