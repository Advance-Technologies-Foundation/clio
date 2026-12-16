using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Clio.Command;
using Clio.Command.SubAgentDesigner;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.SubAgentDesigner;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class ProcessMetadataScanTests {

	[Test]
	[Description("The scan reads the process schemas in pages of 50 ordered by Id until a short page, and collects each row's matches.")]
	public void Scan_Should_Page_Until_A_Short_Page() {
		// Arrange
		IDataServiceRowReader reader = Substitute.For<IDataServiceRowReader>();
		JsonObject[] full = Enumerable.Range(0, 50).Select(index => new JsonObject { ["Id"] = index.ToString() }).ToArray();
		reader.Select("SysSchema", Arg.Any<IReadOnlyList<string>>(), Arg.Any<IReadOnlyDictionary<string, string>>(), 50, 0,
			"Id", Arg.Any<RowFilterComparison>()).Returns(full);
		reader.Select("SysSchema", Arg.Any<IReadOnlyList<string>>(), Arg.Any<IReadOnlyDictionary<string, string>>(), 50, 50,
			"Id", Arg.Any<RowFilterComparison>()).Returns([new JsonObject { ["Id"] = "last" }]);

		// Act
		List<string> ids = ProcessMetadataScan.Scan<string>(reader, ["Name"], row => [row["Id"]!.ToString()]);

		// Assert
		ids.Should().HaveCount(51, because: "both pages are read");
		reader.Received(2).Select("SysSchema",
			Arg.Is<IReadOnlyList<string>>(columns => columns[0] == "Id" && columns.Contains("Name")),
			Arg.Is<IReadOnlyDictionary<string, string>>(filter =>
				filter["ManagerName"] == "ProcessSchemaManager" && filter.Count == 1),
			50, Arg.Any<int>(), "Id", RowFilterComparison.Equal);
	}

	[TestCase("not json")]
	[TestCase("{\"a\":{\"x\":1,\"x\":2}}")]
	[Description("Metadata that is not JSON or holds a duplicate key yields no node, which every caller counts as a process it cannot rule out.")]
	public void FindNodes_Should_Return_No_Node_For_Unreadable_Metadata(string metadata) {
		// Act
		IReadOnlyList<JsonObject> nodes = ProcessMetadataScan.FindNodes(metadata, _ => true);

		// Assert
		nodes.Should().BeEmpty(because: "unreadable metadata must not throw, and an empty answer makes both callers fail closed");
	}

	[Test]
	[Description("Metadata with a byte-order mark is read, and every matching object is found at any depth.")]
	public void FindNodes_Should_Find_Nested_Matches() {
		// Act
		IReadOnlyList<JsonObject> nodes = ProcessMetadataScan.FindNodes("﻿{\"a\":[{\"k\":1},{\"b\":{\"k\":2}}]}",
			node => node.ContainsKey("k"));

		// Assert
		nodes.Select(node => (int)node["k"]!).Should().BeEquivalentTo([1, 2], because: "both nested objects match");
	}
}
