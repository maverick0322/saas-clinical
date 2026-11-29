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

    public async Task<PatientSearchPage> HandleAsync(
        TenantExecutionContext context,
        SearchPatientsQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(query);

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
                cancellationToken);
        }

        var tokens = NameNormalizer.TokenizeSearchQuery(trimmed);
        if (tokens.Count == 0)
        {
            throw new ClinicalDomainException("INVALID_SEARCH_TERM", "Search term must contain searchable characters.");
        }

        return await persistence.SearchAsync(
            context,
            new PatientSearchCriteria(null, tokens, page, pageSize),
            cancellationToken);
    }
}
