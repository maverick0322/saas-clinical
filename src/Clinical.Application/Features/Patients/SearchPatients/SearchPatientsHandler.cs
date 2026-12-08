using Clinical.Application.Authorization;
using Clinical.Application.Common;
using Clinical.Domain.Common;
using Clinical.Domain.Patients;

namespace Clinical.Application.Features.Patients.SearchPatients;

public sealed record SearchPatientsQuery(
    string SearchTerm,
    int Page = 1,
    int PageSize = SearchPatientsHandler.DefaultPageSize);

public sealed class SearchPatientsHandler(IPatientPersistence persistence)
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 50;
    public const int MinimumNameSearchLength = 4;

    public Task<PatientSearchPage> HandleAsync(
        TenantExecutionContext context,
        SearchPatientsQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(query);

        return ExecuteSearchAsync(context, query, accessScope: null, enforceMinNameLength: false, cancellationToken);
    }

    public async Task<PatientSearchPage> HandleAuthorizedAsync(
        ClinicalAuthorizationContext authorization,
        SearchPatientsQuery query,
        IClinicalAuditWriter auditWriter,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authorization);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(auditWriter);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(authorization);
        var result = await ExecuteSearchAsync(
            authorization.ToExecutionContext(),
            query,
            scope,
            enforceMinNameLength: true,
            cancellationToken);

        await auditWriter.WriteAsync(
            authorization.TenantId,
            new ClinicalAuditEvent(
                Guid.CreateVersion7(),
                timeProvider.GetUtcNow(),
                authorization.AccountId,
                authorization.Role.ToString(),
                "SEARCH_PATIENTS",
                "Patient",
                null,
                ClinicalAuditOutcome.Succeeded,
                null,
                authorization.CorrelationId),
            cancellationToken);

        return result;
    }

    public async Task<PatientSearchPage> ListVisibleAsync(
        ClinicalAuthorizationContext authorization,
        string? searchTerm,
        int page,
        int pageSize,
        IClinicalAuditWriter auditWriter,
        TimeProvider timeProvider,
        CancellationToken cancellationToken,
        Guid? specialistId = null)
    {
        ArgumentNullException.ThrowIfNull(authorization);
        ArgumentNullException.ThrowIfNull(auditWriter);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var normalizedPage = page < 1 ? 1 : page;
        var normalizedSize = Math.Clamp(pageSize <= 0 ? 10 : pageSize, 1, MaxPageSize);
        var scope = ClinicalAuthorizationPolicy.ResolveVisiblePatientScope(authorization);
        if (specialistId.HasValue && specialistId.Value != Guid.Empty)
        {
            if (scope.AllowAllTenantPatients)
            {
                scope = ClinicalPatientAccessScope.ByActiveClinicalSpecialists(
                    new HashSet<Guid> { specialistId.Value });
            }
            else if (scope.AllowedSpecialistIds.Contains(specialistId.Value))
            {
                scope = ClinicalPatientAccessScope.ByActiveClinicalSpecialists(
                    new HashSet<Guid> { specialistId.Value });
            }
            else
            {
                scope = ClinicalPatientAccessScope.ByActiveClinicalSpecialists(new HashSet<Guid>());
            }
        }
        var trimmed = searchTerm?.Trim() ?? string.Empty;

        PatientSearchPage result;
        if (trimmed.Length == 0)
        {
            result = await persistence.SearchAsync(
                authorization.ToExecutionContext(),
                new PatientSearchCriteria(null, [], normalizedPage, normalizedSize),
                cancellationToken,
                scope);
        }
        else if (PatientCode.LooksLikePatientCode(trimmed))
        {
            result = await persistence.SearchAsync(
                authorization.ToExecutionContext(),
                new PatientSearchCriteria(trimmed, [], normalizedPage, normalizedSize),
                cancellationToken,
                scope);
        }
        else
        {
            var tokens = NameNormalizer.TokenizeSearchQuery(trimmed);
            result = tokens.Count == 0
                ? new PatientSearchPage([], 0, normalizedPage, normalizedSize)
                : await persistence.SearchAsync(
                    authorization.ToExecutionContext(),
                    new PatientSearchCriteria(null, tokens, normalizedPage, normalizedSize),
                    cancellationToken,
                    scope);
        }

        await auditWriter.WriteAsync(
            authorization.TenantId,
            new ClinicalAuditEvent(
                Guid.CreateVersion7(),
                timeProvider.GetUtcNow(),
                authorization.AccountId,
                authorization.Role.ToString(),
                "LIST_PATIENTS",
                "Patient",
                null,
                ClinicalAuditOutcome.Succeeded,
                null,
                authorization.CorrelationId),
            cancellationToken);

        return result;
    }

    private async Task<PatientSearchPage> ExecuteSearchAsync(
        TenantExecutionContext context,
        SearchPatientsQuery query,
        ClinicalPatientAccessScope? accessScope,
        bool enforceMinNameLength,
        CancellationToken cancellationToken)
    {
        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = Math.Clamp(query.PageSize, 1, MaxPageSize);

        var trimmed = query.SearchTerm?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            throw new ClinicalDomainException("INVALID_SEARCH_TERM", "Search term cannot be empty.");
        }

        if (PatientCode.LooksLikePatientCode(trimmed))
        {
            return await persistence.SearchAsync(
                context,
                new PatientSearchCriteria(trimmed, [], page, pageSize),
                cancellationToken,
                accessScope);
        }

        var tokens = NameNormalizer.TokenizeSearchQuery(trimmed);
        if (tokens.Count == 0)
        {
            throw new ClinicalDomainException("INVALID_SEARCH_TERM", "Search term must contain searchable characters.");
        }

        if (enforceMinNameLength && string.Join(' ', tokens).Length < MinimumNameSearchLength)
        {
            throw new ClinicalDomainException(
                "SEARCH_TERM_TOO_SHORT",
                $"Name search term must be at least {MinimumNameSearchLength} characters.");
        }

        return await persistence.SearchAsync(
            context,
            new PatientSearchCriteria(null, tokens, page, pageSize),
            cancellationToken,
            accessScope);
    }
}
