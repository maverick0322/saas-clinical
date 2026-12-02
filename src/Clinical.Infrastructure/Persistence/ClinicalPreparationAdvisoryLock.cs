using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Clinical.Application.Common;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Clinical.Infrastructure.Persistence;

/// <summary>
/// Holds a PostgreSQL session-level advisory lock (<c>pg_try_advisory_lock</c>) over the active physical connection
/// so concurrent replicas serialize per-tenant database preparation cleanly without external locks.
/// </summary>
internal sealed class ClinicalPreparationAdvisoryLock : IAsyncDisposable
{
    private static readonly byte[] LockDomainPrefix =
        Encoding.UTF8.GetBytes("saas-vital/clinical/prep-lock/v1");

    private readonly NpgsqlConnection _connection;
    private readonly long _lockKey;
    private readonly Guid _tenantId;
    private readonly ILogger _logger;
    private bool _released;

    private ClinicalPreparationAdvisoryLock(
        NpgsqlConnection connection,
        long lockKey,
        Guid tenantId,
        ILogger logger)
    {
        _connection = connection;
        _lockKey = lockKey;
        _tenantId = tenantId;
        _logger = logger;
    }

    public static async Task<ClinicalPreparationAdvisoryLock> AcquireAsync(
        NpgsqlConnection connection,
        Guid tenantId,
        TimeSpan waitBudget,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var lockKey = ComputeAdvisoryLockKey(tenantId);
        var deadline = DateTimeOffset.UtcNow.Add(waitBudget > TimeSpan.Zero ? waitBudget : TimeSpan.FromMilliseconds(500));

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            await using (var cmd = new NpgsqlCommand("SELECT pg_try_advisory_lock(@lockKey);", connection))
            {
                cmd.Parameters.AddWithValue("lockKey", lockKey);
                var result = await cmd.ExecuteScalarAsync(cancellationToken);
                if (result is true)
                {
                    return new ClinicalPreparationAdvisoryLock(connection, lockKey, tenantId, logger);
                }
            }

            var remaining = deadline - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                logger.LogWarning(
                    "Tenant database preparation lock contention for TenantId={TenantId}.",
                    tenantId);
                throw new ClinicalApplicationException(
                    ClinicalErrorCode.PreparationContention,
                    "Another tenant preparation operation is currently in progress.",
                    "CLINICAL_PREPARATION_BUSY");
            }

            var delay = remaining < TimeSpan.FromMilliseconds(50)
                ? remaining
                : TimeSpan.FromMilliseconds(50);
            await Task.Delay(delay, cancellationToken);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_released)
        {
            return;
        }

        _released = true;
        try
        {
            await using var cmd = new NpgsqlCommand("SELECT pg_advisory_unlock(@lockKey);", _connection);
            cmd.Parameters.AddWithValue("lockKey", _lockKey);
            await cmd.ExecuteScalarAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "Failed to release PostgreSQL preparation advisory lock cleanly for TenantId={TenantId} (ExceptionType={ExceptionType}).",
                _tenantId,
                ex.GetType().Name);
        }
    }

    internal static long ComputeAdvisoryLockKey(Guid tenantId)
    {
        const int uuidBytes = 16;
        Span<byte> input = stackalloc byte[LockDomainPrefix.Length + 1 + uuidBytes];
        LockDomainPrefix.CopyTo(input);
        input[LockDomainPrefix.Length] = 0x00;
        tenantId.TryWriteBytes(input[(LockDomainPrefix.Length + 1)..], bigEndian: true, out _);

        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(input, hash);
        return BinaryPrimitives.ReadInt64BigEndian(hash[..8]);
    }
}
