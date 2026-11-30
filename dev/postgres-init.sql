-- Runs once when the local database volume is created (docker-entrypoint-initdb.d).
-- Dev-only passwords. Production creates the same roles in deploy/azure.
CREATE EXTENSION IF NOT EXISTS vector;
CREATE EXTENSION IF NOT EXISTS pg_trgm;
CREATE EXTENSION IF NOT EXISTS unaccent;

-- The role the API and worker use. Not the table owner and no BYPASSRLS, so row-level
-- security always applies to it.
CREATE ROLE baytreel_app LOGIN PASSWORD 'baytreel_app_dev' NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS;
GRANT CONNECT ON DATABASE baytreel TO baytreel_app;
