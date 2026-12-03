START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261203140230_AddNoteSpace') THEN
    ALTER TABLE notes ADD space_id uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261203140230_AddNoteSpace') THEN
    CREATE INDEX ix_notes_space_id ON notes (space_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261203140230_AddNoteSpace') THEN
    ALTER TABLE notes ADD CONSTRAINT fk_notes_spaces_space_id FOREIGN KEY (space_id) REFERENCES spaces (id) ON DELETE SET NULL;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261203140230_AddNoteSpace') THEN
    INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
    VALUES ('20261203140230_AddNoteSpace', '10.0.6');
    END IF;
END $EF$;
COMMIT;

