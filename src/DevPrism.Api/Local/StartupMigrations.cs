// Spec: 04_ARCHITECTURE, 12_SECURITY_AND_OPERATIONS and ADR-28. Opt-in schema upgrade before the host starts.
namespace DevPrism.Api.Local;

using System.Data;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

/// <summary>Upgrades an existing, explicitly selected Prism database using the packaged EF migrations.</summary>
internal static class StartupMigrations
{
    /// <summary>Returns false when the opted-in startup must stop; never logs a connection string or SQL.</summary>
    internal static async Task<bool> ApplyIfEnabledAsync(IConfiguration config, ILogger logger)
    {
        var setting = config["Database:ApplyMigrationsOnStartup"];
        if (setting is null || bool.TryParse(setting, out var enabled) && !enabled) return true;

        var phase = "configuration";
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = deadline.Token;
        try
        {
            if (!bool.TryParse(setting, out _)) throw new InvalidOperationException();
            var target = VerifiedTarget(config);
            phase = "database connection and identity";
            await using var connection = new NpgsqlConnection(target.ConnectionString);
            await connection.OpenAsync(ct);
            await using var db = new DevPrismDbContext(new DbContextOptionsBuilder<DevPrismDbContext>()
                .UseNpgsql(connection).Options);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            await db.Database.ExecuteSqlRawAsync(
                "SET LOCAL search_path = public; SET LOCAL lock_timeout = '10s'", ct);

            // A dedicated owner is required, but a cluster superuser is never an acceptable migrator.
            await using var identity = new NpgsqlCommand("""
                SELECT current_database() = @database AND session_user = @role AND current_user = session_user
                    AND current_schema() = 'public'
                    AND EXISTS (SELECT 1 FROM pg_catalog.pg_database d JOIN pg_catalog.pg_roles r ON r.oid = d.datdba
                        WHERE d.datname = current_database() AND r.rolname = current_user AND NOT r.rolsuper)
                """, connection, (NpgsqlTransaction)transaction.GetDbTransaction());
            identity.Parameters.AddWithValue("database", target.Database!);
            identity.Parameters.AddWithValue("role", target.Username!);
            if (await identity.ExecuteScalarAsync(ct) is not true) throw new InvalidOperationException();

            phase = "existing Prism schema and migration history";
            // Npgsql EF also locks this table while migrating. Read history after acquiring the lock,
            // so two launches cannot both decide to apply the same migration. Never create this table here.
            await db.Database.ExecuteSqlRawAsync("LOCK TABLE public.\"__EFMigrationsHistory\" IN ACCESS EXCLUSIVE MODE", ct);
            await db.Database.ExecuteSqlRawAsync("SELECT id FROM public.projects LIMIT 0", ct);
            var known = db.Database.GetMigrations().Order(StringComparer.Ordinal).ToArray();
            var applied = (await db.Database.GetAppliedMigrationsAsync(ct)).Order(StringComparer.Ordinal).ToArray();
            if (applied.Length == 0 || applied.Length > known.Length || !known.Take(applied.Length).SequenceEqual(applied))
                throw new InvalidOperationException();

            phase = "packaged migration verification";
            if (db.Database.HasPendingModelChanges()) throw new InvalidOperationException();
            var pending = known[applied.Length..];
            if (pending.Length > 0)
            {
                var assembly = db.GetService<IMigrationsAssembly>();
                var provider = db.Database.ProviderName!;
                if (!IsAdditive(pending.SelectMany(id => assembly.CreateMigration(assembly.Migrations[id], provider).UpOperations)))
                {
                    logger.LogError("Prism startup migration refused: at least one pending migration requires manual review and application.");
                    return false;
                }

                phase = "transactional schema upgrade";
                // Generate only the forward path and run its DDL and EF history inserts in this same transaction.
                var sql = db.GetService<IMigrator>().GenerateScript(applied[^1], known[^1], MigrationsSqlGenerationOptions.NoTransactions);
                await using var upgrade = new NpgsqlCommand(sql, connection, (NpgsqlTransaction)transaction.GetDbTransaction())
                    { CommandTimeout = 75 };
                await upgrade.ExecuteNonQueryAsync(ct);
                var updated = (await db.Database.GetAppliedMigrationsAsync(ct)).Order(StringComparer.Ordinal);
                if (!known.SequenceEqual(updated)) throw new InvalidOperationException();
            }

            phase = "migration commit";
            await transaction.CommitAsync(ct);
            if (pending.Length == 0) logger.LogInformation("Prism database schema is up to date; no migrations applied.");
            else logger.LogInformation("Prism database schema upgraded: {MigrationCount} migration(s), ending at {MigrationId}.",
                pending.Length, pending[^1]);
            return true;
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or OperationCanceledException or ArgumentException or InvalidOperationException)
        {
            logger.LogError("Prism startup migration blocked at {Phase}. Startup stopped; verify the target, database access and migration history before relaunching.", phase);
            return false;
        }
    }

    /// <summary>Confirms the explicitly opted-in endpoint and requires certificate verification off loopback.</summary>
    internal static NpgsqlConnectionStringBuilder VerifiedTarget(IConfiguration config)
    {
        var host = config["Database:ExpectedHost"];
        var database = config["Database:ExpectedName"];
        var port = config["Database:ExpectedPort"] ?? "5432";
        var target = new NpgsqlConnectionStringBuilder(config.GetConnectionString("DevPrism"));
        if (string.IsNullOrWhiteSpace(host) || host.IndexOfAny([',', '/', '\\']) >= 0
            || string.IsNullOrWhiteSpace(database) || string.IsNullOrWhiteSpace(target.Username)
            || !string.Equals(target.Host, host, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(target.Database, database, StringComparison.Ordinal)
            || !int.TryParse(port, out var expectedPort) || expectedPort != target.Port
            || (host is not ("localhost" or "127.0.0.1" or "::1") && target.SslMode != SslMode.VerifyFull))
            throw new InvalidOperationException();

        target.Pooling = false;
        target.Timeout = 20;
        target.IncludeErrorDetail = false;
        return target;
    }

    /// <summary>Allows predefined DDL that does not rewrite or tighten existing data; other changes are manual.</summary>
    private static bool IsAdditive(IEnumerable<MigrationOperation> operations)
    {
        var created = new HashSet<string>(StringComparer.Ordinal);
        foreach (var operation in operations)
        {
            switch (operation)
            {
                case CreateTableOperation { Schema: null or "public" } table when created.Add(table.Name):
                case AddColumnOperation { Schema: null or "public", IsNullable: true, DefaultValue: null,
                    DefaultValueSql: null, ComputedColumnSql: null }:
                case CreateIndexOperation { Schema: null or "public" } index when created.Contains(index.Table):
                    break;
                default:
                    return false;
            }
        }
        return true;
    }
}
