namespace ModernWorkElevate.Core.Services;

using ModernWorkElevate.Core.Models;

/// <summary>
/// Read and activation access to the PIM-for-Groups surface for the signed-in user.
/// </summary>
public interface IPimGroupService
{
    /// <summary>Lists the group memberships/ownerships the user is eligible to activate.</summary>
    Task<IReadOnlyList<PimEligibility>> GetEligibleGroupAccessAsync(CancellationToken ct = default);

    /// <summary>Lists the group memberships/ownerships currently PIM-activated for the user.</summary>
    Task<IReadOnlyList<ActiveAssignment>> GetActiveGroupAccessAsync(CancellationToken ct = default);

    /// <summary>Submits a self-activation request for a group-access eligibility.</summary>
    Task<ActivationResult> ActivateAsync(ActivationRequest request, CancellationToken ct = default);

    /// <summary>Submits a self-deactivation request for an active group assignment.</summary>
    Task<ActivationResult> DeactivateAsync(ActiveAssignment assignment, CancellationToken ct = default);

    /// <summary>Lists the user's own group activation requests that are waiting for an approver.</summary>
    Task<IReadOnlyList<PendingApprovalRequest>> GetPendingApprovalsAsync(CancellationToken ct = default);

    /// <summary>
    /// Reads the status of one of the user's own group requests, or <c>null</c> when it
    /// cannot be found (or the id is not a GUID).
    /// </summary>
    Task<ActivationStatus?> GetRequestStatusAsync(string requestId, CancellationToken ct = default);

    /// <summary>
    /// Lists other people's group-access activation requests that wait for the signed-in
    /// user's approval. Only self-activations: extend and renew requests cannot be
    /// answered through the API.
    /// </summary>
    Task<IReadOnlyList<ApprovalReviewRequest>> GetRequestsToReviewAsync(CancellationToken ct = default);

    /// <summary>
    /// Records the signed-in user's <paramref name="decision"/> on <paramref name="request"/>
    /// (Graph). A request someone else answered first comes back as
    /// <see cref="ApprovalReviewResult.AlreadyDecided"/>, not as an error.
    /// </summary>
    Task<ApprovalReviewResult> ReviewAsync(
        ApprovalReviewRequest request,
        ApprovalDecision decision,
        string justification,
        CancellationToken ct = default);

    /// <summary>
    /// Best effort: the name of whoever decided approval <paramref name="approvalId"/>, or
    /// <c>null</c> when the service does not tell the requester. Never throws for a
    /// refusal — the name is a courtesy in a notification, not something to fail over.
    /// </summary>
    Task<string?> GetReviewerNameAsync(string approvalId, CancellationToken ct = default);
}
