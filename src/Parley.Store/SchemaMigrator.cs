using System.Data;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using Microsoft.Data.Sqlite;

namespace Parley.Store;

/// <summary>
/// Applies the embedded SQL migrations that create and evolve the Parley schema, and
/// configures the connection settings the broker depends on.
/// </summary>
/// <remarks>
/// <para>
/// Schema version is tracked with SQLite's <c>user_version</c> pragma. There is no migration
/// framework by design: the broker ships as a single self-contained binary, and a
/// schema-versioning dependency would be the largest thing in it.
/// </para>
/// <para>
/// Migration files live under <c>Migrations/</c>, are embedded as resources, and must be
/// named <c>NNN_description.sql</c>. They are applied in ordinal order of file name, each
/// inside its own transaction together with the version bump — so a failed migration leaves
/// the database at the previous version rather than half-applied. Migration scripts must not
/// contain their own <c>BEGIN</c> or <c>COMMIT</c> statements.
/// </para>
/// </remarks>
public static class SchemaMigrator
{
    private const string ResourcePrefix = "Parley.Store.Migrations.";

    /// <summary>
    /// Brings a database up to the latest schema version, opening and configuring the
    /// connection if required.
    /// </summary>
    /// <param name="connection">The connection to migrate. Opened if not already open.</param>
    /// <returns>
    /// The number of migrations applied. Zero means the database was already current.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// An embedded migration is misnamed or unreadable, or the store is at a schema version
    /// newer than this build knows — which is refused rather than opened, because this code
    /// cannot know what changed in a migration it does not carry.
    /// </exception>
    /// <exception cref="SqliteException">A migration script failed to execute.</exception>
    /// <remarks>
    /// Idempotent and safe to call on every start-up. Migrations already recorded in
    /// <c>user_version</c> are skipped.
    /// </remarks>
    public static int Migrate(SqliteConnection connection) => Migrate(connection, Wipe);

