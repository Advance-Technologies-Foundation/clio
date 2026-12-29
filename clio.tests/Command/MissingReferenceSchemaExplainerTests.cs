using System;
using System.Linq;
using System.Net.Http;
using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using Clio.Command.McpServer;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
internal sealed class MissingReferenceSchemaExplainerTests {
	private static readonly Guid PackageUId = Guid.Parse("11111111-1111-1111-1111-111111111111");
	private static readonly MissingReferenceSchema Missing = new("Order", PackageUId, "UsrDelivery",
		"for lookup column 'UsrOrder'", "lookup column 'UsrOrder' can reference only a non-virtual schema");

	private IRemoteEntitySchemaDesignerClient _designer = null!;
	private IEntitySchemaDependencyResolver _resolver = null!;
	private ILogger _logger = null!;
	private MissingReferenceSchemaExplainer _sut = null!;

	[SetUp]
	public void SetUp() {
		_designer = Substitute.For<IRemoteEntitySchemaDesignerClient>();
		_designer.GetAvailableReferenceSchemas(Arg.Any<GetAvailableSchemasRequestDto>(), Arg.Any<RemoteCommandOptions>())
			.Returns(new AvailableEntitySchemasResponse { Success = true, Items = [] });
		_resolver = Substitute.For<IEntitySchemaDependencyResolver>();
		SetResolution(EntitySchemaDependencyResolution.None);
		_logger = Substitute.For<ILogger>();
		_sut = new MissingReferenceSchemaExplainer(_designer, _resolver, _logger);
	}

	private void SetResolution(EntitySchemaDependencyResolution resolution) =>
		_resolver.Resolve(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>()).Returns(resolution);

	[Test]
	[Description("Names the only package that holds the schema and puts it into the add-package-dependency command.")]
	public void Explain_ShouldGiveReadyCommand_WhenOnePackageHoldsTheSchema() {
		// Arrange
		SetResolution(new EntitySchemaDependencyResolution(["CrtOrder"], 0, true, true));

		// Act
		string message = _sut.Explain(Missing, new RemoteCommandOptions());

		// Assert
		message.Should().Be("Reference schema 'Order' was not found for lookup column 'UsrOrder'. It exists in package "
			+ "'CrtOrder', which is not a dependency of 'UsrDelivery'. Add the dependency with: clio "
			+ "add-package-dependency --package-name UsrDelivery --dependencies CrtOrder",
			because: "the caller must get the cause and a command that can be run as is");
		_resolver.Received(1).Resolve("Order", PackageUId, "UsrDelivery");
	}

	[Test]
	[Description("Lists every package in ranked order and leaves the choice to the caller when several hold the schema.")]
	public void Explain_ShouldListPackages_WhenSeveralHoldTheSchema() {
		// Arrange
		SetResolution(new EntitySchemaDependencyResolution(["CrtOrderApp", "CrtOrder"], 1, true, true));

		// Act
		string message = _sut.Explain(Missing, new RemoteCommandOptions());

		// Assert
		message.Should().Contain("not dependencies of 'UsrDelivery', installed applications first: CrtOrderApp, CrtOrder.",
			because: "the ranked list is what the caller chooses from");
		message.Should().EndWith("--dependencies <PACKAGE>",
			because: "clio must not pick one of several valid packages");
	}

	[Test]
	[Description("Caps a long package list and points at the command that shows the rest.")]
	public void Explain_ShouldCapTheList_WhenManyPackagesHoldTheSchema() {
		// Arrange
		string[] packages = [.. Enumerable.Range(1, 10).Select(index => $"Pkg{index:D2}")];
		SetResolution(new EntitySchemaDependencyResolution(packages, 0, true, true));

		// Act
		string message = _sut.Explain(Missing, new RemoteCommandOptions());

		// Assert
		message.Should().Contain("Pkg08 (+2 more, see find-entity-schema --schema-name Order)",
			because: "a standard schema can have twenty layers and the message must stay short");
		message.Should().NotContain("Pkg09", because: "packages over the cap are only counted");
	}

