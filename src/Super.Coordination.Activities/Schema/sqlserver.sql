-- Table of M.Super.Coordination.Activities for Run Once and the other step activities on SQL Server.
-- Run it as an administrator in the database that the connection strings name. Running it again is safe.
IF SCHEMA_ID(N'super') IS NULL EXEC (N'CREATE SCHEMA super AUTHORIZATION dbo;');

IF OBJECT_ID(N'super.coordination', N'U') IS NULL
    CREATE TABLE super.coordination
    (
        resource_key varchar(100) COLLATE Latin1_General_100_BIN2 NOT NULL CONSTRAINT pk_coordination PRIMARY KEY,
        owner varchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
        done bit NOT NULL,
        expires_at datetime2(3) NOT NULL, -- UTC
        outputs nvarchar(max) NULL
    );

-- The jobs need these four permissions and nothing else. Add the database user of the robots to the role:
--   ALTER ROLE super_coordination ADD MEMBER [robots];
IF DATABASE_PRINCIPAL_ID(N'super_coordination') IS NULL CREATE ROLE super_coordination AUTHORIZATION dbo;
GRANT SELECT, INSERT, UPDATE, DELETE ON OBJECT::super.coordination TO super_coordination;

-- Cleanup. Expired rows have no effect and only take up space. Schedule this part, for example once a day.
-- It leaves out rows that a job uses. With READ_COMMITTED_SNAPSHOT, as in Azure SQL Database, that needs both hints.
WHILE 1 = 1
BEGIN
    DELETE TOP (1000) FROM super.coordination WITH (READPAST, READCOMMITTEDLOCK)
    WHERE expires_at < SYSUTCDATETIME();
    IF @@ROWCOUNT < 1000 BREAK;
END;
