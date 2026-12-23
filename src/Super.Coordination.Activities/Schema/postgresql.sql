-- Table of M.Super.Coordination.Activities for all activities on PostgreSQL.
-- Run it as an administrator in the database that the connection strings name. Running it again is safe.
CREATE SCHEMA IF NOT EXISTS super;

CREATE TABLE IF NOT EXISTS super.coordination
(
    resource_key varchar(100) PRIMARY KEY,
    owner varchar(32) NOT NULL,
    done boolean NOT NULL,
    expires_at timestamptz NOT NULL,
    outputs text
);

-- The jobs need these permissions and nothing else. Add the login of the robots to the role:
--   GRANT super_coordination TO robots;
DO $$
BEGIN
    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'super_coordination') THEN
        CREATE ROLE super_coordination NOLOGIN;
    END IF;
END
$$;
GRANT USAGE ON SCHEMA super TO super_coordination;
GRANT SELECT, INSERT, UPDATE, DELETE ON super.coordination TO super_coordination;

-- Cleanup. Expired rows have no effect and only take up space. Schedule this part, for example once a day.
DELETE FROM super.coordination WHERE expires_at < clock_timestamp();
