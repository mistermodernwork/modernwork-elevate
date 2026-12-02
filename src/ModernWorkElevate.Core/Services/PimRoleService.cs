namespace ModernWorkElevate.Core.Services;

using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Graph;
using Microsoft.Graph.Models;
using Microsoft.Graph.Models.ODataErrors;
using ModernWorkElevate.Core.Auth;
using ModernWorkElevate.Core.ErrorHandling;
using ModernWorkElevate.Core.Graph;
using ModernWorkElevate.Core.Models;
using GraphTicketInfo = Microsoft.Graph.Models.TicketInfo;

/// <summary>
/// Reads and activates the directory-roles PIM surface (<c>/roleManagement/directory/*</c>).
/// </summary>
public sealed class PimRoleService : IPimRoleService
{
    private const string UnknownRoleName = "(unknown role)";

    /// <summary>Expansions every read asks for: the role's name, and its scope's.</summary>
    private static readonly string[] WithScope = ["roleDefinition", "directoryScope"];

    /// <summary>What is left once a tenant refuses to expand the scope.</summary>
    private static readonly string[] WithoutScope = ["roleDefinition"];

    /// <summary>
    /// Last resort: no expansion at all. Rows then show "(unknown role)" instead of the
    /// name, but the user can still see and activate every eligibility.
    /// </summary>
    private static readonly string[] WithoutExpansion = [];

    /// <summary>
    /// What an approver needs to see: the role and who asks. The requester's name comes
    /// from expanding <c>principal</c>; a tenant that refuses it still gets the list, with
    /// the requester shown by object id.
    /// </summary>
    private static readonly string[] WithRequester = ["roleDefinition", "principal"];

    /// <summary>The expansion sets tried in order for the approver's list.</summary>
    private static readonly string[][] ReviewExpansionLevels = [WithRequester, WithoutScope, WithoutExpansion];

    /// <summary>The expansion sets tried in order; a refusal moves on to the next one.</summary>
    private static readonly string[][] ExpansionLevels = [WithScope, WithoutScope, WithoutExpansion];

    /// <summary>
    /// Requests a user files for themselves. Anything else awaiting approval for this
    /// principal — an administrator's assignment — is not something they asked for.
    /// </summary>
    private static readonly UnifiedRoleScheduleRequestActions[] SelfActions =
    [
        UnifiedRoleScheduleRequestActions.SelfActivate,
        UnifiedRoleScheduleRequestActions.SelfExtend,
        UnifiedRoleScheduleRequestActions.SelfRenew,
    ];

    private readonly GraphServiceClient _graph;
    private readonly ILogger<PimRoleService> _logger;

    // ponytail: whether the role-management delegated scopes alone permit expanding
    // directoryScope is unverified beyond one tenant, and a tenant that refuses must
    // still get its list rather than an error. Drop this the day the expansion is
    // proven — the scope name is then simply always there.
    // An index into ExpansionLevels instead of a bool. Field case
    // 2026-10-26: a tenant answered roleEligibilityScheduleInstances with "The query
    // pattern is not supported by the service" — not as 400/403, so the old fallback
    // never ran and the whole eligibility list was lost.
    private int _expansionLevel;

