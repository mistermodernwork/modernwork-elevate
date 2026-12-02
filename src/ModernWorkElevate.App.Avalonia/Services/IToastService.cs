namespace ModernWorkElevate.AppAvalonia.Services;

using ModernWorkElevate.Core.Models;

/// <summary>
/// Shows Windows toast notifications. Justification text is never included.
/// </summary>
public interface IToastService
{
    /// <summary>Shows the outcome of an activation request.</summary>
    void ShowActivationResult(string resourceName, ActivationResult result);

    /// <summary>Shows the outcome of a deactivation request.</summary>
    void ShowDeactivationResult(string resourceName, ActivationResult result);

    /// <summary>
    /// Shows what became of a request that was waiting for approval, naming the approver
    /// when the tenant lets the requester read who it was.
    /// </summary>
    void ShowApprovalOutcome(string resourceName, ApprovalOutcome outcome, string? reviewerName = null);

    /// <summary>
    /// Announces requests that newly wait for the user's approval: one by name, several as
    /// a count. Never includes the requester's reason.
    /// </summary>
    void ShowRequestsToReview(IReadOnlyList<(string Requester, string Resource)> requests);

    /// <summary>Shows a generic error notification.</summary>
    void ShowError(string title, string detail);
}
