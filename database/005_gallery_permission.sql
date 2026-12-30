-- Grant gallery administration to the existing administrator roles without changing other assignments.
INSERT INTO role_permissions (role, permission)
SELECT roles.role, 'manage_gallery'
FROM (VALUES ('super_admin'), ('admin')) AS roles(role)
WHERE NOT EXISTS (
    SELECT 1 FROM role_permissions existing
    WHERE existing.role = roles.role AND existing.permission = 'manage_gallery'
);
