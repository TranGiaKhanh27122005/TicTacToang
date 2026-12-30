using System.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TicTacToang.Infrastructure.Persistence;

if (args.Length == 3 && args[0] == "--inspect-tls")
{
    try
    {
        using var tcp = new System.Net.Sockets.TcpClient();
        await tcp.ConnectAsync(args[1], 5432);
        using var stream = tcp.GetStream();
        await stream.WriteAsync(new byte[] { 0, 0, 0, 8, 4, 210, 22, 47 });
        if (stream.ReadByte() != 'S') throw new InvalidOperationException("PostgreSQL did not accept TLS.");
        using var tls = new System.Net.Security.SslStream(stream, false, (_, _, chain, errors) =>
        {
            Console.WriteLine($"TLS policy errors: {errors}");
            if (chain is not null)
                foreach (var status in chain.ChainStatus)
                    Console.WriteLine($"Chain status: {status.Status}: {status.StatusInformation.Trim()}");
            return false;
        });
        using var root = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(File.ReadAllText(args[2]));
        var policy = new System.Security.Cryptography.X509Certificates.X509ChainPolicy();
        policy.TrustMode = System.Security.Cryptography.X509Certificates.X509ChainTrustMode.CustomRootTrust;
        policy.CustomTrustStore.Add(root);
        policy.RevocationMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck;
        await tls.AuthenticateAsClientAsync(new System.Net.Security.SslClientAuthenticationOptions
        {
            TargetHost = args[1],
            CertificateChainPolicy = policy
        });
    }
    catch (System.Security.Authentication.AuthenticationException)
    {
        Console.WriteLine("TLS inspection complete; connection deliberately rejected without sending credentials.");
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"TLS inspection failed: {ex.GetType().Name}: {ex.Message}");
        return 1;
    }
    return 0;
}

