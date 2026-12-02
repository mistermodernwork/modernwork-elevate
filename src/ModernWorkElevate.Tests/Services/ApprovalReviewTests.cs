namespace ModernWorkElevate.Tests.Services;

using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModernWorkElevate.Core.Auth;
using ModernWorkElevate.Core.Configuration;
using ModernWorkElevate.Core.Graph;
using ModernWorkElevate.Core.Models;
using ModernWorkElevate.Core.Services;
using ModernWorkElevate.Tests.TestSupport;
using Moq;

/// <summary>
/// The approver side: listing other people's requests and recording a decision on all
/// three surfaces. A decision changes someone else's access in the tenant, so the URL,
/// the body and the "someone was faster" path are pinned down here.
/// </summary>
public sealed class ApprovalReviewTests
{
    private const string ApprovalId = "6b7c8d9e-1111-4222-8333-944455566677";
    private const string StepId = "1f2e3d4c-aaaa-4bbb-8ccc-0d0e0f101112";

    private const string RoleRequestsToReview = """
        {
          "value": [
            {
              "id": "6b7c8d9e-1111-4222-8333-944455566677",
              "status": "PendingApproval",
              "action": "selfActivate",
              "approvalId": "6b7c8d9e-1111-4222-8333-944455566677",
              "principalId": "requester-oid",
              "roleDefinitionId": "role-def-ga",
              "directoryScopeId": "/",
              "justification": "INC-42 outage",
              "createdDateTime": "2026-12-02T08:00:00Z",
              "ticketInfo": { "ticketNumber": "INC-42" },
              "scheduleInfo": { "expiration": { "type": "afterDuration", "duration": "PT2H" } },
              "roleDefinition": { "id": "role-def-ga", "displayName": "Global Administrator" },
              "principal": { "@odata.type": "#microsoft.graph.user", "id": "requester-oid", "displayName": "Alex Requester" }
            },
            {
              "id": "7c8d9e0f-1111-4222-8333-944455566677",
              "status": "PendingApproval",
              "action": "selfExtend",
              "principalId": "requester-oid",
              "roleDefinitionId": "role-def-ga",
              "directoryScopeId": "/"
            }
          ]
        }
        """;

    private const string OpenStep = """
        { "value": [ { "id": "1f2e3d4c-aaaa-4bbb-8ccc-0d0e0f101112", "assignedToMe": true, "status": "InProgress", "reviewResult": "NotReviewed" } ] }
        """;

    private const string DecidedStep = """
        { "value": [ { "id": "1f2e3d4c-aaaa-4bbb-8ccc-0d0e0f101112", "assignedToMe": true, "status": "Completed", "reviewResult": "Approved",
          "reviewedDateTime": "2026-12-02T08:05:00Z", "reviewedBy": { "id": "approver-oid", "displayName": "Pat Approver" } } ] }
        """;

    private const string Conflict = """
        { "error": { "code": "Conflict", "message": "The request has already been approved." } }
        """;

    private const string GroupRequestsToReview = """
        {
          "value": [
            {
              "id": "6b7c8d9e-1111-4222-8333-944455566677",
              "status": "PendingApproval",
              "action": "selfActivate",
              "accessId": "owner",
              "groupId": "group-1",
              "principalId": "requester-oid",
              "justification": "Release",
              "principal": { "@odata.type": "#microsoft.graph.user", "id": "requester-oid", "displayName": "Alex Requester" }
            }
          ]
        }
        """;

