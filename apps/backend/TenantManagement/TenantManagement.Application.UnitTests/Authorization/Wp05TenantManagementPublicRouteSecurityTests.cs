using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using ERPEZ.TenantManagement.Api;
using ERPEZ.TenantManagement.Api.Configuration;
using ERPEZ.TenantManagement.Api.Controllers;
using ERPEZ.TenantManagement.Api.Extensions;
using ERPEZ.TenantManagement.Application.Common.Interfaces;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace TenantManagement.Application.UnitTests.Authorization;

/// <summary>
/// WP-0.5 Public Route Security Audit Remediation Tests (TenantManagement.Api):
/// - H-1: HangfireDashboardAuthorizationFilter requires authenticated Platform Administrator.
/// - H-2: ClerkWebhookController fails closed (503) in Production on missing/placeholder secret,
///        rejects invalid Svix signatures (401), and accepts valid HMAC-SHA256 signatures (202).
/// - M-1: Global AuthorizationOptions.FallbackPolicy requires authenticated users + full controller route audit.
/// - M-3: InquiriesController and LicensesController public endpoints carry [EnableRateLimiting].
/// </summary>
public class Wp05TenantManagementPublicRouteSecurityTests
{
    // ── H-1: Hangfire Authorization ──────────────────────────────────────────

