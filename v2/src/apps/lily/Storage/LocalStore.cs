using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;

namespace Shopper.Desktop.Storage;

public sealed class LocalStoreException(string message, Exception? cause = null) : Exception(message, cause);

/// <summary>
/// The till's encrypted file. One thread owns the connection and does the work in the order it was asked, so a fast
/// scanner cannot overtake itself, the window never waits for the disk, and a sale is on disk before it is shown.
/// </summary>
public sealed class LocalStore : IDisposable
{
    private const int KeyLength = 64;
    private readonly SqliteConnection _db;
    private readonly BlockingCollection<Action> _work = [];
    private readonly Thread _thread;
    private bool _closing;

    static LocalStore() => SQLitePCL.Batteries_V2.Init();

    private LocalStore(SqliteConnection db)
    {
        _db = db;
        _thread = new Thread(Work) { IsBackground = true, Name = "till store" };
        _thread.Start();
    }

    /// <param name="key">64 hex digits: the raw SQLCipher key.</param>
    public static LocalStore Open(string path, string key)
    {
        var db = Connect(path, key);
        try
        {
            LocalSchema.Apply(db);
            return new LocalStore(db);
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    internal static SqliteConnection Connect(string path, string key)
    {
        if (key.Length != KeyLength || !key.All(char.IsAsciiHexDigit))
            throw new LocalStoreException("This till's key is damaged.");
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        try
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = $"""
                PRAGMA cipher = 'sqlcipher'; PRAGMA legacy = 4; PRAGMA key = "x'{key}'";
                SELECT count(*) FROM sqlite_master;
                PRAGMA foreign_keys = ON; PRAGMA journal_mode = WAL; PRAGMA synchronous = FULL;
                """;
            command.ExecuteNonQuery();
            return db;
        }
        catch (SqliteException unreadable)
        {
            db.Dispose();
            throw new LocalStoreException("This till's data cannot be opened with its key.", unreadable);
        }
    }

    public Task<T> ReadAsync<T>(Func<SqliteConnection, T> read) => Queue(() => read(_db));

    /// <summary>All of it or none of it.</summary>
    internal Task<T> WriteAsync<T>(Func<SqliteConnection, T> write) =>
        Queue(() =>
        {
            using var transaction = _db.BeginTransaction(deferred: false);
            var result = write(_db);
            transaction.Commit();
            return result;
        });

    public void Dispose()
    {
        lock (_work)
        {
            _closing = true;
            _work.CompleteAdding();
        }
        _thread.Join();
        _db.Dispose();
        _work.Dispose();
    }

    private Task<T> Queue<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        // A window can close between two reads of a basket. Finish accepted work and refuse later calls cleanly.
        lock (_work)
        {
            if (_closing)
                throw new LocalStoreException("This till is closing.");
            _work.Add(Run);
        }
        return done.Task;

        void Run()
        {
            try
            {
                done.SetResult(work());
            }
            catch (Exception failed)
            {
                done.SetException(failed);
            }
        }
    }

    private void Work()
    {
        foreach (var action in _work.GetConsumingEnumerable())
            action();
    }
}
