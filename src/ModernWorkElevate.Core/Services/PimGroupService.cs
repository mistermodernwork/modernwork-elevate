namespace ModernWorkElevate.Core.Services;

using Microsoft.Extensions.Logging;
using Microsoft.Graph;
using Microsoft.Graph.Models;
using Microsoft.Graph.Models.ODataErrors;
using ModernWorkElevate.Core.Auth;
using ModernWorkElevate.Core.ErrorHandling;
using ModernWorkElevate.Core.Graph;
using ModernWorkElevate.Core.Models;

/// <summary>
/// Reads and activates the PIM-for-Groups surface
/// (<c>/identityGovernance/privilegedAccess/group/*</c>). Group display names are
/// resolved separately via <see cref="IGroupResolver"/> — <c>$expand=group</c> is
/// not used because it is unreliable on this surface. This surface has no
/// <c>ticketInfo</c> field, so a ticket reference is folded into the justification.
/// </summary>
public sealed class PimGroupService : IPimGroupService
{
    private readonly GraphServiceClient _graph;
    private readonly IGroupResolver _groupResolver;
    private readonly ILogger<PimGroupService> _logger;

    public PimGroupService(GraphServiceClient graph, IGroupResolver groupResolver, ILogger<PimGroupService> logger)
    {
        _graph = graph;
        _groupResolver = groupResolver;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PimEligibility>> GetEligibleGroupAccessAsync(CancellationToken ct = default)
    {
        var response = await _graph.IdentityGovernance.PrivilegedAccess.Group.EligibilityScheduleInstances
            .FilterByCurrentUserWithOn("principal")
            .GetAsFilterByCurrentUserWithOnGetResponseAsync(cancellationToken: ct)
            .ConfigureAwait(false);

        var instances = response?.Value ?? [];
        if (instances.Count == 0)
        {
            return [];
        }

        var groups = await _groupResolver
            .ResolveAsync(instances.Select(i => i.GroupId ?? string.Empty), ct)
            .ConfigureAwait(false);

        return instances.Select(instance => ToEligibility(instance, groups)).ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ActiveAssignment>> GetActiveGroupAccessAsync(CancellationToken ct = default)
    {
        var response = await _graph.IdentityGovernance.PrivilegedAccess.Group.AssignmentScheduleInstances
            .FilterByCurrentUserWithOn("principal")
            .GetAsFilterByCurrentUserWithOnGetResponseAsync(
                requestConfiguration =>
                    requestConfiguration.QueryParameters.Filter = "assignmentType eq 'Activated'",
                ct)
            .ConfigureAwait(false);

        var instances = response?.Value ?? [];
        if (instances.Count == 0)
        {
            return [];
        }

        var groups = await _groupResolver
            .ResolveAsync(instances.Select(i => i.GroupId ?? string.Empty), ct)
            .ConfigureAwait(false);

        return instances.Select(instance => ToActiveAssignment(instance, groups)).ToList();
    }

    /// <inheritdoc />
    public async Task<ActivationResult> ActivateAsync(ActivationRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Eligibility.Kind is not (PimResourceKind.GroupMembership or PimResourceKind.GroupOwnership))
        {
            throw new ArgumentException("Expected a group eligibility.", nameof(request));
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
        if (assignment.Kind is not (PimResourceKind.GroupMembership or PimResourceKind.GroupOwnership))
        {
            throw new ArgumentException("Expected a group assignment.", nameof(assignment));
        }

        var body = new PrivilegedAccessGroupAssignmentScheduleRequest
        {
            Action = ScheduleRequestActions.SelfDeactivate,
            AccessId = ToAccessId(assignment.Kind),
            PrincipalId = assignment.PrincipalId,
            GroupId = assignment.ResourceId,
        };

        try
        {
            var response = await _graph.IdentityGovernance.PrivilegedAccess.Group.AssignmentScheduleRequests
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
        var response = await _graph.IdentityGovernance.PrivilegedAccess.Group.AssignmentScheduleRequests
            .FilterByCurrentUserWithOn("principal")
            .GetAsFilterByCurrentUserWithOnGetResponseAsync(
                requestConfiguration =>
                    requestConfiguration.QueryParameters.Filter = "status eq 'PendingApproval'",
                ct)
            .ConfigureAwait(false);

        // Only what the user asked for themselves: an owner's or admin's assignment that
        // awaits approval for this principal is not theirs to wait for.
        var requests = (response?.Value ?? [])
            .Where(request => request.Action is ScheduleRequestActions.SelfActivate
                or ScheduleRequestActions.SelfExtend
                or ScheduleRequestActions.SelfRenew)
            .ToList();
        if (requests.Count == 0)
        {
            return [];
        }

        var groups = await _groupResolver
            .ResolveAsync(requests.Select(request => request.GroupId ?? string.Empty), ct)
            .ConfigureAwait(false);

        return requests.Select(request => ToPendingApproval(request, groups)).ToList();
    }

    /// <inheritdoc />
    public async Task<ActivationStatus?> GetRequestStatusAsync(string requestId, CancellationToken ct = default)
    {
        // The id goes into an OData filter: only a GUID gets there.
        if (!Guid.TryParse(requestId, out var id))
        {
            return null;
        }

        var response = await _graph.IdentityGovernance.PrivilegedAccess.Group.AssignmentScheduleRequests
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
        List<PrivilegedAccessGroupAssignmentScheduleRequest> requests;
        try
        {
            requests = await ReadRequestsToReviewAsync(expandPrincipal: true, ct).ConfigureAwait(false);
        }
        catch (ODataError error) when (error.ResponseStatusCode is not (401 or 429 or 502 or 503 or 504))
        {
            // Without the expansion the requester is shown by object id; the list itself matters more.
            _logger.LogDebug(
                "Graph refused $expand=principal on the group approver list ({Code}, HTTP {Status}); retrying without.",
                error.Error?.Code,
                error.ResponseStatusCode);
            requests = await ReadRequestsToReviewAsync(expandPrincipal: false, ct).ConfigureAwait(false);
        }

        // Extend and renew requests cannot be answered through the API; those stay in the portal.
        requests = requests
            .Where(request => request.Action == ScheduleRequestActions.SelfActivate)
            .ToList();
        if (requests.Count == 0)
        {
            return [];
        }

        var groups = await _groupResolver
            .ResolveAsync(requests.Select(request => request.GroupId ?? string.Empty), ct)
            .ConfigureAwait(false);

        return requests
            .Select(request => ToReviewRequest(request, groups))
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
        if (request.Kind is not (PimResourceKind.GroupMembership or PimResourceKind.GroupOwnership))
        {
            throw new ArgumentException("Expected a group-access request.", nameof(request));
        }

        // The id goes into a URL path: only a GUID gets there.
        if (!Guid.TryParse(request.ApprovalId, out var approvalId))
        {
            return ApprovalReviewResult.Failed(new UserFacingError(ErrorSeverity.Fatal, "This request has no approval that can be answered here.", null));
        }

        try
        {
            var approval = _graph.IdentityGovernance.PrivilegedAccess.Group.AssignmentApprovals[approvalId.ToString()];
            var stages = await approval.Stages.GetAsync(cancellationToken: ct).ConfigureAwait(false);
            var stage = ApprovalStepInfo.OpenForMe((stages?.Value ?? []).Select(ToStepInfo));
            if (stage is null || !Guid.TryParse(stage.Id, out var stageId))
            {
                return ApprovalReviewResult.Decided;
            }

            await approval.Stages[stageId.ToString()]
                .PatchAsync(
                    new ApprovalStage
                    {
                        ReviewResult = decision == ApprovalDecision.Approve ? "Approve" : "Deny",
                        Justification = justification,
                    },
                    cancellationToken: ct)
                .ConfigureAwait(false);

            _logger.LogInformation(
                "Approval decision {Decision} recorded for group request {RequestId}",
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
                "Approval decision for group request {RequestId} failed: {Code} (HTTP {Status}). {GraphMessage}",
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
            var stages = await _graph.IdentityGovernance.PrivilegedAccess.Group.AssignmentApprovals[id.ToString()].Stages
                .GetAsync(cancellationToken: ct)
                .ConfigureAwait(false);
            return ApprovalStepInfo.LatestReviewer((stages?.Value ?? []).Select(ToStepInfo));
        }
        catch (ODataError error)
        {
            // A requester is not always allowed to read the approval; the notification then
            // simply says "approved".
            _logger.LogDebug("Reviewer of group approval {ApprovalId} not readable: HTTP {Status}", id, error.ResponseStatusCode);
            return null;
        }
    }

    private static PendingApprovalRequest ToPendingApproval(
        PrivilegedAccessGroupAssignmentScheduleRequest request,
        IReadOnlyDictionary<string, GroupInfo> groups)
    {
        var groupId = request.GroupId ?? string.Empty;
        return new PendingApprovalRequest(
            Kind: ToKind(request.AccessId),
            DisplayName: groups.GetValueOrDefault(groupId)?.DisplayName ?? FallbackName(groupId),
            ResourceId: groupId,
            ScopeId: groupId,
            RequestId: request.Id ?? string.Empty,
            RequestedAt: request.CreatedDateTime,
            RequestedDuration: request.ScheduleInfo?.Expiration?.Duration,
            ApprovalId: request.ApprovalId ?? request.Id);
    }

    private static ApprovalReviewRequest ToReviewRequest(
        PrivilegedAccessGroupAssignmentScheduleRequest request,
        IReadOnlyDictionary<string, GroupInfo> groups)
    {
        var groupId = request.GroupId ?? string.Empty;
        return new ApprovalReviewRequest(
            Kind: ToKind(request.AccessId),
            RequestId: request.Id ?? string.Empty,
            ApprovalId: request.ApprovalId ?? request.Id ?? string.Empty,
            DisplayName: groups.GetValueOrDefault(groupId)?.DisplayName ?? FallbackName(groupId),
            ResourceId: groupId,
            ScopeId: groupId,
            ScopeLabel: null,
            RequesterId: request.PrincipalId ?? string.Empty,
            RequesterName: request.Principal switch
            {
                User user => user.DisplayName,
                Group group => group.DisplayName,
                { } other => other.AdditionalData?.TryGetValue("displayName", out var name) == true ? name?.ToString() : null,
                null => null,
            },
            Justification: request.Justification,
            TicketNumber: null,
            RequestedAt: request.CreatedDateTime,
            RequestedDuration: request.ScheduleInfo?.Expiration?.Duration);
    }

    private static ApprovalStepInfo ToStepInfo(ApprovalStage stage) => new(
        Id: stage.Id ?? string.Empty,
        AssignedToMe: stage.AssignedToMe == true,
        Status: stage.Status,
        ReviewResult: stage.ReviewResult,
        ReviewerName: stage.ReviewedBy?.DisplayName,
        ReviewedAt: stage.ReviewedDateTime);

    private static PimResourceKind ToKind(PrivilegedAccessGroupRelationships? accessId) =>
        accessId == PrivilegedAccessGroupRelationships.Owner
            ? PimResourceKind.GroupOwnership
            : PimResourceKind.GroupMembership;

    private static PrivilegedAccessGroupRelationships ToAccessId(PimResourceKind kind) =>
        kind == PimResourceKind.GroupOwnership
            ? PrivilegedAccessGroupRelationships.Owner
            : PrivilegedAccessGroupRelationships.Member;

    private static string FallbackName(string groupId) => $"(group {groupId})";

    private static string? BuildJustification(ActivationRequest request)
    {
        // PIM-for-Groups has no ticketInfo field — fold any ticket reference into the text.
        if (request.Ticket is null)
        {
            return request.Justification;
        }

        var ticketText = string.IsNullOrWhiteSpace(request.Ticket.TicketSystem)
            ? $"[Ticket: {request.Ticket.TicketNumber}]"
            : $"[Ticket: {request.Ticket.TicketSystem} {request.Ticket.TicketNumber}]";
        return string.IsNullOrWhiteSpace(request.Justification)
            ? ticketText
            : $"{request.Justification} {ticketText}";
    }

    private static PimEligibility ToEligibility(
        PrivilegedAccessGroupEligibilityScheduleInstance instance,
        IReadOnlyDictionary<string, GroupInfo> groups)
    {
        var groupId = instance.GroupId ?? string.Empty;
        var group = groups.GetValueOrDefault(groupId);
        return new PimEligibility(
            Kind: ToKind(instance.AccessId),
            DisplayName: group?.DisplayName ?? FallbackName(groupId),
            ResourceId: groupId,
            ScopeId: groupId,
            PrincipalId: instance.PrincipalId ?? string.Empty,
            EndDateTime: instance.EndDateTime,
            IsRoleAssignableGroup: group?.IsAssignableToRole ?? false);
    }

    private static ActiveAssignment ToActiveAssignment(
        PrivilegedAccessGroupAssignmentScheduleInstance instance,
        IReadOnlyDictionary<string, GroupInfo> groups)
    {
        var groupId = instance.GroupId ?? string.Empty;
        var group = groups.GetValueOrDefault(groupId);
        return new ActiveAssignment(
            Kind: ToKind(instance.AccessId),
            DisplayName: group?.DisplayName ?? FallbackName(groupId),
            ResourceId: groupId,
            ScopeId: groupId,
            PrincipalId: instance.PrincipalId ?? string.Empty,
            StartDateTime: instance.StartDateTime,
            EndDateTime: instance.EndDateTime,
            AssignmentScheduleId: instance.Id ?? string.Empty);
    }

    private ActivationResult Failure(ODataError error)
    {
        _logger.LogWarning(
            "PIM group request failed: {Code} (HTTP {Status}), request-id {RequestId}. {GraphMessage}",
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
        var body = new PrivilegedAccessGroupAssignmentScheduleRequest
        {
            Action = ScheduleRequestActions.SelfActivate,
            AccessId = ToAccessId(request.Eligibility.Kind),
            PrincipalId = request.Eligibility.PrincipalId,
            GroupId = request.Eligibility.ResourceId,
            Justification = BuildJustification(request),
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
        };

        var response = await _graph.IdentityGovernance.PrivilegedAccess.Group.AssignmentScheduleRequests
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

    private async Task<List<PrivilegedAccessGroupAssignmentScheduleRequest>> ReadRequestsToReviewAsync(
        bool expandPrincipal,
        CancellationToken ct)
    {
        var response = await _graph.IdentityGovernance.PrivilegedAccess.Group.AssignmentScheduleRequests
            .FilterByCurrentUserWithOn("approver")
            .GetAsFilterByCurrentUserWithOnGetResponseAsync(
                requestConfiguration =>
                {
                    requestConfiguration.QueryParameters.Filter = "status eq 'PendingApproval'";
                    requestConfiguration.QueryParameters.Expand = expandPrincipal ? ["principal"] : null;
                },
                ct)
            .ConfigureAwait(false);

        return response?.Value ?? [];
    }
}
