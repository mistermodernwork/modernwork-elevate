namespace ModernWorkElevate.Core.Services;

using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Identity.Client;
using ModernWorkElevate.Core.Arm;
using ModernWorkElevate.Core.Auth;
using ModernWorkElevate.Core.Configuration;
using ModernWorkElevate.Core.ErrorHandling;
using ModernWorkElevate.Core.Models;

/// <summary>
/// Fans out to all three PIM surfaces in parallel for reads, and dispatches
/// activation/deactivation to the correct service based on resource kind.
/// </summary>
/// <remarks>
/// All operations resolve a per-account service bundle from
/// <see cref="IAccountScopedServices"/>. The cross-tenant aggregator uses
/// <see cref="Task.WhenAll{T}"/> over independent per-account tasks, each with
/// its own timeout so a slow tenant cannot block the rest. Within an account
/// the Azure surface is isolated the same way — a tenant without the ARM
/// permission must still show its directory roles and groups.
/// </remarks>
public sealed class EligibilityAggregator : IEligibilityAggregator
{
    // Raised from 20 s after a field timeout on a healthy tenant (2026-09-04):
    // the ARM tenant-root listing pages over every scope in the estate, and a
    // single retry on a 429 already exceeded the old budget. Still well inside
    // the 60 s refresh interval.
    private static readonly TimeSpan PerAccountTimeout = TimeSpan.FromSeconds(30);

    // Inside the per-account budget: a consent prompt hanging on the ARM
    // surface must time out before it takes the Graph results down with it.
    private static readonly TimeSpan AzureSurfaceTimeout = TimeSpan.FromSeconds(25);

    // A tenant that has not consented cannot start consenting by itself, so
    // asking again every minute only burns a token call and keeps the same error
    // on screen. In-memory only — a restart tries again.
    private static readonly TimeSpan AzureBackoff = TimeSpan.FromHours(1);

    // The approver's name only decorates a notification; it must not hold the
    // notification back for long.
    private static readonly TimeSpan ReviewerLookupTimeout = TimeSpan.FromSeconds(10);

    private readonly IAccountScopedServices _accountServices;
    private readonly ModernWorkElevateOptions _options;
    private readonly ILogger<EligibilityAggregator> _logger;
    private readonly ConcurrentDictionary<string, (DateTimeOffset Until, string Reason)> _azureBackoff =
        new(StringComparer.OrdinalIgnoreCase);

