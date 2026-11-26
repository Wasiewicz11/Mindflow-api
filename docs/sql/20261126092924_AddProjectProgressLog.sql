START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126092924_AddProjectProgressLog') THEN
    ALTER TABLE projects ADD status character varying(16);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126092924_AddProjectProgressLog') THEN
    CREATE TABLE progress_entries (
        id uuid NOT NULL,
        project_id uuid,
        task_id uuid,
        kind character varying(16) NOT NULL,
        content character varying(10000) NOT NULL,
        status character varying(16),
        user_id uuid NOT NULL,
        created_at timestamp with time zone NOT NULL,
        updated_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_progress_entries PRIMARY KEY (id),
        CONSTRAINT ck_progress_entries_project_or_task CHECK ((project_id IS NULL) <> (task_id IS NULL)),
        CONSTRAINT fk_progress_entries_projects_project_id FOREIGN KEY (project_id) REFERENCES projects (id) ON DELETE CASCADE,
        CONSTRAINT fk_progress_entries_tasks_task_id FOREIGN KEY (task_id) REFERENCES tasks (id) ON DELETE CASCADE,
        CONSTRAINT fk_progress_entries_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126092924_AddProjectProgressLog') THEN
    CREATE INDEX ix_progress_entries_project_id ON progress_entries (project_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126092924_AddProjectProgressLog') THEN
    CREATE INDEX ix_progress_entries_task_id ON progress_entries (task_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126092924_AddProjectProgressLog') THEN
    CREATE INDEX ix_progress_entries_user_id ON progress_entries (user_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126092924_AddProjectProgressLog') THEN
    INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
    VALUES ('20261126092924_AddProjectProgressLog', '10.0.6');
    END IF;
END $EF$;
COMMIT;

