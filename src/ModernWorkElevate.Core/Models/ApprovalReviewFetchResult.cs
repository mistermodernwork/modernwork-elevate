namespace ModernWorkElevate.Core.Models;

/// <summary>
/// The requests one account may approve, plus which surfaces could not be read.
/// </summary>
/// <param name="Items">The requests waiting for this approver, from the surfaces that were read.</param>
/// <param name="UnreadKinds">
/// Kinds whose surface failed. The caller keeps the rows of those kinds it showed before:
/// a failed read is not evidence that a request was answered.
/// </param>
public sealed record ApprovalReviewFetchResult(
    IReadOnlyList<ApprovalReviewRequest> Items,
    IReadOnlySet<PimResourceKind> UnreadKinds)
{
    /// <summary>Whether requests of <paramref name="kind"/> were read in this fetch.</summary>
    public bool WasRead(PimResourceKind kind) => !UnreadKinds.Contains(kind);
}
