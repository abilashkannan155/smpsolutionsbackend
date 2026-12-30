-- Persistent refresh-session storage for hashed refresh tokens, rotation and revocation.
-- The API enforces atomic rotation, replay detection and Origin validation.
CREATE TABLE IF NOT EXISTS auth_sessions (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id uuid NOT NULL REFERENCES admin_users(id) ON DELETE CASCADE,
    family_id uuid NOT NULL,
    refresh_token_hash char(64) NOT NULL UNIQUE,
    created_at timestamptz NOT NULL DEFAULT now(),
    expires_at timestamptz NOT NULL,
    revoked_at timestamptz NULL,
    replaced_by_session_id uuid NULL REFERENCES auth_sessions(id) ON DELETE SET NULL,
    revoke_reason varchar(80) NULL,
    created_ip varchar(45) NULL,
    user_agent varchar(512) NULL,
    CONSTRAINT ck_auth_sessions_expiry CHECK (expires_at > created_at),
    CONSTRAINT ck_auth_sessions_revocation CHECK (
        (revoked_at IS NULL AND revoke_reason IS NULL)
        OR (revoked_at IS NOT NULL)
    ),
    CONSTRAINT ck_auth_sessions_replacement CHECK (
        replaced_by_session_id IS NULL OR replaced_by_session_id <> id
    )
);
CREATE INDEX IF NOT EXISTS ix_auth_sessions_user_active
    ON auth_sessions(user_id, expires_at)
    WHERE revoked_at IS NULL;
CREATE INDEX IF NOT EXISTS ix_auth_sessions_family
    ON auth_sessions(family_id);
CREATE INDEX IF NOT EXISTS ix_auth_sessions_expiry
    ON auth_sessions(expires_at);
