using System.Reflection;
using System.Security.Claims;
using FluentAssertions;
using Lod.EmailManagement.Mcp.Mcp;
using Lod.EmailManagement.Mcp.Models;
using Lod.EmailManagement.Mcp.OAuth;
using Lod.EmailManagement.Mcp.Services;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Moq;

namespace Lod.EmailManagement.Mcp.Tests;

public class EmailMcpToolsTests
{
    private readonly Mock<IMailboxService> _mailboxServiceMock;
    private readonly EmailMcpTools _tools;

    public EmailMcpToolsTests()
    {
        _mailboxServiceMock = new Mock<IMailboxService>();
        _tools = new EmailMcpTools(_mailboxServiceMock.Object);
    }

    [Fact]
    public async Task ListMailboxesCallsService()
    {
        List<MailboxSummary> expected = [new("work", "Work", "work@example.com", true)];
        _mailboxServiceMock.Setup(s => s.ListMailboxes(It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        IReadOnlyList<MailboxSummary> result = await _tools.ListMailboxes();

        result.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task ListMailboxesFiltersByClientAllowedMailboxesWhenPolicyIsProvided()
    {
        List<MailboxSummary> allMailboxes =
        [
            new("personal", "Personal", "personal@example.com", true),
            new("work", "Work", "work@example.com", true)
        ];
        _mailboxServiceMock.Setup(s => s.ListMailboxes(It.IsAny<CancellationToken>()))
            .ReturnsAsync(allMailboxes);

        Mock<IMailboxAccessPolicy> mailboxAccessPolicyMock = new();
        mailboxAccessPolicyMock.Setup(p => p.CanAccessMailbox("mcp_client_1", "personal")).Returns(false);
        mailboxAccessPolicyMock.Setup(p => p.CanAccessMailbox("mcp_client_1", "work")).Returns(true);

        DefaultHttpContext httpContext = new()
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(OAuthConstants.Claims.ClientId, "mcp_client_1")],
                "Bearer"))
        };
        HttpContextAccessor httpContextAccessor = new() { HttpContext = httpContext };

        EmailMcpTools scopedTools = new(_mailboxServiceMock.Object, mailboxAccessPolicyMock.Object, httpContextAccessor);

        IReadOnlyList<MailboxSummary> result = await scopedTools.ListMailboxes();

