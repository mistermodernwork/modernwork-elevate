namespace ModernWorkElevate.Core.Models;

/// <summary>What became of an approve or deny the user submitted.</summary>
/// <param name="Succeeded">The decision was recorded.</param>
/// <param name="AlreadyDecided">
/// Another approver answered first (or the request expired meanwhile). Nothing is left to
/// do; the request leaves the list on the next read.
/// </param>
/// <param name="Error">Why the decision was not recorded, for the UI. <c>null</c> on success.</param>
public sealed record ApprovalReviewResult(bool Succeeded, bool AlreadyDecided, UserFacingError? Error)
{
    /// <summary>The decision was recorded.</summary>
    public static ApprovalReviewResult Success { get; } = new(true, false, null);

    /// <summary>Someone else decided first.</summary>
    public static ApprovalReviewResult Decided { get; } = new(
        false,
        true,
        new UserFacingError(ErrorSeverity.Info, "Another approver has already answered this request.", null));

    /// <summary>The decision failed for <paramref name="error"/>.</summary>
    public static ApprovalReviewResult Failed(UserFacingError error) => new(false, false, error);
}