    private const string ArmRequestsToReview = """
        {
          "value": [
            {
              "name": "fea7a502-9a96-4806-a26f-eee560e52045",
              "properties": {
                "scope": "/subscriptions/sub-1",
                "roleDefinitionId": "/subscriptions/sub-1/providers/Microsoft.Authorization/roleDefinitions/b24988ac-6180-42a0-ab88-20f7382dd24c",
                "principalId": "requester-oid",
                "requestType": "SelfActivate",
                "status": "PendingApproval",
                "approvalId": "/providers/Microsoft.Authorization/roleAssignmentApprovals/6b7c8d9e-1111-4222-8333-944455566677",
                "justification": "Deploy",
                "ticketInfo": { "ticketNumber": "CHG-7" },
                "scheduleInfo": { "expiration": { "type": "AfterDuration", "duration": "PT4H" } },
                "expandedProperties": {
                  "principal": { "id": "requester-oid", "displayName": "Alex Requester", "type": "User" },
                  "scope": { "id": "/subscriptions/sub-1", "displayName": "Pay-As-You-Go", "type": "subscription" },
                  "roleDefinition": { "displayName": "Contributor" }
                }
              }
            },
            {
              "name": "0a1b2c3d-0000-4000-8000-000000000001",
              "properties": {
                "requestType": "SelfActivate",
                "status": "Provisioned",
                "approvalId": "/providers/Microsoft.Authorization/roleAssignmentApprovals/0a1b2c3d-0000-4000-8000-000000000001"
              }
            }
          ]
        }
        """;

    private const string ArmOpenStage = """
        { "value": [ { "name": "1f2e3d4c-aaaa-4bbb-8ccc-0d0e0f101112", "properties": { "assignedToMe": true, "status": "InProgress", "reviewResult": "NotReviewed" } } ] }
        """;

    private const string ArmDecidedStage = """
        { "value": [ { "name": "1f2e3d4c-aaaa-4bbb-8ccc-0d0e0f101112", "properties": { "assignedToMe": false, "status": "Completed", "reviewResult": "Approve",
          "reviewedDateTime": "2026-12-02T08:05:00Z", "reviewedBy": { "principalId": "approver-oid", "principalName": "Pat Approver", "principalType": "user" } } } ] }
        """;

    [Theory]
    [InlineData("https://graph.microsoft.com/v1.0", "https://graph.microsoft.com/beta")]
    [InlineData("https://graph.microsoft.com/v1.0/", "https://graph.microsoft.com/beta")]
    [InlineData("https://microsoftgraph.chinacloudapi.cn/v1.0", "https://microsoftgraph.chinacloudapi.cn/beta")]
    [InlineData(null, "https://graph.microsoft.com/beta")]
    public void BetaBaseUrl_StaysInTheSameCloud(string? v1, string expected)
        => Assert.Equal(expected, GraphBetaRequests.BetaBaseUrl(v1));

    [Fact]
    public void ApprovalStepInfo_OpenForMe_IgnoresStepsOfOthersAndDecidedSteps()
    {
        ApprovalStepInfo[] steps =
        [
            new("a", AssignedToMe: false, "InProgress", "NotReviewed", null, null),
            new("b", AssignedToMe: true, "Completed", "Approve", "Pat", null),
            new("c", AssignedToMe: true, "InProgress", "NotReviewed", null, null),
        ];

        Assert.Equal("c", ApprovalStepInfo.OpenForMe(steps)?.Id);
        Assert.Null(ApprovalStepInfo.OpenForMe(steps[..2]));
    }

