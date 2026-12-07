using Microsoft.Data.Sqlite;

namespace Zmist.Core.Storage;

/// <summary>
/// The one database Zmist keeps (Windows 1.0 spec §5.2 «Where things live»). One connection,
/// one caller at a time: the Mac's <c>DatabaseQueue</c>. Every write is one transaction.
/// </summary>
public sealed class AppDatabase : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private AppDatabase(SqliteConnection connection)
    {
        _connection = connection;
    }

    public static AppDatabase OnDisk(string path)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path));
        if (folder is not null)
        {
            Directory.CreateDirectory(folder);
        }
        var builder = new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true, Pooling = false };
        return Open(builder.ToString(), writeAheadLog: true);
    }

    public static AppDatabase InMemory()
    {
        var builder = new SqliteConnectionStringBuilder { DataSource = ":memory:", ForeignKeys = true, Pooling = false };
        return Open(builder.ToString(), writeAheadLog: false);
    }

    private static AppDatabase Open(string connectionString, bool writeAheadLog)
    {
        var connection = new SqliteConnection(connectionString);
        connection.Open();
        try
        {
            if (writeAheadLog)
            {
                Execute(connection, null, "PRAGMA journal_mode = WAL");
            }
            Migrate(connection);
            return new AppDatabase(connection);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static void Migrate(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction();
        var exists = Scalar<long>(connection, transaction,
            "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = 'grdb_migrations'") > 0;
        if (!exists)
        {
            Execute(connection, transaction, Schema.MigrationsTable);
        }
        var applied = new HashSet<string>(StringComparer.Ordinal);
        using (var command = Command(connection, transaction, "SELECT identifier FROM grdb_migrations"))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                applied.Add(reader.GetString(0));
            }
        }
        foreach (var (identifier, statements) in Schema.Migrations)
        {
            if (applied.Contains(identifier))
            {
                continue;
            }
            foreach (var statement in statements)
            {
                Execute(connection, transaction, statement);
            }
            Execute(connection, transaction, "INSERT INTO grdb_migrations (identifier) VALUES ($identifier)", ("$identifier", identifier));
        }
        transaction.Commit();
    }

    public async Task<T> ReadAsync<T>(Func<SqliteConnection, T> read, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(() => read(_connection), cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<T> WriteAsync<T>(Func<SqliteConnection, SqliteTransaction, T> write, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(() =>
            {
                using var transaction = _connection.BeginTransaction();
                var result = write(_connection, transaction);
                transaction.Commit();
                return result;
            }, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task WriteAsync(Action<SqliteConnection, SqliteTransaction> write, CancellationToken cancellationToken = default) =>
        WriteAsync((connection, transaction) =>
        {
            write(connection, transaction);
            return true;
        }, cancellationToken);

    public static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }
        return command;
    }

    public static int Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, transaction, sql, parameters);
        return command.ExecuteNonQuery();
    }

    public static T Scalar<T>(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, transaction, sql, parameters);
        var value = command.ExecuteScalar();
        if (value is null or DBNull)
        {
            throw new InvalidOperationException("The query returned no value.");
        }
        return (T)Convert.ChangeType(value, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }

    public static List<T> Query<T>(SqliteConnection connection, SqliteTransaction? transaction, string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, transaction, sql, parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
        {
            rows.Add(map(reader));
        }
        return rows;
    }

    public void Dispose()
    {
        _connection.Dispose();
        _gate.Dispose();
    }
}
