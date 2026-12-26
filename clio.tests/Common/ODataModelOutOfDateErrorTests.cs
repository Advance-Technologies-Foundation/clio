using System.Text.Json;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Common;

/// <summary>
/// APD-20112 AC-2: an OData answer that names a property the OData model lacks reaches the agent as "the OData model
/// of &lt;entity&gt; is out of date (column X)", not as the binary (Edm.Stream) column hint, which is kept for a select
/// that really names a binary column.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Common")]
public sealed class ODataModelOutOfDateErrorTests {

	private const string MissingPropertyBody = """
		{"error":{"code":"","message":"An error has occurred.","innererror":{"message":"The EDM instance of type '[Terrasoft.Configuration.OData.Contact Nullable=True]' is missing the property 'DwFirstName'.","type":"System.Runtime.Serialization.SerializationException","stacktrace":""}}}
		""";

	private const string CouldNotFindPropertyBody = """
		{"error":{"code":"","message":"The query specified in the URI is not valid. Could not find a property named 'DwFirstName' on type 'Terrasoft.Configuration.OData.Contact'."}}
		""";

	private const string WritePropertyDoesNotExistBody = """
		{"error":{"code":"","message":"The request is invalid.","innererror":{"message":"body : The property 'DwFirstName' does not exist on type 'Terrasoft.Configuration.OData.Contact'. Make sure to only use property names that are defined by the type.\r\n","type":"","stacktrace":""}}}
		""";

	private static JsonElement Root(string body) => JsonDocument.Parse(body).RootElement;

	[Test]
	[Description("AC-2: 'is missing the property' names the entity and the column as an out-of-date OData model and never mentions a binary column.")]
	public void DescribeStructuredODataError_ShouldReportAnOutOfDateModel_ForAMissingProperty() {
		// Act
		string detail = CreatioResponseError.DescribeStructuredODataError(Root(MissingPropertyBody), "Contact");

		// Assert
		detail.Should().Contain("the OData model of Contact is out of date (column DwFirstName)");
		detail.Should().Contain("Do not edit the schema again; retry once in about a minute");
		detail.Should().Contain("submit the same sync-schemas batch again, unchanged and without run-again",
			because: "the batch journal answers the same batch with its stored result and reads OData again; run-again "
				+ "would apply it again");
		detail.Should().Contain("If that answer confirmed the model, or another tool made the change, submit a sync-schemas "
			+ "batch with run-again: true and no seed-data",
			because: "a stored answer that confirmed the model reads nothing again, so only a batch that runs requests "
				+ "the rebuild, and seed-data would be inserted again");
		detail.Should().NotContain("compile-creatio",
			because: "a full compile does not restore a stale model on .NET (APD-21902)");
		detail.Should().NotContain("Edm.Stream", because: "the select names no binary column; that hint sent the agent the wrong way");
		detail.Should().NotContain("Terrasoft.Configuration", because: "only validated identifiers leave the server text");
	}

	[Test]
	[Description("AC-2: the 400 'Could not find a property named' names the out-of-date model first and keeps the misspelling as the other cause.")]
	public void DescribeStructuredODataError_ShouldNameTheOutOfDateModel_ForAnUnknownProperty() {
		// Act
		string detail = CreatioResponseError.DescribeStructuredODataError(Root(CouldNotFindPropertyBody), "Contact");

		// Assert
		detail.Should().Contain("unknown property 'DwFirstName' on 'Contact'");
		detail.Should().Contain("the OData model of Contact is out of date (column DwFirstName)");
		detail.Should().Contain("Otherwise the name is wrong: correct or remove that name in select, filters, expand or order-by.");
	}

	[Test]
	[Description("AC-2: the null 'property' argument gets the Edm.Stream hint only when select names a binary column.")]
	public void DescribeStructuredODataError_ShouldGiveTheBinaryHint_OnlyWhenSelectNamesABinaryColumn() {
		// Act
		string binary = CreatioResponseError.DescribeStructuredODataError(
			Root(CreatioResponseErrorStructuredDetailTests.BinaryColumnSelectBody), "SysSchema", () => true);
		string notBinary = CreatioResponseError.DescribeStructuredODataError(
			Root(CreatioResponseErrorStructuredDetailTests.BinaryColumnSelectBody), "UsrVehicle", () => false);
		string unknown = CreatioResponseError.DescribeStructuredODataError(
			Root(CreatioResponseErrorStructuredDetailTests.BinaryColumnSelectBody), "UsrVehicle", () => null);

		// Assert
		binary.Should().Contain("select names a binary (Edm.Stream) column").And.NotContain("out of date");
		notBinary.Should().NotContain("Edm.Stream");
		notBinary.Should().Contain("the OData model of UsrVehicle is out of date");
		unknown.Should().ContainAll("binary (Edm.Stream) column", "the OData model of UsrVehicle is out of date");
	}

	[Test]
	[Description("AC-2: the odata-* write tools get the same out-of-date sentence for a payload property the model lacks.")]
	public void AppendStructuredODataWriteError_ShouldReportAnOutOfDateModel_ForAnUnknownPayloadProperty() {
		// Act
		string error = CreatioResponseError.AppendStructuredODataWriteError("Creatio rejected the write.",
			Root(WritePropertyDoesNotExistBody));

		// Assert
		error.Should().StartWith("Creatio rejected the write.");
		error.Should().Contain("the OData model of Contact is out of date (column DwFirstName)");
		error.Should().Contain("correct or remove that name in data");
	}

	[Test]
	[Description("AC-2: with no select there is nothing to check for a binary column, so the read tool does not fetch the metadata.")]
	public void SelectNamesBinaryColumn_ShouldNotFetchMetadata_WithoutASelect() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();

		// Act
		bool? result = ODataReadTool.SelectNamesBinaryColumn(client, Substitute.For<IServiceUrlBuilder>(), "Contact", null);

		// Assert
		result.Should().BeNull();
		client.DidNotReceiveWithAnyArgs().ExecuteGetRequest(default!, default, default, default);
	}
}
