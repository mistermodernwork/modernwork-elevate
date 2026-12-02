namespace ModernWorkElevate.AppAvalonia.Services;

using Microsoft.Extensions.Logging;
using Microsoft.Toolkit.Uwp.Notifications;
using ModernWorkElevate.Core.Models;

/// <summary>
/// Shows toast notifications via <see cref="ToastContentBuilder"/>. A failure to
/// show a toast is logged and swallowed — it must never break an activation flow.
/// Justification text is intentionally never included in the toast body.
/// </summary>
public sealed class ToastService : IToastService
{
    private readonly ILogger<ToastService> _logger;

    public ToastService(ILogger<ToastService> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public void ShowActivationResult(string resourceName, ActivationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var (title, message) = result switch
        {
            { IsSuccess: true, Status: ActivationStatus.PendingApproval } =>
                ("Approval requested", $"{resourceName}: the activation is waiting for approval."),
            { IsSuccess: true } =>
                ("Role activated", $"{resourceName} is now active."),
            { Error: { } error } =>
                ("Activation failed", $"{resourceName}: {error.Message}"),
            _ => ("Activation", resourceName),
        };

        Show(title, message);
    }

    /// <inheritdoc />
    public void ShowDeactivationResult(string resourceName, ActivationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var (title, message) = result.Error is { } error
            ? ("Deactivation failed", $"{resourceName}: {error.Message}")
            : ("Role deactivated", $"{resourceName} was deactivated.");

        Show(title, message);
    }

    /// <inheritdoc />
    public void ShowApprovalOutcome(string resourceName, ApprovalOutcome outcome, string? reviewerName = null)
    {
        var by = string.IsNullOrWhiteSpace(reviewerName) ? null : reviewerName;
        var (title, message) = outcome switch
        {
            ApprovalOutcome.Approved when by is not null => ("Approved", $"{resourceName} was approved by {by} and is now active."),
            ApprovalOutcome.Approved => ("Approved", $"{resourceName} was approved and is now active."),
            ApprovalOutcome.Denied when by is not null => ("Request denied", $"{resourceName}: {by} denied the request."),
            ApprovalOutcome.Denied => ("Request denied", $"{resourceName}: the approver denied the request."),
            ApprovalOutcome.Canceled => ("Request canceled", $"{resourceName}: the request was canceled."),
            ApprovalOutcome.Expired => ("Request expired", $"{resourceName}: no approver responded in time."),
            ApprovalOutcome.Failed => ("Activation failed", $"{resourceName} was approved, but the activation failed."),
            _ => ("Request closed", $"{resourceName} is no longer waiting for approval."),
        };

        Show(title, message);
    }

    /// <inheritdoc />
    public void ShowRequestsToReview(IReadOnlyList<(string Requester, string Resource)> requests)
    {
        ArgumentNullException.ThrowIfNull(requests);
        switch (requests.Count)
        {
            case 0:
                return;
            case 1:
                Show("Approval needed", $"{requests[0].Requester} asks for {requests[0].Resource}. Open ModernWork Elevate to approve or deny.");
                return;
            default:
                Show("Approvals needed", $"{requests.Count} requests wait for your approval. Open ModernWork Elevate to approve or deny.");
                return;
        }
    }

    /// <inheritdoc />
    public void ShowError(string title, string detail) => Show(title, detail);

    private void Show(string title, string message)
    {
        try
        {
            new ToastContentBuilder()
                .AddText(title)
                .AddText(message)
                .Show();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Toast notification could not be shown");
        }
    }
}