    [Fact]
    public void ApprovalStepInfo_LatestReviewer_NamesTheLastDecision()
    {
        ApprovalStepInfo[] steps =
        [
            new("a", false, "Completed", "Approve", "First Stage", DateTimeOffset.Parse("2026-12-02T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture)),
            new("b", false, "Completed", "Approved", "Second Stage", DateTimeOffset.Parse("2026-12-02T09:00:00Z", System.Globalization.CultureInfo.InvariantCulture)),
            new("c", false, "NotStarted", "NotReviewed", "Nobody", null),
        ];

        Assert.Equal("Second Stage", ApprovalStepInfo.LatestReviewer(steps));
        Assert.Null(ApprovalStepInfo.LatestReviewer([steps[2]]));
    }

    [Fact]
    public async Task Role_GetRequestsToReview_AsksAsApproverAndKeepsOnlySelfActivations()
    {
        var handler = new FakeHttpMessageHandler(FakeHttpMessageHandler.JsonResponse(RoleRequestsToReview));
        var service = new PimRoleService(GraphClientTestBuilder.Build(handler), NullLogger<PimRoleService>.Instance);

        var result = await service.GetRequestsToReviewAsync(TestContext.Current.CancellationToken);

        var url = Uri.UnescapeDataString(handler.Requests[0].RequestUri!.ToString());
        Assert.Contains("filterByCurrentUser(on='approver')", url, StringComparison.Ordinal);
        Assert.Contains("status eq 'PendingApproval'", url, StringComparison.Ordinal);
        Assert.Contains("principal", url, StringComparison.Ordinal);

        var request = Assert.Single(result);
        Assert.Equal(PimResourceKind.DirectoryRole, request.Kind);
        Assert.Equal(ApprovalId, request.ApprovalId);
        Assert.Equal("Global Administrator", request.DisplayName);
        Assert.Equal("Alex Requester", request.RequesterName);
        Assert.Equal("requester-oid", request.RequesterId);
        Assert.Equal("INC-42 outage", request.Justification);
        Assert.Equal("INC-42", request.TicketNumber);
        Assert.Equal(TimeSpan.FromHours(2), request.RequestedDuration);
    }

    [Fact]
    public async Task Role_GetRequestsToReview_PrincipalRefused_StillListsWithoutTheName()
    {
        var handler = new FakeHttpMessageHandler(
            FakeHttpMessageHandler.JsonResponse("""{ "error": { "code": "BadRequest", "message": "nope" } }""", HttpStatusCode.BadRequest),
            FakeHttpMessageHandler.JsonResponse(RoleRequestsToReview.Replace("Alex Requester", "ignored", StringComparison.Ordinal)));
        var service = new PimRoleService(GraphClientTestBuilder.Build(handler), NullLogger<PimRoleService>.Instance);

        var result = await service.GetRequestsToReviewAsync(TestContext.Current.CancellationToken);

        Assert.Single(result);
        Assert.DoesNotContain("principal", Uri.UnescapeDataString(handler.Requests[1].RequestUri!.Query), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Role_Review_PatchesTheOpenStepOnBeta()
    {
        var handler = new FakeHttpMessageHandler(
            FakeHttpMessageHandler.JsonResponse(OpenStep),
            new HttpResponseMessage(HttpStatusCode.NoContent));
        var service = new PimRoleService(GraphClientTestBuilder.Build(handler), NullLogger<PimRoleService>.Instance);

        var result = await service.ReviewAsync(RoleRequest(), ApprovalDecision.Approve, "Looks right", TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(
            $"https://graph.microsoft.com/beta/roleManagement/directory/roleAssignmentApprovals/{ApprovalId}/steps",
            handler.Requests[0].RequestUri!.ToString());
        Assert.Equal(HttpMethod.Patch, handler.Requests[1].Method);
        Assert.Equal(
            $"https://graph.microsoft.com/beta/roleManagement/directory/roleAssignmentApprovals/{ApprovalId}/steps/{StepId}",
            handler.Requests[1].RequestUri!.ToString());
        Assert.Contains("\"reviewResult\":\"Approve\"", handler.RequestBodies[1], StringComparison.Ordinal);
        Assert.Contains("\"justification\":\"Looks right\"", handler.RequestBodies[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Role_Review_Deny_SendsDeny()
    {
        var handler = new FakeHttpMessageHandler(
            FakeHttpMessageHandler.JsonResponse(OpenStep),
            new HttpResponseMessage(HttpStatusCode.NoContent));
        var service = new PimRoleService(GraphClientTestBuilder.Build(handler), NullLogger<PimRoleService>.Instance);

        await service.ReviewAsync(RoleRequest(), ApprovalDecision.Deny, "Not on call", TestContext.Current.CancellationToken);

        Assert.Contains("\"reviewResult\":\"Deny\"", handler.RequestBodies[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Role_Review_NoStepOpenForMe_IsAlreadyDecidedAndSendsNothing()
    {
        var handler = new FakeHttpMessageHandler(FakeHttpMessageHandler.JsonResponse(DecidedStep));
        var service = new PimRoleService(GraphClientTestBuilder.Build(handler), NullLogger<PimRoleService>.Instance);

        var result = await service.ReviewAsync(RoleRequest(), ApprovalDecision.Approve, "ok", TestContext.Current.CancellationToken);

        Assert.True(result.AlreadyDecided);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task Role_Review_Conflict_IsAlreadyDecided()
    {
        var handler = new FakeHttpMessageHandler(
            FakeHttpMessageHandler.JsonResponse(OpenStep),
            FakeHttpMessageHandler.JsonResponse(Conflict, HttpStatusCode.Conflict));
        var service = new PimRoleService(GraphClientTestBuilder.Build(handler), NullLogger<PimRoleService>.Instance);

        var result = await service.ReviewAsync(RoleRequest(), ApprovalDecision.Approve, "ok", TestContext.Current.CancellationToken);

        Assert.True(result.AlreadyDecided);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Role_Review_ApprovalIdNotAGuid_NeverReachesTheUrl()
    {
        var handler = new FakeHttpMessageHandler(FakeHttpMessageHandler.JsonResponse(OpenStep));
        var service = new PimRoleService(GraphClientTestBuilder.Build(handler), NullLogger<PimRoleService>.Instance);

        var result = await service.ReviewAsync(
            RoleRequest() with { ApprovalId = "../../me" },
            ApprovalDecision.Approve,
            "ok",
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.NotNull(result.Error);
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task Role_GetReviewerName_ReadsTheDecidedStep()
    {
        var handler = new FakeHttpMessageHandler(FakeHttpMessageHandler.JsonResponse(DecidedStep));
        var service = new PimRoleService(GraphClientTestBuilder.Build(handler), NullLogger<PimRoleService>.Instance);

        Assert.Equal("Pat Approver", await service.GetReviewerNameAsync(ApprovalId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Role_GetReviewerName_RefusedForTheRequester_IsNull()
    {
        var handler = new FakeHttpMessageHandler(
            FakeHttpMessageHandler.JsonResponse("""{ "error": { "code": "Forbidden", "message": "no" } }""", HttpStatusCode.Forbidden));
        var service = new PimRoleService(GraphClientTestBuilder.Build(handler), NullLogger<PimRoleService>.Instance);

        Assert.Null(await service.GetReviewerNameAsync(ApprovalId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Group_GetRequestsToReview_AsksAsApproverAndResolvesTheGroup()
    {
        var handler = new FakeHttpMessageHandler(FakeHttpMessageHandler.JsonResponse(GroupRequestsToReview));
        var resolver = new Mock<IGroupResolver>();
        resolver.Setup(r => r.ResolveAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<string, GroupInfo> { ["group-1"] = new GroupInfo("group-1", "SG-Admins", false) });
        var service = new PimGroupService(GraphClientTestBuilder.Build(handler), resolver.Object, NullLogger<PimGroupService>.Instance);

        var result = await service.GetRequestsToReviewAsync(TestContext.Current.CancellationToken);

        Assert.Contains("filterByCurrentUser(on='approver')", Uri.UnescapeDataString(handler.Requests[0].RequestUri!.ToString()), StringComparison.Ordinal);
        var request = Assert.Single(result);
        Assert.Equal(PimResourceKind.GroupOwnership, request.Kind);
        Assert.Equal("SG-Admins", request.DisplayName);
        Assert.Equal("Alex Requester", request.RequesterName);
        Assert.Equal(ApprovalId, request.ApprovalId);
    }

    [Fact]
    public async Task Group_Review_PatchesTheOpenStageOnV1()
    {
        var handler = new FakeHttpMessageHandler(
            FakeHttpMessageHandler.JsonResponse(OpenStep),
            new HttpResponseMessage(HttpStatusCode.NoContent));
        var service = new PimGroupService(GraphClientTestBuilder.Build(handler), new Mock<IGroupResolver>().Object, NullLogger<PimGroupService>.Instance);

        var result = await service.ReviewAsync(
            RoleRequest() with { Kind = PimResourceKind.GroupMembership },
            ApprovalDecision.Approve,
            "ok",
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(
            $"https://graph.microsoft.com/v1.0/identityGovernance/privilegedAccess/group/assignmentApprovals/{ApprovalId}/stages",
            handler.Requests[0].RequestUri!.ToString());
        Assert.Equal(HttpMethod.Patch, handler.Requests[1].Method);
        Assert.EndsWith($"/stages/{StepId}", handler.Requests[1].RequestUri!.AbsolutePath, StringComparison.Ordinal);
        Assert.Contains("\"reviewResult\":\"Approve\"", handler.RequestBodies[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Arm_GetRequestsToReview_AsksAsApproverAtTenantRoot()
    {
        var handler = new FakeHttpMessageHandler(FakeHttpMessageHandler.JsonResponse(ArmRequestsToReview));
        var service = BuildArm(handler);

        var result = await service.GetRequestsToReviewAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            "/providers/Microsoft.Authorization/roleAssignmentScheduleRequests",
            handler.Requests[0].RequestUri!.AbsolutePath);
        Assert.Contains("$filter=asApprover()", Uri.UnescapeDataString(handler.Requests[0].RequestUri!.Query), StringComparison.Ordinal);
        var request = Assert.Single(result);
        Assert.Equal(ApprovalId, request.ApprovalId);
        Assert.Equal("Contributor", request.DisplayName);
        Assert.Equal("Alex Requester", request.RequesterName);
        Assert.Equal("CHG-7", request.TicketNumber);
        Assert.Equal("Subscription: Pay-As-You-Go", request.ScopeLabel);
    }

    [Fact]
    public async Task Arm_Review_PatchesTheOpenStageWithThePreviewApi()
    {
        var handler = new FakeHttpMessageHandler(
            FakeHttpMessageHandler.JsonResponse(ArmOpenStage),
            FakeHttpMessageHandler.JsonResponse("{}"));
        var service = BuildArm(handler);

        var result = await service.ReviewAsync(
            RoleRequest() with { Kind = PimResourceKind.AzureResourceRole },
            ApprovalDecision.Deny,
            "Not now",
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        var patch = handler.Requests[1];
        Assert.Equal(HttpMethod.Patch, patch.Method);
        Assert.Equal(
            $"/providers/Microsoft.Authorization/roleAssignmentApprovals/{ApprovalId}/stages/{StepId}",
            patch.RequestUri!.AbsolutePath);
        Assert.Contains("api-version=2021-01-01-preview", patch.RequestUri.Query, StringComparison.Ordinal);
        Assert.Contains("\"properties\":{\"reviewResult\":\"Deny\",\"justification\":\"Not now\"}", handler.RequestBodies[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Arm_Review_Conflict_IsAlreadyDecided()
    {
        var handler = new FakeHttpMessageHandler(
            FakeHttpMessageHandler.JsonResponse(ArmOpenStage),
            FakeHttpMessageHandler.JsonResponse(Conflict, HttpStatusCode.Conflict));
        var service = BuildArm(handler);

        var result = await service.ReviewAsync(
            RoleRequest() with { Kind = PimResourceKind.AzureResourceRole },
            ApprovalDecision.Approve,
            "ok",
            TestContext.Current.CancellationToken);

        Assert.True(result.AlreadyDecided);
    }

    [Fact]
    public async Task Arm_GetReviewerName_AcceptsTheFullApprovalResourceId()
    {
        var handler = new FakeHttpMessageHandler(FakeHttpMessageHandler.JsonResponse(ArmDecidedStage));
        var service = BuildArm(handler);

        var name = await service.GetReviewerNameAsync(
            $"/providers/Microsoft.Authorization/roleAssignmentApprovals/{ApprovalId}",
            TestContext.Current.CancellationToken);

        Assert.Equal("Pat Approver", name);
    }

    [Fact]
    public async Task Arm_PendingApproval_CarriesTheApprovalId()
    {
        var handler = new FakeHttpMessageHandler(FakeHttpMessageHandler.JsonResponse(
            ArmRequestsToReview.Replace("requester-oid", "user-oid-1", StringComparison.Ordinal)));
        var service = BuildArm(handler);

        var pending = await service.GetPendingApprovalsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ApprovalId, Assert.Single(pending).ApprovalId);
    }

    [Fact]
    public async Task Aggregator_RequestsToReview_FailedSurfaceIsUnreadNotEmpty()
    {
        var account = new SignedInAccount("oid-a", "tenant-a", "a@example.com", "User A", DateTimeOffset.UtcNow);
        var role = new Mock<IPimRoleService>();
        var group = new Mock<IPimGroupService>();
        var azure = new Mock<IPimAzureResourceService>();
        role.Setup(s => s.GetRequestsToReviewAsync(It.IsAny<CancellationToken>())).ReturnsAsync([RoleRequest()]);
        group.Setup(s => s.GetRequestsToReviewAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("boom"));
        azure.Setup(s => s.GetRequestsToReviewAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var scoped = new Mock<IAccountScopedServices>();
        scoped.Setup(s => s.GetServicesFor(account))
            .Returns(new AccountScopedServiceBundle(role.Object, group.Object, azure.Object, Mock.Of<IPolicyService>()));
        var aggregator = new EligibilityAggregator(
            scoped.Object,
            Options.Create(new ModernWorkElevateOptions()),
            NullLogger<EligibilityAggregator>.Instance);

        var result = (await aggregator.GetAggregatedRequestsToReviewAsync([account], TestContext.Current.CancellationToken))[account];

        Assert.Single(result.Items);
        Assert.True(result.WasRead(PimResourceKind.DirectoryRole));
        Assert.False(result.WasRead(PimResourceKind.GroupMembership));
        Assert.False(result.WasRead(PimResourceKind.GroupOwnership));
        Assert.True(result.WasRead(PimResourceKind.AzureResourceRole));
    }

    [Fact]
    public async Task Aggregator_Review_ServiceThrows_BecomesAFailedResult()
    {
        var account = new SignedInAccount("oid-a", "tenant-a", "a@example.com", "User A", DateTimeOffset.UtcNow);
        var role = new Mock<IPimRoleService>();
        role.Setup(s => s.ReviewAsync(It.IsAny<ApprovalReviewRequest>(), It.IsAny<ApprovalDecision>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("offline"));
        var scoped = new Mock<IAccountScopedServices>();
        scoped.Setup(s => s.GetServicesFor(account))
            .Returns(new AccountScopedServiceBundle(role.Object, Mock.Of<IPimGroupService>(), Mock.Of<IPimAzureResourceService>(), Mock.Of<IPolicyService>()));
        var aggregator = new EligibilityAggregator(
            scoped.Object,
            Options.Create(new ModernWorkElevateOptions()),
            NullLogger<EligibilityAggregator>.Instance);

        var result = await aggregator.ReviewAsync(account, RoleRequest(), ApprovalDecision.Approve, "ok", TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.NotNull(result.Error);
    }

    private static ApprovalReviewRequest RoleRequest() => new(
        Kind: PimResourceKind.DirectoryRole,
        RequestId: ApprovalId,
        ApprovalId: ApprovalId,
        DisplayName: "Global Administrator",
        ResourceId: "role-def-ga",
        ScopeId: "/",
        ScopeLabel: null,
        RequesterId: "requester-oid",
        RequesterName: "Alex Requester",
        Justification: "INC-42",
        TicketNumber: null,
        RequestedAt: null,
        RequestedDuration: null);

    private static PimAzureResourceService BuildArm(HttpMessageHandler handler) => new(
        new HttpClient(handler) { BaseAddress = new Uri("https://management.azure.com/") },
        "approver-oid",
        NullLogger<PimAzureResourceService>.Instance);
}
