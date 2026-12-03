using BaytReel.Core.Data;
using BaytReel.Core.Storage;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Core.Features.Admin;

/// <summary>
/// Deletes everything an agency owns: every row with its <c>agency_id</c> in every module's schema,
/// children before parents, then the agency itself and its files. The audit log is kept (it records
/// who did what, including this deletion). Users stay: a user is a sign-in, not agency data.
/// </summary>
internal static class AgencyDeletion
{
    private static readonly string[] Kept = ["core.audit_log"];

    private sealed record TableRow(string Name);

    private sealed record EdgeRow(string Child, string Parent);

    public static async Task<int> DeleteRowsAsync(CoreDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var tables = await db.Database.SqlQueryRaw<TableRow>("""
            SELECT format('%I.%I', n.nspname, c.relname) AS name
            FROM pg_attribute a
            JOIN pg_class c ON c.oid = a.attrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE a.attname = 'agency_id' AND NOT a.attisdropped AND c.relkind IN ('r', 'p')
              AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND NOT c.relispartition
            """).Select(t => t.Name).ToListAsync(cancellationToken);
        var edges = await db.Database.SqlQueryRaw<EdgeRow>("""
            SELECT format('%I.%I', cn.nspname, cc.relname) AS child, format('%I.%I', pn.nspname, pc.relname) AS parent
            FROM pg_constraint k
            JOIN pg_class cc ON cc.oid = k.conrelid JOIN pg_namespace cn ON cn.oid = cc.relnamespace
            JOIN pg_class pc ON pc.oid = k.confrelid JOIN pg_namespace pn ON pn.oid = pc.relnamespace
            WHERE k.contype = 'f' AND k.conrelid <> k.confrelid
            """).ToListAsync(cancellationToken);

        var deleted = 0;
        foreach (var table in ChildrenFirst(tables.Except(Kept).ToList(), edges))
        {
            // Names come from the catalog, quoted by format('%I'); the agency id is a parameter.
            var sql = "DELETE FROM " + table + " WHERE agency_id = {0}";
            deleted += await db.Database.ExecuteSqlRawAsync(sql, [agencyId], cancellationToken);
        }

        return deleted;
    }

    /// <summary>Orders tables so that a table comes before every table it references.</summary>
    private static List<string> ChildrenFirst(List<string> tables, List<EdgeRow> edges)
    {
        var set = tables.ToHashSet();
        var parentsOf = tables.ToDictionary(t => t, t => edges.Where(e => e.Child == t && set.Contains(e.Parent)).Select(e => e.Parent).ToHashSet());
        var ordered = new List<string>();
        var remaining = tables.ToHashSet();
        while (remaining.Count > 0)
        {
            // A table can go once no remaining table references it.
            var next = remaining.Where(t => !remaining.Any(other => other != t && parentsOf[other].Contains(t))).Order().ToList();
            if (next.Count == 0)
            {
                throw new InvalidOperationException("Tenant tables reference each other in a cycle: " + string.Join(", ", remaining));
            }

            ordered.AddRange(next);
            remaining.ExceptWith(next);
        }

        return ordered;
    }

    public static Task<int> DeleteFilesAsync(S3Store storage, Guid agencyId, CancellationToken cancellationToken) =>
        storage.DeleteAgencyFolderAsync(agencyId, cancellationToken);
}
