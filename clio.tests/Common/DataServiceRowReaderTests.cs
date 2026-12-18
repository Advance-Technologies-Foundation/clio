using System.Text.Json.Nodes;
using Clio.Common;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Common;

[TestFixture]
[Category("Unit")]
[Property("Module", "Common")]
public sealed class DataServiceRowReaderTests {

	private static JsonObject QueryOf(params string[] columns) {
		var items = new JsonObject();
		foreach (string column in columns) {
			items[column] = new JsonObject();
		}
		return new JsonObject { ["columns"] = new JsonObject { ["items"] = items } };
	}

	[Test]
	[Description("Only a read of schema metadata gets the long timeout; a lookup gets the client's default, so a hung stand fails it in time.")]
	public void OptionsFor_Should_Give_The_Long_Timeout_To_Metadata_Reads_Only() {
		// Arrange
		JsonObject metadata = QueryOf("Id", "Checksum", DataServiceRowReader.MetaDataColumn);
		JsonObject lookup = QueryOf("UId", "Name");

		// Act
		CreatioRequestOptions metadataOptions = DataServiceRowReader.OptionsFor(metadata);
		CreatioRequestOptions lookupOptions = DataServiceRowReader.OptionsFor(lookup);
		CreatioRequestOptions noColumns = DataServiceRowReader.OptionsFor(new JsonObject());

		// Assert
		metadataOptions.TimeOut.Should().Be(300_000, because: "a page of process metadata can take minutes on a loaded stand");
		lookupOptions.TimeOut.Should().Be(new CreatioRequestOptions().TimeOut,
			because: "a lookup keeps the client's default timeout");
		noColumns.Should().BeSameAs(DataServiceRowReader.LookupRequestOptions,
			because: "a query without a column list is not a metadata read");
		lookupOptions.MaxAttempts.Should().Be(1, because: "the reader retries a transient failure itself");
		metadataOptions.MaxAttempts.Should().Be(1, because: "a metadata page is not re-sent by the client either");
	}
}
