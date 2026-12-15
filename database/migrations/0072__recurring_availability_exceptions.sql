ALTER TABLE professional_availability_exceptions
    ADD COLUMN recurring_only TINYINT(1) NOT NULL DEFAULT 0,
    ADD CONSTRAINT ck_professional_recurring_exception CHECK (
        recurring_only = 0 OR (recurring_only = 1 AND is_available = 0 AND modality_code = 'both')
    );
