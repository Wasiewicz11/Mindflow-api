START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261207085837_AddGmailConnections') THEN
    CREATE TABLE gmail_connections (
        user_id uuid NOT NULL,
        email character varying(320) NOT NULL,
        refresh_token_encrypted text NOT NULL,
        connected_at timestamp with time zone NOT NULL,
        updated_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_gmail_connections PRIMARY KEY (user_id),
        CONSTRAINT fk_gmail_connections_users_user_id FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261207085837_AddGmailConnections') THEN
    INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
    VALUES ('20261207085837_AddGmailConnections', '10.0.6');
    END IF;
END $EF$;
COMMIT;

