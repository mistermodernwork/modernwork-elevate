namespace ModernWorkElevate.Core.Models;

/// <summary>An approver's answer to an activation request.</summary>
public enum ApprovalDecision
{
    /// <summary>Let the requester have the role.</summary>
    Approve,

    /// <summary>Refuse the request.</summary>
    Deny,
}
