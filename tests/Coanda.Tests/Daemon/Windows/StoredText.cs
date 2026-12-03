using Coanda.Daemon.Store;
using Microsoft.Data.Sqlite;

namespace Coanda.Tests.Daemon.Windows;

/// <summary>The text a store holds where a project's record or the ledger could carry it: every event, and every document outside the node tenant.</summary>
internal static class StoredText
{
    public static IReadOnlyList<string> OutsideNodeTenant(string databasePath)
    {
        List<string> text = [.. RecordHomes.Events(databasePath).Select(e => e.Data)];
        IReadOnlyList<string> tables;
        using (SqliteConnection connection = RecordHomes.Open(databasePath, SqliteOpenMode.ReadOnly))
        {
            tables = RecordExport.AllDocumentTables(connection);
        }

        foreach (string table in tables)
        {
            text.AddRange(RecordHomes.Documents(databasePath, table).Where(d => d.Tenant != Tenants.Node).Select(d => d.Data));
        }

        return text;
    }
}
