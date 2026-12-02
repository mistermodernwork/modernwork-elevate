namespace ModernWorkElevate.Tests.Services;

using System.Net;
using ModernWorkElevate.Core.Auth;
using ModernWorkElevate.Core.Graph;
using ModernWorkElevate.Core.Services;
using ModernWorkElevate.Tests.TestSupport;
using Moq;

public sealed class TenantInfoServiceTests
{
    private static readonly SignedInAccount Account = new("oid-1", "tenant-1", "admin", null, DateTimeOffset.UnixEpoch);

    [Fact]
    public async Task GetTenantDisplayNameAsync_ReturnsTheOrganizationName()
    {
        var handler = new FakeHttpMessageHandler(FakeHttpMessageHandler.JsonResponse(
            """{ "value": [ { "id": "tenant-1", "displayName": "Contoso" } ] }"""));

        var name = await CreateService(handler).GetTenantDisplayNameAsync(Account, TestContext.Current.CancellationToken);

        Assert.Equal("Contoso", name);
        Assert.Contains("/organization", handler.Requests[0].RequestUri!.AbsolutePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetTenantDisplayNameAsync_EmptyCollection_ReturnsNull()
    {
        var handler = new FakeHttpMessageHandler(FakeHttpMessageHandler.JsonResponse("""{ "value": [] }"""));

        var name = await CreateService(handler).GetTenantDisplayNameAsync(Account, TestContext.Current.CancellationToken);

        Assert.Null(name);
    }

    [Fact]
    public async Task GetTenantDisplayNameAsync_GraphRefuses_ReturnsNullInsteadOfThrowing()
    {
        var handler = new FakeHttpMessageHandler(FakeHttpMessageHandler.JsonResponse(
            """{ "error": { "code": "Authorization_RequestDenied", "message": "Insufficient privileges." } }""",
            HttpStatusCode.Forbidden));

        var name = await CreateService(handler).GetTenantDisplayNameAsync(Account, TestContext.Current.CancellationToken);

        Assert.Null(name);
    }

    private static TenantInfoService CreateService(FakeHttpMessageHandler handler)
    {
        var factory = new Mock<IGraphClientFactory>();
        factory.Setup(f => f.CreateFor(It.IsAny<SignedInAccount>())).Returns(GraphClientTestBuilder.Build(handler));
        return new TenantInfoService(factory.Object);
    }
}