if ((args.Length != 1 && !(args.Length == 2 && (args[1] == "--check-connection" || args[1] == "--check-source"))) || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TICTACTOANG_TRANSFER_POSTGRES")))
{
    Console.Error.WriteLine("Usage: set TICTACTOANG_TRANSFER_POSTGRES and pass the source SQLite path as the only argument.");
    return 1;
}

var sourcePath = Path.GetFullPath(args[0]);
if (!File.Exists(sourcePath))
{
    Console.Error.WriteLine("The source SQLite database was not found.");
    return 1;
}

var sqliteConnection = new SqliteConnectionStringBuilder { DataSource = sourcePath, Mode = SqliteOpenMode.ReadOnly }.ToString();
var sourceOptions = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(sqliteConnection).Options;
var targetOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
    .UseNpgsql(Environment.GetEnvironmentVariable("TICTACTOANG_TRANSFER_POSTGRES")!).Options;

var stage = "initializing contexts";
try
{
    await using var source = new ApplicationDbContext(sourceOptions);
    await using var target = new ApplicationDbContext(targetOptions);
    stage = "opening SQLite source";
    await source.Database.OpenConnectionAsync();
    stage = "opening PostgreSQL target";
    await target.Database.OpenConnectionAsync();

    if (args.Length == 2 && args[1] == "--check-connection")
    {
        await using var check = target.Database.GetDbConnection().CreateCommand();
        check.CommandText = "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE'";
        Console.WriteLine($"Connection verified. Public tables: {await check.ExecuteScalarAsync()}");
        return 0;
    }

    stage = "reading SQLite schema";
    var sourceTables = new HashSet<string>(StringComparer.Ordinal);
    await using (var command = source.Database.GetDbConnection().CreateCommand())
    {
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table'";
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) sourceTables.Add(reader.GetString(0));
    }

    string[] required = ["Players", "Tenants", "Matches", "Rooms", "FriendRequests", "Friendships", "RoomInvites", "AiAnalysisAudits", "MembershipTransactions", "ApplicationStates"];
    var missing = required.Where(table => !sourceTables.Contains(table)).ToArray();
    if (missing.Length != 0) throw new InvalidOperationException($"Source schema is missing required tables: {string.Join(", ", missing)}.");

    if (args.Length == 2 && args[1] == "--check-source")
    {
        stage = "starting SQLite read transaction";
        await using var readTransaction = ((SqliteConnection)source.Database.GetDbConnection()).BeginTransaction(deferred: true);
        await source.Database.UseTransactionAsync(readTransaction);
        stage = "reading SQLite records";
        await CheckSourceAsync(source.ApplicationStates, "ApplicationStates");
        await CheckSourceAsync(source.Tenants, "Tenants");
        await CheckSourceAsync(source.Players, "Players");
        await CheckSourceAsync(source.Matches, "Matches");
        await CheckSourceAsync(source.Rooms, "Rooms");
        await CheckSourceAsync(source.FriendRequests, "FriendRequests");
        await CheckSourceAsync(source.Friendships, "Friendships");
        await CheckSourceAsync(source.RoomInvites, "RoomInvites");
        await CheckSourceAsync(source.AiAnalysisAudits, "AiAnalysisAudits");
        await CheckSourceAsync(source.MembershipTransactions, "MembershipTransactions");
        if (sourceTables.Contains("SiteActivityDaily")) await CheckSourceAsync(source.SiteActivityDaily, "SiteActivityDaily");
        if (sourceTables.Contains("AnalyticsCopilotCache")) await CheckSourceAsync(source.AnalyticsCopilotCache, "AnalyticsCopilotCache");
        if (sourceTables.Contains("AnalyticsQueryAudits")) await CheckSourceAsync(source.AnalyticsQueryAudits, "AnalyticsQueryAudits");
        await readTransaction.CommitAsync();
        Console.WriteLine("Source read check complete. No destination changes were made.");
        return 0;
    }

    await using (var command = target.Database.GetDbConnection().CreateCommand())
    {
        command.CommandText = "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE'";
        if (Convert.ToInt64(await command.ExecuteScalarAsync()) != 0)
            throw new InvalidOperationException("Destination must be a new empty PostgreSQL database; no existing tables may be overwritten.");
    }

    // Schema creation happens before the row transaction. A failed transfer leaves an empty schema.
    if (!await target.Database.EnsureCreatedAsync()) throw new InvalidOperationException("Could not create the destination schema.");
    await using var sourceTransaction = ((SqliteConnection)source.Database.GetDbConnection()).BeginTransaction(deferred: true);
    await source.Database.UseTransactionAsync(sourceTransaction);
    await using var targetTransaction = await target.Database.BeginTransactionAsync();

    await CopyAsync(source.ApplicationStates, target.ApplicationStates, target, "ApplicationStates");
    await CopyAsync(source.Tenants, target.Tenants, target, "Tenants");
    await CopyAsync(source.Players, target.Players, target, "Players");
    await CopyAsync(source.Matches, target.Matches, target, "Matches");
    await CopyAsync(source.Rooms, target.Rooms, target, "Rooms");
    await CopyAsync(source.FriendRequests, target.FriendRequests, target, "FriendRequests");
    await CopyAsync(source.Friendships, target.Friendships, target, "Friendships");
    await CopyAsync(source.RoomInvites, target.RoomInvites, target, "RoomInvites");
    await CopyAsync(source.AiAnalysisAudits, target.AiAnalysisAudits, target, "AiAnalysisAudits");
    await CopyAsync(source.MembershipTransactions, target.MembershipTransactions, target, "MembershipTransactions");
    if (sourceTables.Contains("SiteActivityDaily")) await CopyAsync(source.SiteActivityDaily, target.SiteActivityDaily, target, "SiteActivityDaily");
    if (sourceTables.Contains("AnalyticsCopilotCache")) await CopyAsync(source.AnalyticsCopilotCache, target.AnalyticsCopilotCache, target, "AnalyticsCopilotCache");
    if (sourceTables.Contains("AnalyticsQueryAudits")) await CopyAsync(source.AnalyticsQueryAudits, target.AnalyticsQueryAudits, target, "AnalyticsQueryAudits");

    await sourceTransaction.CommitAsync();
    await targetTransaction.CommitAsync();
    Console.WriteLine("Transfer committed. The SQLite source was opened read-only and was not modified.");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Stage: {stage}");
    Console.Error.WriteLine($"Transfer failed ({ex.GetType().Name}). Verify the destination before retrying: it may contain an empty schema, or the commit outcome may be uncertain.");
    for (var cause = ex; cause is not null; cause = cause.InnerException)
    {
        Console.Error.WriteLine($"Cause type: {cause.GetType().FullName}");
        if (cause is PostgresException postgres)
            Console.Error.WriteLine($"PostgreSQL SQLSTATE: {postgres.SqlState}");
        if (cause is SqliteException sqlite)
            Console.Error.WriteLine($"SQLite error code: {sqlite.SqliteErrorCode}, extended: {sqlite.SqliteExtendedErrorCode}; detail: {sqlite.Message}");
        if (cause is System.Net.Sockets.SocketException socket)
            Console.Error.WriteLine($"Socket error: {socket.SocketErrorCode}");
        if (cause is System.Security.Authentication.AuthenticationException authentication)
        {
            var message = authentication.Message;
            var connectionString = Environment.GetEnvironmentVariable("TICTACTOANG_TRANSFER_POSTGRES");
            if (!string.IsNullOrEmpty(connectionString))
            {
                message = message.Replace(connectionString, "[redacted]", StringComparison.Ordinal);
                var password = new NpgsqlConnectionStringBuilder(connectionString).Password;
                if (!string.IsNullOrEmpty(password))
                    message = message.Replace(password, "[redacted]", StringComparison.Ordinal);
            }
            Console.Error.WriteLine($"TLS detail: {message}");
        }
    }
    return 1;
}

static async Task CheckSourceAsync<T>(DbSet<T> source, string name) where T : class
{
    var rows = await source.AsNoTracking().ToListAsync();
    Console.WriteLine($"{name}: {rows.Count} rows read.");
}

static async Task CopyAsync<T>(DbSet<T> source, DbSet<T> target, ApplicationDbContext targetContext, string name) where T : class
{
    var rows = await source.AsNoTracking().ToListAsync();
    foreach (var row in rows)
    {
        foreach (var property in typeof(T).GetProperties().Where(property => property.CanRead && property.CanWrite))
        {
            if (property.GetValue(row) is DateTimeOffset value) property.SetValue(row, value.ToUniversalTime());
        }
    }
    await target.AddRangeAsync(rows);
    await targetContext.SaveChangesAsync();
    targetContext.ChangeTracker.Clear();
    var written = await target.AsNoTracking().CountAsync();
    if (written != rows.Count) throw new InvalidOperationException($"Row count mismatch in {name}.");
    Console.WriteLine($"{name}: {written} rows verified.");
}
