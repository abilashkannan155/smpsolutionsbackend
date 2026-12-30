-- Password version marker allows JWT validation to reject tokens issued before a password change.
ALTER TABLE admin_users
    ADD COLUMN IF NOT EXISTS password_changed_at timestamptz NULL;
