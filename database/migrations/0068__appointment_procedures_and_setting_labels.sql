-- MySQL 8.0.41 / viverappweb. O índice continua reservando uma única cobrança principal ativa.
SET NAMES utf8mb4;
ALTER TABLE payments
    ADD COLUMN is_supplemental TINYINT(1) NOT NULL DEFAULT 0,
    MODIFY COLUMN active_appointment_id BIGINT UNSIGNED GENERATED ALWAYS AS (
        CASE WHEN is_supplemental = 0 AND status_code IN ('pending', 'authorized', 'paid', 'reversal_pending')
            THEN appointment_id ELSE NULL END
    ) STORED,
    ADD CONSTRAINT ck_payments_supplemental CHECK (
        is_supplemental = 0 OR (is_supplemental = 1 AND provider_code = 'internal'
            AND supersedes_payment_id IS NULL AND status_code IN ('paid', 'reversed'))
    ),
    ADD KEY ix_payments_appointment_supplemental (appointment_id, is_supplemental, status_code);

START TRANSACTION;
UPDATE application_settings AS settings
JOIN (
    SELECT 'web.maintenance_mode' AS setting_key, 'Modo de manutenção' AS description
    UNION ALL SELECT 'web.desktop_sidebar_enabled', 'Exibir menu lateral no desktop'
    UNION ALL SELECT 'appointments.allow_clinic_payment', 'Permitir pagamento na clínica'
    UNION ALL SELECT 'appointments.online_calls_enabled', 'Habilitar chamadas online'
    UNION ALL SELECT 'appointments.booking_horizon_days', 'Antecedência máxima do agendamento (dias)'
    UNION ALL SELECT 'appointments.minimum_lead_minutes', 'Antecedência mínima do agendamento (minutos)'
    UNION ALL SELECT 'appointments.allow_elapsed_same_day_booking', 'Permitir agendamento em horário que já passou no mesmo dia'
    UNION ALL SELECT 'appointments.cancellation_cutoff_hours', 'Prazo mínimo para cancelamento (horas)'
    UNION ALL SELECT 'appointments.reschedule_cutoff_hours', 'Prazo mínimo para reagendamento (horas)'
    UNION ALL SELECT 'appointments.slot_interval_minutes', 'Intervalo dos horários oferecidos para agendamento (minutos)'
    UNION ALL SELECT 'appointments.patient_daily_limit', 'Limite diário de atendimentos por paciente'
    UNION ALL SELECT 'appointments.default_consultation_minutes', 'Duração padrão de consultas (minutos)'
    UNION ALL SELECT 'appointments.default_examination_minutes', 'Duração padrão de exames (minutos)'
    UNION ALL SELECT 'appointments.default_surgery_minutes', 'Duração padrão de cirurgias (minutos)'
    UNION ALL SELECT 'appointments.default_procedure_minutes', 'Duração padrão de procedimentos (minutos)'
    UNION ALL SELECT 'appointments.default_specialty_id', 'Especialidade inicial no agendamento'
    UNION ALL SELECT 'manager.appointment_types_enabled', 'Permitir ao Gestor editar tipos e preços de atendimento'
    UNION ALL SELECT 'manager.professional_schedules_enabled', 'Permitir ao Gestor administrar horários dos profissionais'
    UNION ALL SELECT 'manager.professional_services_enabled', 'Permitir ao Gestor vincular serviços dos profissionais'
    UNION ALL SELECT 'manager.point_discounts_enabled', 'Permitir ao Gestor conceder descontos pontuais'
    UNION ALL SELECT 'appointments.point_discount_max_percent', 'Desconto pontual máximo após o Premium (%)'
    UNION ALL SELECT 'appointments.surcharge_max_percent', 'Acréscimo pontual máximo após o Premium (%)'
    UNION ALL SELECT 'appointments.allow_single_service_duration', 'Permitir editar a duração de um único serviço em novos agendamentos pela equipe'
    UNION ALL SELECT 'professional.patient_scheduling_enabled', 'Permitir a médicos e psicólogos agendar para pacientes'
    UNION ALL SELECT 'premium.manager_can_manage', 'Permitir ao Gestor ativar e desfazer o Premium'
    UNION ALL SELECT 'manager.medical_records_write_enabled', 'Permitir ao Gestor escrever no prontuário'
    UNION ALL SELECT 'cash.manager_can_reopen', 'Permitir ao Gestor reabrir o caixa de hoje'
    UNION ALL SELECT 'cash.manager_can_view_cumulative_totals', 'Permitir ao Gestor visualizar os totais gerais do caixa'
    UNION ALL SELECT 'patients.allow_registration_without_cpf', 'Permitir cadastro de paciente sem CPF'
    UNION ALL SELECT 'appointments.allow_pending_no_show', 'Marcar não comparecimento em atendimento aguardando pagamento'
    UNION ALL SELECT 'users.admin_registration_email_enabled', 'Enviar e-mail de acesso ao cadastrar usuário pelo Admin'
    UNION ALL SELECT 'appointments.interval_minutes', 'Intervalo da grade diária (minutos)'
    UNION ALL SELECT 'communications.email_enabled', 'Habilitar comunicações por e-mail'
    UNION ALL SELECT 'communications.sms_enabled', 'Habilitar comunicações por SMS'
    UNION ALL SELECT 'premium.manager_can_decide', 'Permitir ao Gestor decidir solicitações de Premium'
    UNION ALL SELECT 'appointments.arrival_notifications_enabled', 'Habilitar notificações de chegada'
    UNION ALL SELECT 'appointments.arrival_popup_enabled', 'Exibir aviso na tela ao registrar chegada'
    UNION ALL SELECT 'appointments.arrival_sound_enabled', 'Reproduzir som ao registrar chegada'
    UNION ALL SELECT 'appointments.arrival_sound_volume', 'Volume do aviso de chegada (%)'
    UNION ALL SELECT 'appointments.arrival_sound_key', 'Som do aviso de chegada'
    UNION ALL SELECT 'appointments.arrival_notification_retention_days', 'Retenção das notificações de chegada (dias)'
    UNION ALL SELECT 'appointments.arrival_mark_read_on_open', 'Marcar notificações de chegada como lidas ao abrir'
) AS labels ON labels.setting_key = settings.setting_key
SET settings.description = labels.description
WHERE settings.is_secret = 0 AND NOT (BINARY settings.description <=> BINARY labels.description);

INSERT INTO application_settings (setting_key, value_json, description, is_secret, updated_at_utc, row_version)
VALUES ('manager.appointment_procedures_enabled', 'true', 'Permitir ao Gestor adicionar procedimentos a atendimentos existentes', 0, UTC_TIMESTAMP(6), 1);
COMMIT;