    public EligibilityAggregator(
        IAccountScopedServices accountServices,
        IOptions<ModernWorkElevateOptions> options,
        ILogger<EligibilityAggregator> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _accountServices = accountServices;
        _options = options.Value;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<EligibilityFetchResult> GetAllEligibilitiesAsync(
        SignedInAccount account, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        var bundle = _accountServices.GetServicesFor(account);

        var rolesTask = bundle.RoleService.GetEligibleRolesAsync(ct);
        var groupsTask = bundle.GroupService.GetEligibleGroupAccessAsync(ct);
        var azureTask = FetchAzureSafeAsync<PimEligibility>(account, bundle.AzureResourceService.GetEligibleAzureRolesAsync, ct);
        await Task.WhenAll(rolesTask, groupsTask, azureTask).ConfigureAwait(false);

        var azure = await azureTask.ConfigureAwait(false);
        PimEligibility[] all = [.. await rolesTask.ConfigureAwait(false), .. await groupsTask.ConfigureAwait(false), .. azure.Items];

        // One row per activatable role/group/scope — Graph returns one instance per
        // eligibility path (direct, via each group, split schedules).
        var unique = EligibilityDeduplicator.Collapse(all, account.ObjectId, out var collapsed);
        if (collapsed > 0)
        {
            _logger.LogDebug(
                "Collapsed {Count} duplicate eligibility instance(s) for account oid {ObjectId} tenant {TenantId}",
                collapsed,
                account.ObjectId,
                account.TenantId);
        }

        return new EligibilityFetchResult(unique, azure.LoadError);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ActiveAssignment>> GetAllActiveAssignmentsAsync(
        SignedInAccount account, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        var bundle = _accountServices.GetServicesFor(account);

        var rolesTask = bundle.RoleService.GetActiveRolesAsync(ct);
        var groupsTask = bundle.GroupService.GetActiveGroupAccessAsync(ct);
        var azureTask = FetchAzureSafeAsync<ActiveAssignment>(account, bundle.AzureResourceService.GetActiveAzureRolesAsync, ct);
        await Task.WhenAll(rolesTask, groupsTask, azureTask).ConfigureAwait(false);

        // No channel for the Azure reason here — the eligibility list carries it.
        var azure = await azureTask.ConfigureAwait(false);
        ActiveAssignment[] all = [.. await rolesTask.ConfigureAwait(false), .. await groupsTask.ConfigureAwait(false), .. azure.Items];

        // One row per active role/group/scope, like the eligibility list.
        return EligibilityDeduplicator.CollapseActive(all, account.ObjectId);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<SignedInAccount, ActiveAssignmentFetchResult>>
        GetAggregatedActiveAssignmentsAsync(
            IEnumerable<SignedInAccount> accounts, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(accounts);

        var snapshot = accounts.ToList();
        if (snapshot.Count == 0)
        {
            return new Dictionary<SignedInAccount, ActiveAssignmentFetchResult>();
        }

        var tasks = snapshot
            .Select(account => FetchSafeAsync(account, FetchActiveAssignmentsAsync, "Active assignments", ct))
            .ToList();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);

        var dict = new Dictionary<SignedInAccount, ActiveAssignmentFetchResult>();
        for (var i = 0; i < snapshot.Count; i++)
        {
            dict[snapshot[i]] = new ActiveAssignmentFetchResult(results[i].Items, results[i].LoadError);
        }

        return dict;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<SignedInAccount, EligibilityFetchResult>>
        GetAggregatedEligibilitiesAsync(
            IEnumerable<SignedInAccount> accounts, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(accounts);

        var snapshot = accounts.ToList();
        if (snapshot.Count == 0)
        {
            return new Dictionary<SignedInAccount, EligibilityFetchResult>();
        }

        var tasks = snapshot
            .Select(account => FetchSafeAsync(account, FetchEligibilitiesAsync, "Eligibilities", ct))
            .ToList();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);

        var dict = new Dictionary<SignedInAccount, EligibilityFetchResult>();
        for (var i = 0; i < snapshot.Count; i++)
        {
            dict[snapshot[i]] = new EligibilityFetchResult(results[i].Items, results[i].LoadError);
        }

        return dict;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<SignedInAccount, PendingApprovalFetchResult>>
        GetAggregatedPendingApprovalsAsync(
            IEnumerable<SignedInAccount> accounts, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(accounts);

        var snapshot = accounts.ToList();
        var results = await Task.WhenAll(snapshot.Select(account => FetchPendingApprovalsSafeAsync(account, ct)))
            .ConfigureAwait(false);

        var dict = new Dictionary<SignedInAccount, PendingApprovalFetchResult>();
        for (var i = 0; i < snapshot.Count; i++)
        {
            dict[snapshot[i]] = results[i];
        }

        return dict;
    }

    /// <inheritdoc />
    public async Task<ActivationStatus?> GetRequestStatusAsync(
        SignedInAccount account, PimResourceKind kind, string requestId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        var bundle = _accountServices.GetServicesFor(account);

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(PerAccountTimeout);
            return await (kind switch
            {
                PimResourceKind.DirectoryRole => bundle.RoleService.GetRequestStatusAsync(requestId, cts.Token),
                PimResourceKind.AzureResourceRole => bundle.AzureResourceService.GetRequestStatusAsync(requestId, cts.Token),
                _ => bundle.GroupService.GetRequestStatusAsync(requestId, cts.Token),
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Unread is not "decided": the caller falls back to whether the role is active.
            _logger.LogWarning(
                LogRedaction.ForLog(ex),
                "Request status read failed for request {RequestId}, account oid {ObjectId} tenant {TenantId}",
                requestId,
                account.ObjectId,
                account.TenantId);
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<SignedInAccount, ApprovalReviewFetchResult>> GetAggregatedRequestsToReviewAsync(
        IEnumerable<SignedInAccount> accounts, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(accounts);

        var snapshot = accounts.ToList();
        var results = await Task.WhenAll(snapshot.Select(account => FetchRequestsToReviewAsync(account, ct)))
            .ConfigureAwait(false);

        var dict = new Dictionary<SignedInAccount, ApprovalReviewFetchResult>();
        for (var i = 0; i < snapshot.Count; i++)
        {
            dict[snapshot[i]] = results[i];
        }

        return dict;
    }

    /// <inheritdoc />
    public async Task<ApprovalReviewResult> ReviewAsync(
        SignedInAccount account,
        ApprovalReviewRequest request,
        ApprovalDecision decision,
        string justification,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            var bundle = _accountServices.GetServicesFor(account);

            // A click on Approve or Deny: a sign-in or step-up window is what the user expects here.
            using var prompts = InteractiveAuthScope.Allow();
            return await (request.Kind switch
            {
                PimResourceKind.DirectoryRole => bundle.RoleService.ReviewAsync(request, decision, justification, ct),
                PimResourceKind.AzureResourceRole => bundle.AzureResourceService.ReviewAsync(request, decision, justification, ct),
                _ => bundle.GroupService.ReviewAsync(request, decision, justification, ct),
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not ArgumentException)
        {
            _logger.LogWarning(
                LogRedaction.ForLog(ex),
                "Approval decision for request {RequestId} failed for account oid {ObjectId} tenant {TenantId}",
                request.RequestId,
                account.ObjectId,
                account.TenantId);
            return ApprovalReviewResult.Failed(
                PimErrorMapper.MapException(ex, _options.HostingFor(account.Cloud, account.TenantId)));
        }
    }

    /// <inheritdoc />
    public async Task<string?> GetReviewerNameAsync(
        SignedInAccount account, PimResourceKind kind, string approvalId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (string.IsNullOrWhiteSpace(approvalId))
        {
            return null;
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(ReviewerLookupTimeout);
            var bundle = _accountServices.GetServicesFor(account);
            return await (kind switch
            {
                PimResourceKind.DirectoryRole => bundle.RoleService.GetReviewerNameAsync(approvalId, cts.Token),
                PimResourceKind.AzureResourceRole => bundle.AzureResourceService.GetReviewerNameAsync(approvalId, cts.Token),
                _ => bundle.GroupService.GetReviewerNameAsync(approvalId, cts.Token),
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogDebug("Reviewer lookup failed for approval {ApprovalId}: {Reason}", approvalId, ex.GetType().Name);
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<ActivationResult> ActivateAsync(
        SignedInAccount account, ActivationRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(request);
        var bundle = _accountServices.GetServicesFor(account);

        // A click on Activate: a sign-in or step-up window is what the user expects here.
        using var prompts = InteractiveAuthScope.Allow();
        return await (request.Eligibility.Kind switch
        {
            PimResourceKind.DirectoryRole => bundle.RoleService.ActivateAsync(request, ct),
            PimResourceKind.AzureResourceRole => bundle.AzureResourceService.ActivateAsync(request, ct),
            _ => bundle.GroupService.ActivateAsync(request, ct),
        }).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ActivationResult> DeactivateAsync(
        SignedInAccount account, ActiveAssignment assignment, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(assignment);
        var bundle = _accountServices.GetServicesFor(account);

        // A click on Stop.
        using var prompts = InteractiveAuthScope.Allow();
        return await (assignment.Kind switch
        {
            PimResourceKind.DirectoryRole => bundle.RoleService.DeactivateAsync(assignment, ct),
            PimResourceKind.AzureResourceRole => bundle.AzureResourceService.DeactivateAsync(assignment, ct),
            _ => bundle.GroupService.DeactivateAsync(assignment, ct),
        }).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<EligibleChildScope>> GetEligibleChildScopesAsync(
        SignedInAccount account, string scopeId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        return _accountServices.GetServicesFor(account).AzureResourceService.GetEligibleChildScopesAsync(scopeId, ct);
    }

    /// <inheritdoc />
    public void ForgetAzureBackoff(SignedInAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        _azureBackoff.TryRemove(BackoffKey(account), out _);
    }

    /// <inheritdoc />
    public void ForgetAllAzureBackoffs() => _azureBackoff.Clear();

    private static string BackoffKey(SignedInAccount account)
        => $"{account.ObjectId}|{account.TenantId}|{account.Cloud}";

    private async Task<(IReadOnlyList<PimEligibility> Items, string? LoadError)> FetchEligibilitiesAsync(
        SignedInAccount account, CancellationToken ct)
    {
        var result = await GetAllEligibilitiesAsync(account, ct).ConfigureAwait(false);
        return (result.Items, result.LoadError);
    }

    private async Task<(IReadOnlyList<ActiveAssignment> Items, string? LoadError)> FetchActiveAssignmentsAsync(
        SignedInAccount account, CancellationToken ct)
        => (await GetAllActiveAssignmentsAsync(account, ct).ConfigureAwait(false), null);

    /// <summary>
    /// Runs <paramref name="fetch"/> for a single account with a per-account
    /// timeout, logging any failure and returning it as an empty list plus a
    /// user-facing reason. Used by the cross-tenant fan-out so a slow or
    /// broken tenant cannot poison the aggregate result.
    /// </summary>
    private async Task<(IReadOnlyList<T> Items, string? LoadError)> FetchSafeAsync<T>(
        SignedInAccount account,
        Func<SignedInAccount, CancellationToken, Task<(IReadOnlyList<T> Items, string? LoadError)>> fetch,
        string fetchLabel,
        CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(PerAccountTimeout);
            return await fetch(account, cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(
                LogRedaction.ForLog(ex),
                "{Label} fetch failed for account oid {ObjectId} tenant {TenantId}",
                fetchLabel,
                account.ObjectId,
                account.TenantId);
            return (Array.Empty<T>(), PimErrorMapper.DescribeFetchFailure(ex, account.AuthMethod, _options.HostingFor(account.Cloud, account.TenantId)));
        }
    }

    /// <summary>
    /// One account's pending requests across the three surfaces, each read on its own: a
    /// surface that fails is named in <see cref="PendingApprovalFetchResult.UnreadKinds"/>
    /// and the others still report. Only when all three fail is it a
    /// <see cref="PendingApprovalFetchResult.LoadError"/>.
    /// </summary>
    private async Task<PendingApprovalFetchResult> FetchPendingApprovalsSafeAsync(SignedInAccount account, CancellationToken ct)
    {
        try
        {
            return await FetchPendingApprovalsAsync(account, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The per-account timeout, or the account's services failing to build.
            _logger.LogWarning(
                LogRedaction.ForLog(ex),
                "Pending approvals fetch failed for account oid {ObjectId} tenant {TenantId}",
                account.ObjectId,
                account.TenantId);
            return new PendingApprovalFetchResult(
                [],
                PimErrorMapper.DescribeFetchFailure(ex, account.AuthMethod, _options.HostingFor(account.Cloud, account.TenantId)),
                new HashSet<PimResourceKind>());
        }
    }

    private async Task<PendingApprovalFetchResult> FetchPendingApprovalsAsync(SignedInAccount account, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(PerAccountTimeout);
        var bundle = _accountServices.GetServicesFor(account);

        var rolesTask = ReadPendingSurfaceAsync(account, "Directory role", bundle.RoleService.GetPendingApprovalsAsync, cts.Token);
        var groupsTask = ReadPendingSurfaceAsync(account, "Group", bundle.GroupService.GetPendingApprovalsAsync, cts.Token);
        var azureTask = FetchAzureSafeAsync<PendingApprovalRequest>(account, bundle.AzureResourceService.GetPendingApprovalsAsync, cts.Token);
        await Task.WhenAll(rolesTask, groupsTask, azureTask).ConfigureAwait(false);

        var roles = await rolesTask.ConfigureAwait(false);
        var groups = await groupsTask.ConfigureAwait(false);
        var azure = await azureTask.ConfigureAwait(false);

        var unread = new HashSet<PimResourceKind>();
        if (roles.Error is not null)
        {
            unread.Add(PimResourceKind.DirectoryRole);
        }

        if (groups.Error is not null)
        {
            unread.Add(PimResourceKind.GroupMembership);
            unread.Add(PimResourceKind.GroupOwnership);
        }

        if (azure.LoadError is not null)
        {
            unread.Add(PimResourceKind.AzureResourceRole);
        }

        var loadError = roles.Error is not null && groups.Error is not null && azure.LoadError is not null
            ? PimErrorMapper.DescribeFetchFailure(roles.Error, account.AuthMethod, _options.HostingFor(account.Cloud, account.TenantId))
            : null;

        PendingApprovalRequest[] all = [.. roles.Items, .. groups.Items, .. azure.Items];
        return new PendingApprovalFetchResult(all, loadError, unread);
    }

    /// <summary>
    /// One account's requests to review across the three surfaces, each read on its own:
    /// a surface that fails is named in <see cref="ApprovalReviewFetchResult.UnreadKinds"/>
    /// so the caller keeps what it showed before.
    /// </summary>
    private async Task<ApprovalReviewFetchResult> FetchRequestsToReviewAsync(SignedInAccount account, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(PerAccountTimeout);
            var bundle = _accountServices.GetServicesFor(account);

            var rolesTask = ReadReviewSurfaceAsync(account, "Directory role", bundle.RoleService.GetRequestsToReviewAsync, cts.Token);
            var groupsTask = ReadReviewSurfaceAsync(account, "Group", bundle.GroupService.GetRequestsToReviewAsync, cts.Token);
            var azureTask = FetchAzureSafeAsync<ApprovalReviewRequest>(account, bundle.AzureResourceService.GetRequestsToReviewAsync, cts.Token);
            await Task.WhenAll(rolesTask, groupsTask, azureTask).ConfigureAwait(false);

            var roles = await rolesTask.ConfigureAwait(false);
            var groups = await groupsTask.ConfigureAwait(false);
            var azure = await azureTask.ConfigureAwait(false);

            var unread = new HashSet<PimResourceKind>();
            if (roles is null)
            {
                unread.Add(PimResourceKind.DirectoryRole);
            }

            if (groups is null)
            {
                unread.Add(PimResourceKind.GroupMembership);
                unread.Add(PimResourceKind.GroupOwnership);
            }

            if (azure.LoadError is not null)
            {
                unread.Add(PimResourceKind.AzureResourceRole);
            }

            ApprovalReviewRequest[] all = [.. roles ?? [], .. groups ?? [], .. azure.Items];
            return new ApprovalReviewFetchResult(all, unread);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(
                LogRedaction.ForLog(ex),
                "Requests-to-review fetch failed for account oid {ObjectId} tenant {TenantId}",
                account.ObjectId,
                account.TenantId);
            return new ApprovalReviewFetchResult([], Enum.GetValues<PimResourceKind>().ToHashSet());
        }
    }

    /// <summary>One Graph surface's requests to review, or <c>null</c> when it could not be read.</summary>
    private async Task<IReadOnlyList<ApprovalReviewRequest>?> ReadReviewSurfaceAsync(
        SignedInAccount account,
        string surface,
        Func<CancellationToken, Task<IReadOnlyList<ApprovalReviewRequest>>> read,
        CancellationToken ct)
    {
        try
        {
            return await read(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Debug, not Warning: most users approve nothing, and a tenant that refuses the
            // approver query would otherwise write a warning every minute.
            _logger.LogDebug(
                "{Surface} requests-to-review fetch failed for account oid {ObjectId} tenant {TenantId}: {Reason}",
                surface,
                account.ObjectId,
                account.TenantId,
                ex.GetType().Name);
            return null;
        }
    }

    /// <summary>One Graph surface's pending requests, or its failure as a value.</summary>
    private async Task<(IReadOnlyList<PendingApprovalRequest> Items, Exception? Error)> ReadPendingSurfaceAsync(
        SignedInAccount account,
        string surface,
        Func<CancellationToken, Task<IReadOnlyList<PendingApprovalRequest>>> read,
        CancellationToken ct)
    {
        try
        {
            return (await read(ct).ConfigureAwait(false), null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(
                LogRedaction.ForLog(ex),
                "{Surface} pending approvals fetch failed for account oid {ObjectId} tenant {TenantId}",
                surface,
                account.ObjectId,
                account.TenantId);
            return ([], ex);
        }
    }

    /// <summary>
    /// Runs one Azure Resource Manager read with its own timeout and turns its
    /// failure into a user-facing reason instead of an exception, so the Graph
    /// surfaces of the same account are unaffected. A failed token acquisition
    /// (consent missing, prompt dismissed) or a timed-out prompt puts the
    /// enrollment on <see cref="AzureBackoff"/>; an ordinary ARM error is
    /// simply retried on the next refresh.
    /// </summary>
    private async Task<(IReadOnlyList<T> Items, string? LoadError)> FetchAzureSafeAsync<T>(
        SignedInAccount account,
        Func<CancellationToken, Task<IReadOnlyList<T>>> fetch,
        CancellationToken ct)
    {
        var key = BackoffKey(account);
        if (_azureBackoff.TryGetValue(key, out var backoff) && backoff.Until > DateTimeOffset.UtcNow)
        {
            return (Array.Empty<T>(), backoff.Reason);
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(AzureSurfaceTimeout);
            return (await fetch(cts.Token).ConfigureAwait(false), null);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(
                LogRedaction.ForLog(ex),
                "Azure resource roles fetch failed for account oid {ObjectId} tenant {TenantId}",
                account.ObjectId,
                account.TenantId);

            var reason = "Azure resource roles unavailable: " + (ex is OperationCanceledException
                ? "the request timed out."
                : PimErrorMapper.DescribeAzureFetchFailure(ex, account.AuthMethod, _options.HostingFor(account.Cloud, account.TenantId)));

            // Only a sign-in failure that needs a person (consent, Conditional Access)
            // earns the hour. Anything transient — a slow read on a large estate, a token
            // call that didn't finish, no network or a broker not ready yet right after
            // logon — may well succeed on the next tick, and an hour without Azure roles
            // behind a stale banner is the worse answer by far.
            if (ex is MsalException && !PimErrorMapper.IsTransientFailure(ex))
            {
                _azureBackoff[key] = (DateTimeOffset.UtcNow + AzureBackoff, reason);
            }

            return (Array.Empty<T>(), reason);
        }
    }
}
