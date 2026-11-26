START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126121731_AddProjectStatusTemplates') THEN
    CREATE TABLE project_status_templates (
        id uuid NOT NULL,
        user_id uuid NOT NULL,
        name character varying(40) NOT NULL,
        is_default boolean NOT NULL,
        created_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_project_status_templates PRIMARY KEY (id),
        CONSTRAINT fk_project_status_templates_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126121731_AddProjectStatusTemplates') THEN
    CREATE TABLE project_status_options (
        id uuid NOT NULL,
        template_id uuid NOT NULL,
        name character varying(40) NOT NULL,
        color character varying(7) NOT NULL,
        sort_order integer NOT NULL,
        CONSTRAINT pk_project_status_options PRIMARY KEY (id),
        CONSTRAINT fk_project_status_options_project_status_templates_template_id FOREIGN KEY (template_id) REFERENCES project_status_templates (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126121731_AddProjectStatusTemplates') THEN
    CREATE INDEX ix_project_status_options_template_id_sort_order ON project_status_options (template_id, sort_order);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126121731_AddProjectStatusTemplates') THEN
    CREATE UNIQUE INDEX ix_project_status_templates_user_id_default ON project_status_templates (user_id) WHERE is_default;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126121731_AddProjectStatusTemplates') THEN
    CREATE INDEX ix_project_status_templates_user_id_name ON project_status_templates (user_id, name);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126121731_AddProjectStatusTemplates') THEN
    ALTER TABLE projects ADD status_template_id uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126121731_AddProjectStatusTemplates') THEN
    ALTER TABLE projects ADD status_id uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126121731_AddProjectStatusTemplates') THEN
    ALTER TABLE progress_entries ADD status_name character varying(40);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126121731_AddProjectStatusTemplates') THEN
    ALTER TABLE progress_entries ADD status_color character varying(7);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126121731_AddProjectStatusTemplates') THEN
    INSERT INTO project_status_templates (id, user_id, name, is_default, created_at)
    SELECT gen_random_uuid(), u.id, 'Domyślny', TRUE, now()
    FROM users u;

    INSERT INTO project_status_options (id, template_id, name, color, sort_order)
    SELECT gen_random_uuid(), t.id, m.name, m.color, m.sort_order
    FROM project_status_templates t
    CROSS JOIN (VALUES ('Active', 'W toku', '#3b82f6', 0), ('OnHold', 'Wstrzymany', '#f59e0b', 1), ('Done', 'Zakończony', '#22c55e', 2)) AS m (status, name, color, sort_order)
    WHERE t.is_default;

    UPDATE projects p
    SET status_template_id = t.id
    FROM project_status_templates t
    WHERE t.user_id = p.user_id AND t.is_default;

    UPDATE projects p
    SET status_id = o.id
    FROM project_status_options o, (VALUES ('Active', 'W toku', '#3b82f6', 0), ('OnHold', 'Wstrzymany', '#f59e0b', 1), ('Done', 'Zakończony', '#22c55e', 2)) AS m (status, name, color, sort_order)
    WHERE p.status = m.status AND o.template_id = p.status_template_id AND o.name = m.name;

    UPDATE progress_entries e
    SET status_name = m.name, status_color = m.color
    FROM (VALUES ('Active', 'W toku', '#3b82f6', 0), ('OnHold', 'Wstrzymany', '#f59e0b', 1), ('Done', 'Zakończony', '#22c55e', 2)) AS m (status, name, color, sort_order)
    WHERE e.status = m.status;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126121731_AddProjectStatusTemplates') THEN
    ALTER TABLE projects ALTER COLUMN status_template_id SET NOT NULL;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126121731_AddProjectStatusTemplates') THEN
    CREATE INDEX ix_projects_status_id ON projects (status_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126121731_AddProjectStatusTemplates') THEN
    CREATE INDEX ix_projects_status_template_id ON projects (status_template_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126121731_AddProjectStatusTemplates') THEN
    ALTER TABLE projects ADD CONSTRAINT fk_projects_project_status_options_status_id FOREIGN KEY (status_id) REFERENCES project_status_options (id) ON DELETE SET NULL;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126121731_AddProjectStatusTemplates') THEN
    ALTER TABLE projects ADD CONSTRAINT fk_projects_project_status_templates_status_template_id FOREIGN KEY (status_template_id) REFERENCES project_status_templates (id) ON DELETE RESTRICT;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126121731_AddProjectStatusTemplates') THEN
    ALTER TABLE projects DROP COLUMN status;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126121731_AddProjectStatusTemplates') THEN
    ALTER TABLE progress_entries DROP COLUMN status;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126121731_AddProjectStatusTemplates') THEN
    INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
    VALUES ('20261126121731_AddProjectStatusTemplates', '10.0.6');
    END IF;
END $EF$;
COMMIT;

