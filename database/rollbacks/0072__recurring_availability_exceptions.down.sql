DELETE FROM professional_availability_exceptions WHERE recurring_only = 1;

ALTER TABLE professional_availability_exceptions
    DROP CHECK ck_professional_recurring_exception,
    DROP COLUMN recurring_only;
