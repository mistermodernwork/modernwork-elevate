namespace ModernWorkElevate.Core.Models;

/// <summary>
/// Someone else's activation request that the signed-in user may approve or deny —
/// what the PIM portal shows under "Approve requests".
/// </summary>
/// <param name="Kind">Which API surface the request belongs to.</param>
/// <param name="RequestId">The schedule request's id (Graph) or name (ARM).</param>
/// <param name="ApprovalId">
/// The id of the approval the decision is recorded on. Graph uses the request id; ARM
/// names a <c>roleAssignmentApprovals</c> resource, of which this is the last segment.
/// </param>
/// <param name="DisplayName">Role display name, or resolved group display name.</param>
/// <param name="ResourceId">Role definition id (directory or Azure role) or group id.</param>
/// <param name="ScopeId">Directory scope id, group id, or ARM scope — as the request carries it.</param>
/// <param name="ScopeLabel">Human-readable scope. Display only.</param>
/// <param name="RequesterId">Object id of the person who asked.</param>
/// <param name="RequesterName">Their display name, when the service names them.</param>
/// <param name="Justification">
/// The requester's reason. Shown to the approver, never logged — it may carry incident detail.
/// </param>
/// <param name="TicketNumber">The ticket the requester referenced, if any.</param>
/// <param name="RequestedAt">When the request was created, if the service says.</param>
/// <param name="RequestedDuration">The activation length asked for, if the service says.</param>
public sealed record ApprovalReviewRequest(
    PimResourceKind Kind,
    string RequestId,
    string ApprovalId,
    string DisplayName,
    string ResourceId,
    string ScopeId,
    string? ScopeLabel,
    string RequesterId,
    string? RequesterName,
    string? Justification,
    string? TicketNumber,
    DateTimeOffset? RequestedAt,
    TimeSpan? RequestedDuration);
