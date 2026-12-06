START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261206183313_AddCustomRemindersAndEmailSettings') THEN
    CREATE TABLE email_settings (
        user_id uuid NOT NULL,
        host character varying(255) NOT NULL,
        port integer NOT NULL,
        use_ssl boolean NOT NULL,
        username character varying(255),
        password_encrypted text,
        from_address character varying(320) NOT NULL,
        recipient character varying(320),
        updated_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_email_settings PRIMARY KEY (user_id),
        CONSTRAINT fk_email_settings_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261206183313_AddCustomRemindersAndEmailSettings') THEN
    CREATE TABLE task_reminders (
        id uuid NOT NULL,
        task_id uuid NOT NULL,
        user_id uuid NOT NULL,
        remind_at timestamp with time zone NOT NULL,
        channels integer NOT NULL,
        sent_at timestamp with time zone,
        created_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_task_reminders PRIMARY KEY (id),
        CONSTRAINT fk_task_reminders_tasks_task_id FOREIGN KEY (task_id) REFERENCES tasks (id) ON DELETE CASCADE,
        CONSTRAINT fk_task_reminders_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261206183313_AddCustomRemindersAndEmailSettings') THEN
    CREATE INDEX ix_task_reminders_remind_at ON task_reminders (remind_at) WHERE sent_at IS NULL;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261206183313_AddCustomRemindersAndEmailSettings') THEN
    CREATE INDEX ix_task_reminders_task_id ON task_reminders (task_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261206183313_AddCustomRemindersAndEmailSettings') THEN
    CREATE INDEX ix_task_reminders_user_id ON task_reminders (user_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261206183313_AddCustomRemindersAndEmailSettings') THEN
    INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
    VALUES ('20261206183313_AddCustomRemindersAndEmailSettings', '10.0.6');
    END IF;
END $EF$;
COMMIT;

