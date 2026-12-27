using Microsoft.Data.Sqlite;

namespace ImageStash.Tests.Support;

/// <summary>A closed store taken back to version 6 (before per-item <c>size_check_owed</c> tracking), keeping every earlier table and trigger.</summary>
public static class VersionSixStore
{
    /// <summary>The columns the seventh schema step adds, in its order.</summary>
    public static readonly string[] SeventhStepColumns = ["size_check_owed"];

    public const string WithoutSeventhStep = "ALTER TABLE items DROP COLUMN size_check_owed;";

    public static void Make(string storeFile)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = storeFile, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = WithoutSeventhStep + " PRAGMA user_version = 6;";
        command.ExecuteNonQuery();
    }
}