    /// <summary>Brings a database up to date, wiping it first with <paramref name="wipe"/> when it is due one.</summary>
    /// <param name="connection">The connection to migrate.</param>
    /// <param name="wipe">The wipe, which a test replaces with one that fails.</param>
    /// <returns>The number of migrations applied.</returns>
    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification =
            "No statement here can carry user input. The wipe is a constant of this class (or a test's), the migration body is read from an " +
            "embedded resource compiled into this assembly, and the user_version value is an " +
            "int parsed from that resource's file name. PRAGMA does not accept parameters, so " +
            "interpolation is the only option for the version bump. Every other statement in " +
            "this assembly is parameterised, and CA2100 remains an error to keep it that way.")]
    internal static int Migrate(SqliteConnection connection, string wipe)
    {
        ArgumentNullException.ThrowIfNull(connection);

        if (connection.State != System.Data.ConnectionState.Open)
        {
            connection.Open();
        }

        Configure(connection);

        var current = GetUserVersion(connection);

        // A database written by a newer Parley than this one is refused rather than served: a
        // migration that drops a column, renames a table or tightens a constraint would be met by
        // code that believes none of it happened, and the first sign would be a write that fails
        // or one that succeeds against the wrong meaning. It is reachable in ordinary upgrading,
        // when the old scheduled task restarts after a new Parley is installed.
        if (current > LatestVersion)
        {
            throw new InvalidOperationException(
                $"This store is at schema {current} and this Parley only knows {LatestVersion}. " +
                "It was written by a newer version and will not be opened, because this build " +
                "cannot know what changed. Install the newer Parley; an older one still starting " +
                "after an install is the usual cause. See `Upgrading` in docs/operating.md.");
        }

        // **Text deleted before deletes were secure is wiped once** (lens 2 run 96): a store that held work before
        // migration 004 kept the bytes of every conversation destroyed, purged or pruned until something overwrote
        // them. VACUUM rewrites the file from its live rows and cannot run inside a transaction. It runs before the
        // migrations, so one that fails (a nearly full disk) leaves the store as it was, at its old schema, and the next
        // start tries again; after them, a failure left a store upgraded, reported as not, and never wiped (lens 3 run
        // 107). A new store has nothing deleted to wipe.
        if (current is > 0 and < SecureDeleteSince)
        {
            using var wiping = connection.CreateCommand();
            wiping.CommandText = wipe;
            wiping.ExecuteNonQuery();
        }

        var applied = 0;

        foreach (var (version, sql) in LoadMigrations())
        {
            if (version <= current)
            {
                continue;
            }

            var rebuilds = sql.StartsWith(RebuildsAReferencedTable, StringComparison.Ordinal);

            try
            {
                if (rebuilds)
                {
                    // Before the transaction: SQLite ignores this pragma inside one. With keys on, dropping a table other
                    // tables reference deletes or refuses every child row, so a rebuild runs with them off and checks every
                    // key itself before it commits.
                    SetForeignKeys(connection, on: false);
                }

                if (Apply(connection, version, sql, rebuilds))
                {
                    applied++;
                }
            }
            finally
            {
                if (rebuilds)
                {
                    SetForeignKeys(connection, on: true);
                }
            }
        }

        return applied;
    }

    /// <summary>The first line of a migration that rebuilds a table other tables reference by key.</summary>
    /// <remarks>
    /// Such a migration runs with foreign keys off, as SQLite's own procedure for changing a table requires, and the
    /// migrator checks every key inside its transaction before it commits, so a row left pointing at nothing refuses the
    /// whole migration and the store stays at its old schema.
    /// </remarks>
    internal const string RebuildsAReferencedTable = "-- parley: rebuilds a referenced table";

    /// <summary>Turns foreign key enforcement on or off for a connection, outside any transaction.</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="on">Whether keys are enforced.</param>
    private static void SetForeignKeys(SqliteConnection connection, bool on)
    {
        using var command = connection.CreateCommand();
        if (on)
        {
            command.CommandText = "PRAGMA foreign_keys = ON;";
        }
        else
        {
            command.CommandText = "PRAGMA foreign_keys = OFF;";
        }

        command.ExecuteNonQuery();
    }

    /// <summary>Applies one migration and its version bump in one transaction, unless another process already has.</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="version">The migration's number.</param>
    /// <param name="sql">Its statements.</param>
    /// <param name="checkKeys">Whether every foreign key is checked before it commits.</param>
    /// <returns>Whether it was applied here.</returns>
    /// <exception cref="InvalidOperationException">A row points at nothing after a rebuild; nothing was applied.</exception>
    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "The same statements as Migrate's, which carries the justification: embedded migrations and an int.")]
    private static bool Apply(SqliteConnection connection, int version, string sql, bool checkKeys)
    {
        // IMMEDIATE, so the write lock is taken before the decision to apply rather than at
        // the first CREATE TABLE. A deferred transaction acquires nothing until it writes,
        // which leaves the version read above outside any lock at all.
        using var transaction = connection.BeginTransaction(
            IsolationLevel.Serializable, deferred: false);

        // Read again inside the lock. Two processes opening one project at the same moment
        // both see an empty database and both decide to apply 001; SQLite serialises them, so
        // the second arrives holding the lock with the tables already created. Every agent has
        // its own process, so this is the ordinary case after a reboot.
        if (version <= GetUserVersion(connection, transaction))
        {
            transaction.Rollback();
            return false;
        }

        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = sql;

            // Step every statement here rather than with ExecuteNonQuery. An ADD COLUMN on a STRICT table reads as
            // a statement that returns rows, and the provider then runs the rest while the reader is disposed and
            // swallows their errors: a disk filling up during 008 committed the column without its backfill and
            // reported the store upgraded (review, lens 2 round 34). NextResult runs the next statement and throws.
            using var reader = command.ExecuteReader();

            while (reader.NextResult())
            {
            }
        }

        if (checkKeys)
        {
            using var check = connection.CreateCommand();
            check.Transaction = transaction;
            check.CommandText = "SELECT count(*) FROM pragma_foreign_key_check;";

            var broken = Convert.ToInt64(check.ExecuteScalar(), CultureInfo.InvariantCulture);

            if (broken > 0)
            {
                // Not committed, so the rebuild goes with it and the store stays at its old schema.
                // The hint is a plain literal: InterpolatedSqlHolesTests reads an interpolated string naming a pragma as SQL.
                throw new InvalidOperationException(FormattableString.Invariant(
                    $"Migration {version:D3} would leave {broken} row(s) pointing at nothing, so it was not applied and the store is as it was. ")
                    + "A row pointing at nothing was there before the upgrade; `PRAGMA foreign_key_check` on a copy of the store names it.");
            }
        }

        using (var bump = connection.CreateCommand())
        {
            bump.Transaction = transaction;

            // PRAGMA does not accept parameters. The value is an integer parsed from an
            // embedded resource name, never from user input, so interpolation is safe
            // here in a way it would not be for any other statement in the codebase.
            bump.CommandText = FormattableString.Invariant($"PRAGMA user_version = {version};");
            bump.ExecuteNonQuery();
        }

        transaction.Commit();
        return true;
    }

    /// <summary>The statement that wipes a store of deleted text: a rewrite, then the log copied in and emptied.</summary>
    /// <remarks>
    /// Run once on upgrade for text deleted before deletes were secure, and after every act that removes text
    /// (<see cref="ParleyDatabase.Flush"/>), because secure deletion zeroes a row only where it lives now: a page split
    /// leaves an old copy in the page's free gap, which only a rewrite reaches (lens 2 run 116).
    /// </remarks>
    internal const string Wipe = "VACUUM; PRAGMA wal_checkpoint(TRUNCATE);";

    /// <summary>The first schema whose stores have only ever deleted securely, so older ones are wiped once on upgrade.</summary>
    private const int SecureDeleteSince = 4;

    /// <summary>
    /// Applies the connection-level settings the broker's correctness depends on.
    /// </summary>
    /// <param name="connection">The open connection to configure.</param>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    /// These are per-connection settings, not per-database, so every connection the broker
    /// opens must be configured. <see cref="Migrate(SqliteConnection)"/> does this for the connection it is
    /// given; other connections are the caller's responsibility.
    /// </para>
    /// <list type="bullet">
    /// <item>
    /// <description>
    /// <c>journal_mode = WAL</c> — survives hard power loss and lets readers proceed
    /// concurrently with a writer, which the reaper and the inbox drain both depend on.
    /// </description>
    /// </item>
    /// <item>
    /// <description>
    /// <c>synchronous = NORMAL</c> — the standard companion to WAL, trading a durability
    /// window on power loss for materially fewer syncs.
    /// </description>
    /// </item>
    /// <item>
    /// <description>
    /// <c>foreign_keys = ON</c> — SQLite disables these by default, and the schema relies on
    /// them to prevent exchanges referencing unregistered agents.
    /// </description>
    /// </item>
    /// <item>
    /// <description>
    /// <c>busy_timeout = 5000</c> — waits rather than failing immediately when another
    /// connection holds the write lock.
    /// </description>
    /// </item>
    /// <item>
    /// <description>
    /// <c>secure_delete = ON</c> — overwrites what a delete removes. SQLite otherwise leaves the bytes in the file
    /// until a later write lands on them, so a copy of the store would still hold the text of conversations destroy,
    /// purge and retention removed (SPEC.md §14). The overwrite lands in the write-ahead log, so each of those acts
    /// also empties the log into the store when it returns (<c>ParleyDatabase.Flush</c>).
    /// </description>
    /// </item>
    /// </list>
    /// </remarks>
    public static void Configure(SqliteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        using var command = connection.CreateCommand();
        command.CommandText =
            """
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;
            PRAGMA foreign_keys = ON;
            PRAGMA busy_timeout = 5000;
            PRAGMA secure_delete = ON;
            """;
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Gets the schema version a database is brought to by everything this build ships.
    /// </summary>
    /// <remarks>
    /// Read from the embedded migrations rather than written down, so it cannot disagree with
    /// what <see cref="Migrate(SqliteConnection)"/> would actually apply. It exists because a reader needs to know
    /// whether a database is older than the code reading it: the operator's tool never migrates,
    /// so without this a report against a database one migration behind fails on a missing table
    /// with a stack trace, instead of saying which of the two is out of date.
    /// </remarks>
    public static int LatestVersion => LoadMigrations().Max(m => m.Version);

    /// <summary>
    /// Reads the schema version currently recorded in the database.
    /// </summary>
    /// <param name="connection">The open connection to query.</param>
    /// <returns>
    /// The highest migration number applied, or zero for an empty database.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    public static int GetUserVersion(SqliteConnection connection) =>
        GetUserVersion(connection, transaction: null);

    /// <summary>
    /// Reads the schema version currently recorded in the database, within a transaction.
    /// </summary>
    /// <param name="connection">The open connection to query.</param>
    /// <param name="transaction">The transaction to read within, or <see langword="null"/>.</param>
    /// <returns>
    /// The highest migration number applied, or zero for an empty database.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// The overload exists so the migration loop can re-read the version while holding the write
    /// lock. Read outside one, the answer is only ever a description of the past.
    /// </remarks>
    private static int GetUserVersion(SqliteConnection connection, SqliteTransaction? transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static IEnumerable<(int Version, string Sql)> LoadMigrations()
    {
        var assembly = Assembly.GetExecutingAssembly();

        var names = assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal)
                        && n.EndsWith(".sql", StringComparison.Ordinal))
            .OrderBy(n => n, StringComparer.Ordinal);

        foreach (var name in names)
        {
            var bare = name[ResourcePrefix.Length..];
            var underscore = bare.IndexOf('_', StringComparison.Ordinal);

            if (underscore <= 0 || !int.TryParse(
                    bare.AsSpan(0, underscore),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var version))
            {
                throw new InvalidOperationException(
                    $"Migration '{bare}' is misnamed. Expected 'NNN_description.sql'.");
            }

            using var stream = assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException($"Could not read migration '{name}'.");
            using var reader = new StreamReader(stream);

            yield return (version, reader.ReadToEnd());
        }
    }
}
