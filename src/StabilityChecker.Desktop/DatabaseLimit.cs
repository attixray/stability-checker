using Microsoft.Data.Sqlite;
using System.Globalization;

namespace StabilityChecker.Desktop;

// The setting is per recorder. A compatible background writer can read it
// without the dashboard ever opening its database for writing.
static class DatabaseLimit
{
    internal const int DefaultMb = 20, MaximumMb = 500;
    internal const int BytesPerMb = 1_000_000;
    internal static string FileFor(string database) => database + ".limit-mb";

    internal static int Read(string database, int fallback = DefaultMb)
    {
        try
        {
            var file = FileFor(database);
            if (File.Exists(file) && int.TryParse(File.ReadAllText(file).Trim(), out int mb) && mb is >= 1 and <= MaximumMb)
                return mb;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return fallback;
    }

    internal static void Save(string database, int mb)
    {
        if (mb is < 1 or > MaximumMb) throw new ArgumentOutOfRangeException(nameof(mb));
        var file = FileFor(database);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, mb.ToString(CultureInfo.InvariantCulture));
            File.Move(temporary, file, true);
        }
        finally { File.Delete(temporary); }
    }
}

// SQLite limits logical database pages, including indexes and free pages.
// WAL and shared memory are separate. The limit is connection-local.
sealed class RecordingBudget(SqliteConnection db, string path)
{
    int appliedMb, pages;

    int Scalar(string sql)
    {
        using var query = db.CreateCommand();
        query.CommandText = sql;
        return Convert.ToInt32(query.ExecuteScalar());
    }

    void Evict(int count)
    {
        using var delete = db.CreateCommand();
        delete.CommandText = "DELETE FROM samples WHERE t IN (SELECT t FROM samples ORDER BY t LIMIT $count)";
        delete.Parameters.AddWithValue("$count", count);
        if (delete.ExecuteNonQuery() == 0) throw new IOException("Cannot free recording space.");
    }

    void Configure(int mb)
    {
        pages = mb * DatabaseLimit.BytesPerMb / Scalar("PRAGMA page_size");
        if (Scalar("PRAGMA page_count") > pages)
        {
            // A smaller setting may only require reclaiming already free space.
            Scalar("VACUUM");
            while (Scalar("PRAGMA page_count") > pages)
            {
                int used = Scalar("PRAGMA page_count") - Scalar("PRAGMA freelist_count");
                while (used > pages - 2)
                {
                    int total = Scalar("SELECT count(*) FROM samples");
                    if (total <= 1) throw new IOException("Database metadata exceeds the configured limit.");
                    int remove = (int)((long)total * (used - pages + 2) / used);
                    Evict(Math.Clamp(remove, 1, total - 1));
                    used = Scalar("PRAGMA page_count") - Scalar("PRAGMA freelist_count");
                }
                Scalar("VACUUM");
            }
            Scalar("PRAGMA wal_checkpoint(PASSIVE)");
        }
        if (Scalar($"PRAGMA max_page_count={pages}") != pages) throw new IOException("Cannot set recording limit.");
        appliedMb = mb;
    }

    internal void Write(Action insert)
    {
        int mb = DatabaseLimit.Read(path, appliedMb == 0 ? DatabaseLimit.DefaultMb : appliedMb);
        if (mb != appliedMb) Configure(mb);
        try { insert(); }
        catch (SqliteException e) when (e.SqliteErrorCode == 13)
        {
            if (Scalar("PRAGMA page_count") < pages - 2 || Scalar("PRAGMA freelist_count") > 2) throw;
            // SQLITE_FULL rolls back the insert. Reuse a small batch of the
            // oldest pages, regardless of timestamp horizon or boot count.
            while (Scalar("PRAGMA freelist_count") < 3) Evict(16);
            insert();
        }
    }
}
