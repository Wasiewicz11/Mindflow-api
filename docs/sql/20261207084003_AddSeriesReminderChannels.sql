START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261207084003_AddSeriesReminderChannels') THEN
    ALTER TABLE task_recurrences ADD reminder_channels integer NOT NULL DEFAULT 15;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261207084003_AddSeriesReminderChannels') THEN
    ALTER TABLE task_recurrences ADD reminder_time time without time zone;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261207084003_AddSeriesReminderChannels') THEN
    INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
    VALUES ('20261207084003_AddSeriesReminderChannels', '10.0.6');
    END IF;
END $EF$;
COMMIT;

