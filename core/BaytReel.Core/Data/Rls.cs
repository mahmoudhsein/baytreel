namespace BaytReel.Core.Data;

/// <summary>
/// SQL for row-level security, used by migrations. Every tenant table gets a policy for the app
/// role on <c>app.agency_id</c> (set per command by <see cref="Tenancy.TenantCommandInterceptor"/>)
/// and a policy that lets the platform role see all rows. Neither role owns the tables or has
/// BYPASSRLS, so the policies always apply; with no tenant set the app role sees no rows.
/// Migrations call these, so never change what an existing method generates: add a new one.
/// </summary>
public static class Rls
{
    /// <summary>Schema-level setup: the tenant function and schema usage for both roles. Run once per schema.</summary>
    public static string SchemaSetup(string schema) => $"""
        GRANT USAGE ON SCHEMA {schema} TO {DatabaseSetup.AppRole}, {DatabaseSetup.PlatformRole};
        CREATE OR REPLACE FUNCTION {schema}.current_agency_id() RETURNS uuid
            LANGUAGE sql STABLE PARALLEL SAFE
            AS $$ SELECT NULLIF(current_setting('app.agency_id', true), '')::uuid $$;
        GRANT EXECUTE ON FUNCTION {schema}.current_agency_id() TO {DatabaseSetup.AppRole}, {DatabaseSetup.PlatformRole};
        """;

    /// <summary>
    /// A tenant table: the app role may use rows of the current agency only (<paramref name="appPrivileges"/>
    /// limits what it may do with them); the platform role may use every row.
    /// </summary>
    public static string TenantTable(string schema, string table, string appPrivileges = "SELECT, INSERT, UPDATE, DELETE", string tenantColumn = "agency_id") => $"""
        ALTER TABLE {schema}.{table} ENABLE ROW LEVEL SECURITY;
        CREATE POLICY tenant_isolation ON {schema}.{table} TO {DatabaseSetup.AppRole}
            USING ({tenantColumn} = {schema}.current_agency_id())
            WITH CHECK ({tenantColumn} = {schema}.current_agency_id());
        CREATE POLICY platform_all ON {schema}.{table} TO {DatabaseSetup.PlatformRole} USING (true) WITH CHECK (true);
        GRANT {appPrivileges} ON {schema}.{table} TO {DatabaseSetup.AppRole};
        GRANT SELECT, INSERT, UPDATE, DELETE ON {schema}.{table} TO {DatabaseSetup.PlatformRole};
        """;

    /// <summary>A table only platform code may touch (no app role access at all).</summary>
    public static string PlatformTable(string schema, string table) => $"""
        ALTER TABLE {schema}.{table} ENABLE ROW LEVEL SECURITY;
        CREATE POLICY platform_all ON {schema}.{table} TO {DatabaseSetup.PlatformRole} USING (true) WITH CHECK (true);
        GRANT SELECT, INSERT, UPDATE, DELETE ON {schema}.{table} TO {DatabaseSetup.PlatformRole};
        """;
}
