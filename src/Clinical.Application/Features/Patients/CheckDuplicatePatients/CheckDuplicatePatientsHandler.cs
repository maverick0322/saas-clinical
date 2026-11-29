using Clinical.Application.Common;
using Clinical.Domain.Common;

namespace Clinical.Application.Features.Patients.CheckDuplicatePatients;

public sealed record CheckDuplicatePatientsQuery(
    string GivenNames,
    string? FirstSurname,
    string? SecondSurname,
    DateOnly BirthDate,
    int MaxCandidates = CheckDuplicatePatientsHandler.DefaultMaxCandidates);

public sealed record DuplicateCandidate(
    Guid PatientId,
    Guid ClinicalRecordId,
    string PatientCode,
    string FullName,
    DateOnly BirthDate);

public sealed record DuplicateCheckResult(
    IReadOnlyList<DuplicateCandidate> Matches,
    bool HasPossibleDuplicates,
    bool IsInconclusive);

public sealed class CheckDuplicatePatientsHandler(IPatientPersistence persistence)
{
    public const int DefaultMaxCandidates = 50;

    public async Task<DuplicateCheckResult> HandleAsync(
        TenantExecutionContext context,
        CheckDuplicatePatientsQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(query);

        if (string.IsNullOrWhiteSpace(query.GivenNames))
        {
            throw new ClinicalDomainException("INVALID_GIVEN_NAMES", "Given names are required for duplicate check.");
        }

        if (query.BirthDate == default)
        {
            throw new ClinicalDomainException("INVALID_BIRTH_DATE", "Birth date is required for duplicate check.");
        }

        var maxCandidates = Math.Clamp(query.MaxCandidates, 1, DefaultMaxCandidates);
        var searchName = NameNormalizer.BuildSearchName(query.GivenNames, query.FirstSurname, query.SecondSurname);
        var page = await persistence.FindCandidatesBySearchNameAsync(
            context,
            searchName,
            maxCandidates,
            cancellationToken);

        var matches = page.Candidates
            .Where(candidate => candidate.BirthDate == query.BirthDate)
            .Select(candidate => new DuplicateCandidate(
                candidate.PatientId,
                candidate.ClinicalRecordId,
                candidate.PatientCode,
                candidate.FullName,
                candidate.BirthDate))
            .ToArray();

        return new DuplicateCheckResult(
            matches,
            HasPossibleDuplicates: matches.Length > 0,
            IsInconclusive: page.IsInconclusive);
    }
}
