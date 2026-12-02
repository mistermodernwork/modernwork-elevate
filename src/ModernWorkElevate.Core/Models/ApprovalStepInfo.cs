namespace ModernWorkElevate.Core.Models;

/// <summary>
/// One step of an approval (Graph calls it a step or a stage, ARM a stage) — the unit an
/// approver's decision is recorded on.
/// </summary>
/// <param name="Id">The step's id; the decision is a PATCH on it.</param>
/// <param name="AssignedToMe">Whether the signed-in user is one of this step's approvers.</param>
/// <param name="Status">
/// <c>InProgress</c> while it waits for an answer; <c>NotStarted</c>, <c>Completed</c>,
/// <c>Expired</c> and friends otherwise.
/// </param>
/// <param name="ReviewResult">
/// <c>NotReviewed</c>, or the decision — <c>Approve</c>/<c>Deny</c> on most surfaces,
/// <c>Approved</c>/<c>Denied</c> on Graph beta's directory-role steps.
/// </param>
/// <param name="ReviewerName">Who decided, when the service names them.</param>
/// <param name="ReviewedAt">When the decision was taken.</param>
public sealed record ApprovalStepInfo(
    string Id,
    bool AssignedToMe,
    string? Status,
    string? ReviewResult,
    string? ReviewerName,
    DateTimeOffset? ReviewedAt)
{
    /// <summary>Whether a decision has been recorded on this step.</summary>
    public bool IsDecided => ReviewResult is { Length: > 0 } result
        && !string.Equals(result, "NotReviewed", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether this step waits for the signed-in user's answer right now.</summary>
    public bool IsOpenForMe => AssignedToMe
        && !IsDecided
        && string.Equals(Status, "InProgress", StringComparison.OrdinalIgnoreCase);

    /// <summary>The step the signed-in user answers, or <c>null</c> when none is open for them.</summary>
    public static ApprovalStepInfo? OpenForMe(IEnumerable<ApprovalStepInfo> steps)
        => steps.FirstOrDefault(step => step.IsOpenForMe && step.Id.Length > 0);

    /// <summary>
    /// The name of whoever took the latest decision, or <c>null</c> when nobody is named.
    /// With several stages, the last answer is the one that let the role through.
    /// </summary>
    public static string? LatestReviewer(IEnumerable<ApprovalStepInfo> steps)
        => steps
            .Where(step => step.IsDecided && !string.IsNullOrWhiteSpace(step.ReviewerName))
            .OrderByDescending(step => step.ReviewedAt ?? DateTimeOffset.MinValue)
            .Select(step => step.ReviewerName)
            .FirstOrDefault();
}
