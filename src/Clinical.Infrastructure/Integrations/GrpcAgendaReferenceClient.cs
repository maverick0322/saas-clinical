using System.Security.Cryptography.X509Certificates;
using Clinical.Application.Common;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Saas.Contracts.AgendaReference.V1;

namespace Clinical.Infrastructure.Integrations;

internal sealed class GrpcAgendaReferenceClient(
    IOptions<AgendaGrpcClientOptions> optionsAccessor,
    TimeProvider timeProvider,
    ILogger<GrpcAgendaReferenceClient> logger)
    : IAgendaReferenceClient, IDisposable
{
    private readonly Lock _sync = new();
    private GrpcChannel? _channel;
    private X509Certificate2Collection? _customRoots;
    private AgendaReferenceService.AgendaReferenceServiceClient? _client;
    private string? _serviceKey;

    public async Task<AgendaAppointmentReference?> GetAppointmentReferenceAsync(
        Guid tenantId,
        Guid appointmentId,
        string? correlationId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (client, serviceKey, timeoutSeconds) = GetOrInitializeClient();

        var request = new GetAppointmentReferenceRequest
        {
            TenantId = tenantId.ToString("D"),
            AppointmentId = appointmentId.ToString("D")
        };

        var headers = new Metadata { { "x-internal-service-key", serviceKey } };
        if (!string.IsNullOrWhiteSpace(correlationId))
        {
            headers.Add("x-correlation-id", correlationId.Trim());
        }

        var deadline = timeProvider.GetUtcNow().UtcDateTime.AddSeconds(Math.Clamp(timeoutSeconds, 1, 30));

        try
        {
            var response = await client.GetAppointmentReferenceAsync(
                request,
                headers,
                deadline,
                cancellationToken);

            return MapReference(response, tenantId, appointmentId);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.Cancelled && cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("Agenda gRPC call was cancelled by caller.", ex, cancellationToken);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
        {
            return null;
        }
        catch (RpcException ex)
        {
            throw TranslateRpcException(ex, tenantId, appointmentId);
        }
    }

    private AgendaAppointmentReference MapReference(
        GetAppointmentReferenceResponse response,
        Guid expectedTenantId,
        Guid expectedAppointmentId)
    {
        if (!Guid.TryParseExact(response.TenantId, "D", out var respTenantId) ||
            !Guid.TryParseExact(response.AppointmentId, "D", out var respAppointmentId) ||
            !Guid.TryParseExact(response.PatientId, "D", out var respPatientId) ||
            !Guid.TryParseExact(response.SpecialistId, "D", out var respSpecialistId) ||
            respTenantId != expectedTenantId ||
            respAppointmentId != expectedAppointmentId ||
            respPatientId == Guid.Empty ||
            respSpecialistId == Guid.Empty)
        {
            logger.LogError(
                "Agenda GetAppointmentReference returned incoherent identifiers for tenant {TenantId} and appointment {AppointmentId}.",
                expectedTenantId,
                expectedAppointmentId);
            throw new ClinicalApplicationException(
                ClinicalErrorCode.TransientUnavailable,
                "Agenda service returned an incoherent appointment reference.",
                "CLINICAL_AGENDA_INCOHERENT_RESPONSE");
        }

        var status = response.Status switch
        {
            AppointmentStatus.Unspecified => AgendaAppointmentStatus.Unspecified,
            AppointmentStatus.Programada => AgendaAppointmentStatus.Programada,
            AppointmentStatus.Confirmada => AgendaAppointmentStatus.Confirmada,
            AppointmentStatus.EnCurso => AgendaAppointmentStatus.EnCurso,
            AppointmentStatus.Completada => AgendaAppointmentStatus.Completada,
            AppointmentStatus.Cancelada => AgendaAppointmentStatus.Cancelada,
            AppointmentStatus.NoAsistio => AgendaAppointmentStatus.NoAsistio,
            _ => AgendaAppointmentStatus.Unspecified
        };

        return new AgendaAppointmentReference(
            respTenantId,
            respAppointmentId,
            respPatientId,
            respSpecialistId,
            status);
    }

    private ClinicalApplicationException TranslateRpcException(RpcException ex, Guid tenantId, Guid appointmentId)
    {
        if (ex.StatusCode == StatusCode.DeadlineExceeded)
        {
            logger.LogWarning(
                "Agenda gRPC call timed out for tenant {TenantId}, appointment {AppointmentId}.",
                tenantId,
                appointmentId);
            return new ClinicalApplicationException(
                ClinicalErrorCode.OperationTimeout,
                "Agenda reference service timed out.",
                ex,
                "CLINICAL_AGENDA_TIMEOUT");
        }

        if (ex.StatusCode is StatusCode.InvalidArgument)
        {
            return new ClinicalApplicationException(
                ClinicalErrorCode.ValidationFailed,
                "Agenda rejected the appointment reference request.",
                ex,
                "CLINICAL_INVALID_APPOINTMENT_ID");
        }

        logger.LogError(
            "Agenda gRPC call failed with status {StatusCode} for tenant {TenantId}, appointment {AppointmentId}.",
            ex.StatusCode,
            tenantId,
            appointmentId);

        return new ClinicalApplicationException(
            ClinicalErrorCode.TransientUnavailable,
            "Agenda reference service is unavailable.",
            ex,
            "CLINICAL_AGENDA_UNAVAILABLE");
    }

    private (AgendaReferenceService.AgendaReferenceServiceClient Client, string ServiceKey, int TimeoutSeconds) GetOrInitializeClient()
    {
        lock (_sync)
        {
            var opts = optionsAccessor.Value;
            if (!opts.IsConfigured)
            {
                throw new ClinicalApplicationException(
                    ClinicalErrorCode.TransientUnavailable,
                    "Agenda gRPC client is not configured.",
                    "CLINICAL_AGENDA_NOT_CONFIGURED");
            }

            if (_client is not null && _serviceKey is not null)
            {
                return (_client, _serviceKey, opts.TimeoutSeconds);
            }

            var serviceKey = GrpcTlsClientChannelFactory.LoadUtf8ServiceKey(
                opts.InternalServiceKeyFilePath,
                AgendaGrpcClientOptions.MinimumServiceKeyBytes,
                "Agenda:InternalServiceKeyFilePath",
                logger);

            var (channel, roots) = GrpcTlsClientChannelFactory.CreateChannel(
                opts.GrpcAddress,
                opts.ServerCaCertificatePath,
                timeProvider,
                "Agenda",
                logger);

            _channel = channel;
            _customRoots = roots;
            _serviceKey = serviceKey;
            _client = new AgendaReferenceService.AgendaReferenceServiceClient(channel);

            return (_client, _serviceKey, opts.TimeoutSeconds);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _channel?.Dispose();
            _channel = null;
            _client = null;
            _serviceKey = null;
            GrpcTlsClientChannelFactory.DisposeCertificateCollection(_customRoots);
            _customRoots = null;
        }
    }
}
