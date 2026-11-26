START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126093254_AddTaskSoftDelete') THEN
    DROP INDEX ix_tasks_user_id_external_source_external_id;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126093254_AddTaskSoftDelete') THEN
    ALTER TABLE tasks ADD deleted_at timestamp with time zone;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126093254_AddTaskSoftDelete') THEN
    CREATE INDEX ix_tasks_user_id_deleted_at ON tasks (user_id, deleted_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126093254_AddTaskSoftDelete') THEN
    CREATE UNIQUE INDEX ix_tasks_user_id_external_source_external_id ON tasks (user_id, external_source, external_id) WHERE external_source IS NOT NULL AND deleted_at IS NULL;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126093254_AddTaskSoftDelete') THEN
    INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
    VALUES ('20261126093254_AddTaskSoftDelete', '10.0.6');
    END IF;
END $EF$;
COMMIT;

