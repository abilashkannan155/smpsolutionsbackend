-- Persistent role-to-permission assignments. Existing role defaults are seeded by the API bootstrap.
CREATE TABLE IF NOT EXISTS role_permissions (
 role varchar(40) NOT NULL CHECK (role IN ('super_admin','admin','content_editor')),
 permission varchar(100) NOT NULL,
 PRIMARY KEY (role, permission)
);
CREATE INDEX IF NOT EXISTS ix_role_permissions_permission ON role_permissions(permission);
