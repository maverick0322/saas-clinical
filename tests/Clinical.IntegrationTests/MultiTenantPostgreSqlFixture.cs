using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Clinical.Infrastructure.DependencyInjection;
using Clinical.Infrastructure.Multitenancy;
using Clinical.Infrastructure.Persistence;
using Clinical.Infrastructure.Security;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;

namespace Clinical.IntegrationTests;

[CollectionDefinition(CollectionName)]
public sealed class MultiTenantPostgreSqlCollection : ICollectionFixture<MultiTenantPostgreSqlFixture>
{
    public const string CollectionName = "MultiTenantPostgreSql";
}

public sealed class MultiTenantPostgreSqlFixture : IAsyncLifetime
{
    private IContainer? _tenant1Container;
    private IContainer? _tenant2Container;
    private string _secretsRootDir = string.Empty;
    private string _connectionsDir = string.Empty;
    private string _keysDir = string.Empty;
    private string _tenant1Password = string.Empty;
    private string _tenant2Password = string.Empty;
    private string _tenant1Host = "127.0.0.1";
    private int _tenant1Port;
    private string _tenant2Host = "127.0.0.1";
    private int _tenant2Port;

    public Guid Tenant1Id { get; } = Guid.Parse("10000000-0000-7000-8000-000000000001");
    public Guid Tenant2Id { get; } = Guid.Parse("20000000-0000-7000-8000-000000000002");

    public string ConnectionsDirectory => _connectionsDir;
    public string KeysDirectory => _keysDir;

    public string Tenant1ConnectionString { get; private set; } = string.Empty;
    public string Tenant2ConnectionString { get; private set; } = string.Empty;
    public string Tenant1KeyBase64 { get; private set; } = string.Empty;
    public string Tenant2KeyBase64 { get; private set; } = string.Empty;

    public async ValueTask InitializeAsync()
    {
        _secretsRootDir = Path.Combine(Path.GetTempPath(), $"clinical-it-{Guid.NewGuid():N}");
        _connectionsDir = Path.Combine(_secretsRootDir, "connections");
        _keysDir = Path.Combine(_secretsRootDir, "keys");
        Directory.CreateDirectory(_connectionsDir);
        Directory.CreateDirectory(_keysDir);

        _tenant1Password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        _tenant2Password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

        var (cert1, key1) = CreateEphemeralServerCertificate("pg-tenant-1.local");
        var (cert2, key2) = CreateEphemeralServerCertificate("pg-tenant-2.local");

        _tenant1Container = BuildTlsPostgresContainer(_tenant1Password, cert1, key1);
        _tenant2Container = BuildTlsPostgresContainer(_tenant2Password, cert2, key2);

        await Task.WhenAll(_tenant1Container.StartAsync(), _tenant2Container.StartAsync());

        _tenant1Host = _tenant1Container.Hostname;
        _tenant1Port = _tenant1Container.GetMappedPublicPort(5432);
        _tenant2Host = _tenant2Container.Hostname;
        _tenant2Port = _tenant2Container.GetMappedPublicPort(5432);

        Tenant1ConnectionString = BuildClinicalConnectionString(_tenant1Host, _tenant1Port, _tenant1Password);
        Tenant2ConnectionString = BuildClinicalConnectionString(_tenant2Host, _tenant2Port, _tenant2Password);

        File.WriteAllText(Path.Combine(_connectionsDir, $"{Tenant1Id:D}.connection"), Tenant1ConnectionString);
        File.WriteAllText(Path.Combine(_connectionsDir, $"{Tenant2Id:D}.connection"), Tenant2ConnectionString);

        Tenant1KeyBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        Tenant2KeyBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        File.WriteAllText(Path.Combine(_keysDir, $"{Tenant1Id:D}.v1.key"), Tenant1KeyBase64);
        File.WriteAllText(Path.Combine(_keysDir, $"{Tenant2Id:D}.v1.key"), Tenant2KeyBase64);

        await ApplyMigrationsAndInitializeMetadataAsync(Tenant1ConnectionString, Tenant1Id);
        await ApplyMigrationsAndInitializeMetadataAsync(Tenant2ConnectionString, Tenant2Id);
    }

    public async ValueTask DisposeAsync()
    {
        if (_tenant1Container is not null)
        {
            await _tenant1Container.DisposeAsync();
        }

        if (_tenant2Container is not null)
        {
            await _tenant2Container.DisposeAsync();
        }

        if (!string.IsNullOrWhiteSpace(_secretsRootDir) && Directory.Exists(_secretsRootDir))
        {
            Directory.Delete(_secretsRootDir, recursive: true);
        }
    }

