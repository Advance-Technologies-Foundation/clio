using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Clio.Command.RelatedPages;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>Covers the lookup of the root page schema for the related-page add-on.</summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class RelatedPageSchemaResolverTests {
	private const string SelectQueryUrl = "http://test/SelectQuery";
	private const string PageName = "UsrOrderFormPage";
	private const string RootUId = "cc000000-0000-0000-0000-00000000000a";
	private const string ReplacingUId = "cc000000-0000-0000-0000-0000000000ff";

	private IApplicationClient _applicationClient;
	private RelatedPageSchemaResolver _resolver;
	private PageRow[] _rows;

	private sealed record PageRow(string UId, string Name, bool ExtendParent);

	[SetUp]
	public void SetUp() {
		// The replacing schema comes first, so taking the first row is a wrong answer.
		_rows = [new PageRow(ReplacingUId, PageName, ExtendParent: true), new PageRow(RootUId, PageName, ExtendParent: false)];
		_applicationClient = Substitute.For<IApplicationClient>();
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(call => Select(call.ArgAt<string>(1)));
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build("/DataService/json/SyncReply/SelectQuery").Returns(SelectQueryUrl);
		_resolver = new RelatedPageSchemaResolver(_applicationClient, urlBuilder);
	}

	private string Select(string query) {
		int rowCount = JsonNode.Parse(query)!["rowCount"]!.GetValue<int>();
		var rows = _rows.Where(row => query.Contains($"\"{row.UId}\"") || query.Contains($"\"{row.Name}\""));
		return JsonSerializer.Serialize(new { success = true, rows = rowCount > 0 ? rows.Take(rowCount) : rows });
	}

	[Test]
	[Description("A page name resolves to the root schema UId when the page is also replaced in another package.")]
	public void ResolveByName_ShouldReturnRootSchemaUId_WhenPageIsReplaced() {
		// Act
		string uId = _resolver.ResolveByName($" {PageName} ");

		// Assert
		uId.Should().Be(RootUId, because: "Creatio finds a page only by the UId of its root schema");
	}

	[TestCase(ReplacingUId)]
	[TestCase(RootUId)]
	[TestCase("{CC000000-0000-0000-0000-0000000000FF}")]
	[Description("The UId of any schema of the page resolves to the root schema UId, in any GUID format.")]
	public void FindByUId_ShouldReturnRootSchemaUId_WhenSchemaExists(string schemaUId) {
		// Act
		string uId = _resolver.FindByUId(schemaUId);

		// Assert
		uId.Should().Be(RootUId, because: "a replacing schema UId is stored but never opens the page");
	}

	[Test]
	[Description("A UId that no schema has is reported as unknown, not as an error.")]
	public void FindByUId_ShouldReturnNull_WhenSchemaDoesNotExist() {
		// Arrange
		_rows = [];

		// Act
		string uId = _resolver.FindByUId(RootUId);

		// Assert
		uId.Should().BeNull(because: "the caller decides whether an unknown page is an error");
	}

	[Test]
	[Description("A page name that does not exist fails with the name of the page.")]
	public void ResolveByName_ShouldThrow_WhenPageDoesNotExist() {
		// Arrange
		_rows = [];

		// Act
		Action act = () => _resolver.ResolveByName(PageName);

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage($"*{PageName}*not found*",
			because: "the caller must see which page is missing");
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("A page that has only replacing schemas fails instead of returning one of them.")]
	public void Resolve_ShouldThrow_WhenPageHasNoRootSchema(bool byName) {
		// Arrange
		_rows = [new PageRow(ReplacingUId, PageName, ExtendParent: true)];

		// Act
		Action act = () => _ = byName ? _resolver.ResolveByName(PageName) : _resolver.FindByUId(ReplacingUId);

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*no root schema*",
			because: "a replacing schema UId must never be offered as the page");
	}

	[TestCase("<html>login</html>", true)]
	[TestCase("<html>login</html>", false)]
	[TestCase("{\"success\":false}", true)]
	[TestCase("{\"success\":false}", false)]
	[Description("A lookup that fails, for example because the session expired, is an error and not an unknown page.")]
	public void Resolve_ShouldThrow_WhenQueryFails(string response, bool byName) {
		// Arrange
		_applicationClient.ExecutePostRequest(SelectQueryUrl, Arg.Any<string>()).Returns(response);

		// Act
		Action act = () => _ = byName ? _resolver.ResolveByName(PageName) : _resolver.FindByUId(RootUId);

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*cannot be resolved*",
			because: "treating a failed lookup as an unknown page would store an unchecked UId");
	}
}
