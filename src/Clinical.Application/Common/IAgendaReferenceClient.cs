namespace Clinical.Application.Common;

public enum AgendaAppointmentStatus
{
    Unspecified = 0,
    Programada = 1,
    Confirmada = 2,
    EnCurso = 3,
    Completada = 4,
    Cancelada = 5,
    NoAsistio = 6
}

public sealed record AgendaAppointmentReference(
    Guid TenantId,
    Guid AppointmentId,
    Guid PatientId,
    Guid SpecialistId,
    AgendaAppointmentStatus Status);

public interface IAgendaReferenceClient
{
    Task<AgendaAppointmentReference?> GetAppointmentReferenceAsync(
        Guid tenantId,
        Guid appointmentId,
        string? correlationId,
        CancellationToken cancellationToken);
}