    public ServiceProvider BuildServiceProvider(
        string? connectionsDirectory = null,
        string? keysDirectory = null,
        ILoggerProvider? extraLoggerProvider = null)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{TenantDatabasesOptions.SectionName}:{nameof(TenantDatabasesOptions.SecretsDirectory)}"] = connectionsDirectory ?? _connectionsDir,
                [$"{TenantEncryptionOptions.SectionName}:{nameof(TenantEncryptionOptions.KeysDirectory)}"] = keysDirectory ?? _keysDir
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging(logging =>
        {
            logging.ClearProviders();
            logging.SetMinimumLevel(LogLevel.Information);
            if (extraLoggerProvider is not null)
            {
                logging.AddProvider(extraLoggerProvider);
            }
        });
        services.AddClinicalCore(config);
        return services.BuildServiceProvider();
    }

    internal ClinicalDbContext CreateDbContext(string connectionString)
    {
        var options = new DbContextOptionsBuilder<ClinicalDbContext>()
            .UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable(
                    ClinicalDbContext.MigrationsHistoryTableName,
                    ClinicalDbContext.SchemaName))
            .Options;

        return new ClinicalDbContext(options);
    }

    public async Task ResetClinicalDataAsync(CancellationToken cancellationToken = default)
    {
        await ResetDatabaseAsync(Tenant1ConnectionString, cancellationToken);
        await ResetDatabaseAsync(Tenant2ConnectionString, cancellationToken);
    }

    public string BuildSwappedConnectionDirectory(Guid requestedTenantId, string targetConnectionString)
    {
        var dir = Path.Combine(_secretsRootDir, $"swap-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, $"{requestedTenantId:D}.connection"), targetConnectionString);
        return dir;
    }

    public async Task<string> CreateUninitializedClinicalDatabaseConnectionAsync(
        Guid tenantForContainer,
        string databaseName,
        CancellationToken cancellationToken = default)
    {
        var container = tenantForContainer == Tenant1Id ? _tenant1Container! : _tenant2Container!;
        var host = tenantForContainer == Tenant1Id ? _tenant1Host : _tenant2Host;
        var port = tenantForContainer == Tenant1Id ? _tenant1Port : _tenant2Port;
        var password = tenantForContainer == Tenant1Id ? _tenant1Password : _tenant2Password;

        await container.ExecAsync(
            [
                "su", "-", "postgres", "-c",
                $"psql -v ON_ERROR_STOP=1 -d postgres -c \"CREATE DATABASE \\\"{databaseName}\\\" OWNER clinical_owner;\""
            ],
            cancellationToken);

        return $"Host={host};Port={port};Database={databaseName};Username=clinical_owner;Password={password};SslMode=Require";
    }

    private static async Task ResetDatabaseAsync(string connectionString, CancellationToken cancellationToken)
    {
        const string sql = """
            TRUNCATE TABLE
                clinical.allergies,
                clinical.medical_history_entries,
                clinical.clinical_histories,
                clinical.clinical_records,
                clinical.patients;
            ALTER SEQUENCE clinical.patient_code_seq RESTART WITH 1;
            """;

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(cancellationToken);
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task ApplyMigrationsAndInitializeMetadataAsync(string connectionString, Guid tenantId)
    {
        await using var dbContext = CreateDbContext(connectionString);
        await dbContext.Database.MigrateAsync();

        const string insertSql = """
            INSERT INTO clinical.tenant_metadata (singleton_id, tenant_id, initialized_at_utc)
            VALUES (1, @tenantId, @initializedAtUtc)
            ON CONFLICT (singleton_id) DO NOTHING;
            """;

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(insertSql, conn);
        cmd.Parameters.AddWithValue("tenantId", tenantId);
        cmd.Parameters.AddWithValue("initializedAtUtc", DateTimeOffset.UtcNow);
        await cmd.ExecuteNonQueryAsync();
    }

    private static string BuildClinicalConnectionString(string host, int port, string password) =>
        $"Host={host};Port={port};Database=clinical;Username=clinical_owner;Password={password};SslMode=Require;Timeout=5;Command Timeout=15";

    private static IContainer BuildTlsPostgresContainer(string clinicalOwnerPassword, string certPem, string keyPem)
    {
        var startupScript = $$"""
            set -euo pipefail
            mkdir -p /tmp/pgssl /tmp/pgdata
            cat <<'EOF' > /tmp/pgssl/server.crt
            {{certPem.TrimEnd()}}
            EOF
            cat <<'EOF' > /tmp/pgssl/server.key
            {{keyPem.TrimEnd()}}
            EOF
            chown -R postgres:postgres /tmp/pgssl /tmp/pgdata
            chmod 600 /tmp/pgssl/server.key

            su - postgres -c "initdb -D /tmp/pgdata --auth=trust --encoding=UTF8 >/dev/null"
            cat >> /tmp/pgdata/postgresql.conf <<EOF
            listen_addresses = '*'
            port = 5432
            ssl = on
            ssl_cert_file = '/tmp/pgssl/server.crt'
            ssl_key_file = '/tmp/pgssl/server.key'
            password_encryption = 'scram-sha-256'
            EOF

            cat > /tmp/pgdata/pg_hba.conf <<EOF
            local all all trust
            hostssl clinical clinical_owner all scram-sha-256
            host all clinical_owner all reject
            host all all all scram-sha-256
            EOF

            su - postgres -c "pg_ctl -D /tmp/pgdata -l /tmp/pg.log start >/dev/null"
            su - postgres -c "psql -v ON_ERROR_STOP=1 -d postgres" <<SQL
            CREATE ROLE clinical_owner WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD '{{clinicalOwnerPassword}}';
            CREATE DATABASE clinical OWNER clinical_owner;
            SQL
            exec su - postgres -c "pg_ctl -D /tmp/pgdata stop >/dev/null && postgres -D /tmp/pgdata"
            """;

        return new ContainerBuilder("postgres:17-alpine")
            .WithPortBinding(5432, true)
            .WithCommand("sh", "-c", startupScript.Replace("\r\n", "\n", StringComparison.Ordinal))
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("database system is ready to accept connections"))
            .Build();
    }

    private static (string CertPem, string KeyPem) CreateEphemeralServerCertificate(string commonName)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest($"CN={commonName}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var now = DateTimeOffset.UtcNow;
        using var cert = request.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(2));
        return (cert.ExportCertificatePem(), rsa.ExportPkcs8PrivateKeyPem());
    }
}
