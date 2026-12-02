namespace ModernWorkElevate.Core.Services;

using ModernWorkElevate.Core.Models;

/// <summary>
/// Read and activation access to PIM for Azure Resources — Azure RBAC eligibilities
/// at management-group, subscription, resource-group or resource scope — for the
/// signed-in user, through Azure Resource Manager rather than Microsoft Graph.
/// </summary>
public interface IPimAzureResourceService
{
    /// <summary>Lists the Azure resource roles the user is eligible to activate, across all scopes of the tenant.</summary>
    Task<IReadOnlyList<PimEligibility>> GetEligibleAzureRolesAsync(CancellationToken ct = default);

    /// <summary>Lists the Azure resource roles currently PIM-activated for the user.</summary>
    Task<IReadOnlyList<ActiveAssignment>> GetActiveAzureRolesAsync(CancellationToken ct = default);

    /// <summary>
    /// Lists every management group and subscription beneath <paramref name="scopeId"/>
    /// on which the user's eligibility there may be activated instead of on the whole
    /// scope — ARM's <c>eligibleChildResources</c>, which answers with direct children
    /// only, walked down the hierarchy. Ordered by how much they grant: subscriptions
    /// first, grouped under their management group, then the management groups.
    /// </summary>
    Task<IReadOnlyList<EligibleChildScope>> GetEligibleChildScopesAsync(string scopeId, CancellationToken ct = default);

    /// <summary>Submits a self-activation request for an Azure-resource-role eligibility.</summary>
    Task<ActivationResult> ActivateAsync(ActivationRequest request, CancellationToken ct = default);

    /// <summary>Submits a self-deactivation request for an active Azure-resource-role assignment.</summary>
    Task<ActivationResult> DeactivateAsync(ActiveAssignment assignment, CancellationToken ct = default);

    /// <summary>
    /// Lists the user's own Azure-role activation requests that are waiting for an
    /// approver (<c>$filter=asRequestor()</c> at tenant root).
    /// </summary>
    Task<IReadOnlyList<PendingApprovalRequest>> GetPendingApprovalsAsync(CancellationToken ct = default);

    /// <summary>
    /// Reads the status of one of the user's own requests by its name, or <c>null</c>
    /// when ARM no longer lists it.
    /// </summary>
    Task<ActivationStatus?> GetRequestStatusAsync(string requestId, CancellationToken ct = default);

    /// <summary>
    /// Reads the role settings for <paramref name="roleDefinitionId"/> at
    /// <paramref name="scopeId"/>. Uncached — <see cref="IPolicyService"/> owns the cache.
    /// </summary>
    Task<ActivationPolicy> GetPolicyAsync(string scopeId, string roleDefinitionId, CancellationToken ct = default);

    /// <summary>
    /// Lists other people's Azure-role activation requests that wait for the signed-in
    /// user's approval. Only self-activations: extend and renew requests cannot be
    /// answered through the API.
    /// </summary>
    Task<IReadOnlyList<ApprovalReviewRequest>> GetRequestsToReviewAsync(CancellationToken ct = default);

    /// <summary>
    /// Records the signed-in user's <paramref name="decision"/> on <paramref name="request"/>
    /// (ARM). A request someone else answered first comes back as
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
