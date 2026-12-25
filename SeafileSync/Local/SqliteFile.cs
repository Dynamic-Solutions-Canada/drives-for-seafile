using Microsoft.Data.Sqlite;

namespace SeafileSync.Local;

/// <summary>
/// One SQLite file and the only connection to it. Every call holds the same lock, so it can be used from several
/// threads.
/// </summary>
internal sealed class SqliteFile : IDisposable
{
    /// <summary>
    /// What is added to the file's name for the empty file that says it is damaged. SQLite notices damage only when it
    /// comes across it, which can be long after opening, and then every later start would come across it again.
    /// </summary>
    public const string DamageMark = "-damaged";

    private const int Corrupt = 11;
    private const int NotADatabase = 26;

    private readonly Lock _lock = new();
    private readonly string _path;
    private readonly SqliteConnection _connection;
    private bool _inTransaction;

    /// <summary>Runs before anything is written, so that tests can have any one write fail.</summary>
    internal Action? BeforeWrite { get; set; }

    /// <summary>Opens the file, making an empty one when it is not there.</summary>
    /// <exception cref="SqliteException">It cannot be opened, or is not such a file.</exception>
    public SqliteFile(string path)
    {
        _path = path;

        // Pooling would keep the file open after Dispose, and only one connection is ever used.
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());

        try
        {
            _connection.Open();
            // With the write-ahead log this setting cannot damage the file; at worst the last moment is redone.
            Execute("PRAGMA journal_mode = WAL");
            Execute("PRAGMA synchronous = NORMAL");
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    /// <summary>Whether the file turned out to be damaged.</summary>
    public bool IsDamaged { get; private set; }

    public static bool IsDamage(SqliteException e) => e.SqliteErrorCode is Corrupt or NotADatabase;

    /// <summary>Whether a file was found to be damaged when it was last used.</summary>
    public static bool WasFoundDamaged(string path) => File.Exists(path + DamageMark);

    public void Dispose() => _connection.Dispose();

    /// <summary>Makes several changes as one: all of them last, or none.</summary>
    public void InTransaction(Action change)
    {
        lock (_lock)
        {
            if (_inTransaction)
            {
                change();
                return;
            }

            using SqliteTransaction transaction = _connection.BeginTransaction();
            _inTransaction = true;

            try
            {
                change();
                transaction.Commit();
            }
            finally
            {
                _inTransaction = false;
            }
        }
    }

    public void Execute(string sql, params (string Name, object? Value)[] parameters)
    {
        lock (_lock)
        {
            BeforeWrite?.Invoke();
            Run(sql, parameters, command => command.ExecuteNonQuery());
        }
    }

    /// <summary>Returns the first column of the first row, or null when there is none.</summary>
    public object? ReadOne(string sql, params (string Name, object? Value)[] parameters)
    {
        lock (_lock)
        {
            return Run(sql, parameters, command => command.ExecuteScalar()) is { } value and not DBNull ? value : null;
        }
    }

    public List<T> Read<T>(string sql, Func<SqliteDataReader, T> convert, params (string Name, object? Value)[] parameters)
    {
        lock (_lock)
        {
            return Run(sql, parameters, command =>
            {
                using SqliteDataReader reader = command.ExecuteReader();
                List<T> rows = [];

                while (reader.Read())
                {
                    rows.Add(convert(reader));
                }

                return rows;
            });
        }
    }

    /// <summary>Runs one command, and notes it when the file turns out to be damaged.</summary>
    private T Run<T>(string sql, (string Name, object? Value)[] parameters, Func<SqliteCommand, T> run)
    {
        try
        {
            using SqliteCommand command = Command(sql, parameters);
            return run(command);
        }
        catch (SqliteException e) when (IsDamage(e))
        {
            IsDamaged = true;
            File.WriteAllBytes(_path + DamageMark, []);
            throw;
        }
    }

    private SqliteCommand Command(string sql, (string Name, object? Value)[] parameters)
    {
        SqliteCommand command = _connection.CreateCommand();
        command.CommandText = sql;

        foreach ((string name, object? value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }
}
