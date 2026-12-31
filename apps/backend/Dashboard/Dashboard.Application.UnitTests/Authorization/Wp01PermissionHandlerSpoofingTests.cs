using System.Security.Claims;
using ERPEZ.Shared.Authorization;
using ERPEZ.Shared.Constants;
using ERPEZ.Shared.Interfaces;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Moq;
using Xunit;

namespace Dashboard.Application.UnitTests.Authorization;

/// <summary>
/// WP-0.1: identity must come from signed token claims only. Client-supplied headers and
/// hardcoded administrator emails must never grant elevated access.
/// </summary>
public class Wp01PermissionHandlerSpoofingTests
{
    private const string formerlyHardcodedEmail = "superadmin@erpez.dev";
    private const string formerlyHardcodedPersonalEmail = "jeanmaureal@gmail.com";

    private readonly Mock<IUserAuthorizationService> authServiceMock = new();
    private readonly Mock<ITenantContextService> tenantContextMock = new();
    private readonly Guid tenantId = Guid.NewGuid();

    public Wp01PermissionHandlerSpoofingTests()
    {
        tenantContextMock.Setup(t => t.TenantId).Returns(tenantId);
        authServiceMock
            .Setup(a => a.HasPermissionAsync(It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
    }

    [Theory]
    [InlineData(formerlyHardcodedEmail)]
    [InlineData(formerlyHardcodedPersonalEmail)]
    public async Task SpoofedUserEmailHeader_WithoutTokenEmail_ShouldFailClosed(string spoofedEmail)
    {
        var handler = CreateHandler(BuildConfiguration(spoofedEmail), headers: new() { ["X-User-Email"] = spoofedEmail });

        var succeeded = await AuthorizeAsync(handler, new Claim("sub", "attacker-1"));

        succeeded.Should().BeFalse("a client-supplied X-User-Email header must never establish identity");
    }

    [Theory]
    [InlineData(formerlyHardcodedEmail)]
    [InlineData(formerlyHardcodedPersonalEmail)]
    public async Task FormerlyHardcodedAdminEmail_InTokenWithoutConfiguration_ShouldFailClosed(string tokenEmail)
    {
        var handler = CreateHandler(BuildConfiguration(string.Empty));

        var succeeded = await AuthorizeAsync(handler,
            new Claim("sub", "user-1"),
            new Claim("email", tokenEmail),
            new Claim(PlatformAdminEmailPolicy.emailVerifiedClaim, "true"));

        succeeded.Should().BeFalse("administrator emails must no longer be hardcoded in source");
    }

    [Fact]
    public async Task ConfiguredBreakGlassEmail_InSignedTokenClaim_ShouldSucceed()
    {
        const string breakGlassEmail = "emergency.admin@agency.gov.ph";
        var handler = CreateHandler(BuildConfiguration($"other@agency.gov.ph, {breakGlassEmail}"));

        var succeeded = await AuthorizeAsync(handler,
            Permissions.Platform.pricingManage,
            new Claim("sub", "admin-1"),
            new Claim("email", breakGlassEmail.ToUpperInvariant()),
            new Claim(PlatformAdminEmailPolicy.emailVerifiedClaim, "true"));

        succeeded.Should().BeTrue("explicit deployment configuration matched against a verified token email is the sanctioned break-glass path");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    [InlineData("not-a-boolean")]
    public async Task ConfiguredBreakGlassEmail_WithoutVerifiedEmailClaim_ShouldFailClosed(string? emailVerified)
    {
        const string breakGlassEmail = "emergency.admin@agency.gov.ph";
        var handler = CreateHandler(BuildConfiguration(breakGlassEmail));
        var claims = new List<Claim> { new("sub", "tenant-user-1"), new("email", breakGlassEmail) };
        if (emailVerified is not null)
        {
            claims.Add(new Claim(PlatformAdminEmailPolicy.emailVerifiedClaim, emailVerified));
        }

        var succeeded = await AuthorizeAsync(handler, [.. claims]);

        succeeded.Should().BeFalse("an unverified email must never confer platform privileges");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" , ,")]
    public void PlatformAdminEmailPolicy_WithMissingOrEmptyConfiguration_ShouldGrantNothing(string? configuredEmails)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [PlatformAdminEmailPolicy.configurationKey] = configuredEmails ?? string.Empty })
            .Build();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("sub", "u"), new Claim("email", "anyone@agency.gov.ph"), new Claim(PlatformAdminEmailPolicy.emailVerifiedClaim, "true")],
            "TestAuth"));

        PlatformAdminEmailPolicy.IsConfiguredPlatformAdmin(principal, configuration).Should().BeFalse();
    }

    [Fact]
    public void PlatformAdminEmailPolicy_ForUnauthenticatedPrincipal_ShouldGrantNothing()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("email", "emergency.admin@agency.gov.ph"), new Claim(PlatformAdminEmailPolicy.emailVerifiedClaim, "true")]));

        PlatformAdminEmailPolicy.IsConfiguredPlatformAdmin(principal, BuildConfiguration("emergency.admin@agency.gov.ph"))
            .Should().BeFalse();
    }

    [Fact]
    public async Task ConfiguredBreakGlassEmail_SuppliedOnlyViaHeader_ShouldFailClosed()
    {
        const string breakGlassEmail = "emergency.admin@agency.gov.ph";
        var handler = CreateHandler(BuildConfiguration(breakGlassEmail), headers: new() { ["X-User-Email"] = breakGlassEmail });

        var succeeded = await AuthorizeAsync(handler, new Claim("sub", "attacker-2"));

        succeeded.Should().BeFalse();
    }

    [Fact]
    public async Task RegularUser_WithGrantedPermission_ShouldStillSucceed()
    {
        authServiceMock
            .Setup(a => a.HasPermissionAsync("user-ok", tenantId, Permissions.Procurement.bacManage, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        var handler = CreateHandler(BuildConfiguration(string.Empty));

        var succeeded = await AuthorizeAsync(handler, new Claim("sub", "user-ok"), new Claim("email", "officer@agency.gov.ph"));

        succeeded.Should().BeTrue("removing the header fallback must not break legitimate token-based authorization");
    }

    private PermissionAuthorizationHandler CreateHandler(IConfiguration configuration, Dictionary<string, string>? headers = null)
    {
        var httpContext = new DefaultHttpContext();
        foreach (var (name, value) in headers ?? [])
        {
            httpContext.Request.Headers[name] = value;
        }

        var accessor = new HttpContextAccessor { HttpContext = httpContext };
        return new PermissionAuthorizationHandler(authServiceMock.Object, tenantContextMock.Object, accessor, configuration);
    }

    private static IConfiguration BuildConfiguration(string platformAdminEmails) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [PlatformAdminEmailPolicy.configurationKey] = platformAdminEmails })
            .Build();

    private static Task<bool> AuthorizeAsync(PermissionAuthorizationHandler handler, params Claim[] claims) =>
        AuthorizeAsync(handler, Permissions.Procurement.bacManage, claims);

    private static async Task<bool> AuthorizeAsync(PermissionAuthorizationHandler handler, string permission, params Claim[] claims)
    {
        var requirement = new PermissionRequirement(permission);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));
        var context = new AuthorizationHandlerContext([requirement], principal, null);

        await handler.HandleAsync(context);
        return context.HasSucceeded;
    }
}
