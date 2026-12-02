using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Clinical.Application.Common;
using Clinical.Application.Features.Tenants.EnsureClinicalTenantReady;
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
    private string _trustDir = string.Empty;
    private string _tenant1Password = string.Empty;
    private string _tenant2Password = string.Empty;
    private string _tenant1Host = "127.0.0.1";
    private int _tenant1Port;
    private string _tenant2Host = "127.0.0.1";
    private int _tenant2Port;
    private X509Certificate2? _commonCaCert;
    private RSA? _commonCaKey;
    private X509Certificate2? _legacyCaCert;
    private RSA? _legacyCaKey;
    private X509Certificate2? _untrustedCaCert;
    private RSA? _untrustedCaKey;

    public Guid Tenant1Id { get; } = Guid.Parse("10000000-0000-7000-8000-000000000001");
    public Guid Tenant2Id { get; } = Guid.Parse("20000000-0000-7000-8000-000000000002");

    public Guid Tenant1OperationId { get; } = Guid.Parse("11111111-1111-7111-8111-111111111101");
    public Guid Tenant2OperationId { get; } = Guid.Parse("22222222-2222-7222-8222-222222222202");

    public string Tenant1InfraRef => $"saas-tenant-databases/pg-{Tenant1Id:N}@uid-t1-0001";
    public string Tenant2InfraRef => $"saas-tenant-databases/pg-{Tenant2Id:N}@uid-t2-0002";

    public string ConnectionsDirectory => _connectionsDir;
    public string KeysDirectory => _keysDir;
    public string TrustDirectory => _trustDir;
    public string CommonCaPath => Path.Combine(_trustDir, "ca.crt");
    public string LegacyCaPath => Path.Combine(_trustDir, "legacy-lab-ca.crt");
    public string UntrustedCaPath => Path.Combine(_trustDir, "untrusted-ca.crt");

    public string Tenant1Host => _tenant1Host;
    public int Tenant1Port => _tenant1Port;
    public string Tenant2Host => _tenant2Host;
    public int Tenant2Port => _tenant2Port;

    public string Tenant1ConnectionString { get; private set; } = string.Empty;
    public string Tenant2ConnectionString { get; private set; } = string.Empty;
    public string Tenant1KeyBase64 { get; private set; } = string.Empty;
    public string Tenant2KeyBase64 { get; private set; } = string.Empty;
    public byte[] Tenant1KeyFingerprint { get; private set; } = [];
    public byte[] Tenant2KeyFingerprint { get; private set; } = [];

    public async ValueTask InitializeAsync()
    {
        _secretsRootDir = Path.Combine(Path.GetTempPath(), $"clinical-it-{Guid.NewGuid():N}");
        _connectionsDir = Path.Combine(_secretsRootDir, "connections");
        _keysDir = Path.Combine(_secretsRootDir, "keys");
        _trustDir = Path.Combine(_secretsRootDir, "trust");
        Directory.CreateDirectory(_connectionsDir);
        Directory.CreateDirectory(_keysDir);
        Directory.CreateDirectory(_trustDir);

        (_commonCaCert, _commonCaKey) = CreateCertificateAuthority("CN=saas-vital-test-common-ca");
        (_legacyCaCert, _legacyCaKey) = CreateCertificateAuthority("CN=saas-vital-test-legacy-ca");
        (_untrustedCaCert, _untrustedCaKey) = CreateCertificateAuthority("CN=saas-vital-test-untrusted-ca");

        File.WriteAllText(CommonCaPath, _commonCaCert.ExportCertificatePem());
        File.WriteAllText(LegacyCaPath, _legacyCaCert.ExportCertificatePem());
        File.WriteAllText(UntrustedCaPath, _untrustedCaCert.ExportCertificatePem());

        _tenant1Password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        _tenant2Password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

        var (cert1, key1) = CreateSignedServerCertificate(
            "localhost",
            _commonCaCert,
            _commonCaKey,
            ["localhost", "host.docker.internal", $"pg-{Tenant1Id:N}-rw.saas-tenant-databases.svc"],
            [IPAddress.Loopback]);

        var (cert2, key2) = CreateSignedServerCertificate(
            "localhost",
            _commonCaCert,
            _commonCaKey,
            ["localhost", "host.docker.internal", $"pg-{Tenant2Id:N}-rw.saas-tenant-databases.svc"],
            [IPAddress.Loopback]);

        _tenant1Container = BuildTlsPostgresContainer(_tenant1Password, cert1, key1);
        _tenant2Container = BuildTlsPostgresContainer(_tenant2Password, cert2, key2);

        await Task.WhenAll(_tenant1Container.StartAsync(), _tenant2Container.StartAsync());

        _tenant1Host = _tenant1Container.Hostname;
        _tenant1Port = _tenant1Container.GetMappedPublicPort(5432);
        _tenant2Host = _tenant2Container.Hostname;
        _tenant2Port = _tenant2Container.GetMappedPublicPort(5432);

        Tenant1ConnectionString = BuildVerifyFullConnectionString(_tenant1Host, _tenant1Port, _tenant1Password, CommonCaPath);
        Tenant2ConnectionString = BuildVerifyFullConnectionString(_tenant2Host, _tenant2Port, _tenant2Password, CommonCaPath);

        File.WriteAllText(
            Path.Combine(_connectionsDir, $"{Tenant1Id:D}.connection"),
            BuildRequireConnectionString(_tenant1Host, _tenant1Port, _tenant1Password));
        File.WriteAllText(
            Path.Combine(_connectionsDir, $"{Tenant2Id:D}.connection"),
            BuildRequireConnectionString(_tenant2Host, _tenant2Port, _tenant2Password));

        var key1Bytes = RandomNumberGenerator.GetBytes(32);
        var key2Bytes = RandomNumberGenerator.GetBytes(32);
        Tenant1KeyBase64 = Convert.ToBase64String(key1Bytes);
        Tenant2KeyBase64 = Convert.ToBase64String(key2Bytes);
        Tenant1KeyFingerprint = ClinicalEncryptionKeyFingerprint.Compute(Tenant1Id, 1, key1Bytes);
        Tenant2KeyFingerprint = ClinicalEncryptionKeyFingerprint.Compute(Tenant2Id, 1, key2Bytes);

        File.WriteAllText(Path.Combine(_keysDir, $"{Tenant1Id:D}.v1.key"), Tenant1KeyBase64);
        File.WriteAllText(Path.Combine(_keysDir, $"{Tenant2Id:D}.v1.key"), Tenant2KeyBase64);

        await ApplyMigrationsAndInitializeMetadataAsync(
            Tenant1ConnectionString,
            Tenant1Id,
            Tenant1InfraRef,
            Tenant1OperationId,
            Tenant1OperationId.ToString("D"),
            1u,
            Tenant1KeyFingerprint);

        await ApplyMigrationsAndInitializeMetadataAsync(
            Tenant2ConnectionString,
            Tenant2Id,
            Tenant2InfraRef,
            Tenant2OperationId,
            Tenant2OperationId.ToString("D"),
            1u,
            Tenant2KeyFingerprint);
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

        _commonCaCert?.Dispose();
        _commonCaKey?.Dispose();
        _legacyCaCert?.Dispose();
        _legacyCaKey?.Dispose();
        _untrustedCaCert?.Dispose();
        _untrustedCaKey?.Dispose();

        if (!string.IsNullOrWhiteSpace(_secretsRootDir) && Directory.Exists(_secretsRootDir))
        {
            Directory.Delete(_secretsRootDir, recursive: true);
        }
    }

    public ServiceProvider BuildServiceProvider(
        string? connectionsDirectory = null,
        string? keysDirectory = null,
        ILoggerProvider? extraLoggerProvider = null,
        string? trustDirectory = null,
        IReadOnlyDictionary<Guid, (string Host, int Port)>? destinationAllowList = null)
    {
        var configMap = new Dictionary<string, string?>
        {
            [$"{TenantDatabasesOptions.SectionName}:{nameof(TenantDatabasesOptions.SecretsDirectory)}"] = connectionsDirectory ?? _connectionsDir,
            [$"{TenantDatabasesOptions.SectionName}:{nameof(TenantDatabasesOptions.TrustDirectory)}"] = trustDirectory ?? _trustDir,
            [$"{TenantDatabasesOptions.SectionName}:{nameof(TenantDatabasesOptions.AllowedPort)}"] = "0",
            [$"{TenantEncryptionOptions.SectionName}:{nameof(TenantEncryptionOptions.KeysDirectory)}"] = keysDirectory ?? _keysDir
        };

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(configMap)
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

        var allowMap = destinationAllowList is not null
            ? new Dictionary<Guid, (string Host, int Port)>(destinationAllowList)
            : new Dictionary<Guid, (string Host, int Port)>
            {
                [Tenant1Id] = (_tenant1Host, _tenant1Port),
                [Tenant2Id] = (_tenant2Host, _tenant2Port)
            };

        services.AddSingleton<ITenantDestinationPolicy>(new TestTenantDestinationPolicy(allowMap));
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

    public async Task RestoreTenantMetadataAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var (connStr, infraRef, opId, fp) = tenantId == Tenant1Id
            ? (Tenant1ConnectionString, Tenant1InfraRef, Tenant1OperationId, Tenant1KeyFingerprint)
            : (Tenant2ConnectionString, Tenant2InfraRef, Tenant2OperationId, Tenant2KeyFingerprint);

        await using var conn = new NpgsqlConnection(connStr);
        await conn.OpenAsync(cancellationToken);
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO clinical.tenant_metadata (
                singleton_id,
                tenant_id,
                initialized_at_utc,
                infrastructure_resource_ref,
                initial_provisioning_operation_id,
                initial_provisioning_request_id,
                encryption_key_version,
                encryption_key_fingerprint)
            VALUES (1, @tenantId, @initializedAtUtc, @infraRef, @opId, @reqId, @keyVer, @fp)
            ON CONFLICT (singleton_id) DO NOTHING;
            """,
            conn);
        cmd.Parameters.AddWithValue("tenantId", tenantId);
        cmd.Parameters.AddWithValue("initializedAtUtc", DateTimeOffset.UtcNow);
        cmd.Parameters.AddWithValue("infraRef", infraRef);
        cmd.Parameters.AddWithValue("opId", opId);
        cmd.Parameters.AddWithValue("reqId", opId.ToString("D"));
        cmd.Parameters.AddWithValue("keyVer", 1L);
        cmd.Parameters.AddWithValue("fp", fp);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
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

        return $"Host={host};Port={port};Database={databaseName};Username=clinical_owner;Password={password};SslMode=VerifyFull;Root Certificate={CommonCaPath}";
    }

    internal async Task<PreparedPostgresContainerHandle> StartEmptyTlsPostgresContainerAsync(
        Guid tenantId,
        CaAuthorityKind authorityKind = CaAuthorityKind.Common,
        IReadOnlyList<string>? customDnsSans = null,
        bool includeLoopbackIpSan = true,
        CancellationToken cancellationToken = default)
    {
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var (caCert, caKey) = authorityKind switch
        {
            CaAuthorityKind.Common => (_commonCaCert!, _commonCaKey!),
            CaAuthorityKind.Legacy => (_legacyCaCert!, _legacyCaKey!),
            CaAuthorityKind.Untrusted => (_untrustedCaCert!, _untrustedCaKey!),
            _ => throw new ArgumentOutOfRangeException(nameof(authorityKind))
        };

        var dnsSans = customDnsSans ?? ["localhost", "host.docker.internal", $"pg-{tenantId:N}-rw.saas-tenant-databases.svc"];
        var ipSans = includeLoopbackIpSan ? new[] { IPAddress.Loopback } : Array.Empty<IPAddress>();
        var (certPem, keyPem) = CreateSignedServerCertificate("localhost", caCert, caKey, dnsSans, ipSans);

        var container = BuildTlsPostgresContainer(password, certPem, keyPem);
        await container.StartAsync(cancellationToken);

        var host = container.Hostname;
        var port = container.GetMappedPublicPort(5432);
        return new PreparedPostgresContainerHandle(
            container,
            host,
            port,
            password,
            BuildRequireConnectionString(host, port, password),
            BuildVerifyFullConnectionString(host, port, password, CommonCaPath));
    }

    internal static (string CertPem, string KeyPem) CreateSignedServerCertificate(
        string commonName,
        X509Certificate2 issuerCert,
        RSA issuerKey,
        IEnumerable<string> dnsSans,
        IEnumerable<IPAddress> ipSans)
    {
        using var serverKey = RSA.Create(2048);
        var request = new CertificateRequest($"CN={commonName}", serverKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));

        var sanBuilder = new SubjectAlternativeNameBuilder();
        foreach (var dns in dnsSans)
        {
            sanBuilder.AddDnsName(dns);
        }

        foreach (var ip in ipSans)
        {
            sanBuilder.AddIpAddress(ip);
        }

        request.CertificateExtensions.Add(sanBuilder.Build());

        var serial = RandomNumberGenerator.GetBytes(12);
        serial[0] &= 0x7F;
        var now = DateTimeOffset.UtcNow;
        using var signedCert = request.Create(issuerCert, issuerCert.NotBefore, issuerCert.NotAfter, serial);
        return (signedCert.ExportCertificatePem(), serverKey.ExportPkcs8PrivateKeyPem());
    }

    private static (X509Certificate2 Cert, RSA Key) CreateCertificateAuthority(string subjectName)
    {
        var key = RSA.Create(2048);
        var request = new CertificateRequest(subjectName, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        var now = DateTimeOffset.UtcNow;
        var cert = request.CreateSelfSigned(now.AddMinutes(-10), now.AddDays(30));
        return (cert, key);
    }

    private static async Task ResetDatabaseAsync(string connectionString, CancellationToken cancellationToken)
    {
        const string sql = """
            TRUNCATE TABLE
                clinical.clinical_indications,
                clinical.clinical_note_addenda,
                clinical.clinical_notes,
                clinical.clinical_encounters,
                clinical.patient_preparation_addenda,
                clinical.patient_preparations,
                clinical.clinical_history_blood_type_changes,
                clinical.treating_specialist_assignments,
                clinical.clinical_audit_events,
                clinical.primary_specialist_assignments,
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

    private async Task ApplyMigrationsAndInitializeMetadataAsync(
        string connectionString,
        Guid tenantId,
        string infraRef,
        Guid operationId,
        string requestId,
        uint keyVersion,
        byte[] keyFingerprint)
    {
        await using var dbContext = CreateDbContext(connectionString);
        await dbContext.Database.MigrateAsync();

        const string insertSql = """
            INSERT INTO clinical.tenant_metadata (
                singleton_id,
                tenant_id,
                initialized_at_utc,
                infrastructure_resource_ref,
                initial_provisioning_operation_id,
                initial_provisioning_request_id,
                encryption_key_version,
                encryption_key_fingerprint)
            VALUES (1, @tenantId, @initializedAtUtc, @infraRef, @opId, @reqId, @keyVer, @fp)
            ON CONFLICT (singleton_id) DO NOTHING;
            """;

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(insertSql, conn);
        cmd.Parameters.AddWithValue("tenantId", tenantId);
        cmd.Parameters.AddWithValue("initializedAtUtc", DateTimeOffset.UtcNow);
        cmd.Parameters.AddWithValue("infraRef", infraRef);
        cmd.Parameters.AddWithValue("opId", operationId);
        cmd.Parameters.AddWithValue("reqId", requestId);
        cmd.Parameters.AddWithValue("keyVer", checked((long)keyVersion));
        cmd.Parameters.AddWithValue("fp", keyFingerprint);
        await cmd.ExecuteNonQueryAsync();
    }

    private static string BuildRequireConnectionString(string host, int port, string password) =>
        $"Host={host};Port={port};Database=clinical;Username=clinical_owner;Password={password};SslMode=Require;Timeout=5;Command Timeout=15";

    private static string BuildVerifyFullConnectionString(string host, int port, string password, string rootCaPath) =>
        $"Host={host};Port={port};Database=clinical;Username=clinical_owner;Password={password};SslMode=VerifyFull;Root Certificate={rootCaPath};Timeout=5;Command Timeout=15";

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

    internal enum CaAuthorityKind
    {
        Common,
        Legacy,
        Untrusted
    }

    internal sealed class PreparedPostgresContainerHandle(
        IContainer container,
        string host,
        int port,
        string password,
        string requireConnectionString,
        string verifyFullConnectionString) : IAsyncDisposable
    {
        public IContainer Container { get; } = container;
        public string Host { get; } = host;
        public int Port { get; } = port;
        public string Password { get; } = password;
        public string RequireConnectionString { get; } = requireConnectionString;
        public string VerifyFullConnectionString { get; } = verifyFullConnectionString;

        public ValueTask DisposeAsync() => Container.DisposeAsync();
    }

    private sealed class TestTenantDestinationPolicy(IReadOnlyDictionary<Guid, (string Host, int Port)> allowed)
        : ITenantDestinationPolicy
    {
        public void ValidateDestination(
            Guid tenantId,
            string host,
            int port,
            InfrastructureResourceReference? expectedInfrastructureRef)
        {
            if (allowed.Count == 0)
            {
                return;
            }

            if (allowed.TryGetValue(tenantId, out var expected)
                && string.Equals(expected.Host, host.Trim(), StringComparison.OrdinalIgnoreCase)
                && expected.Port == port)
            {
                return;
            }

            throw new ClinicalApplicationException(
                ClinicalErrorCode.TenantIdentityMismatch,
                "Target database host or port does not match expected test tenant endpoint.",
                "CLINICAL_DESTINATION_HOST_MISMATCH");
        }
    }
}
