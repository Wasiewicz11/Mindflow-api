START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126141542_AddAiAgent') THEN
    ALTER TABLE user_ai_settings ADD agent_enabled boolean NOT NULL DEFAULT FALSE;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126141542_AddAiAgent') THEN
    CREATE TABLE ai_agent_runs (
        id uuid NOT NULL,
        user_id uuid NOT NULL,
        created_at timestamp with time zone NOT NULL,
        status character varying(16) NOT NULL,
        input_kind character varying(16) NOT NULL,
        command character varying(5000) NOT NULL,
        summary character varying(2000) NOT NULL,
        provider character varying(20) NOT NULL,
        model character varying(100) NOT NULL,
        plan_json jsonb NOT NULL,
        results_json jsonb,
        applied_at timestamp with time zone,
        undone_at timestamp with time zone,
        previous_run_id uuid,
        CONSTRAINT pk_ai_agent_runs PRIMARY KEY (id),
        CONSTRAINT fk_ai_agent_runs_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126141542_AddAiAgent') THEN
    CREATE INDEX ix_ai_agent_runs_user_id_created_at ON ai_agent_runs (user_id, created_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261126141542_AddAiAgent') THEN
    INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
    VALUES ('20261126141542_AddAiAgent', '10.0.6');
    END IF;
END $EF$;
COMMIT;

