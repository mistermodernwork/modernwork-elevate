namespace ModernWorkElevate.AppAvalonia.ViewModels;

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModernWorkElevate.Core.Auth;
using ModernWorkElevate.Core.Models;

/// <summary>
/// A row in the "Requests to approve" list: someone else's activation request that the
/// signed-in user is an approver for. The approver writes a reason and approves or denies
/// it here instead of in the portal.
/// </summary>
public sealed partial class ApprovalReviewItemViewModel : ObservableObject
{
    /// <summary>The longest reason PIM accepts for a decision.</summary>
    public const int MaxJustificationLength = 500;

    private readonly Func<ApprovalReviewItemViewModel, ApprovalDecision, Task> _review;

    /// <summary>Tenant display name, pushed in by the shell once resolved.</summary>
    [ObservableProperty]
    private string? _tenantName;

    /// <summary>The user's short name for the approving enrollment, or <c>null</c> when none is set.</summary>
    [ObservableProperty]
    private string? _accountAlias;

    /// <summary>Subscription name for a resource-group scope, resolved by the shell.</summary>
    [ObservableProperty]
    private string? _scopeSubscriptionName;

    /// <summary>The approver's reason for the decision. Required by PIM; never logged.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApproveCommand))]
    [NotifyCanExecuteChangedFor(nameof(DenyCommand))]
    private string _decisionJustification = string.Empty;

    /// <summary>A decision is on its way to the service.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApproveCommand))]
    [NotifyCanExecuteChangedFor(nameof(DenyCommand))]
    private bool _isSubmitting;

    /// <summary>Why the last decision was not recorded, or <c>null</c>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorText;

    public ApprovalReviewItemViewModel(
        ApprovalReviewRequest request,
        SignedInAccount account,
        Func<ApprovalReviewItemViewModel, ApprovalDecision, Task> review)
    {
        Request = request;
        Account = account;
        _review = review;
    }

    /// <summary>The request as the service reported it.</summary>
    public ApprovalReviewRequest Request { get; }

    /// <summary>The approver's enrollment the request was read through.</summary>
    public SignedInAccount Account { get; }

    /// <summary>Role or group name.</summary>
    public string DisplayName => Request.DisplayName;

    /// <summary>"Requested by: Alex Example" — or the object id when the tenant did not name them.</summary>
    public string RequesterLine => $"Requested by: {RequesterLabel}";

    /// <summary>The requester's reason, as they wrote it.</summary>
    public string ReasonLine => $"Reason: {Request.Justification}";

    /// <summary>Whether the requester gave a reason.</summary>
    public bool HasReason => !string.IsNullOrWhiteSpace(Request.Justification);

    /// <summary>"Ticket: INC-42".</summary>
    public string TicketLine => $"Ticket: {Request.TicketNumber}";

    /// <summary>Whether the requester referenced a ticket.</summary>
    public bool HasTicket => !string.IsNullOrWhiteSpace(Request.TicketNumber);

    /// <summary>"Tenant: Contoso · as admin@contoso.com" — which of the user's sign-ins answers.</summary>
    public string TenantLine
        => $"Tenant: {TenantLabelFormatter.Format(TenantName, Account.TenantId)} · as {AccountAlias ?? Account.Username}";

    /// <inheritdoc cref="ActiveAssignmentItemViewModel.TypeLine"/>
    public string TypeLine => $"Type: {ResourceKindLabels.For(Request.Kind)}";

    /// <inheritdoc cref="ActiveAssignmentItemViewModel.ShowType"/>
    public bool ShowType => Request.Kind != PimResourceKind.AzureResourceRole;

    /// <inheritdoc cref="ActiveAssignmentItemViewModel.ScopeLine"/>
    public string ScopeLine => Request.Kind == PimResourceKind.AzureResourceRole
        ? $"Scope: {ScopeNameFormatter.Describe(Request.ScopeId, Request.ScopeLabel, ScopeSubscriptionName)}"
        : Request.ScopeLabel ?? string.Empty;

    /// <inheritdoc cref="ActiveAssignmentItemViewModel.HasScope"/>
    public bool HasScope => !string.IsNullOrWhiteSpace(Request.ScopeLabel);

    /// <summary>Tenant GUID behind the tenant line.</summary>
    public string TenantTooltip => Account.TenantId;

    /// <summary>Full scope path behind the scope line.</summary>
    public string ScopeTooltip => Request.ScopeId;

    /// <summary>"Requested 14:32 · 2h".</summary>
    public string RequestedLine
    {
        get
        {
            if (Request.RequestedAt is not { } requestedAt)
            {
                return Request.RequestedDuration is { } only && only > TimeSpan.Zero
                    ? $"For {DurationLabel.Format(only)}"
                    : string.Empty;
            }

            var at = requestedAt.ToLocalTime();
            var when = at.Date == DateTimeOffset.Now.Date
                ? at.ToString("t", CultureInfo.CurrentCulture)
                : at.ToString("g", CultureInfo.CurrentCulture);
            return Request.RequestedDuration is { } duration && duration > TimeSpan.Zero
                ? $"Requested {when} · {DurationLabel.Format(duration)}"
                : $"Requested {when}";
        }
    }

    /// <summary>Whether there is a requested-at or duration line to show.</summary>
    public bool HasRequestedLine => RequestedLine.Length > 0;

    /// <summary>Whether <see cref="ErrorText"/> has something to say.</summary>
    public bool HasError => !string.IsNullOrEmpty(ErrorText);

    /// <summary>What a screen reader announces for the row.</summary>
    public string AccessibleName => $"{RequesterLabel} requests {DisplayName}. {RequestedLine}";

    /// <summary>A short label for notifications: who asks for what.</summary>
    public string RequesterLabel => !string.IsNullOrWhiteSpace(Request.RequesterName)
        ? Request.RequesterName!
        : $"user {Request.RequesterId}";

    private bool CanDecide()
        => !IsSubmitting
            && !string.IsNullOrWhiteSpace(DecisionJustification)
            && DecisionJustification.Length <= MaxJustificationLength;

    [RelayCommand(CanExecute = nameof(CanDecide))]
    private Task ApproveAsync() => _review(this, ApprovalDecision.Approve);

    [RelayCommand(CanExecute = nameof(CanDecide))]
    private Task DenyAsync() => _review(this, ApprovalDecision.Deny);

    partial void OnTenantNameChanged(string? value) => OnPropertyChanged(nameof(TenantLine));

    partial void OnAccountAliasChanged(string? value) => OnPropertyChanged(nameof(TenantLine));

    partial void OnScopeSubscriptionNameChanged(string? value) => OnPropertyChanged(nameof(ScopeLine));
}
