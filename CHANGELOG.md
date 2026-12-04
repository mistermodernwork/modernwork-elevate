# Changelog

All notable changes to ModernWork Elevate. Versions follow [semantic versioning](https://semver.org). Each
entry also ships inside the app as its "what's new" text (`packaging/release-notes/<version>.md`).

## Unreleased

Already on `master`, coming with the next version. Nothing yet.

## 1.5.3

Approver improvements; no change in permissions, settings, stored data or network destinations.

- Approvals: opening the popup reloads every list (requests to approve, own pending requests,
  active and eligible roles) when the last successful refresh is more than 15 seconds old. The
  60-second background refresh is unchanged; a faster poll was not added, to keep the load on
  Microsoft Graph and Azure Resource Manager the same for users who approve nothing.
- Notifications: clicking any toast from the app opens the popup, also when the click starts a
  closed app. Before, the click only dismissed the toast.

## 1.5.2

Maintenance release for the installer; no change in the app, features, permissions, settings or
network destinations.

- Installer: WiX Toolset 5.0.2 → 7.0.1 (WixToolset.Sdk, WixToolset.Util.wixext). WiX v5 has had no
  community security fixes since 2026-02-05, and the Util custom action that closes a running app
  during upgrades runs inside the MSI. Every MSI table is identical to the WiX v5 build apart from the
  per-build `ProductCode`.
- Build: WiX v7 requires accepting its Open Source Maintenance Fee EULA. `build.ps1 -AcceptWixEula`
  does that; without it the MSI step stops with `WIX7015`. The EULA asks a fee only of users with
  revenue from WiX use and an annual gross revenue of US$10,000 or more. Organizations that build their
  own MSI check the terms for themselves (`docs/deployment.md`).
## 1.5.1

Maintenance release; no change in features, permissions, settings or network destinations.

- Dependencies: Microsoft.Graph 5.105.0 → 6.12.0 (Microsoft.Graph.Core 4.0.1) with Kiota 1.22.2 →
  2.2.0; activation request bodies are byte-identical to 1.5.0. MSAL.NET (Client, Broker,
  Extensions.Msal) 4.92.0 → 4.93.0. Avalonia 12.1.6 → 12.2.1. Serilog.Extensions.Hosting 8.0.0 →
  10.0.0. Microsoft.Extensions.* stay on 10.0.x: the 11.x packages would ship their own
  `System.Text.Json` and three other runtime assemblies, which .NET 10 runtime security patches would
  then no longer reach.
- Build: the test platform (Microsoft.Testing.Platform 2.5.2, deprecated on NuGet) is pinned to
  2.5.3; CI and release builds opt out of .NET CLI and test-platform telemetry.
## 1.5.0

- **Approve requests in the app.** Approvers get a **Requests to approve** section at the top of the
  panel: other people's activation requests that wait for them — directory roles, PIM for Groups
  and Azure resource roles, in every connected tenant — with requester, reason, ticket, scope and
  duration. Type a reason and click **Approve** or **Deny**; the decision is recorded in PIM as in
  the portal. A request another approver answered first is reported as such. New requests are
  announced once with a notification. Extend and renew requests stay in the portal (Microsoft
  offers no API for them). No new permission; directory-role decisions use Graph's beta
  `roleAssignmentApprovals`, Azure ones ARM's `2021-01-01-preview` approvals API.
- **Approved by whom, active right away.** When your own request is approved, the app renews the
  account's tokens silently before it tells you, so a directory role or PIM group is already in the
  token, and the notification names the approver where the tenant lets the requester read it.
- Maintenance: the ARM bearer token is only attached to https requests for the cloud's ARM host;
  CI and release actions are pinned to commit SHAs; a failing scheduled update check can no longer
  end the app; `Remove-ModernWorkElevateUserData.ps1 -AllProfiles` does not follow junctions;
  System.Drawing.Common 11, Serilog.Sinks.File 7, StyleCop.Analyzers 1.3.180.

## 1.4.2

- Logs no longer contain sign-in names (UPN) or mail addresses from Graph, Azure Resource Manager or
  sign-in error messages (for example ARM's `AuthorizationFailed`, which names the caller), including
  unhandled exceptions; the address is masked, error code, HTTP status and request id stay in the log.
  Also covers the pending-approval reads added in 1.4.

## 1.4.1

First release of the 1.4 line; contains everything listed under 1.4.0.

- 1.4.0 was tagged but never published: the release workflow had become invalid (GitHub evaluates
  `${{ }}` even inside comments of a `run:` block, and an empty one rejected the whole file), so
  the tag started no build. Fixed; the app code is the same as in 1.4.0.

## 1.4.0

- **Optional check for new versions.** Settings → Updates → *Check for new versions* (off by
  default) asks GitHub once a day for the latest release and shows a notice only when a newer
  version exists; its button opens the release page. Nothing is downloaded or installed. New
  machine policy `UpdateCheck` (ADMX *Check GitHub for new versions*): 1 = on, 0 = never contact
  GitHub. The earlier `AutomaticUpdatesEnabled` setting — written as true without asking — no
  longer counts as consent. The unused download/restart flow of the update window is removed.
  `PRIVACY.md` names GitHub as the one optional destination.
- **Installer detects .NET 10.** The MSI's runtime check never found an installed runtime — WiX put
  the search depth on the directory row, not the file row, so `System.Private.CoreLib.dll` was never
  looked for in the version folder — and every install needed `SKIPRUNTIMECHECK=1`. The check now
  reads the version of `dotnet.exe`; the property is only needed when the runtime comes later.
- **Waiting for approval.** Your own activation requests that an approver has not decided yet are
  listed above ACTIVE — for directory roles, PIM for Groups and Azure resource roles, read from
  Microsoft, so they survive a restart and include requests made in the portal. While something
  waits, the app checks every 15 seconds; an approval, denial, expiry or cancellation raises a
  notification, and an approved role switches to ACTIVE at once. No new permission: the app reads
  the request status only, so the notification does not name the approver.
- Release builds can be signed with Azure Artifact Signing: the release workflow signs in with
  GitHub OIDC (environment `release`) instead of importing a `.pfx` secret, which new publicly
  trusted certificates no longer allow. `build.ps1` / `sign.ps1` gain `-ArtifactSigningMetadata` and
  `-ArtifactSigningDlib`; certificate signing with `-CertificateThumbprint` is unchanged. Without
  configuration, releases stay unsigned. Setup: `docs/code-signing-wdac.md`.
- Tests moved from xunit 2.9.3 to xunit v3 (`xunit.v3` 4.0.3) on Microsoft.Testing.Platform:
  `dotnet test` runs in the .NET 10 SDK's MTP mode (`global.json` → `test.runner`), coverage comes
  from `coverlet.MTP` 10.1.1 with its settings in `src/ModernWorkElevate.Tests/testconfig.json`
  (replaces `coverlet.runsettings`). `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk` and
  `coverlet.collector` are no longer needed. Tests pass `TestContext.Current.CancellationToken`
  to async calls (xunit analyzer xUnit1051). No change to the app.
- Dependencies: Microsoft.Extensions.* 10.0.15 (.NET 10 servicing), Microsoft.Graph 5.105.0 (pulls
  Microsoft.IdentityModel 8.x instead of the deprecated 7.6), System.Drawing.Common 4.7.3,
  Serilog.Sinks.Console 6.1.1; test tooling updated.
- Links open in the browser only when they are absolute `https` URLs.
- CI runs with a read-only `GITHUB_TOKEN`; the release job reads the tag name from the
  environment instead of interpolating it into the script.

## 1.3.6

First public release; contains everything listed under 1.3.1 and 1.3.2.

- GitHub Actions updated: `actions/checkout` 7, `actions/setup-dotnet` 6, `actions/upload-artifact` 7.
- Release workflow: `SHA256SUMS.txt` is written after hashing instead of inside the same pipeline,
  which locked the file and failed the "Package deployment kit" step.
- Build output (`artifacts/`) is ignored and no longer part of the repository.
- ADMX namespace prefix renamed from `entrapimmanager` to `modernworkelevate`; the namespace and the
  registry paths are unchanged, so existing Group Policy settings keep working.
- Installer default version and detection script aligned with `Directory.Build.props`.

## 1.3.2

- Background reads (refresh timer, policy prefetch, network-change reload) never open a WAM
  window: `InteractiveAuthScope` allows prompts only for Activate, Stop, Extend and Refresh.
  A tenant whose session expired shows "Sign-in required … Click Refresh".
- Refresh renews each account's Graph token first — silently, or with one sign-in window per
  account, sequentially and with a 5-minute budget.
- A dismissed sign-in window suppresses further prompts for that enrollment for 15 seconds.
- The tray popup stays open while a WAM window is open and takes the focus back afterwards; a
  hidden popup is no longer used as the prompt's parent window.
- Activation and deactivation get the 5-minute sign-in budget instead of 30 seconds.
- Fresh-sign-in guide link points at the `master` branch.

## 1.3.1

- New app and tray icon: a blue tile with an upward arrow; status dot unchanged. Icons are
  generated with `build/generate-icons.py` (cairosvg + Pillow) instead of a bash script.
- The list reloads a few seconds after the network comes back (logon, wake-up, VPN), and every
  20 seconds while a tenant shows a load error.
- Transient failures of the background Azure sign-in (no network, broker not ready) no longer park
  the Azure surface for an hour; only failures that need an admin (consent, Conditional Access) do.
- Refresh button and tray menu forget the Azure backoff and ask again; so does a new sign-in.
- Proxy: the app's own requests (Graph, Azure Resource Manager, MSAL metadata, network check)
  answer an authenticating proxy with the Windows logon (Kerberos/NTLM) instead of failing with
  407 — for PAC setups that send only the sign-in hosts through the proxy (tenant restrictions v2).
- Tenant restrictions (AADSTS5000211 / AADSTS500021) get their own message naming the
  cross-tenant access settings; deployment guide has a new network, proxy and tenant restrictions
  section.
- Network check: HTTP 407 counts as a failure (it was "reachable"), and a host routed differently
  from its group is marked "direct" or "via <proxy>".
- Using directives sorted for StyleCop SA1210 after the rename.
- Azure load errors name the cause: Azure Resource Manager unreachable (proxy/firewall), proxy
  authentication (407), a transient sign-in failure, or a generic Azure-specific text.

## 1.3.0

First public release.

- Activation of Entra ID directory roles, PIM for Groups (membership and ownership) and PIM for
  Azure resources across several accounts, tenants and the Global and China clouds.
- Sign-in exclusively through the Windows account broker (WAM); no tokens on disk; no device-code
  or password flows.
- Per-machine WiX MSI with silent install, in-place upgrade and detection script; machine policy
  with ADMX/ADML (tenant list, tenant lock); per-user data with a user-only ACL.
- Windows 11 design with the user's accent colour; one row per role/group/scope.
- Graph queries fall back to smaller `$expand` sets when a tenant rejects them.
- Build script with tests, signing (signtool or Authenticode fallback), signature report and MSI;
  GitHub workflow that publishes signed or unsigned MSIs as a release.