    public PimRoleService(GraphServiceClient graph, ILogger<PimRoleService> logger)
    {
        _graph = graph;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PimEligibility>> GetEligibleRolesAsync(CancellationToken ct = default)
    {
        var response = await ReadWithScopeAsync(
            (expand, token) => _graph.RoleManagement.Directory.RoleEligibilityScheduleInstances
                .FilterByCurrentUserWithOn("principal")
                .GetAsFilterByCurrentUserWithOnGetResponseAsync(
                    requestConfiguration => requestConfiguration.QueryParameters.Expand = expand.Length == 0 ? null : expand,
                    token),
            ct)
            .ConfigureAwait(false);

        var instances = response?.Value ?? [];
        return instances.Select(ToEligibility).ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ActiveAssignment>> GetActiveRolesAsync(CancellationToken ct = default)
    {
        var response = await ReadWithScopeAsync(
            (expand, token) => _graph.RoleManagement.Directory.RoleAssignmentScheduleInstances
                .FilterByCurrentUserWithOn("principal")
                .GetAsFilterByCurrentUserWithOnGetResponseAsync(
                    requestConfiguration =>
                    {
                        requestConfiguration.QueryParameters.Expand = expand.Length == 0 ? null : expand;
                        requestConfiguration.QueryParameters.Filter = "assignmentType eq 'Activated'";
                    },
                    token),
            ct)
            .ConfigureAwait(false);

        var instances = response?.Value ?? [];
        return instances.Select(ToActiveAssignment).ToList();
    }

    /// <inheritdoc />
    public async Task<ActivationResult> ActivateAsync(ActivationRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Eligibility.Kind != PimResourceKind.DirectoryRole)
        {
            throw new ArgumentException("Expected a directory-role eligibility.", nameof(request));
        }

        try
        {
            return await SubmitActivationAsync(request, DateTimeOffset.UtcNow, ct).ConfigureAwait(false);
        }
        catch (ODataError error) when (PimErrorMapper.IsStartTimeInPast(error))
        {
            try
            {
                // Clock skew between client and Microsoft — retry once, slightly in the future.
                return await SubmitActivationAsync(request, DateTimeOffset.UtcNow.AddSeconds(30), ct)
                    .ConfigureAwait(false);
            }
            catch (ODataError retryError)
            {
                return Failure(retryError);
            }
        }
        catch (ODataError error)
        {
            return Failure(error);
        }
    }

    /// <inheritdoc />
    public async Task<ActivationResult> DeactivateAsync(ActiveAssignment assignment, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        if (assignment.Kind != PimResourceKind.DirectoryRole)
        {
            throw new ArgumentException("Expected a directory-role assignment.", nameof(assignment));
        }

        var body = new UnifiedRoleAssignmentScheduleRequest
        {
            Action = UnifiedRoleScheduleRequestActions.SelfDeactivate,
            PrincipalId = assignment.PrincipalId,
            RoleDefinitionId = assignment.ResourceId,
            DirectoryScopeId = assignment.ScopeId,
        };

        try
        {
            var response = await _graph.RoleManagement.Directory.RoleAssignmentScheduleRequests
                .PostAsync(body, cancellationToken: ct)
                .ConfigureAwait(false);

            return new ActivationResult(
                RequestId: response?.Id ?? string.Empty,
                Status: ActivationStatusParser.Parse(response?.Status),
                StartDateTime: null,
                EndDateTime: null,
                Error: null);
        }
        catch (ODataError error)
        {
            return Failure(error);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PendingApprovalRequest>> GetPendingApprovalsAsync(CancellationToken ct = default)
    {
        List<UnifiedRoleAssignmentScheduleRequest> requests;
        try
        {
            requests = await ReadPendingRequestsAsync(WithoutScope, ct).ConfigureAwait(false);
        }
        catch (ODataError error) when (IsExpansionRefusal(error))
        {
            // Not through ReadWithScopeAsync: its step-down is shared with the eligibility
            // and active reads, and a refusal here must not cost those their role names.
            // Without the name the row still says what is pending, as "(unknown role)".
            requests = await ReadPendingRequestsAsync(WithoutExpansion, ct).ConfigureAwait(false);
        }

        return requests
            .Where(request => request.Action is { } action && SelfActions.Contains(action))
            .Select(ToPendingApproval)
            .ToList();
    }

    /// <inheritdoc />
    public async Task<ActivationStatus?> GetRequestStatusAsync(string requestId, CancellationToken ct = default)
    {
        // The id goes into an OData filter: only a GUID gets there.
        if (!Guid.TryParse(requestId, out var id))
        {
            return null;
        }

        var response = await _graph.RoleManagement.Directory.RoleAssignmentScheduleRequests
            .FilterByCurrentUserWithOn("principal")
            .GetAsFilterByCurrentUserWithOnGetResponseAsync(
                requestConfiguration => requestConfiguration.QueryParameters.Filter = $"id eq '{id}'",
                ct)
            .ConfigureAwait(false);

        return response?.Value?.FirstOrDefault() is { } request
            ? ActivationStatusParser.Parse(request.Status)
            : null;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ApprovalReviewRequest>> GetRequestsToReviewAsync(CancellationToken ct = default)
    {
        List<UnifiedRoleAssignmentScheduleRequest>? requests = null;
        for (var level = 0; requests is null; level++)
        {
            try
            {
                requests = await ReadRequestsToReviewAsync(ReviewExpansionLevels[level], ct).ConfigureAwait(false);
            }
            catch (ODataError error) when (level < ReviewExpansionLevels.Length - 1 && IsExpansionRefusal(error))
            {
                _logger.LogDebug(
                    "Graph refused $expand={Expand} on the approver list ({Code}, HTTP {Status}); retrying with less.",
                    string.Join(',', ReviewExpansionLevels[level]),
                    error.Error?.Code,
                    error.ResponseStatusCode);
            }
        }

        // Graph cannot answer an extend or renew request through the API; those stay in the portal.
        return requests
            .Where(request => request.Action == UnifiedRoleScheduleRequestActions.SelfActivate)
            .Select(ToReviewRequest)
            .Where(request => request.ApprovalId.Length > 0)
            .ToList();
    }

    /// <inheritdoc />
    public async Task<ApprovalReviewResult> ReviewAsync(
        ApprovalReviewRequest request,
        ApprovalDecision decision,
        string justification,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(justification);
        if (request.Kind != PimResourceKind.DirectoryRole)
        {
            throw new ArgumentException("Expected a directory-role request.", nameof(request));
        }

        // The id goes into a URL path: only a GUID gets there.
        if (!Guid.TryParse(request.ApprovalId, out var approvalId))
        {
            return ApprovalReviewResult.Failed(new UserFacingError(ErrorSeverity.Fatal, "This request has no approval that can be answered here.", null));
        }

        try
        {
            using var document = await GraphBetaRequests
                .GetAsync(_graph, $"roleManagement/directory/roleAssignmentApprovals/{approvalId}/steps", ct)
                .ConfigureAwait(false);
            var step = ApprovalStepInfo.OpenForMe(ParseSteps(document));
            if (step is null || !Guid.TryParse(step.Id, out var stepId))
            {
                return ApprovalReviewResult.Decided;
            }

            var body = new Dictionary<string, string>
            {
                ["reviewResult"] = decision == ApprovalDecision.Approve ? "Approve" : "Deny",
                ["justification"] = justification,
            };
            await GraphBetaRequests
                .PatchAsync(_graph, $"roleManagement/directory/roleAssignmentApprovals/{approvalId}/steps/{stepId}", body, ct)
                .ConfigureAwait(false);

            _logger.LogInformation(
                "Approval decision {Decision} recorded for directory-role request {RequestId}",
                decision,
                request.RequestId);
            return ApprovalReviewResult.Success;
        }
        catch (ODataError error) when (error.ResponseStatusCode == 409)
        {
            return ApprovalReviewResult.Decided;
        }
        catch (ODataError error)
        {
            _logger.LogWarning(
                "Approval decision for directory-role request {RequestId} failed: {Code} (HTTP {Status}). {GraphMessage}",
                request.RequestId,
                error.Error?.Code,
                error.ResponseStatusCode,
                LogRedaction.Redact(error.Error?.Message));
            return ApprovalReviewResult.Failed(PimErrorMapper.Map(error));
        }
    }

    /// <inheritdoc />
    public async Task<string?> GetReviewerNameAsync(string approvalId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(approvalId, out var id))
        {
            return null;
        }

        try
        {
            using var document = await GraphBetaRequests
                .GetAsync(_graph, $"roleManagement/directory/roleAssignmentApprovals/{id}/steps", ct)
                .ConfigureAwait(false);
            return ApprovalStepInfo.LatestReviewer(ParseSteps(document));
        }
        catch (Exception ex) when (ex is ODataError or JsonException)
        {
            // A requester is not always allowed to read the approval; the notification then
            // simply says "approved".
            _logger.LogDebug("Reviewer of approval {ApprovalId} not readable: {Reason}", id, ex.GetType().Name);
            return null;
        }
    }

    private static PendingApprovalRequest ToPendingApproval(UnifiedRoleAssignmentScheduleRequest request) => new(
        Kind: PimResourceKind.DirectoryRole,
        DisplayName: request.RoleDefinition?.DisplayName ?? UnknownRoleName,
        ResourceId: request.RoleDefinitionId ?? string.Empty,
        ScopeId: request.DirectoryScopeId ?? "/",
        RequestId: request.Id ?? string.Empty,
        RequestedAt: request.CreatedDateTime,
        RequestedDuration: request.ScheduleInfo?.Expiration?.Duration,
        ScopeLabel: ScopeLabelOf(request.DirectoryScopeId, null),
        ApprovalId: request.ApprovalId ?? request.Id);

    private static ApprovalReviewRequest ToReviewRequest(UnifiedRoleAssignmentScheduleRequest request) => new(
        Kind: PimResourceKind.DirectoryRole,
        RequestId: request.Id ?? string.Empty,
        ApprovalId: request.ApprovalId ?? request.Id ?? string.Empty,
        DisplayName: request.RoleDefinition?.DisplayName ?? UnknownRoleName,
        ResourceId: request.RoleDefinitionId ?? string.Empty,
        ScopeId: request.DirectoryScopeId ?? "/",
        ScopeLabel: ScopeLabelOf(request.DirectoryScopeId, null),
        RequesterId: request.PrincipalId ?? string.Empty,
        RequesterName: DisplayNameOf(request.Principal),
        Justification: request.Justification,
        TicketNumber: request.TicketInfo?.TicketNumber,
        RequestedAt: request.CreatedDateTime,
        RequestedDuration: request.ScheduleInfo?.Expiration?.Duration);

    /// <summary>
    /// Reads the <c>value</c> array of a Graph beta <c>approvalStep</c> collection. Beta's
    /// directory-role steps answer <c>Approved</c>/<c>Denied</c> where v1.0 stages say
    /// <c>Approve</c>/<c>Deny</c>; <see cref="ApprovalStepInfo"/> accepts both.
    /// </summary>
    private static List<ApprovalStepInfo> ParseSteps(JsonDocument document)
    {
        var steps = new List<ApprovalStepInfo>();
        if (!document.RootElement.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return steps;
        }

        foreach (var step in value.EnumerateArray())
        {
            string? reviewer = null;
            if (step.TryGetProperty("reviewedBy", out var reviewedBy) && reviewedBy.ValueKind == JsonValueKind.Object)
            {
                reviewer = JsonText(reviewedBy, "displayName");
            }

            DateTimeOffset? reviewedAt = null;
            if (step.TryGetProperty("reviewedDateTime", out var time)
                && time.ValueKind == JsonValueKind.String
                && time.TryGetDateTimeOffset(out var parsed))
            {
                reviewedAt = parsed;
            }

            steps.Add(new ApprovalStepInfo(
                Id: JsonText(step, "id") ?? string.Empty,
                AssignedToMe: step.TryGetProperty("assignedToMe", out var mine) && mine.ValueKind == JsonValueKind.True,
                Status: JsonText(step, "status"),
                ReviewResult: JsonText(step, "reviewResult"),
                ReviewerName: reviewer,
                ReviewedAt: reviewedAt));
        }

        return steps;
    }

    private static string? JsonText(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static PimEligibility ToEligibility(UnifiedRoleEligibilityScheduleInstance instance) => new(
        Kind: PimResourceKind.DirectoryRole,
        DisplayName: instance.RoleDefinition?.DisplayName ?? UnknownRoleName,
        ResourceId: instance.RoleDefinitionId ?? string.Empty,
        ScopeId: instance.DirectoryScopeId ?? "/",
        PrincipalId: instance.PrincipalId ?? string.Empty,
        EndDateTime: instance.EndDateTime,
        IsRoleAssignableGroup: false,
        ScopeLabel: ScopeLabelOf(instance.DirectoryScopeId, instance.DirectoryScope));

    private static ActiveAssignment ToActiveAssignment(UnifiedRoleAssignmentScheduleInstance instance) => new(
        Kind: PimResourceKind.DirectoryRole,
        DisplayName: instance.RoleDefinition?.DisplayName ?? UnknownRoleName,
        ResourceId: instance.RoleDefinitionId ?? string.Empty,
        ScopeId: instance.DirectoryScopeId ?? "/",
        PrincipalId: instance.PrincipalId ?? string.Empty,
        StartDateTime: instance.StartDateTime,
        EndDateTime: instance.EndDateTime,
        AssignmentScheduleId: instance.Id ?? string.Empty,
        ScopeLabel: ScopeLabelOf(instance.DirectoryScopeId, instance.DirectoryScope));

    /// <summary>
    /// Names an administrative-unit or single-object scope. <c>null</c> for a
    /// tenant-wide role, which is what a row without a scope has always meant.
    /// </summary>
    private static string? ScopeLabelOf(string? directoryScopeId, DirectoryObject? scope)
        => DirectoryScopeLabel.For(directoryScopeId, scope?.OdataType, DisplayNameOf(scope));

    /// <summary>
    /// The expanded scope's display name. <see cref="DirectoryObject"/> has none of
    /// its own — the property lives on each derived type — so the known ones are read
    /// directly and anything else through the untyped payload the SDK kept.
    /// </summary>
    private static string? DisplayNameOf(DirectoryObject? scope) => scope switch
    {
        null => null,
        User user => user.DisplayName,
        AdministrativeUnit unit => unit.DisplayName,
        Application application => application.DisplayName,
        ServicePrincipal servicePrincipal => servicePrincipal.DisplayName,
        Group group => group.DisplayName,
        _ => scope.AdditionalData?.TryGetValue("displayName", out var value) == true ? value?.ToString() : null,
    };

    /// <summary>
    /// True for an error that a smaller query may avoid. Not for sign-in (401), throttling
    /// (429) or a service that is briefly unavailable (502–504): those fail the same way
    /// without the expansion, and stepping down would lose names for no reason.
    /// </summary>
    private static bool IsExpansionRefusal(ODataError error)
        => error.ResponseStatusCode is not (401 or 429 or 502 or 503 or 504)
            || (error.Error?.Message?.Contains("query pattern is not supported", StringComparison.OrdinalIgnoreCase) ?? false);

    /// <summary>
    /// Runs a read with the richest expansion the tenant accepts: role name and scope name,
    /// then role name only, then nothing. Losing a name costs a line of detail; losing the
    /// list costs the user every role they have. Once a level is refused it is skipped for
    /// the lifetime of this service (one per account).
    /// </summary>
    private async Task<TResponse?> ReadWithScopeAsync<TResponse>(
        Func<string[], CancellationToken, Task<TResponse?>> read,
        CancellationToken ct)
    {
        while (true)
        {
            var level = _expansionLevel;
            try
            {
                return await read(ExpansionLevels[level], ct).ConfigureAwait(false);
            }
            catch (ODataError error) when (level < ExpansionLevels.Length - 1 && IsExpansionRefusal(error))
            {
                _logger.LogWarning(
                    "Graph refused $expand={Expand} ({Code}, HTTP {Status}: {GraphMessage}); retrying with less expansion from here on.",
                    string.Join(',', ExpansionLevels[level]),
                    error.Error?.Code,
                    error.ResponseStatusCode,
                    LogRedaction.Redact(error.Error?.Message));
                _expansionLevel = level + 1;
            }
        }
    }

    private async Task<List<UnifiedRoleAssignmentScheduleRequest>> ReadPendingRequestsAsync(
        string[] expand,
        CancellationToken ct)
    {
        var response = await _graph.RoleManagement.Directory.RoleAssignmentScheduleRequests
            .FilterByCurrentUserWithOn("principal")
            .GetAsFilterByCurrentUserWithOnGetResponseAsync(
                requestConfiguration =>
                {
                    requestConfiguration.QueryParameters.Expand = expand.Length == 0 ? null : expand;
                    requestConfiguration.QueryParameters.Filter = "status eq 'PendingApproval'";
                },
                ct)
            .ConfigureAwait(false);

        return response?.Value ?? [];
    }

    private async Task<List<UnifiedRoleAssignmentScheduleRequest>> ReadRequestsToReviewAsync(
        string[] expand,
        CancellationToken ct)
    {
        var response = await _graph.RoleManagement.Directory.RoleAssignmentScheduleRequests
            .FilterByCurrentUserWithOn("approver")
            .GetAsFilterByCurrentUserWithOnGetResponseAsync(
                requestConfiguration =>
                {
                    requestConfiguration.QueryParameters.Expand = expand.Length == 0 ? null : expand;
                    requestConfiguration.QueryParameters.Filter = "status eq 'PendingApproval'";
                },
                ct)
            .ConfigureAwait(false);

        return response?.Value ?? [];
    }

    private ActivationResult Failure(ODataError error)
    {
        _logger.LogWarning(
            "PIM role request failed: {Code} (HTTP {Status}), request-id {RequestId}. {GraphMessage}",
            error.Error?.Code,
            error.ResponseStatusCode,
            error.Error?.InnerError?.RequestId,
            LogRedaction.Redact(error.Error?.Message));

        return new(
            RequestId: string.Empty,
            Status: ActivationStatus.Failed,
            StartDateTime: null,
            EndDateTime: null,
            Error: PimErrorMapper.Map(error));
    }

    private async Task<ActivationResult> SubmitActivationAsync(
        ActivationRequest request,
        DateTimeOffset startDateTime,
        CancellationToken ct)
    {
        var body = new UnifiedRoleAssignmentScheduleRequest
        {
            Action = UnifiedRoleScheduleRequestActions.SelfActivate,
            PrincipalId = request.Eligibility.PrincipalId,
            RoleDefinitionId = request.Eligibility.ResourceId,

            // directoryScopeId is passed through verbatim — never normalized.
            DirectoryScopeId = request.Eligibility.ScopeId,
            Justification = request.Justification,
            IsValidationOnly = request.IsValidationOnly,
            ScheduleInfo = new RequestSchedule
            {
                StartDateTime = startDateTime,
                Expiration = new ExpirationPattern
                {
                    Type = ExpirationPatternType.AfterDuration,
                    Duration = request.Duration,
                },
            },
            TicketInfo = request.Ticket is null
                ? null
                : new GraphTicketInfo
                {
                    TicketNumber = request.Ticket.TicketNumber,
                    TicketSystem = request.Ticket.TicketSystem,
                },
        };

        var response = await _graph.RoleManagement.Directory.RoleAssignmentScheduleRequests
            .PostAsync(
                body,
                requestConfiguration =>
                {
                    if (request.AuthContextClaim is { } acrs)
                    {
                        // The policy demands a Conditional Access authentication
                        // context; the token for this POST must carry the acrs
                        // claim or Graph rejects it with HTTP 400 (not a 401
                        // claims challenge). Never log the acrs value itself.
                        _logger.LogInformation(
                            "Activation requires authentication-context step-up; acquiring token with claims");
                        requestConfiguration.Options.Add(new AuthContextRequestOption
                        {
                            ClaimsJson = ClaimsChallengeParser.BuildAuthContextClaims(acrs),
                        });
                    }
                },
                ct)
            .ConfigureAwait(false);

        return new ActivationResult(
            RequestId: response?.Id ?? string.Empty,
            Status: ActivationStatusParser.Parse(response?.Status),
            StartDateTime: startDateTime,
            EndDateTime: startDateTime + request.Duration,
            Error: null);
    }
}
