using Microsoft.Data.Sqlite;

namespace Styckkoll.Api;

public static class Database
{
    public static string PathFor(IWebHostEnvironment environment, IConfiguration configuration)
    {
        var configured = configuration["STYCKKOLL_DB_PATH"];
        return string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(environment.ContentRootPath, "styckkoll.db")
            : Path.GetFullPath(configured);
    }

    public static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWrite,
            ForeignKeys = true
        }.ToString());
        connection.Open();
        return connection;
    }

    public static void Initialize(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            using var file = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.OpenOrCreate,
                Access = FileAccess.ReadWrite,
                Share = FileShare.ReadWrite,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            });
        }

        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            ForeignKeys = true
        }.ToString());
        connection.Open();
        Initialize(connection);
    }

    public static void Initialize(SqliteConnection connection)
    {
        using var setup = connection.CreateCommand();
        setup.CommandText = "PRAGMA foreign_keys = ON;";
        setup.ExecuteNonQuery();
        setup.CommandText = "PRAGMA foreign_keys;";
        if ((long)setup.ExecuteScalar()! != 1)
            throw new InvalidOperationException("Främmande nycklar kunde inte aktiveras för databasen.");

        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version;";
        var version = (long)command.ExecuteScalar()!;
        if (version == 0)
        {
            command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';";
            if ((long)command.ExecuteScalar()! != 0)
                throw new InvalidOperationException("Databasen innehåller tabeller men saknar versionsinformation.");

            command.CommandText = ReadScript("schema.sql");
            command.ExecuteNonQuery();
            command.CommandText = "PRAGMA user_version = 1;";
            command.ExecuteNonQuery();
            version = 1;
        }

        if (version == 1)
        {
            command.CommandText = ReadScript("migration-2.sql");
            command.ExecuteNonQuery();
            command.CommandText = "PRAGMA user_version = 2;";
            command.ExecuteNonQuery();
            version = 2;
        }

        if (version == 2)
        {
            command.CommandText = ReadScript("migration-3.sql");
            command.ExecuteNonQuery();
            command.CommandText = "PRAGMA user_version = 3;";
            command.ExecuteNonQuery();
            version = 3;
        }

        if (version == 3)
        {
            command.CommandText = ReadScript("migration-4.sql");
            command.ExecuteNonQuery();
            command.CommandText = "PRAGMA user_version = 4;";
            command.ExecuteNonQuery();
            version = 4;
        }

        if (version == 4)
        {
            command.CommandText = ReadScript("migration-5.sql");
            command.ExecuteNonQuery();
            command.CommandText = "PRAGMA user_version = 5;";
            command.ExecuteNonQuery();
            version = 5;
        }

        if (version == 5)
        {
            command.CommandText = ReadScript("migration-6.sql");
            command.ExecuteNonQuery();
            command.CommandText = "PRAGMA user_version = 6;";
            command.ExecuteNonQuery();
            version = 6;
        }

        if (version != 6)
        {
            throw new InvalidOperationException($"Databasversion {version} stöds inte.");
        }

        transaction.Commit();
    }

    private static string ReadScript(string name)
    {
        using var stream = typeof(Database).Assembly.GetManifestResourceStream($"Styckkoll.Api.Data.{name}")
            ?? throw new InvalidOperationException($"Databasschemat {name} saknas.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