        result.Should().ContainSingle().Which.Id.Should().Be("work");
    }

    [Fact]
    public async Task ListMailboxesReturnsEmptyWhenClientClaimIsMissingAndPolicyIsProvided()
    {
        List<MailboxSummary> allMailboxes =
        [
            new("personal", "Personal", "personal@example.com", true)
        ];
        _mailboxServiceMock.Setup(s => s.ListMailboxes(It.IsAny<CancellationToken>()))
            .ReturnsAsync(allMailboxes);

        Mock<IMailboxAccessPolicy> mailboxAccessPolicyMock = new();
        mailboxAccessPolicyMock.Setup(p => p.CanAccessMailbox(null, "personal")).Returns(false);

        EmailMcpTools scopedTools = new(_mailboxServiceMock.Object, mailboxAccessPolicyMock.Object, new HttpContextAccessor());

        IReadOnlyList<MailboxSummary> result = await scopedTools.ListMailboxes();

        result.Should().BeEmpty();
    }

    [Fact]
    public async Task ListFoldersCallsService()
    {
        List<MailboxFolder> expected = [new("INBOX", "INBOX", "INBOX", "Inbox", 10, 2, [])];
        _mailboxServiceMock.Setup(s => s.ListFolders("work", It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        IReadOnlyList<MailboxFolder> result = await _tools.ListFolders("work");

        result.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task ListFolderItemsCallsServiceWithParameters()
    {
        List<EmailSummary> expected = [new("1", "Subject", new("a@b.com", null), [], DateTimeOffset.UtcNow, false, false, 100)];
        _mailboxServiceMock.Setup(s => s.ListFolderItems("work", "INBOX", 25, 5, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        IReadOnlyList<EmailSummary> result = await _tools.ListFolderItems("work", "INBOX", 25, 5, true);

        result.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task GetItemCallsService()
    {
        EmailDetail expected = new("1", "Subject", new("a@b.com", null), [], [], [], DateTimeOffset.UtcNow, "body", null, true, false, []);
        _mailboxServiceMock.Setup(s => s.GetItem("work", "INBOX", "1", true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        EmailDetail? result = await _tools.GetItem("work", "INBOX", "1", true);

        result.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task MoveItemCallsService()
    {
        OperationResult expected = new(true, "Item moved");
        _mailboxServiceMock.Setup(s => s.MoveItem("work", "INBOX", "Archive", "1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        OperationResult result = await _tools.MoveItem("work", "INBOX", "Archive", "1");

        result.Should().Be(expected);
    }

    [Fact]
    public async Task TrashItemCallsService()
    {
        OperationResult expected = new(true, "Item trashed");
        _mailboxServiceMock.Setup(s => s.TrashItem("work", "INBOX", "1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        OperationResult result = await _tools.TrashItem("work", "INBOX", "1");

        result.Should().Be(expected);
    }

    [Fact]
    public async Task ArchiveItemCallsService()
    {
        OperationResult expected = new(true, "Item archived");
        _mailboxServiceMock.Setup(s => s.ArchiveItem("work", "INBOX", "1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        OperationResult result = await _tools.ArchiveItem("work", "INBOX", "1");

        result.Should().Be(expected);
    }

    [Fact]
    public async Task SendEmailPropagatesExceptionWhenServiceThrows()
    {
        _mailboxServiceMock.Setup(s => s.SendEmail("work", It.IsAny<SendEmailRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Email sending is disabled by configuration."));

        Func<Task> act = async () => await _tools.SendEmail("work", ["user@example.com"], "Subject", "Body");

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*disabled by configuration*");
    }

    [Fact]
    public async Task ListFolderItemsUsesDefaultParameters()
    {
        List<EmailSummary> expected = [];
        _mailboxServiceMock.Setup(s => s.ListFolderItems("work", "INBOX", 50, 0, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        IReadOnlyList<EmailSummary> result = await _tools.ListFolderItems("work", "INBOX");

        result.Should().BeEquivalentTo(expected);
        _mailboxServiceMock.Verify(s => s.ListFolderItems("work", "INBOX", 50, 0, false, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetItemReturnsNullWhenNotFound()
    {
        _mailboxServiceMock.Setup(s => s.GetItem("work", "INBOX", "missing-id", true, It.IsAny<CancellationToken>()))
            .ReturnsAsync((EmailDetail?)null);

        EmailDetail? result = await _tools.GetItem("work", "INBOX", "missing-id");

        result.Should().BeNull();
    }

    [Fact]
    public async Task SendEmailPassesAllOptionalParameters()
    {
        SendEmailRequest? capturedRequest = null;
        _mailboxServiceMock.Setup(s => s.SendEmail("work", It.IsAny<SendEmailRequest>(), It.IsAny<CancellationToken>()))
            .Callback<string, SendEmailRequest, CancellationToken>((_, req, _) => capturedRequest = req)
            .ReturnsAsync(new OperationResult(true, "Sent"));

        List<string> to = ["to@example.com"];
        List<string> cc = ["cc@example.com"];
        List<string> bcc = ["bcc@example.com"];

        OperationResult result = await _tools.SendEmail("work", to, "Subject", "BodyText", "<b>BodyHtml</b>", cc, bcc);

        result.Success.Should().BeTrue();
        capturedRequest.Should().NotBeNull();
        capturedRequest!.To.Should().BeEquivalentTo(to);
        capturedRequest.Subject.Should().Be("Subject");
        capturedRequest.BodyText.Should().Be("BodyText");
        capturedRequest.BodyHtml.Should().Be("<b>BodyHtml</b>");
        capturedRequest.Cc.Should().BeEquivalentTo(cc);
        capturedRequest.Bcc.Should().BeEquivalentTo(bcc);
    }

    [Fact]
    public async Task CreateFolderCallsService()
    {
        OperationResult expected = new(true, "Folder created");
        _mailboxServiceMock.Setup(s => s.CreateFolder("work", "Projects", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        OperationResult result = await _tools.CreateFolder("work", "Projects");

        result.Should().Be(expected);
    }

    [Fact]
    public async Task CreateFolderCallsServiceWithParentFolder()
    {
        OperationResult expected = new(true, "Folder created");
        _mailboxServiceMock.Setup(s => s.CreateFolder("work", "SubProject", "Projects", It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        OperationResult result = await _tools.CreateFolder("work", "SubProject", "Projects");

        result.Should().Be(expected);
    }

    [Fact]
    public async Task MarkItemReadCallsService()
    {
        OperationResult expected = new(true, "Item marked as read");
        _mailboxServiceMock.Setup(s => s.SetItemReadStatus("work", "INBOX", "123", true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        OperationResult result = await _tools.MarkItemRead("work", "INBOX", "123");

        result.Should().Be(expected);
    }

    [Fact]
    public async Task MarkItemUnreadCallsService()
    {
        OperationResult expected = new(true, "Item marked as unread");
        _mailboxServiceMock.Setup(s => s.SetItemReadStatus("work", "INBOX", "123", false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        OperationResult result = await _tools.MarkItemUnread("work", "INBOX", "123");

        result.Should().Be(expected);
    }

    [Fact]
    public async Task MarkItemFlaggedCallsService()
    {
        OperationResult expected = new(true, "Item marked as flagged");
        _mailboxServiceMock.Setup(s => s.SetItemFlaggedStatus("work", "INBOX", "123", true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        OperationResult result = await _tools.MarkItemFlagged("work", "INBOX", "123");

        result.Should().Be(expected);
    }

    [Fact]
    public async Task MarkItemUnflaggedCallsService()
    {
        OperationResult expected = new(true, "Item marked as unflagged");
        _mailboxServiceMock.Setup(s => s.SetItemFlaggedStatus("work", "INBOX", "123", false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        OperationResult result = await _tools.MarkItemUnflagged("work", "INBOX", "123");

        result.Should().Be(expected);
    }

    [Fact]
    public async Task DownloadAttachmentCallsService()
    {
        EmailAttachmentContent expected = new("0", "report.pdf", "application/pdf", 1024, "AQIDBA==");
        _mailboxServiceMock.Setup(s => s.GetAttachment("work", "INBOX", "100", "0", It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        EmailAttachmentContent? result = await _tools.DownloadAttachment("work", "INBOX", "100", "0");

        result.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task DownloadAttachmentReturnsNullWhenNotFound()
    {
        _mailboxServiceMock.Setup(s => s.GetAttachment("work", "INBOX", "100", "99", It.IsAny<CancellationToken>()))
            .ReturnsAsync((EmailAttachmentContent?)null);

        EmailAttachmentContent? result = await _tools.DownloadAttachment("work", "INBOX", "100", "99");

        result.Should().BeNull();
    }

    [Fact]
    public void AllMcpToolsExposeExpectedTitlesAndAnnotationHints()
    {
        Dictionary<string, ExpectedToolMetadata> expectedByName = new(StringComparer.Ordinal)
        {
            ["list_mailboxes"] = new("List Mailboxes", ReadOnly: true, Destructive: false, Idempotent: true, OpenWorld: false),
            ["list_folders"] = new("List Folders", ReadOnly: true, Destructive: false, Idempotent: true, OpenWorld: false),
            ["list_folder_items"] = new("List Folder Items", ReadOnly: true, Destructive: false, Idempotent: true, OpenWorld: false),
            ["get_item"] = new("Get Item", ReadOnly: true, Destructive: false, Idempotent: true, OpenWorld: false),
            ["download_attachment"] = new("Download Attachment", ReadOnly: true, Destructive: false, Idempotent: true, OpenWorld: false),
            ["move_item"] = new("Move Item", ReadOnly: false, Destructive: false, Idempotent: false, OpenWorld: false),
            ["trash_item"] = new("Trash Item", ReadOnly: false, Destructive: true, Idempotent: false, OpenWorld: false),
            ["archive_item"] = new("Archive Item", ReadOnly: false, Destructive: false, Idempotent: false, OpenWorld: false),
            ["send_email"] = new("Send Email", ReadOnly: false, Destructive: true, Idempotent: false, OpenWorld: true),
            ["create_folder"] = new("Create Folder", ReadOnly: false, Destructive: false, Idempotent: false, OpenWorld: false),
            ["mark_item_read"] = new("Mark Item Read", ReadOnly: false, Destructive: false, Idempotent: true, OpenWorld: false),
            ["mark_item_unread"] = new("Mark Item Unread", ReadOnly: false, Destructive: false, Idempotent: true, OpenWorld: false),
            ["mark_item_flagged"] = new("Mark Item Flagged", ReadOnly: false, Destructive: false, Idempotent: true, OpenWorld: false),
            ["mark_item_unflagged"] = new("Mark Item Unflagged", ReadOnly: false, Destructive: false, Idempotent: true, OpenWorld: false)
        };

        List<MethodInfo> toolMethods = typeof(EmailMcpTools)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(static method => method.GetCustomAttribute<McpServerToolAttribute>() is not null)
            .ToList();

        toolMethods.Should().HaveCount(expectedByName.Count);

        HashSet<string> observedNames = new(StringComparer.Ordinal);
        foreach (MethodInfo method in toolMethods)
        {
            McpServerTool serverTool = McpServerTool.Create(method, _tools);
            Tool protocolTool = serverTool.ProtocolTool;

            observedNames.Add(protocolTool.Name).Should().BeTrue($"tool '{protocolTool.Name}' should be unique");
            expectedByName.Should().ContainKey(protocolTool.Name);

            ExpectedToolMetadata expected = expectedByName[protocolTool.Name];
            protocolTool.Title.Should().Be(expected.Title, $"tool '{protocolTool.Name}' should expose the expected title");
            protocolTool.Annotations.Should().NotBeNull($"tool '{protocolTool.Name}' should expose annotations");
            protocolTool.Annotations!.ReadOnlyHint.Should().Be(expected.ReadOnly, $"tool '{protocolTool.Name}' ReadOnlyHint mismatch");
            protocolTool.Annotations.DestructiveHint.Should().Be(expected.Destructive, $"tool '{protocolTool.Name}' DestructiveHint mismatch");
            protocolTool.Annotations.IdempotentHint.Should().Be(expected.Idempotent, $"tool '{protocolTool.Name}' IdempotentHint mismatch");
            protocolTool.Annotations.OpenWorldHint.Should().Be(expected.OpenWorld, $"tool '{protocolTool.Name}' OpenWorldHint mismatch");
        }

        observedNames.Should().BeEquivalentTo(expectedByName.Keys);
    }

    private sealed record class ExpectedToolMetadata(
        string Title,
        bool ReadOnly,
        bool Destructive,
        bool Idempotent,
        bool OpenWorld);
}
