namespace ModernWorkElevate.Core.Services;

using ModernWorkElevate.Core.Auth;
using ModernWorkElevate.Core.Models;

/// <summary>
/// Single entry point for the UI: merges the directory-roles, PIM-for-Groups and
/// Azure-resource-roles surfaces, and dispatches activation/deactivation to the
/// correct service by kind. All operations are pinned to a <see cref="SignedInAccount"/>; per-account
/// service bundles are resolved by <see cref="IAccountScopedServices"/>.
/// </summary>
public interface IEligibilityAggregator
{
    /// <summary>
    /// Lists everything the given <paramref name="account"/> can activate. The
    /// Azure surface fails soft: when it cannot be read (typically a tenant that
    /// has not consented to the Azure Service Management permission) the Graph
    /// rows are still returned and <see cref="EligibilityFetchResult.LoadError"/>
    /// says why the Azure rows are missing.
    /// </summary>
    Task<EligibilityFetchResult> GetAllEligibilitiesAsync(
        SignedInAccount account, CancellationToken ct = default);

    /// <summary>Lists the active assignments for the given <paramref name="account"/>.</summary>
    Task<IReadOnlyList<ActiveAssignment>> GetAllActiveAssignmentsAsync(
        SignedInAccount account, CancellationToken ct = default);

    /// <summary>
    /// Fans out across <paramref name="accounts"/> in parallel and returns the
    /// active assignments per account. Failures on individual accounts are
    /// logged and surfaced as an empty list plus an
    /// <see cref="ActiveAssignmentFetchResult.LoadError"/> — a slow or broken
    /// tenant must not block the rest, and a caller waiting for a role to be given
    /// up must not read a failed fetch as "it is gone".
    /// </summary>
    Task<IReadOnlyDictionary<SignedInAccount, ActiveAssignmentFetchResult>>
        GetAggregatedActiveAssignmentsAsync(
            IEnumerable<SignedInAccount> accounts, CancellationToken ct = default);

    /// <summary>
    /// Fans out across <paramref name="accounts"/> in parallel and returns the
    /// eligibilities per account. Mirrors
    /// <see cref="GetAggregatedActiveAssignmentsAsync"/> — a failure on a single
    /// tenant is logged, yields an empty list and carries a user-facing
    /// <see cref="EligibilityFetchResult.LoadError"/> so the UI can say why.
    /// </summary>
    Task<IReadOnlyDictionary<SignedInAccount, EligibilityFetchResult>>
        GetAggregatedEligibilitiesAsync(
            IEnumerable<SignedInAccount> accounts, CancellationToken ct = default);

    /// <summary>
    /// Fans out across <paramref name="accounts"/> in parallel and returns each account's
    /// own activation requests that are waiting for an approver. A read that fails is
    /// reported (<see cref="PendingApprovalFetchResult.LoadError"/>,
    /// <see cref="PendingApprovalFetchResult.AzureAvailable"/>), never returned as an
    /// empty list — "nothing pending" would announce decisions nobody made.
    /// </summary>
    Task<IReadOnlyDictionary<SignedInAccount, PendingApprovalFetchResult>>
        GetAggregatedPendingApprovalsAsync(
            IEnumerable<SignedInAccount> accounts, CancellationToken ct = default);

    /// <summary>
    /// Reads the status of one of <paramref name="account"/>'s requests, or <c>null</c>
    /// when it cannot be read. Never prompts for sign-in: this runs in the background.
    /// </summary>
    Task<ActivationStatus?> GetRequestStatusAsync(
        SignedInAccount account, PimResourceKind kind, string requestId, CancellationToken ct = default);

    /// <summary>Activates an eligibility under <paramref name="account"/>.</summary>
    Task<ActivationResult> ActivateAsync(
        SignedInAccount account, ActivationRequest request, CancellationToken ct = default);

    /// <summary>Deactivates an active assignment under <paramref name="account"/>.</summary>
    Task<ActivationResult> DeactivateAsync(
        SignedInAccount account, ActiveAssignment assignment, CancellationToken ct = default);

    /// <summary>
    /// Lists the management groups and subscriptions an Azure eligibility at
    /// <paramref name="scopeId"/> may be activated on instead of the whole scope — see
    /// <see cref="IPimAzureResourceService.GetEligibleChildScopesAsync"/>. Not softened
    /// like the reads: the activation panel shows the failure inline.
    /// </summary>
    Task<IReadOnlyList<EligibleChildScope>> GetEligibleChildScopesAsync(
        SignedInAccount account, string scopeId, CancellationToken ct = default);

    /// <summary>
    /// Forgets the one-hour Azure backoff for <paramref name="account"/>, so the next
    /// read tries the Azure surface again instead of waiting the hour out.
    /// </summary>
    /// <remarks>
    /// The backoff is keyed by (oid, tenant, cloud) and therefore survives removing an
    /// account and signing in again — which is exactly what someone does after an admin
    /// finally granted the Azure Service Management consent. Without this, the obvious
    /// remedy silently changes nothing and the tenant stays dark until a restart.
    /// </remarks>
    void ForgetAzureBackoff(SignedInAccount account);

    /// <summary>
    /// Forgets every Azure backoff, so the next read tries all Azure surfaces again.
    /// Called when the user reloads by hand and when the network comes back: both are
    /// moments when a failure an hour ago says nothing about the next attempt.
    /// </summary>
    void ForgetAllAzureBackoffs();

    /// <summary>
    /// Lists, per account, the requests of other people that wait for the account's
    /// approval — on all three surfaces, each read on its own. Never prompts for sign-in.
    /// </summary>
    Task<IReadOnlyDictionary<SignedInAccount, ApprovalReviewFetchResult>> GetAggregatedRequestsToReviewAsync(
        IEnumerable<SignedInAccount> accounts, CancellationToken ct = default);

    /// <summary>
    /// Approves or denies <paramref name="request"/> as <paramref name="account"/>. A click
    /// by the user: a sign-in or step-up window may open. Failures come back as a result,
    /// never as an exception.
    /// </summary>
    Task<ApprovalReviewResult> ReviewAsync(
        SignedInAccount account,
        ApprovalReviewRequest request,
        ApprovalDecision decision,
        string justification,
        CancellationToken ct = default);

    /// <summary>
    /// Best effort: who decided <paramref name="approvalId"/>, for the requester's
    /// notification. <c>null</c> on any failure; never prompts.
    /// </summary>
    Task<string?> GetReviewerNameAsync(
        SignedInAccount account, PimResourceKind kind, string approvalId, CancellationToken ct = default);
}