	[Test]
	[Description("Does not state that the packages are not dependencies when the dependency list could not be read.")]
	public void Explain_ShouldNotClaimMissingDependency_WhenDependenciesAreUnknown() {
		// Arrange
		SetResolution(new EntitySchemaDependencyResolution(["CrtOrder"], 0, true, false));

		// Act
		string message = _sut.Explain(Missing, new RemoteCommandOptions());

		// Assert
		message.Should().Contain("could not read the dependencies of 'UsrDelivery'",
			because: "the caller must know that the list was not filtered");
		message.Should().NotContain("not a dependency", because: "clio did not verify that claim");
	}

	[Test]
	[Description("Keeps the bare message when no package holds the schema.")]
	public void Explain_ShouldKeepBareMessage_WhenSchemaDoesNotExist() {
		// Arrange
		SetResolution(EntitySchemaDependencyResolution.None);

		// Act
		string message = _sut.Explain(Missing, new RemoteCommandOptions());

		// Assert
		message.Should().Be("Reference schema 'Order' was not found for lookup column 'UsrOrder'.",
			because: "a dependency hint for a schema that does not exist would mislead");
	}

	[Test]
	[Description("Reports that the package search failed instead of presenting it as an empty result.")]
	public void Explain_ShouldReportFailedSearch_WhenLookupDidNotComplete() {
		// Arrange
		SetResolution(EntitySchemaDependencyResolution.LookupFailed("timed out"));

		// Act
		string message = _sut.Explain(Missing, new RemoteCommandOptions());

		// Assert
		message.Should().Contain("could not check whether it exists in a package that 'UsrDelivery' does not depend on",
			because: "a search that did not finish proves nothing about the schema");
		TransientNetworkFailureClassifier.IsTransientErrorMessage(message).Should().BeFalse(
			because: "sync-schemas must not repeat the operation because its diagnostic search timed out");
		message.Should().NotContain("add-package-dependency", because: "no missing dependency was found");
	}

	[Test]
	[Description("Reports a virtual schema as virtual and does not search packages, because no dependency would help.")]
	public void Explain_ShouldReportVirtualSchema_WithoutDependencyHint() {
		// Arrange
		_designer.GetAvailableReferenceSchemas(
				Arg.Is<GetAvailableSchemasRequestDto>(request => request.AllowVirtual && request.PackageUId == PackageUId),
				Arg.Any<RemoteCommandOptions>())
			.Returns(new AvailableEntitySchemasResponse {
				Success = true, Items = [new ManagerItemDto { UId = Guid.NewGuid(), Name = "order" }]
			});

		// Act
		string message = _sut.Explain(Missing, new RemoteCommandOptions());

		// Assert
		message.Should().Be(
			"Reference schema 'Order' is virtual; lookup column 'UsrOrder' can reference only a non-virtual schema.",
			because: "the package already sees the schema, so the cause is its kind");
		_resolver.DidNotReceive().Resolve(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>());
	}

	[Test]
	[Description("Still reports the missing schema and its package when the check for a virtual schema fails.")]
	public void Explain_ShouldKeepNotFoundMessage_WhenVirtualCheckFails() {
		// Arrange
		_designer.GetAvailableReferenceSchemas(Arg.Any<GetAvailableSchemasRequestDto>(), Arg.Any<RemoteCommandOptions>())
			.Returns(_ => throw new HttpRequestException("The request timed out"));
		SetResolution(new EntitySchemaDependencyResolution(["CrtOrder"], 0, true, true));

		// Act
		string message = _sut.Explain(Missing, new RemoteCommandOptions());

		// Assert
		message.Should().StartWith(
			"Reference schema 'Order' was not found for lookup column 'UsrOrder'. It exists in package 'CrtOrder'",
			because: "a failed diagnostic read must not replace the error the caller has to act on");
		message.Should().NotContain("timed out",
			because: "sync-schemas would repeat the operation for an error that looks like a network failure");
		_logger.Received(1).WriteWarning(Arg.Is<string>(text => text.Contains("'Order' is virtual")
			&& text.Contains("timed out")));
	}
}
