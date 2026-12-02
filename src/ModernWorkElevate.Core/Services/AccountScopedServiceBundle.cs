namespace ModernWorkElevate.Core.Services;

/// <summary>
/// Holds the per-account service instances. The <see cref="PolicyService"/>
/// shares the singleton <see cref="Core.Caching.PolicyCache"/> — keys are
/// already tenant-scoped, so caching across accounts is safe.
/// </summary>
public sealed record AccountScopedServiceBundle(
    IPimRoleService RoleService,
    IPimGroupService GroupService,
    IPimAzureResourceService AzureResourceService,
    IPolicyService PolicyService);
