using System.Security.Claims;
using ERPEZ.API.Controllers;
using ERPEZ.Application.Common.Helpers;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Domain.Entities.Planning;
using ERPEZ.Domain.Enums;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Constants;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;
using System.Linq.Expressions;

namespace Dashboard.Application.UnitTests.Authorization;

/// <summary>
/// WP-0.1: resource-level authorization for generated document downloads.
/// </summary>
public class Wp01GeneratedDocumentDownloadAuthorizationTests
{
    private readonly Mock<IUnitOfWork> unitOfWorkMock = new();
    private readonly Mock<IGeneratedDocumentRepository> repositoryMock = new();
    private readonly Mock<IDocumentStorageService> storageMock = new();
    private readonly Mock<IAuthorizationService> authorizationMock = new();

    public Wp01GeneratedDocumentDownloadAuthorizationTests()
    {
        unitOfWorkMock.Setup(u => u.GeneratedDocumentRepository).Returns(repositoryMock.Object);
        storageMock.Setup(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync([1, 2, 3]);
    }

    [Fact]
    public void EveryDocumentType_ShouldMapToAPermission()
    {
        var unmapped = Enum.GetValues<DocumentType>()
            .Where(t => GeneratedDocumentPermissions.GetRequiredPermission(t) is null)
            .ToList();

        unmapped.Should().BeEmpty("a new document type must declare which permission may download it");
    }

    [Fact]
    public async Task Download_WhenCallerLacksDocumentTypePermission_ShouldForbidWithoutReadingStorage()
    {
        SetupDocument(DocumentType.NoticeOfAward);
        SetupAuthorization(Permissions.Procurement.awardView, succeeded: false);

        var result = await CreateController().Download(Guid.NewGuid(), authorizationMock.Object);

        result.Should().BeOfType<ForbidResult>();
        storageMock.Verify(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Download_WhenCallerHoldsDocumentTypePermission_ShouldReturnFile()
    {
        SetupDocument(DocumentType.Contract);
        SetupAuthorization(Permissions.Procurement.contractView, succeeded: true);

        var result = await CreateController().Download(Guid.NewGuid(), authorizationMock.Object);

        result.Should().BeOfType<FileContentResult>();
    }

    [Theory]
    [InlineData(DocumentType.PurchaseRequest, "procurement.pr.manage")]
    [InlineData(DocumentType.Apr, "procurement.pr.manage")]
    [InlineData(DocumentType.NoticeOfAward, "procurement.award.view")]
    [InlineData(DocumentType.NoticeToProceed, "procurement.ntp.view")]
    public async Task Download_ForEachProcurementDocumentType_ShouldRequireThatTypesPermission(DocumentType documentType, string requiredPermission)
    {
        SetupDocument(documentType);
        authorizationMock
            .Setup(a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object?>(), It.IsAny<string>()))
            .ReturnsAsync(AuthorizationResult.Failed());
        SetupAuthorization(requiredPermission, succeeded: true);

        var allowed = await CreateController().Download(Guid.NewGuid(), authorizationMock.Object);

        allowed.Should().BeOfType<FileContentResult>();
        authorizationMock.Verify(a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object?>(), requiredPermission), Times.Once);
    }

    [Theory]
    [InlineData(DocumentType.PurchaseRequest, "procurement.po.manage")]
    [InlineData(DocumentType.Apr, "procurement.bac.manage")]
    [InlineData(DocumentType.NoticeOfAward, "procurement.pr.manage")]
    [InlineData(DocumentType.NoticeToProceed, "procurement.bac.manage")]
    public async Task Download_WithPermissionForADifferentDocumentType_ShouldForbid(DocumentType storedType, string callerPermission)
    {
        // The permission check uses the stored document's type, so an ID pointing at a different
        // document type is judged by that document's own permission, not the caller's intent.
        SetupDocument(storedType);
        authorizationMock
            .Setup(a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object?>(), It.IsAny<string>()))
            .ReturnsAsync(AuthorizationResult.Failed());
        SetupAuthorization(callerPermission, succeeded: true);

        var result = await CreateController().Download(Guid.NewGuid(), authorizationMock.Object);

        result.Should().BeOfType<ForbidResult>();
        storageMock.Verify(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Download_WhenDocumentBelongsToAnotherTenant_ShouldReturnNotFound()
    {
        // The tenant-scoped query filter yields no row for another tenant's document.
        repositoryMock
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<GeneratedDocument, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((GeneratedDocument?)null);

        var act = () => CreateController().Download(Guid.NewGuid(), authorizationMock.Object);

        await act.Should().ThrowAsync<ERPEZ.Shared.Exceptions.NotFoundException>();
        storageMock.Verify(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private void SetupDocument(DocumentType documentType)
    {
        repositoryMock
            .Setup(r => r.FindAsync(It.IsAny<Expression<Func<GeneratedDocument, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GeneratedDocument
            {
                DocumentType = documentType,
                Format = ExportFormat.Pdf,
                StoragePath = "documents/test.pdf",
                FileName = "test.pdf"
            });
    }

    private void SetupAuthorization(string permission, bool succeeded)
    {
        authorizationMock
            .Setup(a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object?>(), permission))
            .ReturnsAsync(succeeded ? AuthorizationResult.Success() : AuthorizationResult.Failed());
    }

    private DocumentController CreateController() =>
        new(Mock.Of<IMediator>(), unitOfWorkMock.Object, storageMock.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "user-1")], "TestAuth"))
                }
            }
        };
}
