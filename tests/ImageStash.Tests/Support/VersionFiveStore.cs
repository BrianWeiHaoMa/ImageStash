using Microsoft.Data.Sqlite;

namespace ImageStash.Tests.Support;

/// <summary>A closed store taken back to the version before pinned tags, keeping every earlier table and trigger.</summary>
public static class VersionFiveStore
{
    public const string WithoutSixthStep = VersionSixStore.WithoutSeventhStep + "\nDROP TABLE IF EXISTS pinned_tags;";

    public static void Make(string storeFile)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = storeFile, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = WithoutSixthStep + " PRAGMA user_version = 5;";
        command.ExecuteNonQuery();
    }
}