    [Fact]
    public void H1_TenantManagementHangfireFilter_DeniesAnonymousAndTenantUsers_AllowsPlatformAdmin()
    {
        HangfireDashboardAuthorizationFilter.IsAuthorizedPlatformAdmin(null).Should().BeFalse();
        var tenantAdmin = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "u1"), new Claim(ClaimTypes.Role, "Tenant Administrator")],
            authenticationType: "TestAuth"));
        HangfireDashboardAuthorizationFilter.IsAuthorizedPlatformAdmin(tenantAdmin).Should().BeFalse();

        var platformAdmin = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "pa1"), new Claim("is_super_admin", "true")],
            authenticationType: "TestAuth"));
        HangfireDashboardAuthorizationFilter.IsAuthorizedPlatformAdmin(platformAdmin).Should().BeTrue();
    }

    // ── H-2: Clerk Webhook Fail-Closed Signature Verification ────────────────

    private static ClerkWebhookController CreateWebhookController(
        string? secret,
        string environmentName,
        string payload,
        string? svixId,
        string? svixTimestamp,
        string? svixSignature,
        Mock<IWebhookInboxService> inboxMock)
    {
        var envMock = new Mock<IWebHostEnvironment>();
        envMock.SetupGet(e => e.EnvironmentName).Returns(environmentName);

        var config = new ConfigurationBuilder().Build();
        var controller = new ClerkWebhookController(
            inboxMock.Object,
            Options.Create(new ClerkSettings { WebhookSecret = secret ?? string.Empty }),
            config,
            Mock.Of<IServiceProvider>(),
            NullLogger<ClerkWebhookController>.Instance,
            envMock.Object);

        var httpCtx = new DefaultHttpContext();
        httpCtx.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(payload));
        if (svixId != null) httpCtx.Request.Headers["svix-id"] = svixId;
        if (svixTimestamp != null) httpCtx.Request.Headers["svix-timestamp"] = svixTimestamp;
        if (svixSignature != null) httpCtx.Request.Headers["svix-signature"] = svixSignature;

        controller.ControllerContext = new ControllerContext { HttpContext = httpCtx };
        return controller;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("whsec_placeholder_secret")]
    public async Task H2_ClerkWebhook_MissingOrPlaceholderSecretInProduction_ShouldFailClosed503(string? badSecret)
    {
        var inboxMock = new Mock<IWebhookInboxService>();
        var controller = CreateWebhookController(
            badSecret, "Production", "{\"type\":\"organization.created\"}",
            "msg_123", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), "v1,fake", inboxMock);

        var result = await controller.HandleWebhook(CancellationToken.None);

        result.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(503);
        inboxMock.Verify(i => i.IngestAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task H2_ClerkWebhook_InvalidSignature_ShouldReject401_AndValidSignature_ShouldAccept202()
    {
        var rawSecretBytes = Encoding.UTF8.GetBytes("test-webhook-signing-key-32bytes!");
        var svixSecret = "whsec_" + Convert.ToBase64String(rawSecretBytes);
        var payload = "{\"type\":\"organization.created\",\"data\":{\"id\":\"org_1\"}}";
        var svixId = "msg_valid_001";
        var svixTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();

        // 1. Invalid signature -> 401 Unauthorized
        var inboxBad = new Mock<IWebhookInboxService>();
        var badController = CreateWebhookController(
            svixSecret, "Production", payload, svixId, svixTs, "v1,AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=", inboxBad);
        var badResult = await badController.HandleWebhook(CancellationToken.None);
        badResult.Should().BeOfType<UnauthorizedObjectResult>();
        inboxBad.Verify(i => i.IngestAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);

        // 2. Valid Svix HMAC-SHA256 signature -> 202 Accepted
        var signedContent = $"{svixId}.{svixTs}.{payload}";
        using var hmac = new HMACSHA256(rawSecretBytes);
        var validSig = "v1," + Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(signedContent)));

        var inboxGood = new Mock<IWebhookInboxService>();
        inboxGood.Setup(i => i.IngestAsync(svixId, payload, It.IsAny<CancellationToken>()))
            .ReturnsAsync(WebhookIngestionStatus.Accepted);
        var goodController = CreateWebhookController(
            svixSecret, "Production", payload, svixId, svixTs, validSig, inboxGood);

        var goodResult = await goodController.HandleWebhook(CancellationToken.None);
        goodResult.Should().BeOfType<AcceptedResult>();
        inboxGood.Verify(i => i.IngestAsync(svixId, payload, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task H2a_ClerkWebhook_WhitespaceOptionsSecret_ShouldFallbackToConfigurationSecret()
    {
        var rawSecretBytes = Encoding.UTF8.GetBytes("config-fallback-signing-key-32b!");
        var svixSecret = "whsec_" + Convert.ToBase64String(rawSecretBytes);
        var payload = "{\"type\":\"organization.updated\",\"data\":{\"id\":\"org_2\"}}";
        var svixId = "msg_fallback_001";
        var svixTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();

        var signedContent = $"{svixId}.{svixTs}.{payload}";
        using var hmac = new HMACSHA256(rawSecretBytes);
        var validSig = "v1," + Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(signedContent)));

        var envMock = new Mock<IWebHostEnvironment>();
        envMock.SetupGet(e => e.EnvironmentName).Returns("Production");

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Clerk:WebhookSecret"] = svixSecret })
            .Build();

        var inboxMock = new Mock<IWebhookInboxService>();
        inboxMock.Setup(i => i.IngestAsync(svixId, payload, It.IsAny<CancellationToken>()))
            .ReturnsAsync(WebhookIngestionStatus.Accepted);

        var controller = new ClerkWebhookController(
            inboxMock.Object,
            Options.Create(new ClerkSettings { WebhookSecret = "   " }),
            config,
            Mock.Of<IServiceProvider>(),
            NullLogger<ClerkWebhookController>.Instance,
            envMock.Object);

        var httpCtx = new DefaultHttpContext();
        httpCtx.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(payload));
        httpCtx.Request.Headers["svix-id"] = svixId;
        httpCtx.Request.Headers["svix-timestamp"] = svixTs;
        httpCtx.Request.Headers["svix-signature"] = validSig;
        controller.ControllerContext = new ControllerContext { HttpContext = httpCtx };

        var result = await controller.HandleWebhook(CancellationToken.None);
        result.Should().BeOfType<AcceptedResult>();
        inboxMock.Verify(i => i.IngestAsync(svixId, payload, It.IsAny<CancellationToken>()), Times.Once);
    }

    // ── M-1: Global Fallback Policy & Full TenantManagement Route Audit ──────

    [Fact]
    public void M1_TenantManagementApi_ConfiguresGlobalAuthenticatedFallbackPolicy()
    {
        var builder = WebApplication.CreateBuilder();
        builder.AddApiServices();
        using var sp = builder.Services.BuildServiceProvider();

        var authOptions = sp.GetRequiredService<IOptions<AuthorizationOptions>>().Value;
        authOptions.FallbackPolicy.Should().NotBeNull();
        authOptions.FallbackPolicy!.Requirements.Should().Contain(r => r is DenyAnonymousAuthorizationRequirement);
    }

    [Fact]
    public void M1_TenantManagementApi_EveryActionIsAuthenticatedOrExplicitlyAllowListed()
    {
        var expectedAnonymous = new HashSet<string>(StringComparer.Ordinal)
        {
            "AuthController.GetDevUsers",
            "AuthController.DevLogin",
            "AuthController.Login",
            "AuthController.Register",
            "AuthController.RefreshToken",
            "ClerkWebhookController.HandleWebhook",
            "InquiriesController.RequestQuote",
            "InquiriesController.Subscribe",
            "InquiriesController.ScheduleDemo",
            "LicensesController.ValidateLicense"
        };

        var controllers = typeof(ClerkWebhookController).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(ControllerBase).IsAssignableFrom(t));

        var actualAnonymous = new HashSet<string>(StringComparer.Ordinal);
        var unprotected = new List<string>();

        foreach (var ctrl in controllers)
        {
            var ctrlAuth = ctrl.GetCustomAttributes(true).OfType<AuthorizeAttribute>().Any();
            var ctrlAnon = ctrl.GetCustomAttributes(true).OfType<AllowAnonymousAttribute>().Any();

            foreach (var method in ctrl.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (!method.GetCustomAttributes(true).Any(a => a is Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute))
                    continue;

                var key = $"{ctrl.Name}.{method.Name}";
                var methodAnon = method.GetCustomAttributes(true).OfType<AllowAnonymousAttribute>().Any();
                var methodAuth = method.GetCustomAttributes(true).OfType<AuthorizeAttribute>().Any();

                if (methodAnon || (ctrlAnon && !methodAuth))
                    actualAnonymous.Add(key);
                else if (!methodAuth && !ctrlAuth)
                    unprotected.Add(key);
            }
        }

        unprotected.Should().BeEmpty("every TenantManagement API action must declare [Authorize]/[HasPermission] or [AllowAnonymous]");
        actualAnonymous.Should().BeEquivalentTo(expectedAnonymous, "anonymous routes must match the audited allowlist");
    }

    // ── M-3: Public Rate Limiting Attributes ─────────────────────────────────

    [Fact]
    public void M3_TenantManagementPublicEndpoints_DeclareExplicitRateLimitingPolicies()
    {
        static string? GetPolicy(Type controller, string methodName) =>
            controller.GetMethod(methodName)?.GetCustomAttribute<EnableRateLimitingAttribute>()?.PolicyName;

        GetPolicy(typeof(InquiriesController), nameof(InquiriesController.RequestQuote)).Should().Be(PublicRateLimitPolicies.publicInquiries);
        GetPolicy(typeof(InquiriesController), nameof(InquiriesController.Subscribe)).Should().Be(PublicRateLimitPolicies.publicInquiries);
        GetPolicy(typeof(InquiriesController), nameof(InquiriesController.ScheduleDemo)).Should().Be(PublicRateLimitPolicies.publicInquiries);
        GetPolicy(typeof(LicensesController), nameof(LicensesController.ValidateLicense)).Should().Be(PublicRateLimitPolicies.publicLicenseValidate);
        GetPolicy(typeof(AuthController), nameof(AuthController.Login)).Should().Be(PublicRateLimitPolicies.publicAuth);
        GetPolicy(typeof(AuthController), nameof(AuthController.Register)).Should().Be(PublicRateLimitPolicies.publicAuth);
        GetPolicy(typeof(AuthController), nameof(AuthController.RefreshToken)).Should().Be(PublicRateLimitPolicies.publicAuth);
    }
}
