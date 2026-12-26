using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Clio.Command.ProcessModel;
using Clio.Tests.Common;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.ProcessModel;

/// <summary>
/// Unit tests for <see cref="ProcessBlockKeyCheck"/> - the pre-send refusal of element and block keys the
/// CrtProcessBuilder contract does not declare: a package before 1.6.6.136 drops them without a word, a current one
/// refuses or ignores them, and this check answers first (ENG-103085, ENG-95244).
/// </summary>
[TestFixture]
[Property("Module", "ProcessModel")]
[Category("Unit")]
public sealed class ProcessBlockKeyCheckTests {

	private const string ReproElement = """
		{
		  "name": "ReadFiledRequest",
		  "type": "readData",
		  "readData": {
		    "source": "AppRequest",
		    "mode": "first",
		    "filter": {
		      "object": "AppRequest",
		      "conditions": [
		        { "column": "Id", "comparison": "equal",
		          "elementParameter": { "elementName": "RequestFiledSignal", "parameter": "RecordId" } }
		      ]
		    }
		  }
		}
		""";

	private static ProcessBlockKeyCheckResult CheckElements(params string[] elements) =>
		ProcessBlockKeyCheck.Check(JsonNode.Parse(
			$"{{\"name\":\"UsrP\",\"elements\":[{string.Join(",", elements)}],\"flows\":[]}}"));

	private static ProcessBlockKeyCheckResult CheckOperations(string operations) =>
		ProcessBlockKeyCheck.Check(JsonNode.Parse(operations));

	[Test]
	[Description("The ENG-103085 repro: a filter nested inside the readData block is refused, names the element and the key path, and points to the element-level filter - instead of the build saving a Read data that reads the first record.")]
	public void Check_Should_RefuseAFilterNestedInReadData_AndPointToTheElementLevelFilter() {
		// Act
		ProcessBlockKeyCheckResult result = CheckElements(ReproElement);

		// Assert
		result.Error.Should().NotBeNull(because: "the server drops the nested filter and the element reads the first record");
		result.Error.Should().Contain("'ReadFiledRequest'", because: "the refusal names the element");
		result.Error.Should().Contain("'readData.filter'", because: "the refusal names the key path the caller sent");
		result.Error.Should().Contain("ELEMENT-level 'filter'",
			because: "the caller is told where the filter belongs");
		result.Error.Should().Contain("Accepted readData keys: source, mode, aggregation, columns, numberOfRecords, sort",
			because: "the refusal lists the block's real keys");
	}

	[TestCase("setElement")]
	[TestCase("removeElement")]
	[Description("A name sent in 'element' - the addElement OBJECT on the server - is refused for an operation on an existing element and points to 'elementName'; the same operation naming its element by 'elementName' passes clean.")]
	public void Check_Should_RefuseANameInElement_AndPointToElementName(string op) {
		// Act
		ProcessBlockKeyCheckResult refused = CheckOperations($"[{{\"op\":\"{op}\",\"element\":\"Send1\"}}]");
		ProcessBlockKeyCheckResult accepted = CheckOperations($"[{{\"op\":\"{op}\",\"elementName\":\"Send1\"}}]");

		// Assert
		refused.Error.Should().StartWith("Nothing was sent:", because: "the server cannot read a name in 'element'");
		refused.Error.Should().Contain($"operations[0] ({op})", because: "the refusal names the operation");
		refused.Error.Should().Contain("\"elementName\": \"Send1\"",
			because: "the refusal shows the key to use, with the caller's own element name");
		accepted.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "'elementName' is the key the server reads for an existing element");
	}

	[Test]
	[Description("A name sent in 'element' on addElement is refused with the fix for that operation: 'element' takes the new element as an object with its name and type. It is not told to name an existing element with 'elementName', which addElement has none of.")]
	public void Check_Should_RefuseANameInElement_OnAddElement_AndAskForTheElementObject() {
		// Act
		ProcessBlockKeyCheckResult refused = CheckOperations("[{\"op\":\"addElement\",\"element\":\"Send1\"}]");

		// Assert
		refused.Error.Should().StartWith("Nothing was sent:", because: "the server cannot read a name in 'element'");
		refused.Error.Should().Contain("operations[0] (addElement)", because: "the refusal names the operation");
		refused.Error.Should().Contain("as an object with its 'name' and 'type'",
			because: "addElement adds a new element, so the fix is the element object, not a reference to an existing one");
		refused.Error.Should().Contain("\"element\": {\"name\": \"Send1\", \"type\": ...}",
			because: "the refusal shows the object shape with the caller's own value as its name");
		refused.Error.Should().NotContain("Name an existing element",
			because: "addElement has no existing element to name");
	}

	private const string OneAttachmentObject = """{"processParameter":"Docs"}""";

	private static ProcessBlockKeyCheckResult CheckAttachments(string route, string attachments) {
		string email = $"{{\"subject\":\"s\",\"attachments\":{attachments}}}";
		return route switch {
			"create" => CheckElements($"{{\"name\":\"SE1\",\"type\":\"sendEmail\",\"email\":{email}}}"),
			"addElement" => CheckOperations(
				$"[{{\"op\":\"addElement\",\"element\":{{\"name\":\"SE1\",\"type\":\"sendEmail\",\"email\":{email}}}}}]"),
			_ => CheckOperations(
				$"[{{\"op\":\"setElement\",\"elementName\":\"SE1\",\"elementUpdate\":{{\"email\":{email}}}}}]")
		};
	}

	[TestCase("create")]
	[TestCase("setElement")]
	[TestCase("addElement")]
	[Description("email.attachments sent as one object instead of a list is refused before sending, on create, setElement and addElement: the server's contract reads a list there and fails the whole request on an object, so the refusal says nothing was sent, names the member and shows the array shape.")]
	public void Check_Should_RefuseAttachmentsSentAsOneObject(string route) {
		// Act
		ProcessBlockKeyCheckResult refused = CheckAttachments(route, OneAttachmentObject);
		ProcessBlockKeyCheckResult accepted = CheckAttachments(route, $"[{OneAttachmentObject}]");

		// Assert
		refused.Error.Should().StartWith("Nothing was sent:",
			because: "an object where the contract reads a list fails the whole request on the server");
		refused.Error.Should().Contain("email.attachments' takes a LIST of attachment entries, so a single object",
			because: "the refusal names the member and what was wrong with it");
		refused.Error.Should().Contain("\"attachments\": [",
			because: "the refusal shows the array shape to send instead");
		accepted.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "the same entry wrapped in an array is the shape the server reads");
	}

	[TestCase("create")]
	[TestCase("setElement")]
	[TestCase("addElement")]
	[Description("email.attachments whose entries are not objects - a string and a number among object entries - is refused before sending on every route, naming each wrong entry by its index; a null entry is not refused here, because the server reads it and refuses an entry with no source in its own words.")]
	public void Check_Should_RefuseAttachmentEntriesThatAreNotObjects(string route) {
		// Act
		ProcessBlockKeyCheckResult refused = CheckAttachments(route, $"[{OneAttachmentObject}, \"Docs\", 7]");
		ProcessBlockKeyCheckResult withNull = CheckAttachments(route, $"[{OneAttachmentObject}, null]");

		// Assert
		refused.Error.Should().StartWith("Nothing was sent:",
			because: "an entry that is not an object fails the whole request on the server");
		refused.Error.Should().Contain("email.attachments[1]', '",
			because: "the refusal names the string entry by its index");
		refused.Error.Should().Contain("email.attachments[2]' are not objects",
			because: "the refusal names the number entry too, in one sentence");
		refused.Error.Should().NotContain("attachments[0]",
			because: "the object entry is well formed");
		withNull.Error.Should().BeNull(because: "a null entry reaches the server, which refuses it in its own words");
	}

	[Test]
	[Description("A wrong attachments shape and an unknown key in a well-formed entry of the same list are refused together, so one round trip fixes both.")]
	public void Check_Should_ReportAnUnknownEntryKey_AlongsideANonObjectEntry() {
		// Act
		ProcessBlockKeyCheckResult refused = CheckAttachments("setElement", """[{"parameter":"Docs"}, "Doc"]""");

		// Assert
		refused.Error.Should().Contain("'elementUpdate.email.attachments[0].parameter' is not a key",
			because: "the object entry is still walked for keys the contract drops");
		refused.Error.Should().Contain("email.attachments[1]' is not an object",
			because: "the non-object entry is refused in the same reply");
	}

	[Test]
	[Description("The misplaced value is printed as the caller wrote it: a non-ASCII name and an apostrophe appear as themselves rather than as HTML-safe escapes, so the key the refusal shows can be copied back.")]
	public void Check_Should_PrintTheMisplacedNameReadably() {
		// Act
		ProcessBlockKeyCheckResult refused =
			CheckOperations("[{\"op\":\"setElement\",\"element\":\"Лист O'Brien\"}]");

		// Assert
		refused.Error.Should().Contain("\"elementName\": \"Лист O'Brien\"",
			because: "the printed key is meant to be copied back, so its characters must appear as themselves");
		refused.Error.Should().NotContain("\\u",
			because: "neither a Cyrillic letter nor an apostrophe needs an escape in JSON");
	}

	[Test]
	[Description("The repro with the filter moved to element level - the documented shape - passes without an error or a warning.")]
	public void Check_Should_AcceptAnElementLevelFilter() {
		// Arrange
		string element = """
			{ "name": "ReadFiledRequest", "type": "readData",
			  "readData": { "source": "AppRequest", "mode": "first", "columns": ["Id"], "sort": { "column": "CreatedOn", "direction": "desc" } },
			  "filter": { "object": "AppRequest", "logicalOperation": "and",
			    "conditions": [ { "column": "Id", "comparison": "equal",
			      "elementParameter": { "elementName": "RequestFiledSignal", "parameter": "RecordId" } } ],
			    "groups": [ { "logicalOperation": "or", "conditions": [ { "column": "Name", "comparison": "contains", "value": "x" } ] } ] } }
			""";

		// Act
		ProcessBlockKeyCheckResult result = CheckElements(element);

		// Assert
		result.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "every key is one the server declares, so there is nothing to refuse or warn about");
	}

	private static ProcessBlockKeyCheckResult CheckFilterCondition(string route, string condition) {
		string filter = $"{{\"object\":\"Contact\",\"conditions\":[{condition}]}}";
		return route == "create"
			? CheckElements(
				$"{{\"name\":\"ReadContacts\",\"type\":\"readData\",\"readData\":{{\"source\":\"Contact\"}},\"filter\":{filter}}}")
			: CheckOperations($"[{{\"op\":\"setFilter\",\"elementName\":\"ReadContacts\",\"filter\":{filter}}}]");
	}

	[TestCase("create")]
	[TestCase("setFilter")]
	[Description("ENG-105557: a filter condition over several lookup records - 'values' with equal - is a key the server declares from CrtProcessBuilder 1.6.6.162, so it passes clean on create and on setFilter.")]
	public void Check_Should_AcceptAValueList_OnCreateAndSetFilter(string route) {
		// Act
		ProcessBlockKeyCheckResult result = CheckFilterCondition(route,
			"""{"column":"Country","comparison":"equal","values":["Algeria","Andorra"]}""");

		// Assert
		result.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "'values' is a FilterConditionDescriptor key of the bundled package");
	}

	[TestCase("create")]
	[TestCase("setFilter")]
	[Description("ENG-105557 D7: a list in a filter condition's 'value' - the form agents reach for first - is refused before sending, because the server cannot read the whole request (it answered 'a response clio could not read'); the refusal points to 'values'.")]
	public void Check_Should_RefuseAListInValue_AndPointToValues(string route) {
		// Act
		ProcessBlockKeyCheckResult refused = CheckFilterCondition(route,
			"""{"column":"Country","comparison":"equal","value":["Algeria","Andorra"]}""");

		// Assert
		refused.Error.Should().StartWith("Nothing was sent:",
			because: "a list where the contract reads one string fails the whole request on the server");
		refused.Error.Should().Contain("conditions[0].value' is a list",
			because: "the refusal names the member and what was wrong with it");
		refused.Error.Should().Contain("\"values\": [...]", because: "the refusal shows the shape to send instead");
	}

	[Test]
	[Description("ENG-105557 D7: an object in a filter condition's 'value' fails the whole request as well, so it is refused before sending and the refusal asks for the constant as a string.")]
	public void Check_Should_RefuseAnObjectInValue() {
		// Act
		ProcessBlockKeyCheckResult refused = CheckFilterCondition("setFilter",
			"""{"column":"Country","comparison":"equal","value":{"value":"Algeria"}}""");

		// Assert
		refused.Error.Should().StartWith("Nothing was sent:", because: "the server cannot read an object there");
		refused.Error.Should().Contain("conditions[0].value' is an object",
			because: "the refusal names the member and what was wrong with it");
	}

	[TestCase("\"Algeria\"", "\"Algeria\"")]
	[TestCase("{\"value\":\"Algeria\"}", "an object")]
	[Description("ENG-105557: 'values' that is not a list - one string or an object - fails the whole request on the server, so it is refused before sending with the list shape to send instead.")]
	public void Check_Should_RefuseValuesThatIsNotAList(string values, string printed) {
		// Act
		ProcessBlockKeyCheckResult refused = CheckFilterCondition("create",
			$"{{\"column\":\"Country\",\"comparison\":\"equal\",\"values\":{values}}}");

		// Assert
		refused.Error.Should().Contain($"conditions[0].values' takes a LIST of records, so {printed}",
			because: "the refusal names the member and what was sent there");
		refused.Error.Should().Contain("\"values\": [\"<record>\", \"<record>\"]",
			because: "the refusal shows the list shape");
	}

	[Test]
	[Description("ENG-105557: an entry of 'values' that is an object or a list fails the whole request, so it is refused before sending; plain strings are what the server reads.")]
	public void Check_Should_RefuseAnObjectEntryInValues() {
		// Act
		ProcessBlockKeyCheckResult refused = CheckFilterCondition("setFilter",
			"""{"column":"Country","comparison":"equal","values":["Algeria",{"value":"Andorra"}]}""");

		// Assert
		refused.Error.Should().Contain("every entry of '", because: "the refusal is about the entries")
			.And.Contain("conditions[0].values' is one record as a string",
				because: "the refusal names the member and the shape each entry takes");
	}

	[TestCase("{\"object\":\"Contact\"}")]
	[TestCase("{\"object\":\"Contact\",\"source\":\"Contact\"}")]
	[Description("'object' inside readData stays refused and points to 'source' - with or without a source beside it. Before, only the source-less shape was stopped (by 'requires a source'), and the object next to a source was dropped silently.")]
	public void Check_Should_RefuseObjectInReadData_AndPointToSource(string readData) {
		// Act
		ProcessBlockKeyCheckResult result = CheckElements(
			$"{{\"name\":\"Read1\",\"type\":\"readData\",\"readData\":{readData}}}");

		// Assert
		result.Error.Should().Contain("'readData.object'", because: "object is not a readData key");
		result.Error.Should().Contain("names its object in 'source'", because: "the caller is pointed to source");
	}

	[TestCase("changeData", "{\"source\":\"Contact\",\"values\":[],\"filter\":{}}", "changeData.filter", "ELEMENT-level 'filter'")]
	[TestCase("addData", "{\"source\":\"Contact\",\"rows\":[]}", "addData.rows", "Accepted addData keys")]
	[TestCase("deleteData", "{\"source\":\"Contact\",\"conditions\":[]}", "deleteData.conditions", "Accepted deleteData keys")]
	[TestCase("formula", "{\"body\":\"1\",\"expression\":\"2\"}", "formula.expression", "Accepted formula keys")]
	[TestCase("scriptTask", "{\"body\":\"return true;\",\"code\":\"x\"}", "scriptTask.code", "Accepted scriptTask keys")]
	[TestCase("subProcess", "{\"process\":\"UsrChild\"}", "subProcess.process", "'processName'")]
	[TestCase("email", "{\"subject\":\"s\",\"recipients\":[]}", "email.recipients", "Accepted email keys")]
	[TestCase("approval", "{\"approverType\":\"employee\"}", "approval.approverType", "\"approver\":{\"type\"")]
	[TestCase("openEditPage", "{\"page\":\"P\",\"completionMode\":\"x\"}", "openEditPage.completionMode", "\"completion\":{\"mode\"")]
	[TestCase("preconfiguredPage", "{\"page\":\"P\",\"buttons\":[{\"name\":\"B\",\"action\":\"x\"}]}", "preconfiguredPage.buttons[0].action", "Accepted button keys")]
	[TestCase("accessRights", "{\"source\":\"Contact\"}", "accessRights.source", "names its object in 'object'")]
	[TestCase("signal", "{\"entity\":\"Contact\",\"on\":\"added\",\"columns\":[]}", "signal.columns", "Accepted signal keys")]
	[TestCase("readData", "{\"Source\":\"Contact\"}", "readData.Source", "keys are case-sensitive: write 'source'")]
	[TestCase("readData", "{\"source\":\"Contact\",\"caption\":\"x\"}", "readData.caption", "element-level key: move it out")]
	[TestCase("readData", "{\"source\":\"Contact\",\"sort\":{\"column\":\"Name\",\"order\":\"desc\"}}", "readData.sort.order", "Accepted sort keys")]
	[TestCase("fileProcessing", "{\"attachments\":{\"object\":\"Account\"},\"filter\":{}}", "fileProcessing.filter", "ELEMENT-level 'filter'")]
	[TestCase("fileProcessing", "{\"report\":{\"printable\":\"P\",\"fileNameSuffix\":{\"text\":\"x\"}}}", "fileProcessing.report.fileNameSuffix.text", "Accepted value source keys")]
	[TestCase("fileProcessing", "{\"files\":{\"parameter\":\"PFiles\"}}", "fileProcessing.files.parameter", "Accepted files keys")]
	[Description("An unknown key in any configuration block - not only readData - is refused with its key path and a pointer: a known synonym, a case-only mismatch, an element-level key misplaced into the block, or the block's accepted keys.")]
	public void Check_Should_RefuseAnUnknownKeyInAnyBlock(string block, string body, string path, string pointer) {
		// Act
		ProcessBlockKeyCheckResult result = CheckElements($"{{\"name\":\"E1\",\"type\":\"x\",\"{block}\":{body}}}");

		// Assert
		result.Error.Should().Contain($"'{path}'", because: "the refusal names the exact key path");
		result.Error.Should().Contain(pointer, because: "the refusal says where the key belongs or what is accepted");
	}

	[Test]
	[Description("A Process file element carrying a valid fileProcessing block - every group of the Object attachments variant, the shared value-source vocabulary and the reused Read data sort - passes clean on create and in a setElement update, so clio does not refuse the block before the server reads it.")]
	public void Check_Should_AcceptAValidFileProcessingBlock_OnCreateAndSetElement() {
		// Arrange
		string element = """
			{ "name": "ReadFiles", "type": "fileProcessing",
			  "fileProcessing": { "source": "attachments", "action": "saveToAttachments",
			    "attachments": { "object": "Account", "storage": "dedicated", "fileObject": "AccountFile", "linkColumn": "Account",
			      "recordId": { "processParameter": "PAccount" }, "numberOfRecords": 10,
			      "sort": { "column": "CreatedOn", "direction": "desc" } },
			    "saveTo": { "object": "Contact", "linkColumn": "Contact", "storage": "dedicated", "fileObject": "ContactFile",
			      "recordId": { "sourceElement": "ReadContact", "sourceElementParameter": "ResultEntity", "sourceColumn": "Id" } } },
			  "filter": { "object": "AccountFile", "conditions": [ { "column": "Name", "comparison": "contains", "value": ".pdf" } ] } }
			""";
		string operations = """
			[ { "op": "setElement", "elementName": "ReadFiles", "elementUpdate": {
			    "fileProcessing": { "attachments": { "recordId": { "expression": "[#SysVariable.CurrentUserContact#]" } } } } } ]
			""";

		// Act
		ProcessBlockKeyCheckResult create = CheckElements(element);
		ProcessBlockKeyCheckResult update = CheckOperations(operations);

		// Assert
		create.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "every fileProcessing key is one FileProcessingDescriptor and its groups declare");
		update.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "setElement takes the same fileProcessing block through ProcessElementUpdateDescriptor.FileProcessing");
	}

	[Test]
	[Description("A misspelled key inside fileProcessing.attachments is refused naming the element and the full key path, with the case-only pointer - instead of the server dropping it and reading the attachments of no record.")]
	public void Check_Should_RefuseATypoInsideFileProcessingAttachments_NamingThePath() {
		// Act
		ProcessBlockKeyCheckResult result = CheckElements(
			"{\"name\":\"ReadFiles\",\"type\":\"fileProcessing\",\"fileProcessing\":{\"attachments\":{\"object\":\"Account\","
			+ "\"recordID\":{\"processParameter\":\"PAccount\"},\"numberOfRecord\":5}}}");

		// Assert
		result.Error.Should().Contain("'ReadFiles'", because: "the refusal names the element");
		result.Error.Should().Contain("'fileProcessing.attachments.recordID'",
			because: "the refusal names the exact key path inside the attachments group");
		result.Error.Should().Contain("keys are case-sensitive: write 'recordId'",
			because: "a case-only mismatch is pointed to the declared spelling");
		result.Error.Should().Contain("'fileProcessing.attachments.numberOfRecord'",
			because: "every unknown key is reported, not only the first");
		result.Error.Should().Contain("Accepted attachments keys:",
			because: "the refusal lists the attachments group's real keys");
	}

	[Test]
	[Description("A described Process file element fed back keeps building: the describe-only members (actionStored, outputs, issues on the block, display on every value source) are not refused but listed as ignored read-backs.")]
	public void Check_Should_TolerateNotRefuse_FileProcessingDescribeOnlyFields() {
		// Arrange
		string element = """
			{ "name": "ReadFiles", "type": "fileProcessing",
			  "fileProcessing": { "source": "attachments", "action": "useInProcess", "actionStored": false,
			    "outputs": [ { "parameter": "ObjectFiles", "item": "File" } ], "issues": [ "an unset action" ],
			    "attachments": { "object": "Account", "recordId": { "processParameter": "PAccount", "display": "Account" } },
			    "saveTo": { "object": "Contact", "recordId": { "value": "c1", "display": "John Best" } } } }
			""";

		// Act
		ProcessBlockKeyCheckResult result = CheckElements(element);

		// Assert
		result.Error.Should().BeNull(because: "describe-only members are derived and harmless to ignore");
		result.IgnoredReadBacks.Should().ContainSingle(because: "the ignored fields are listed in one summary line")
			.Which.Should().Contain("fileProcessing.actionStored", because: "the block's describe-only flag is named")
			.And.Contain("fileProcessing.outputs", because: "the derived outputs are named")
			.And.Contain("fileProcessing.issues", because: "the derived issues are named")
			.And.Contain("fileProcessing.attachments.recordId.display",
				because: "a value source's display is describe-only")
			.And.Contain("fileProcessing.saveTo.recordId.display",
				because: "display is tolerated on every value source, saveTo's included");
	}

	[Test]
	[Description("A Generated report and a Process parameter element with valid report and files groups pass clean, so clio does not refuse the two variants' write members before the server reads them.")]
	public void Check_Should_AcceptValidReportAndFilesGroups() {
		// Arrange
		string elements = """
			{ "name": "Report1", "type": "fileProcessing",
			  "fileProcessing": { "source": "report", "action": "saveToAttachments",
			    "report": { "printable": "6c1a3a39-0000-4000-8000-000000000001", "type": "MS Word", "object": "Invoice",
			      "recordId": { "processParameter": "PInvoice" }, "separateReports": true,
			      "fileNameSuffix": { "value": "copy" } },
			    "saveTo": { "object": "Invoice", "recordId": { "processParameter": "PInvoice" } } } },
			{ "name": "Files1", "type": "fileProcessing",
			  "fileProcessing": { "source": "files", "action": "saveToAttachments",
			    "files": { "sourceElement": "Report1", "sourceElementParameter": "ReportFiles" },
			    "saveTo": { "object": "Contact", "recordId": { "processParameter": "PContact" } } } }
			""";

		// Act
		ProcessBlockKeyCheckResult result = CheckElements(elements);

		// Assert
		result.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "every report and files key is one FileProcessingReportDescriptor or FileProcessingFilesDescriptor declares");
	}

	[Test]
	[Description("Described Generated report and Process parameter elements fed back keep building: report.caption, report.convertToPdf, bindingLevels and the display of files are listed as ignored read-backs, never refused.")]
	public void Check_Should_TolerateNotRefuse_ReportAndFilesDescribeOnlyFields() {
		// Arrange
		string elements = """
			{ "name": "Report1", "type": "fileProcessing",
			  "fileProcessing": { "source": "report", "action": "useInProcess", "actionStored": true,
			    "report": { "printable": "p1", "caption": "Invoice", "convertToPdf": false, "type": "MS Word",
			      "object": "Invoice", "recordId": { "processParameter": "PInvoice", "display": "Invoice" },
			      "separateReports": true } } },
			{ "name": "Files1", "type": "fileProcessing",
			  "fileProcessing": { "source": "files", "bindingLevels": "both",
			    "files": { "processParameter": "Docs", "display": "Documents" },
			    "saveTo": { "object": "Contact", "recordId": { "value": "c1", "display": "John Best" } } } }
			""";

		// Act
		ProcessBlockKeyCheckResult result = CheckElements(elements);

		// Assert
		result.Error.Should().BeNull(because: "the two variants' describe-only members are derived and harmless to ignore");
		result.IgnoredReadBacks.Should().ContainSingle(
				because: "the ignored fields of both elements are reported in one warning, and their seven stay below the cap that would shorten it")
			.Which.Should().NotContain("more)", because: "every ignored field is listed, none folded into a count")
			.And.Contain("fileProcessing.actionStored", because: "the block's describe-only flag is named")
			.And.Contain("fileProcessing.report.caption", because: "the printable's caption is describe-only")
			.And.Contain("fileProcessing.report.convertToPdf", because: "the printable's PDF flag is describe-only")
			.And.Contain("fileProcessing.report.recordId.display", because: "display is tolerated on the report's value sources")
			.And.Contain("fileProcessing.bindingLevels", because: "the bound levels of Files are describe-only")
			.And.Contain("fileProcessing.files.display", because: "the files source carries describe's display too");
	}

	[Test]
	[Description("A sourceColumn on the files group is refused, not tolerated as a read-back: the write side has no such member, and dropping it would copy the files of another source than the caller named.")]
	public void Check_Should_RefuseASourceColumnOnTheFilesGroup() {
		// Act
		ProcessBlockKeyCheckResult result = CheckElements(
			"{\"name\":\"Files1\",\"type\":\"fileProcessing\",\"fileProcessing\":{\"files\":{\"sourceElement\":\"R\","
			+ "\"sourceElementParameter\":\"ResultEntity\",\"sourceColumn\":\"File\"}}}");

		// Assert
		result.Error.Should().Contain("'fileProcessing.files.sourceColumn'",
			because: "files takes no sourceColumn, and the refusal names the exact key path");
	}

	[Test]
	[Description("A described files group that names a record column - the shape describe reports when Files is bound to a column of a record - is refused on a setElement resubmit with a pointer that says why and how to keep the stored binding: leave files out. Without it a caller resubmitting the describe output reads a bare unknown-key refusal for a key describe itself produced.")]
	public void Check_Should_PointToKeepingTheStoredBinding_WhenADescribedFilesSourceColumnIsResubmitted() {
		// Arrange
		const string operations = """
			[ { "op": "setElement", "elementName": "Files1", "elementUpdate": { "fileProcessing": {
			    "files": { "sourceElement": "ReadInvoice", "sourceElementParameter": "ResultEntity",
			      "sourceColumn": "Attachment", "display": "Invoice.Attachment" } } } } ]
			""";

		// Act
		ProcessBlockKeyCheckResult result = CheckOperations(operations);

		// Assert
		result.Error.Should().Contain("'elementUpdate.fileProcessing.files.sourceColumn' is not a key of the 'files' block",
			because: "the write contract has no sourceColumn, and dropping it would bind another source than the described column");
		result.Error.Should().Contain("describe reports 'files' this way when Files is bound to a column of a record",
			because: "the refusal must say the key came from describe, so the caller does not hunt for a typo");
		result.Error.Should().Contain("on setElement leave 'files' out to keep the stored binding, or bind another source",
			because: "an omitted files group is kept as stored, which is the one way to resubmit such an element unchanged");
	}

	[Test]
	[Description("An unknown key deep inside the element's own filter (a condition, an element-parameter reference) is refused too, because the server drops it the same way.")]
	public void Check_Should_RefuseAnUnknownKeyInsideTheFilterTree() {
		// Arrange
		string element = """
			{ "name": "R", "type": "readData", "readData": { "source": "Contact" },
			  "filter": { "object": "Contact", "conditions": [ { "column": "Id", "operator": "equal",
			    "elementParameter": { "elementName": "S", "param": "RecordId" } } ] } }
			""";

		// Act
		ProcessBlockKeyCheckResult result = CheckElements(element);

		// Assert
		result.Error.Should().Contain("'filter.conditions[0].operator'", because: "the condition's operator key is comparison");
		result.Error.Should().Contain("'filter.conditions[0].elementParameter.param'",
			because: "every unknown key is reported, not only the first");
	}

	[Test]
	[Description("An unknown key at element level is refused too; parameters and connections point to where they are really written.")]
	public void Check_Should_RefuseUnknownElementKeys_WithPointers() {
		// Act
		ProcessBlockKeyCheckResult result = CheckElements(
			"{\"name\":\"T\",\"type\":\"userTask\",\"parameters\":[],\"connections\":[],\"color\":\"red\"}");

		// Assert
		result.Error.Should().Contain("'parameters' is not a key of the element - an element's inputs are bound through",
			because: "parameters are bound through mappings");
		result.Error.Should().Contain("setConnections", because: "connections are set by their own operation");
		result.Error.Should().Contain("'color' is not a key of the element", because: "an unknown element key is refused");
	}

	[Test]
	[Description("A described element fed back keeps building: the derived read-back fields describe-business-process emits (position, uid, sourceSchemaUId, outputs, ...) are not refused but listed as ignored read-backs.")]
	public void Check_Should_TolerateNotRefuse_DescribeReadBackFields() {
		// Arrange
		string element = """
			{ "name": "R", "uid": "u", "type": "readData", "buildType": "readData", "position": { "x": 1, "y": 2 },
			  "size": {}, "readData": { "source": "Contact", "sourceSchemaUId": "g", "outputs": ["ResultEntity"] },
			  "signal": null }
			""";

		// Act
		ProcessBlockKeyCheckResult result = CheckElements(element);

		// Assert
		result.Error.Should().BeNull(because: "read-back fields are derived and harmless to ignore");
		result.IgnoredReadBacks.Should().ContainSingle(because: "the ignored fields are listed in one summary line")
			.Which.Should().Contain("readData.sourceSchemaUId", because: "the block's ignored field is named")
			.And.Contain("position", because: "the element's ignored field is named")
			.And.Contain("readData.outputs", because: "every ignored field is named");
	}

	[Test]
	[Description("modify-business-process: a filter nested in setElement's readData points to the setFilter operation; one inside an addElement element points to the element-level filter; setFilter and setSignal payloads are checked as well.")]
	public void Check_Should_RefuseMisplacedKeysInModifyOperations() {
		// Arrange
		string operations = """
			[
			  { "op": "setElement", "elementName": "Read1", "elementUpdate": { "readData": { "source": "Contact", "filter": {} } } },
			  { "op": "setElement", "elementName": "Read2", "elementUpdate": { "filter": {} } },
			  { "op": "addElement", "element": { "name": "Read3", "type": "readData", "readData": { "source": "Contact", "filter": {} } } },
			  { "op": "setFilter", "elementName": "Read4", "filter": { "object": "Contact", "where": [] } },
			  { "op": "SETSIGNAL", "elementName": "Start", "signal": { "entity": "Contact", "event": "added" } }
			]
			""";

		// Act
		ProcessBlockKeyCheckResult result = CheckOperations(operations);

		// Assert
		result.Error.Should().Contain("operations[0] (setElement 'Read1'): 'elementUpdate.readData.filter'",
			because: "the setElement block key is refused with its operation and path");
		result.Error.Should().Contain("{\"op\":\"setFilter\"", because: "setElement points a filter to setFilter");
		result.Error.Should().Contain("operations[1] (setElement 'Read2'): 'elementUpdate.filter'",
			because: "elementUpdate has no filter member");
		result.Error.Should().Contain("operations[2] (addElement 'Read3'): 'element.readData.filter'",
			because: "an addElement element is checked like a create element");
		result.Error.Should().Contain("'filter.where'", because: "a setFilter payload is checked");
		result.Error.Should().Contain("'signal.event'", because: "a setSignal payload is checked, op case-insensitively");
	}

	[Test]
	[Description("A key the element declares is pointed back to element level only when it sits directly in a block; deeper (a recipient's 'name') it is that object's own unknown field, and setElement names the element-level keys it cannot change.")]
	public void Check_Should_PointToElementLevel_OnlyDirectlyInsideABlock() {
		// Arrange
		string operations = """
			[
			  { "op": "addElement", "element": { "name": "Mail", "type": "sendEmail", "email": { "to": [ { "value": "a@b.c", "name": "A" } ] } } },
			  { "op": "setElement", "elementName": "Mail", "elementUpdate": { "lane": "Lane2" } }
			]
			""";

		// Act
		ProcessBlockKeyCheckResult result = CheckOperations(operations);

		// Assert
		result.Error.Should().Contain("'element.email.to[0].name' is not a key of the 'recipient' block. Accepted",
			because: "a recipient's name is not the element's name, so no element-level pointer is given");
		result.Error.Should().Contain("'elementUpdate.lane' is not a key of the 'elementUpdate' block - 'lane' is set when the element is added",
			because: "setElement cannot change an element-level key and says so");
		result.Error.Should().Contain("elementUpdate carries caption, useBackgroundMode and the configuration blocks only",
			because: "the pointer names what setElement does change, the caption among it");
	}

	[Test]
	[Description("setElement takes a caption under elementUpdate: the element is renamed in place, so the key is not refused.")]
	public void Check_Should_AcceptCaption_UnderElementUpdate() {
		// Arrange
		string operations = """
			[ { "op": "setElement", "elementName": "Wait1", "elementUpdate": { "caption": "Wait for the reply" } } ]
			""";

		// Act
		ProcessBlockKeyCheckResult result = CheckOperations(operations);

		// Assert
		result.Error.Should().BeNull(because: "caption is a key of elementUpdate");
		result.IgnoredReadBacks.Should().BeEmpty(because: "caption is written, not a read-back field");
	}

	[Test]
	[Description("A described event sub-process fed back into addElement reports its read-only eventSubProcess member as ignored instead of refusing it.")]
	public void Check_Should_TolerateEventSubProcess_AsReadBack() {
		// Arrange
		string operations = """
			[ { "op": "addElement", "element": { "name": "Sub1", "type": "ProcessSchemaEventSubProcess",
			    "eventSubProcess": { "elements": [ { "name": "MsgStart", "type": "ProcessSchemaStartMessageEvent",
			      "message": "Reply" } ], "flows": [] } } } ]
			""";

		// Act
		ProcessBlockKeyCheckResult result = CheckOperations(operations);

		// Assert
		result.Error.Should().BeNull(because: "eventSubProcess is a describe-only member, ignored rather than refused");
		result.IgnoredReadBacks.Should().ContainSingle(because: "the ignored fields are listed in one summary line")
			.Which.Should().Contain("element.eventSubProcess", because: "the ignored member is named");
	}

	[Test]
	[Description("Inside the element's own filter or signal, an element-level key name is that object's unknown field - not a key misplaced into a configuration block - so no element-level pointer is given.")]
	public void Check_Should_NotPointToElementLevel_FromInsideTheElementFilterOrSignal() {
		// Act
		ProcessBlockKeyCheckResult result = CheckElements(
			"{\"name\":\"S\",\"type\":\"signalStart\",\"signal\":{\"entity\":\"Contact\",\"caption\":\"x\"},"
			+ "\"filter\":{\"object\":\"Contact\",\"filter\":{}}}");

		// Assert
		result.Error.Should().Contain("'signal.caption' is not a key of the 'signal' block. Accepted",
			because: "a signal's unknown caption gets the accepted keys, not a move-to-element pointer");
		result.Error.Should().Contain("'filter.filter' is not a key of the 'filter' block. Accepted",
			because: "a filter nested in the element's filter must not be told to use the filter it is already in");
	}

	[Test]
	[Description("A repeated key - which JsonNode.Parse accepts and only trips over when the object is read - is refused with its location instead of escaping as an ArgumentException, in a block and in an operation.")]
	public void Check_Should_RefuseARepeatedKey() {
		// Act
		ProcessBlockKeyCheckResult inBlock = CheckElements(
			"{\"name\":\"R\",\"type\":\"readData\",\"readData\":{\"source\":\"A\",\"source\":\"B\"}}");
		ProcessBlockKeyCheckResult inOperation = CheckOperations(
			"[{\"op\":\"setFilter\",\"op\":\"setSignal\",\"elementName\":\"S\"}]");

		// Assert
		inBlock.Error.Should().Contain("'R': 'readData' repeats a key",
			because: "a repeated block key is ambiguous and is refused with the block it sits in");
		inOperation.Error.Should().Contain("operations[0]: the object repeats a key",
			because: "a repeated operation key is refused, not thrown as an ArgumentException");
	}

	[Test]
	[Description("Valid modify operations - including ops whose payload this check does not walk - pass clean.")]
	public void Check_Should_AcceptValidModifyOperations() {
		// Arrange
		string operations = """
			[
			  { "op": "setElement", "elementName": "Read1", "elementUpdate": { "readData": { "source": "Contact", "mode": "count" }, "useBackgroundMode": true } },
			  { "op": "setFilter", "elementName": "Read1", "filter": { "object": "Contact", "conditions": [ { "column": "Name", "comparison": "equal", "value": "A" } ] } },
			  { "op": "addMapping", "mapping": { "elementName": "Read1", "elementParameter": "X", "value": "1" } },
			  { "op": "addFlow", "source": "A", "target": "B" }
			]
			""";

		// Act
		ProcessBlockKeyCheckResult result = CheckOperations(operations);

		// Assert
		result.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean, because: "every walked key is declared by the server");
	}

	[Test]
	[Description("An attachments list on the Send email block passes clean on every route the block travels - a create element, an addElement element, a setElement update, and an empty list (which removes every attachment) - so clio no longer refuses email.attachments before the server reads it.")]
	public void Check_Should_AcceptAnAttachmentsList_OnEveryRoute() {
		// Arrange
		const string email = """
			{ "mode": "manual", "subject": "Your invoice", "to": [ { "processParameter": "Contact" } ],
			  "attachments": [
			    { "sourceElement": "GenerateInvoice", "sourceElementParameter": "ReportFiles" },
			    { "sourceElement": "ReadContractFiles", "sourceElementParameter": "ObjectFiles.File" },
			    { "processParameter": "Documents" },
			    { "expression": "[#Documents#]" } ] }
			""";
		string element = $$"""{ "name": "SE1", "type": "sendEmail", "email": {{email}} }""";
		string operations = $$"""
			[ { "op": "addElement", "element": { "name": "SE2", "type": "sendEmail", "email": {{email}} } },
			  { "op": "setElement", "elementName": "SE1", "elementUpdate": { "email": {{email}} } },
			  { "op": "setElement", "elementName": "SE3", "elementUpdate": { "email": { "attachments": [] } } } ]
			""";

		// Act
		ProcessBlockKeyCheckResult create = CheckElements(element);
		ProcessBlockKeyCheckResult modify = CheckOperations(operations);

		// Assert
		create.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "SendEmailDescriptor declares attachments and every entry key is a SendEmailAttachmentDescriptor member");
		modify.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "addElement and setElement carry the same email block, and an empty list is how every attachment is removed");
	}

	[TestCase("sourceElementParam", "Accepted attachment keys: processParameter, sourceElement, sourceElementParameter, expression, value")]
	[TestCase("file", "Accepted attachment keys:")]
	[TestCase("SourceElement", "keys are case-sensitive: write 'sourceElement'")]
	[Description("An unknown key inside an attachment entry is refused naming the element and the entry's key path, with the entry's accepted keys - instead of the server dropping the key and attaching nothing from the source the caller meant.")]
	public void Check_Should_RefuseAnUnknownAttachmentEntryKey_NamingItsPath(string key, string pointer) {
		// Arrange
		string element =
			$"{{\"name\":\"SE1\",\"type\":\"sendEmail\",\"email\":{{\"subject\":\"s\",\"attachments\":[{{\"{key}\":\"OF1\"}}]}}}}";

		// Act
		ProcessBlockKeyCheckResult result = CheckElements(element);

		// Assert
		result.Error.Should().NotBeNull(because: "the server drops an undeclared entry key without a word");
		result.Error.Should().Contain("'SE1'", because: "the refusal names the element");
		result.Error.Should().Contain($"'email.attachments[0].{key}'",
			because: "the refusal names the entry and the key inside it");
		result.Error.Should().Contain(pointer, because: "the refusal says what an attachment entry accepts");
	}

	[Test]
	[Description("A described attachment entry fed back verbatim - the modify recipe is describe, edit the list, send it back - keeps building: its slot, bindingLevels and issues are listed as ignored read-backs, never refused.")]
	public void Check_Should_TolerateTheReadBackFields_OfADescribedEntry() {
		// Arrange
		string operations = """
			[ { "op": "setElement", "elementName": "SE1", "elementUpdate": { "email": { "attachments": [
			    { "sourceElement": "OF1", "sourceElementParameter": "ObjectFiles", "slot": "Attachments1", "bindingLevels": "both" },
			    { "processParameter": "Doc", "slot": "Attachments3", "bindingLevels": "itemOnly",
			      "issues": [ "'Attachments3' is empty and attaches nothing" ] } ] } } } ]
			""";

		// Act
		ProcessBlockKeyCheckResult result = CheckOperations(operations);

		// Assert
		result.Error.Should().BeNull(because: "the read-back members are derived on describe and harmless to ignore");
		result.IgnoredReadBacks.Should().ContainSingle(because: "the ignored fields are listed in one summary line")
			.Which.Should().Contain("email.attachments[0].slot", because: "the stored row name is describe-only")
			.And.Contain("email.attachments[0].bindingLevels", because: "the bound levels are describe-only")
			.And.Contain("email.attachments[1].issues", because: "the issues are describe-only");
	}

	[Test]
	[Description("A Call web service element carrying a valid webService block - service, method, timeoutSeconds and ignoreErrors - passes clean on every route the block travels: a create element, an addElement element and a setElement update, a partial one included (Q2), so clio does not refuse the block before the server reads it.")]
	public void Check_Should_AcceptTheWebServiceBlock_OnEveryRoute() {
		// Arrange
		const string block = """{ "service": "UsrWscEchoService", "method": "UsrWscEcho", "timeoutSeconds": 30, "ignoreErrors": true }""";
		string element = $$"""{ "name": "WS1", "type": "webService", "webService": {{block}} }""";
		string operations = $$"""
			[ { "op": "addElement", "element": { "name": "WS2", "type": "webService", "webService": {{block}} } },
			  { "op": "setElement", "elementName": "WS1", "elementUpdate": { "webService": {{block}} } },
			  { "op": "setElement", "elementName": "WS1", "elementUpdate": { "webService": { "method": "UsrWscGet", "timeoutSeconds": 0 } } } ]
			""";

		// Act
		ProcessBlockKeyCheckResult create = CheckElements(element);
		ProcessBlockKeyCheckResult modify = CheckOperations(operations);

		// Assert
		create.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "every key of the block is a WebServiceDescriptor member");
		modify.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "addElement and setElement carry the same block, and a setElement may send only the members it changes");
	}

	[TestCase("multiInstanceOptions")]
	[TestCase("timeout")]
	[TestCase("Method")]
	[Description("An unknown key in the webService block is refused before sending, naming the element, the key path and the block's accepted keys - webService.multiInstanceOptions included, because a Call web service element is never multi-instance on this route (Q20) - instead of the server refusing it, or an older one dropping it and saving a different call than the caller described.")]
	public void Check_Should_RefuseAnUnknownWebServiceKey_NamingItsPath(string key) {
		// Arrange
		string element = $$"""{ "name": "WS1", "type": "webService", "webService": { "service": "UsrWscEchoService", "method": "UsrWscEcho", "{{key}}": 1 } }""";

		// Act
		ProcessBlockKeyCheckResult result = CheckElements(element);

		// Assert
		result.Error.Should().StartWith("Nothing was sent", because: "the refusal is clio's own, before anything is posted");
		result.Error.Should().Contain("'WS1'", because: "the refusal names the element");
		result.Error.Should().Contain($"'webService.{key}'", because: "the refusal names the key path inside the block");
		result.Error.Should().Contain("Accepted webService keys: service, method, timeoutSeconds, ignoreErrors",
			because: "the refusal says what the block accepts");
	}

	[TestCase("1.5")]
	[TestCase("0.4")]
	[TestCase("3000000000")]
	[TestCase("1e30")]
	[Description("A webService.timeoutSeconds that is not a whole Int32 - the fractional seconds describe reports for a timeout stored in milliseconds, or a number beyond Int32, one too large even for decimal included - is refused before sending with the remedy, because the server's serializer cannot read it and fails the whole request in a reply that does not name the member.")]
	public void Check_Should_RefuseATimeoutThatIsNotWholeSeconds(string timeout) {
		// Arrange
		string element = $$"""{ "name": "WS1", "type": "webService", "webService": { "service": "UsrWscEchoService", "method": "UsrWscEcho", "timeoutSeconds": {{timeout}} } }""";
		string operations = $$"""[ { "op": "setElement", "elementName": "WS1", "elementUpdate": { "webService": { "timeoutSeconds": {{timeout}} } } } ]""";

		// Act
		ProcessBlockKeyCheckResult create = CheckElements(element);
		ProcessBlockKeyCheckResult modify = CheckOperations(operations);

		// Assert
		create.Error.Should().StartWith("Nothing was sent", because: "the refusal is clio's own, before anything is posted");
		create.Error.Should().Contain($"'webService.timeoutSeconds' is {timeout}",
			because: "the refusal names the member and the value sent");
		create.Error.Should().Contain("leave timeoutSeconds out to keep the stored timeout",
			because: "the refusal carries the remedy that keeps the stored value");
		create.Error.Should().Contain("the server refuses more than 2147483",
			because: "the whole-seconds bound is the server's, which clio does not check, so the text says whose it is");
		modify.Error.Should().Contain("'elementUpdate.webService.timeoutSeconds'",
			because: "a setElement sending only the timeout is checked the same way");
	}

	[TestCase("30")]
	[TestCase("0")]
	[TestCase("7.0")]
	[TestCase("2147484")]
	[Description("A whole-seconds webService.timeoutSeconds passes the check - 0 included, which clears a stored timeout, 7.0, the spelling describe uses for a whole timeout, which the server reads, and a whole value above the server's own 2147483-second maximum, which the server refuses naming that bound.")]
	public void Check_Should_AcceptAWholeSecondsTimeout(string timeout) {
		// Arrange
		string operations = $$"""[ { "op": "setElement", "elementName": "WS1", "elementUpdate": { "webService": { "timeoutSeconds": {{timeout}} } } } ]""";

		// Act
		ProcessBlockKeyCheckResult result = CheckOperations(operations);

		// Assert
		result.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean, because: "a whole number of seconds is what the server reads");
	}

	[Test]
	[Description("A described webService block fed back unchanged - the replay rule describe states (Q14), service being the name string on both sides - keeps building: serviceUId, serviceResolved, methodResolved, issues and parameters are describe-only, so they are listed as ignored read-backs, never refused.")]
	public void Check_Should_TolerateTheReadBackFields_OfADescribedBlock() {
		// Arrange
		string operations = """
			[ { "op": "setElement", "elementName": "WS1", "elementUpdate": { "webService": {
			    "service": "UsrWscEchoService", "serviceUId": "2ac0b905-591d-4623-a8bf-990846cea7d3", "method": "UsrWscEcho",
			    "timeoutSeconds": 30, "ignoreErrors": true, "serviceResolved": true, "methodResolved": true, "issues": [],
			    "parameters": [ { "name": "UsrWscText_In", "tag": "UsrWscText", "direction": "in", "type": "MaxSizeText", "bound": true } ] } } } ]
			""";

		// Act
		ProcessBlockKeyCheckResult result = CheckOperations(operations);

		// Assert
		result.Error.Should().BeNull(because: "the read-back members are derived on describe and harmless to ignore");
		result.IgnoredReadBacks.Should().ContainSingle(because: "the ignored fields are listed in one summary line")
			.Which.Should().Contain("webService.serviceUId", because: "the stored service UId is describe-only")
			.And.Contain("webService.serviceResolved", because: "the service flag is describe-only")
			.And.Contain("webService.methodResolved", because: "the method flag is describe-only")
			.And.Contain("webService.issues", because: "the issues are describe-only")
			.And.Contain("webService.parameters", because: "the stored parameter tree is describe-only");
	}

	[Test]
	[Description("Enforcing a described webService block fed back unchanged does not refuse it: the describe-only members are tolerated, and the check still lists them as ignored. clio writes no warning of its own about them - Enforce takes no logger - because the server names the same members in its own warning.")]
	public void Enforce_Should_NotRefuseADescribedBlock() {
		// Arrange
		JsonNode operations = JsonNode.Parse("""
			[ { "op": "setElement", "elementName": "WS1", "elementUpdate": { "webService": {
			    "service": "UsrWscEchoService", "serviceUId": "2ac0b905-591d-4623-a8bf-990846cea7d3", "method": "UsrWscEcho",
			    "serviceResolved": true, "methodResolved": true, "issues": [] } } } ]
			""");

		// Act
		Action act = () => ProcessBlockKeyCheck.Enforce(operations);

		// Assert
		act.Should().NotThrow(because: "describe-only members are tolerated, never refused");
		ProcessBlockKeyCheck.Check(operations).IgnoredReadBacks.Should().ContainSingle(
			because: "the check still knows which members it tolerated, though Enforce no longer writes them anywhere");
	}

	[Test]
	[Description("A Send chat message element carrying a valid chatMessage block - from and to in the shared value-source shape, messageSource, template or message, ignoreErrors and columnValues - passes clean on a create element, an addElement element and a setElement update, a partial one included, so clio does not refuse the block before the server reads it.")]
	public void Check_Should_AcceptTheChatMessageBlock_OnEveryRoute() {
		// Arrange
		const string block = """
			{ "from": { "expression": "[#SysSettings.UsrSupportChatChannel<Guid>#]" },
			  "to": { "sourceElement": "ReadCase", "sourceElementParameter": "ResultEntity", "sourceColumn": "Contact" },
			  "messageSource": "template", "template": "Creating new case from chat", "ignoreErrors": true,
			  "columnValues": [ { "column": "Case", "processParameter": "CaseId" } ] }
			""";
		string element = $$"""{ "name": "Chat1", "type": "sendChatMessage", "chatMessage": {{block}} }""";
		string operations = $$"""
			[ { "op": "addElement", "element": { "name": "Chat2", "type": "sendChatMessage", "chatMessage": {{block}} } },
			  { "op": "setElement", "elementName": "Chat1", "elementUpdate": { "chatMessage": {{block}} } },
			  { "op": "setElement", "elementName": "Chat1", "elementUpdate": { "chatMessage": { "messageSource": "custom", "message": "Your appointment is confirmed.", "columnValues": [] } } } ]
			""";

		// Act
		ProcessBlockKeyCheckResult create = CheckElements(element);
		ProcessBlockKeyCheckResult modify = CheckOperations(operations);

		// Assert
		create.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "every key of the block, its value sources and its column values is a server contract member");
		modify.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "addElement and setElement carry the same block, and a setElement may send only the members it changes");
	}

	[TestCase("body", "the chat text is 'message'")]
	[TestCase("channel", "the channel the message is sent from is 'from'")]
	[TestCase("contact", "the contact the message is sent to is 'to'")]
	[TestCase("Message", "keys are case-sensitive: write 'message'")]
	[Description("An unknown key in the chatMessage block is refused before sending, naming the element, the key path and the block's accepted keys, and pointing a Send email habit (body) or a designer label (channel, contact) at the member that sets it - instead of the server refusing it, or an older one dropping it and saving a different message than the caller described.")]
	public void Check_Should_RefuseAnUnknownChatMessageKey_NamingItsPathAndPointer(string key, string pointer) {
		// Arrange
		string element = $$"""{ "name": "Chat1", "type": "sendChatMessage", "chatMessage": { "from": { "value": "Support Telegram" }, "{{key}}": "x" } }""";

		// Act
		ProcessBlockKeyCheckResult result = CheckElements(element);

		// Assert
		result.Error.Should().StartWith("Nothing was sent", because: "the refusal is clio's own, before anything is posted");
		result.Error.Should().Contain("'Chat1'", because: "the refusal names the element");
		result.Error.Should().Contain($"'chatMessage.{key}'", because: "the refusal names the key path inside the block");
		result.Error.Should().Contain(pointer, because: "the refusal points at the member the caller meant");
		result.Error.Should().Contain("Accepted chatMessage keys: from, to, messageSource, template, message, ignoreErrors, columnValues",
			because: "the refusal says what the block accepts");
	}

	[Test]
	[Description("An unknown key inside a chatMessage value source or column value is refused naming its own path and its own set - a columnValues entry is labelled as such, not as the changeData 'values entry' it shares a contract with.")]
	public void Check_Should_RefuseAnUnknownKeyInsideAChatMessageValueSourceOrColumnValue() {
		// Arrange
		string element = """
			{ "name": "Chat1", "type": "sendChatMessage", "chatMessage": {
			    "to": { "processParameter": "ContactId", "parameter": "x" },
			    "columnValues": [ { "column": "Case", "processParameter": "CaseId", "values": [] } ] } }
			""";

		// Act
		ProcessBlockKeyCheckResult result = CheckElements(element);

		// Assert
		result.Error.Should().Contain("'chatMessage.to.parameter' is not a key of the 'value source' block",
			because: "a value-source key is checked against the shared value-source vocabulary");
		result.Error.Should().Contain("'chatMessage.columnValues[0].values' is not a key of the 'columnValues entry' block",
			because: "a column value is named for the block member it sits in");
	}

	[TestCase("to", """[ { "processParameter": "ContactA" }, { "processParameter": "ContactB" } ]""", "sends to ONE contact")]
	[TestCase("from", """[ { "value": "Support Telegram" } ]""", "sends from ONE channel")]
	[Description("A list in chatMessage.to or chatMessage.from is refused before sending with the one-value hint, naming its path: the element sends to one contact (and the refusal says how to reach several) from one channel. The server would bind the list as an unknown key and refuse it too; clio says so first and covers from as well.")]
	public void Check_Should_RefuseAListInAChatMessageValueSource_WithTheOneValueHint(string member, string list,
		string hint) {
		// Arrange
		string element = $$"""{ "name": "Chat1", "type": "sendChatMessage", "chatMessage": { "{{member}}": {{list}} } }""";
		string operations = $$"""[ { "op": "setElement", "elementName": "Chat1", "elementUpdate": { "chatMessage": { "{{member}}": {{list}} } } } ]""";

		// Act
		ProcessBlockKeyCheckResult create = CheckElements(element);
		ProcessBlockKeyCheckResult modify = CheckOperations(operations);

		// Assert
		create.Error.Should().StartWith("Nothing was sent", because: "the refusal is clio's own, before anything is posted");
		create.Error.Should().Contain($"'chatMessage.{member}' is a list, but it takes ONE value-source object",
			because: "the refusal names the member and the one shape it takes");
		create.Error.Should().Contain(hint, because: "the refusal says the element takes one value");
		modify.Error.Should().Contain($"'elementUpdate.chatMessage.{member}' is a list",
			because: "a setElement is checked the same way");
	}

	[Test]
	[Description("A bare string in chatMessage.to is refused before sending and the refusal shows the value-source object it belongs in, because the server's serializer cannot read a string where it expects an object.")]
	public void Check_Should_RefuseABareStringInAChatMessageValueSource() {
		// Arrange
		string element = """{ "name": "Chat1", "type": "sendChatMessage", "chatMessage": { "to": "ContactId" } }""";

		// Act
		ProcessBlockKeyCheckResult result = CheckElements(element);

		// Assert
		result.Error.Should().Contain("'chatMessage.to' is \"ContactId\", which the server cannot read",
			because: "the refusal names the member and the value sent");
		result.Error.Should().Contain("\"to\": {\"value\": \"ContactId\"}",
			because: "the refusal shows the object shape the value belongs in");
	}

	[Test]
	[Description("A described chatMessage block fed back unchanged - the replay rule describe states - keeps building: templateName, outputs and issues are describe-only, so they are listed as ignored read-backs, never refused, and a value source's display is tolerated the same way.")]
	public void Check_Should_TolerateTheReadBackFields_OfADescribedChatMessageBlock() {
		// Arrange
		string operations = """
			[ { "op": "setElement", "elementName": "Chat1", "elementUpdate": { "chatMessage": {
			    "from": { "value": "6f2b2f4e-3c1a-4b0e-9a55-5f7e6a1d1b11", "display": "Support Telegram" },
			    "to": { "processParameter": "ContactId" }, "messageSource": "template",
			    "template": "[#Lookup.93030575-f70f-4041-902e-c4badaf62c63.0b3e2a52-1d3f-4c5e-8a7f-1b2c3d4e5f60#]",
			    "templateName": "Creating new case from chat", "ignoreErrors": false, "columnValues": [],
			    "outputs": [ "SendStatus", "SendStatusDetails" ], "issues": [] } } } ]
			""";

		// Act
		ProcessBlockKeyCheckResult result = CheckOperations(operations);

		// Assert
		result.Error.Should().BeNull(because: "the read-back members are derived on describe and harmless to ignore");
		result.IgnoredReadBacks.Should().ContainSingle(because: "the ignored fields are listed in one summary line")
			.Which.Should().Contain("chatMessage.templateName", because: "the template name is describe-only")
			.And.Contain("chatMessage.outputs", because: "the outputs list is describe-only")
			.And.Contain("chatMessage.issues", because: "the issues are describe-only")
			.And.Contain("chatMessage.from.display", because: "a value source's display is describe-only");
	}

	[Test]
	[Description("A Call Creatio.ai element carrying a valid creatioAi block - agent or agentUId, files entries in each source shape, resync on setElement - passes clean on a create element, an addElement element and a setElement update, so clio does not refuse the block before the server reads it.")]
	public void Check_Should_AcceptTheCreatioAiBlock_OnEveryRoute() {
		// Arrange
		const string block = """
			{ "agent": "UsrContractChecker",
			  "files": [ { "sourceElement": "ReadFiles", "sourceElementParameter": "ObjectFiles" },
			             { "processParameter": "ContractFile" }, { "expression": "[#ContractFiles#]" } ] }
			""";
		string element = $$"""{ "name": "Ai1", "type": "callCreatioAi", "creatioAi": {{block}} }""";
		string operations = $$"""
			[ { "op": "addElement", "element": { "name": "Ai2", "type": "callCreatioAi", "creatioAi": { "agentUId": "8a3c7b0e-1d2f-4e5a-9b6c-7d8e9f0a1b2c" } } },
			  { "op": "setElement", "elementName": "Ai1", "elementUpdate": { "creatioAi": {{block}} } },
			  { "op": "setElement", "elementName": "Ai1", "elementUpdate": { "creatioAi": { "resync": true, "files": [] } } } ]
			""";

		// Act
		ProcessBlockKeyCheckResult create = CheckElements(element);
		ProcessBlockKeyCheckResult modify = CheckOperations(operations);

		// Assert
		create.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "every key of the block and of its files entries is a server contract member");
		modify.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "addElement and setElement carry the same block, and a setElement may send only the members it changes");
	}

	[TestCase("skill", "name the Sub-agent in 'agent'")]
	[TestCase("intent", "name the Sub-agent in 'agent'")]
	[TestCase("attachments", "the files handed to the Sub-agent are 'files'")]
	[TestCase("Agent", "keys are case-sensitive: write 'agent'")]
	[Description("An unknown key in the creatioAi block is refused before sending, naming the element, the key path and the block's accepted keys, and pointing a platform word (skill, intent) or a Send email habit (attachments) at the member that sets it.")]
	public void Check_Should_RefuseAnUnknownCreatioAiKey_NamingItsPathAndPointer(string key, string pointer) {
		// Arrange
		string element = $$"""{ "name": "Ai1", "type": "callCreatioAi", "creatioAi": { "agent": "UsrContractChecker", "{{key}}": "x" } }""";

		// Act
		ProcessBlockKeyCheckResult result = CheckElements(element);

		// Assert
		result.Error.Should().StartWith("Nothing was sent", because: "the refusal is clio's own, before anything is posted");
		result.Error.Should().Contain("'Ai1'", because: "the refusal names the element");
		result.Error.Should().Contain($"'creatioAi.{key}'", because: "the refusal names the key path inside the block");
		result.Error.Should().Contain(pointer, because: "the refusal points at the member the caller meant");
		result.Error.Should().Contain("Accepted creatioAi keys: agent, agentUId, files, resync",
			because: "the refusal says what the block accepts");
	}

	[Test]
	[Description("creatioAi.files sent as one object, or with an entry that is not an object, is refused before sending on create and setElement: the server's contract reads a list of objects there and fails the whole request otherwise, so the refusal says nothing was sent, names the member and shows the array shape.")]
	public void Check_Should_RefuseAWrongCreatioAiFilesShape_BeforeSending() {
		// Arrange
		string element = """{ "name": "Ai1", "type": "callCreatioAi", "creatioAi": { "agent": "UsrA", "files": { "processParameter": "ContractFile" } } }""";
		string operations = """[ { "op": "setElement", "elementName": "Ai1", "elementUpdate": { "creatioAi": { "files": [ { "processParameter": "ContractFile" }, "ContractFile" ] } } } ]""";

		// Act
		ProcessBlockKeyCheckResult create = CheckElements(element);
		ProcessBlockKeyCheckResult modify = CheckOperations(operations);

		// Assert
		create.Error.Should().StartWith("Nothing was sent", because: "the refusal is clio's own, before anything is posted");
		create.Error.Should().Contain("'creatioAi.files' takes a LIST of files slot entries, so a single object",
			because: "the refusal names the member and the shape it takes");
		create.Error.Should().Contain("\"files\": [", because: "the refusal shows the array shape");
		modify.Error.Should().Contain("'elementUpdate.creatioAi.files[1]' is not an object",
			because: "each wrong entry is named by its index");
		modify.Error.Should().Contain("Each files slot entry is an object naming one source",
			because: "the refusal names the entry kind of this block, not the email attachment");
	}

	[Test]
	[Description("The five intermediate event blocks - timerWait in each source shape, signalWait in custom and record mode with every recordId source, signalThrow, messageWait and messageThrow - pass clean on a create element, an addElement element and a setElement update, so clio does not refuse a block the server reads.")]
	public void Check_Should_AcceptTheIntermediateEventBlocks_OnEveryRoute() {
		// Arrange
		string[] elements = [
			"""{ "name": "Wait1", "type": "timerWait", "timerWait": { "value": 2, "unit": "minutes" } }""",
			"""{ "name": "Wait2", "type": "timerWait", "timerWait": { "processParameter": "DelaySeconds" } }""",
			"""{ "name": "Wait3", "type": "timerWait", "timerWait": { "sourceElement": "Calc", "sourceElementParameter": "Seconds" } }""",
			"""{ "name": "Wait4", "type": "timerWait", "timerWait": { "expression": "[#DelaySeconds#] * 60" } }""",
			"""{ "name": "Sync", "type": "signalWait", "signalWait": { "name": "UsrSyncFinished" } }""",
			"""
			{ "name": "Onboarded", "type": "signalWait", "useBackgroundMode": true,
			  "signalWait": { "entity": "Account", "on": "modified", "changedColumns": [ "UsrOnboarded" ],
			                  "recordId": { "processParameter": "AccountId" } },
			  "filter": { "object": "Account", "conditions": [ { "column": "UsrOnboarded", "comparison": "equal", "value": "true" } ] } }
			""",
			"""{ "name": "Gone", "type": "signalWait", "signalWait": { "entity": "Account", "on": "deleted", "recordId": { "value": "8a3c7b0e-1d2f-4e5a-9b6c-7d8e9f0a1b2c" } } }""",
			"""{ "name": "Announce", "type": "signalThrow", "signalThrow": { "name": "UsrSyncFinished" } }""",
			"""{ "name": "AwaitReply", "type": "messageWait", "messageWait": { "name": "Recalculated" } }""",
			"""{ "name": "AskRecalc", "type": "messageThrow", "messageThrow": { "name": "Recalculate" } }"""
		];
		const string operations = """
			[ { "op": "addElement", "element": { "name": "Wait5", "type": "timerWait", "timerWait": { "value": 1, "unit": "hours" } } },
			  { "op": "setElement", "elementName": "Wait5", "elementUpdate": { "timerWait": { "value": 30, "unit": "seconds" } } },
			  { "op": "setElement", "elementName": "Sync", "elementUpdate": { "signalWait": { "entity": "Contact",
			      "recordId": { "sourceElement": "ReadContact", "sourceElementParameter": "ResultEntity", "sourceColumn": "Id" } } } },
			  { "op": "setElement", "elementName": "Announce", "elementUpdate": { "useBackgroundMode": false, "signalThrow": { "name": "UsrDone" } } },
			  { "op": "setElement", "elementName": "AwaitReply", "elementUpdate": { "messageWait": { "name": "Done" } } },
			  { "op": "setElement", "elementName": "AskRecalc", "elementUpdate": { "messageThrow": { "name": "Go" } } } ]
			""";

		// Act
		ProcessBlockKeyCheckResult create = CheckElements(elements);
		ProcessBlockKeyCheckResult modify = CheckOperations(operations);

		// Assert
		create.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "every key of the five blocks and of the record wait's recordId is a server contract member");
		modify.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "addElement and setElement carry the same five blocks");
	}

	[Test]
	[Description("The messageStart block passes clean on a create element, an addElement element and a setElement update, beside either value of useBackgroundMode, so clio does not refuse a block the server reads.")]
	public void Check_Should_AcceptTheMessageStartBlock_OnEveryRoute() {
		// Arrange
		string[] elements = [
			"""{ "name": "OrderChanged", "type": "messageStart", "messageStart": { "name": "UsrOrderChanged" } }""",
			"""{ "name": "OrderClosed", "type": "messageStart", "messageStart": { "name": "UsrOrderClosed" }, "useBackgroundMode": true }"""
		];
		const string operations = """
			[ { "op": "addElement", "element": { "name": "OrderChanged", "type": "messageStart",
			      "messageStart": { "name": "UsrOrderChanged" }, "useBackgroundMode": false } },
			  { "op": "setElement", "elementName": "OrderChanged", "elementUpdate": { "messageStart": { "name": "UsrOrderUpdated" } } } ]
			""";

		// Act
		ProcessBlockKeyCheckResult create = CheckElements(elements);
		ProcessBlockKeyCheckResult modify = CheckOperations(operations);

		// Assert
		create.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "'name' is the block's one server contract member");
		modify.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "addElement and setElement carry the same block");
	}

	[Test]
	[Description("An empty timerWait block - what describe reads back for a timer with no wait of its own - passes clean on a create element, an addElement element and a setElement update, so describe's block replays unchanged and the server, not clio, decides what it means on each route.")]
	public void Check_Should_AcceptAnEmptyTimerWaitBlock_OnEveryRoute() {
		// Arrange
		string[] elements = ["""{ "name": "Wait1", "type": "timerWait", "timerWait": { } }"""];
		const string operations = """
			[ { "op": "addElement", "element": { "name": "Wait2", "type": "timerWait", "timerWait": { } } },
			  { "op": "setElement", "elementName": "Wait1", "elementUpdate": { "timerWait": { } } } ]
			""";

		// Act
		ProcessBlockKeyCheckResult create = CheckElements(elements);
		ProcessBlockKeyCheckResult modify = CheckOperations(operations);

		// Assert
		create.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "an empty block carries no key to refuse and is one object, the shape the server reads");
		modify.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "addElement and setElement take the same empty block");
	}

	[TestCase("timerWait", """{ "value": 2, "units": "minutes" }""", "units", "Accepted timerWait keys: value, unit, processParameter, sourceElement, sourceElementParameter, expression")]
	[TestCase("timerWait", """{ "seconds": 120 }""", "seconds", "a wait is 'value' with 'unit'")]
	[TestCase("signalWait", """{ "message": "UsrSyncFinished" }""", "message", "a custom signal's name is 'name'")]
	[TestCase("signalWait", """{ "entity": "Account", "recordId": { "processParameter": "AccountId" }, "filter": {} }""", "filter", "the element-level 'filter'")]
	[TestCase("signalThrow", """{ "signal": "UsrSyncFinished" }""", "signal", "the signalThrow name is 'name'")]
	[TestCase("messageWait", """{ "message": "Done" }""", "message", "the messageWait name is 'name'")]
	[TestCase("messageThrow", """{ "Name": "Go" }""", "Name", "keys are case-sensitive: write 'name'")]
	[TestCase("messageStart", """{ "message": "UsrOrderChanged" }""", "message", "the messageStart name is 'name'")]
	[TestCase("messageStart", """{ "name": "UsrOrderChanged", "from": "Mail" }""", "from", "Accepted messageStart keys: name.")]
	[Description("An unknown key in an intermediate event block or the messageStart block is refused before sending, naming the element, the key path, the block's accepted keys or a pointer to the member the caller meant.")]
	public void Check_Should_RefuseAnUnknownIntermediateEventKey_NamingItsPath(string block, string body, string key,
			string expected) {
		// Arrange
		string element = $$"""{ "name": "Ev1", "type": "{{block}}", "{{block}}": {{body}} }""";

		// Act
		ProcessBlockKeyCheckResult result = CheckElements(element);

		// Assert
		result.Error.Should().StartWith("Nothing was sent", because: "the refusal is clio's own, before anything is posted");
		result.Error.Should().Contain("'Ev1'", because: "the refusal names the element");
		result.Error.Should().Contain($"'{block}.{key}'", because: "the refusal names the key path inside the block");
		result.Error.Should().Contain(expected, because: "the refusal says what the block takes or where the key belongs");
	}

	[Test]
	[Description("An unknown key inside a record wait's recordId is refused naming its nested path and the value-source keys.")]
	public void Check_Should_RefuseAnUnknownSignalWaitRecordIdKey_NamingItsNestedPath() {
		// Arrange
		const string element = """{ "name": "Onboarded", "type": "signalWait", "signalWait": { "entity": "Account", "recordId": { "parameter": "AccountId" } } }""";

		// Act
		ProcessBlockKeyCheckResult result = CheckElements(element);

		// Assert
		result.Error.Should().Contain("'signalWait.recordId.parameter'", because: "the refusal names the nested key path");
		result.Error.Should().Contain("processParameter", because: "the refusal lists the value-source keys recordId takes");
	}

	[TestCase("""{ "name": "Wait1", "type": "timerWait", "timerWait": 120 }""", "'timerWait' is 120", "\"timerWait\": {\"value\": 2, \"unit\": \"minutes\"}")]
	[TestCase("""{ "name": "Ev", "type": "signalWait", "signalWait": { "entity": "Account", "recordId": "8a3c7b0e-1d2f-4e5a-9b6c-7d8e9f0a1b2c" } }""", "'signalWait.recordId' is \"8a3c7b0e-1d2f-4e5a-9b6c-7d8e9f0a1b2c\"", "{\"value\": \"<record id>\"}")]
	[TestCase("""{ "name": "Ev", "type": "signalWait", "signalWait": "UsrSyncFinished" }""", "'signalWait' is \"UsrSyncFinished\"", "\"signalWait\": {\"name\": \"UsrSyncFinished\"}")]
	[TestCase("""{ "name": "Ev", "type": "signalThrow", "signalThrow": "UsrSyncFinished" }""", "'signalThrow' is \"UsrSyncFinished\"", "\"signalThrow\": {\"name\": \"...\"}")]
	[TestCase("""{ "name": "Ev", "type": "messageWait", "messageWait": [ "Done" ] }""", "'messageWait' is [\"Done\"]", "\"messageWait\": {\"name\": \"...\"}")]
	[TestCase("""{ "name": "Ev", "type": "messageThrow", "messageThrow": true }""", "'messageThrow' is true", "\"messageThrow\": {\"name\": \"...\"}")]
	[TestCase("""{ "name": "Ev", "type": "messageStart", "messageStart": "UsrOrderChanged" }""", "'messageStart' is \"UsrOrderChanged\"", "\"messageStart\": {\"name\": \"...\"}")]
	[Description("An intermediate event block, the messageStart block, or a record wait's recordId, sent as a bare value is refused before sending: the server's contract reads ONE object there and fails the whole request otherwise, so the refusal says nothing was sent, names the path, lists the keys the object takes and shows an example.")]
	public void Check_Should_RefuseANonObjectIntermediateEventBlock_BeforeSending(string element, string path, string example) {
		// Act
		ProcessBlockKeyCheckResult result = CheckElements(element);

		// Assert
		result.Error.Should().StartWith("Nothing was sent", because: "the refusal is clio's own, before anything is posted");
		result.Error.Should().Contain(path, because: "the refusal names the path and echoes what was sent");
		result.Error.Should().Contain("it takes ONE object with the keys", because: "the refusal names the shape and lists its keys");
		result.Error.Should().Contain(example, because: "the refusal shows the object shape to send");
	}

	[TestCase("""{ "value": "2 minutes" }""", "'timerWait.value' is \"2 minutes\"", "whole number")]
	[TestCase("""{ "value": 1.5, "unit": "hours" }""", "'timerWait.value' is 1.5", "whole number")]
	[TestCase("""{ "value": 2, "unit": [ "minutes" ] }""", "'timerWait.unit' is [\"minutes\"]", "ONE string, not a list")]
	[Description("A timerWait member the server cannot read - a value that is not a whole number, a unit sent as a list - is refused before sending, naming the member path, because it fails the whole request.")]
	public void Check_Should_RefuseAnUnreadableTimerWaitMember_BeforeSending(string body, string path, string expected) {
		// Arrange
		string element = $$"""{ "name": "Wait1", "type": "timerWait", "timerWait": {{body}} }""";

		// Act
		ProcessBlockKeyCheckResult result = CheckElements(element);

		// Assert
		result.Error.Should().StartWith("Nothing was sent", because: "the refusal is clio's own, before anything is posted");
		result.Error.Should().Contain(path, because: "the refusal names the member and echoes its value");
		result.Error.Should().Contain(expected, because: "the refusal says what the member takes");
	}

	[Test]
	[Description("A record wait's changedColumns sent as one string, or with a nested object, is refused before sending on setElement, naming the member: the server reads a list of column names there.")]
	public void Check_Should_RefuseAWrongSignalWaitChangedColumnsShape_BeforeSending() {
		// Arrange
		const string operations = """
			[ { "op": "setElement", "elementName": "Ev", "elementUpdate": { "signalWait": { "entity": "Account", "changedColumns": "Name", "recordId": { "processParameter": "AccountId" } } } },
			  { "op": "setElement", "elementName": "Ev2", "elementUpdate": { "signalWait": { "entity": "Account", "changedColumns": [ { "column": "Name" } ], "recordId": { "processParameter": "AccountId" } } } } ]
			""";

		// Act
		ProcessBlockKeyCheckResult result = CheckOperations(operations);

		// Assert
		result.Error.Should().Contain("'elementUpdate.signalWait.changedColumns' is \"Name\"",
			because: "a single string is refused naming the member");
		result.Error.Should().Contain("LIST of column names", because: "the refusal names the shape it takes");
		result.Error.Should().Contain("every entry of 'elementUpdate.signalWait.changedColumns' is one column name",
			because: "a nested object in the list is refused too");
	}

	[Test]
	[Description("A described signalWait block fed back unchanged keeps building: the watched object's schema UId and the record source's display text are describe-only, so they are listed as ignored read-backs, never refused.")]
	public void Check_Should_TolerateTheReadBackFields_OfADescribedSignalWaitBlock() {
		// Arrange
		const string operations = """
			[ { "op": "setElement", "elementName": "Onboarded", "elementUpdate": { "signalWait": {
			    "entity": "Account", "entitySchemaUId": "25d7c1ab-1de0-4501-b402-02e0e5a72d6e", "on": "modified",
			    "changedColumns": [ "UsrOnboarded" ], "recordId": { "processParameter": "AccountId", "display": "Account Id" } } } } ]
			""";

		// Act
		ProcessBlockKeyCheckResult result = CheckOperations(operations);

		// Assert
		result.Error.Should().BeNull(because: "the read-back members are derived on describe and harmless to ignore");
		result.IgnoredReadBacks.Should().ContainSingle(because: "the ignored fields are listed in one summary line")
			.Which.Should().Contain("signalWait.entitySchemaUId", because: "the object's schema UId is describe-only")
			.And.Contain("signalWait.recordId.display", because: "the record source's display text is describe-only");
	}

	[TestCase("signal", "a signal WAIT is changed by sending its 'signalWait' block here")]
	[TestCase("timer", "a timer WAIT is changed by sending its 'timerWait' block here")]
	[Description("A start's signal or timer block sent in a setElement update is refused with a pointer that also names the intermediate event block, so an agent changing a wait is sent to signalWait or timerWait rather than to setSignal or setTimer.")]
	public void Check_Should_PointASetElementSignalOrTimerAtTheWaitBlock(string key, string pointer) {
		// Arrange
		string operations = $$"""[ { "op": "setElement", "elementName": "Ev", "elementUpdate": { "{{key}}": { } } } ]""";

		// Act
		ProcessBlockKeyCheckResult result = CheckOperations(operations);

		// Assert
		result.Error.Should().StartWith("Nothing was sent", because: "the refusal is clio's own, before anything is posted");
		result.Error.Should().Contain(pointer, because: "the pointer names the in-place block of the intermediate kind too");
	}

	[Test]
	[Description("A described creatioAi block fed back unchanged - the replay rule describe states - keeps building: the Sub-agent's identity, its parameters, the status codes, the drift and a files entry's slot, binding levels and issues are describe-only, so they are listed as ignored read-backs, never refused.")]
	public void Check_Should_TolerateTheReadBackFields_OfADescribedCreatioAiBlock() {
		// Arrange
		string operations = """
			[ { "op": "setElement", "elementName": "Ai1", "elementUpdate": { "creatioAi": {
			    "agent": "UsrContractChecker", "agentUId": "8a3c7b0e-1d2f-4e5a-9b6c-7d8e9f0a1b2c",
			    "agentCaption": "Contract checker", "agentType": "Skill", "agentMode": "Workflows", "agentStatus": "Active",
			    "found": true, "selectable": true, "inputs": [ { "name": "ContractText", "type": "Text", "bound": true } ],
			    "outputs": [ "ExecutionStatus", "Summary" ], "results": [ "ExecutedSuccessfully" ], "inSync": false,
			    "drift": { "missing": [ "Language" ], "extra": [], "retyped": [], "restamped": [] }, "foreign": [],
			    "files": [ { "processParameter": "ContractFile", "slot": "Files1", "bindingLevels": "itemOnly", "issues": null } ] } } } ]
			""";

		// Act
		ProcessBlockKeyCheckResult result = CheckOperations(operations);

		// Assert
		result.Error.Should().BeNull(because: "the read-back members are derived on describe and harmless to ignore");
		result.IgnoredReadBacks.Should().ContainSingle(because: "the ignored fields are listed in one summary line")
			.Which.Should().Contain("creatioAi.agentCaption", because: "the Sub-agent's caption is describe-only")
			.And.Contain("creatioAi.inputs", because: "the generated inputs are describe-only")
			.And.Contain("(and 7 more)",
				because: "the results, inSync, drift, foreign and each files entry's slot, bindingLevels and issues are counted too");
	}

	[Test]
	[Description("A timerStart element carrying a timer block - a structured kind with its nested weekday, and a cron kind with its window, zone and misfire flag - passes clean on a create element, an addElement element and a setTimer operation, so clio does not refuse the block before the server reads it (TC-U-02).")]
	public void Check_Should_AcceptTheTimerBlock_OnEveryRoute() {
		// Arrange
		const string monthly = """
			{ "schedule": "month", "every": 1, "at": "08:30", "weekday": { "position": "third", "day": "wed" },
			  "start": "2090-01-01T00:00", "end": "2091-01-01T00:00", "timeZone": "FLE Standard Time",
			  "repeatOnMisfire": false }
			""";
		const string other = """
			{ "schedule": "cron", "cron": "0 15 10 ? * MON-FRI", "timeZone": "UTC" }
			""";
		string element = $$"""{ "name": "Timer1", "type": "timerStart", "timer": {{monthly}} }""";
		string operations = $$"""
			[ { "op": "addElement", "element": { "name": "Timer2", "type": "timerStart", "timer": {{other}} } },
			  { "op": "setTimer", "elementName": "Timer1", "timer": { "schedule": "week", "daysOfWeek": [ "mon", "fri" ], "at": "02:30" } },
			  { "op": "setTimer", "elementName": "Timer1", "timer": { "end": null, "dayOfMonth": "last", "fromHour": 9, "toHour": 18, "workday": "first", "month": 3 } } ]
			""";

		// Act
		ProcessBlockKeyCheckResult create = CheckElements(element);
		ProcessBlockKeyCheckResult modify = CheckOperations(operations);

		// Assert
		create.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "every key of the timer block and of its weekday is a server contract member");
		modify.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "addElement and setTimer carry the same block, and clio checks keys only, never which kind takes which field");
	}

	[TestCase("cronExpression", "a Quartz cron is 'cron'")]
	[TestCase("interval", "a repeat step is 'every'")]
	[TestCase("timezone", "keys are case-sensitive: write 'timeZone'")]
	[Description("An unknown key in the timer block is refused before sending, naming the element, the key path and the block's accepted keys, and pointing a common misspelling at the member that sets it (TC-U-03).")]
	public void Check_Should_RefuseAnUnknownTimerKey_NamingItsPath(string key, string pointer) {
		// Arrange
		string element = $$"""{ "name": "Timer1", "type": "timerStart", "timer": { "schedule": "day", "{{key}}": "x" } }""";

		// Act
		ProcessBlockKeyCheckResult result = CheckElements(element);

		// Assert
		result.Error.Should().StartWith("Nothing was sent", because: "the refusal is clio's own, before anything is posted");
		result.Error.Should().Contain("'Timer1'", because: "the refusal names the element");
		result.Error.Should().Contain($"'timer.{key}' is not a key of the 'timer' block",
			because: "the refusal names the key path inside the block");
		result.Error.Should().Contain(pointer, because: "the refusal points at the member the caller meant");
		result.Error.Should().Contain("Accepted timer keys: schedule, every, at, fromHour, toHour, daysOfWeek, dayOfMonth, "
			+ "weekday, workday, month, cron, start, end, timeZone, repeatOnMisfire",
			because: "the refusal says what the block accepts");
	}

	[Test]
	[Description("An unknown key inside timer.weekday is refused under the weekday's own label and accepted keys, on create and on setTimer (TC-U-04).")]
	public void Check_Should_RefuseAnUnknownKeyInsideTheTimerWeekday() {
		// Arrange
		string element = """{ "name": "Timer1", "type": "timerStart", "timer": { "schedule": "month", "weekday": { "position": "first", "weekday": "mon" } } }""";
		string operations = """[ { "op": "setTimer", "elementName": "Timer1", "timer": { "schedule": "year", "month": 5, "weekday": { "nth": 2, "day": "sun" } } } ]""";

		// Act
		ProcessBlockKeyCheckResult create = CheckElements(element);
		ProcessBlockKeyCheckResult modify = CheckOperations(operations);

		// Assert
		create.Error.Should().Contain("'timer.weekday.weekday' is not a key of the 'weekday' block",
			because: "a weekday key is checked against the weekday's own set");
		create.Error.Should().Contain("Accepted weekday keys: position, day", because: "the refusal names that set");
		modify.Error.Should().Contain("operations[0] (setTimer 'Timer1'): 'timer.weekday.nth' is not a key of the 'weekday' block",
			because: "a setTimer payload is walked into the nested weekday as well");
	}

	[Test]
	[Description("A described timer block fed back unchanged keeps building: storedCron, designerKind and scheduled are describe-only, so they are listed as ignored read-backs, never refused, on addElement and on setTimer, and the scheduled object is not walked (TC-U-05).")]
	public void Check_Should_TolerateTheReadBackFields_OfADescribedTimerBlock() {
		// Arrange
		const string described = """
			{ "schedule": "cron", "cron": "0 0 8 ? * 2", "timeZone": "UTC", "repeatOnMisfire": false,
			  "storedCron": "0 0 8 ? * 2", "designerKind": "week",
			  "scheduled": { "state": "scheduled", "nextFireTimeUtc": "2090-01-02T08:00:00Z" } }
			""";
		string operations = $$"""
			[ { "op": "addElement", "element": { "name": "Timer2", "type": "timerStart", "timer": {{described}} } },
			  { "op": "setTimer", "elementName": "Timer1", "timer": {{described}} } ]
			""";

		// Act
		ProcessBlockKeyCheckResult result = CheckOperations(operations);

		// Assert
		result.Error.Should().BeNull(because: "the read-back members are derived on describe and harmless to ignore");
		result.IgnoredReadBacks.Should().ContainSingle(because: "the ignored fields are listed in one summary line")
			.Which.Should().Contain("element.timer.storedCron", because: "the stored cron is describe-only")
			.And.Contain("element.timer.designerKind", because: "the stored kind is describe-only")
			.And.Contain("timer.scheduled", because: "the scheduler state is describe-only")
			.And.Contain("operations[1] (setTimer 'Timer1'): timer.storedCron",
				because: "the setTimer route lists its own read-backs, not only the addElement ones")
			.And.NotContain("scheduled.state", because: "a read-back object is tolerated whole, not walked");
	}

	[Test]
	[Description("A setTimer operation's timer payload is walked, op case-insensitively, while its own op, elementName and timer keys pass; a setTimer without a timer object has nothing to walk and is left to the server (TC-U-06).")]
	public void Check_Should_WalkTheSetTimerOp() {
		// Arrange
		string valid = """[ { "op": "setTimer", "elementName": "Timer1", "timer": { "timeZone": "UTC" } }, { "op": "setTimer", "elementName": "Timer1" } ]""";
		string invalid = """[ { "op": "SETTIMER", "elementName": "Timer1", "timer": { "schedule": "day", "frequency": "daily" } } ]""";

		// Act
		ProcessBlockKeyCheckResult accepted = CheckOperations(valid);
		ProcessBlockKeyCheckResult refused = CheckOperations(invalid);

		// Assert
		accepted.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "op, elementName and timer are the setTimer operation's keys and a lone timeZone is a declared member");
		refused.Error.Should().Contain("operations[0] (SETTIMER 'Timer1'): 'timer.frequency' is not a key of the 'timer' block",
			because: "the setTimer payload is checked like the create block, op case-insensitively");
	}

	[TestCase("""{ "timer": { "schedule": "day" } }""")]
	[TestCase("""{ "useBackgroundMode": true, "timer": {} }""")]
	[Description("setElement with a timer key is refused before sending and pointed at the setTimer operation, the way a setElement signal is pointed at setSignal - the server refuses it too, saying to use setTimer (TC-U-06).")]
	public void Check_Should_PointSetElementTimerToSetTimer(string update) {
		// Arrange
		string operations = $$"""[ { "op": "setElement", "elementName": "Timer1", "elementUpdate": {{update}} } ]""";

		// Act
		ProcessBlockKeyCheckResult result = CheckOperations(operations);

		// Assert
		result.Error.Should().Contain("'elementUpdate.timer' is not a key of the 'elementUpdate' block",
			because: "elementUpdate does not declare the timer block");
		result.Error.Should().Contain("""{"op":"setTimer","elementName":...,"timer":{...}}""",
			because: "the refusal names the operation that changes a timer start's schedule");
	}

	[TestCase("""[ { "schedule": "day" } ]""", "'timer' is [{\"schedule\":\"day\"}], which the server cannot read: it takes ONE timer object")]
	[TestCase("\"day\"", "'timer' is \"day\", which the server cannot read: it takes ONE timer object")]
	[TestCase("""{ "schedule": "month", "weekday": "wed" }""", "'timer.weekday' is \"wed\", which the server cannot read: it takes ONE object")]
	[TestCase("""{ "schedule": "month", "weekday": [ { "position": "first", "day": "mon" } ] }""", "'timer.weekday' is [")]
	[TestCase("""{ "schedule": "week", "daysOfWeek": "mon" }""", "'timer.daysOfWeek' is \"mon\", which the server cannot read: it takes a LIST of day names")]
	[TestCase("""{ "schedule": "week", "daysOfWeek": [ "mon", 2 ] }""", "every entry of 'timer.daysOfWeek' is one day name as a string (\"sun\" ... \"sat\"); the server refuses any other entry as an unknown day name")]
	[TestCase("""{ "schedule": "minute", "every": 1.5 }""", "'timer.every' is 1.5, which the server cannot read: it takes a whole number")]
	[TestCase("""{ "schedule": "minute", "fromHour": "abc" }""", "'timer.fromHour' is \"abc\", which the server cannot read: it takes a whole number")]
	[TestCase("""{ "schedule": "minute", "every": "1.5" }""", "'timer.every' is \"1.5\", which the server cannot read: it takes a whole number")]
	[TestCase("""{ "schedule": "hour", "toHour": 1e10 }""", "'timer.toHour' is 1e10, which the server cannot read: it takes a whole number")]
	[TestCase("""{ "schedule": "year", "month": true }""", "'timer.month' is true, which the server cannot read: it takes a whole number")]
	[TestCase("""{ "schedule": "month", "dayOfMonth": 15.5 }""", "'timer.dayOfMonth' is 15.5: it takes a day number (1..31) or \"last\", and the server refuses anything else")]
	[TestCase("""{ "schedule": "month", "dayOfMonth": true }""", "'timer.dayOfMonth' is true: it takes a day number (1..31) or \"last\", and the server refuses anything else")]
	[TestCase("""{ "schedule": "day", "at": "08:00", "repeatOnMisfire": "yes" }""", "'timer.repeatOnMisfire' is \"yes\", which the server cannot read: it takes true or false")]
	[TestCase("""{ "schedule": "day", "at": "08:00", "repeatOnMisfire": "True" }""", "'timer.repeatOnMisfire' is \"True\", which the server cannot read: it takes true or false")]
	[TestCase("""{ "schedule": "day", "at": "08:00", "repeatOnMisfire": [ true ] }""", "'timer.repeatOnMisfire' is [true], which the server cannot read: it takes true or false")]
	[TestCase("""{ "schedule": "month", "weekday": { "position": [ "third" ], "day": "wed" } }""", "'timer.weekday.position' is [\"third\"], which the server cannot read: it takes ONE string, not a list")]
	[TestCase("""{ "schedule": "month", "weekday": { "position": "third", "day": { "name": "wed" } } }""", "'timer.weekday.day' is {\"name\":\"wed\"}, which the server cannot read: it takes ONE string, not an object")]
	[TestCase("""{ "schedule": "month", "dayOfMonth": [ 1, 15 ] }""", "'timer.dayOfMonth' is [1,15], which the server cannot read")]
	[TestCase("""{ "schedule": "day", "at": [ "08:00", "17:00" ] }""", "'timer.at' is [\"08:00\",\"17:00\"], which the server cannot read: it takes ONE string, not a list")]
	[TestCase("""{ "schedule": "cron", "cron": { "expression": "0 0 8 * * ?" } }""", "'timer.cron' is {\"expression\":\"0 0 8 * * ?\"}, which the server cannot read: it takes ONE string, not an object")]
	[TestCase("""{ "schedule": [ "day" ], "at": "08:00" }""", "'timer.schedule' is [\"day\"], which the server cannot read: it takes ONE string, not a list")]
	[TestCase("""{ "schedule": "day", "at": "08:00", "start": [ "2026-01-01" ] }""", "'timer.start' is [\"2026-01-01\"], which the server cannot read: it takes ONE string, not a list")]
	[TestCase("""{ "schedule": "day", "at": "08:00", "end": { "date": "2026-12-31" } }""", "'timer.end' is {\"date\":\"2026-12-31\"}, which the server cannot read: it takes ONE string, not an object")]
	[TestCase("""{ "schedule": "day", "at": "08:00", "timeZone": [ "UTC" ] }""", "'timer.timeZone' is [\"UTC\"], which the server cannot read: it takes ONE string, not a list")]
	[TestCase("""{ "schedule": "month", "workday": { "position": "first" } }""", "'timer.workday' is {\"position\":\"first\"}, which the server cannot read: it takes ONE string, not an object")]
	[Description("A timer block of a shape the server's serializer cannot read - not one object, a scalar or list weekday or a list or object inside it, a daysOfWeek that is not a list of strings, an every/fromHour/toHour/month that is fractional, out of range, boolean or a string that is not a number, a repeatOnMisfire that is not a boolean, a number or \"true\"/\"false\", a list or object in a string member (schedule, at, cron, start, end, timeZone, workday) - is refused before sending with its path, instead of failing the whole request on the server; a dayOfMonth scalar that is neither a whole number nor a string is refused too, by the server's own rule.")]
	public void Check_Should_RefuseATimerShapeTheServerCannotRead(string timerJson, string expected) {
		// Arrange
		string element = $$"""{ "name": "Timer1", "type": "timerStart", "timer": {{timerJson}} }""";

		// Act
		ProcessBlockKeyCheckResult result = CheckElements(element);

		// Assert
		result.Error.Should().StartWith("Nothing was sent", because: "the refusal is clio's own, before anything is posted");
		result.Error.Should().Contain(expected, because: "the refusal names the member, what was sent and the shape it takes");
	}

	[Test]
	[Description("The setTimer route refuses the same timer shapes: a timer that is not an object, and a wrong-shaped member inside it, each named with the operation.")]
	public void Check_Should_RefuseATimerShape_OnTheSetTimerOp() {
		// Arrange
		string operations = """
			[ { "op": "setTimer", "elementName": "Timer1", "timer": [ { "schedule": "day" } ] },
			  { "op": "setTimer", "elementName": "Timer2", "timer": { "schedule": "week", "daysOfWeek": "fri" } } ]
			""";

		// Act
		ProcessBlockKeyCheckResult result = CheckOperations(operations);

		// Assert
		result.Error.Should().Contain("operations[0] (setTimer 'Timer1'): 'timer' is [",
			because: "a list where the operation takes one timer object is refused with the operation named");
		result.Error.Should().Contain("operations[1] (setTimer 'Timer2'): 'timer.daysOfWeek' is \"fri\"",
			because: "a wrong-shaped member inside a setTimer timer is refused with its path");
	}

	[Test]
	[Description("The shapes the server reads pass the shape guard (DataContractJsonSerializer, measured on net472 and net8.0): a whole-number or string dayOfMonth, whole-number every/fromHour/toHour/month also as a quoted number (\"5\", \"5.0\", \"1e1\", 9.0), a repeatOnMisfire boolean, number or \"true\"/\"false\", a weekday object, a daysOfWeek list of strings, string schedule members, and null members.")]
	public void Check_Should_AcceptTheTimerShapesTheServerReads() {
		// Arrange
		string operations = """
			[ { "op": "setTimer", "elementName": "Timer1", "timer": { "schedule": "month", "dayOfMonth": 15, "every": 2 } },
			  { "op": "setTimer", "elementName": "Timer1", "timer": { "schedule": "month", "dayOfMonth": "last", "weekday": null } },
			  { "op": "setTimer", "elementName": "Timer1", "timer": { "schedule": "minute", "every": 5, "fromHour": 9, "toHour": 18 } },
			  { "op": "setTimer", "elementName": "Timer1", "timer": { "schedule": "minute", "every": "5", "fromHour": "9", "toHour": " 18 " } },
			  { "op": "setTimer", "elementName": "Timer1", "timer": { "schedule": "minute", "every": "5.0", "fromHour": 9.0, "toHour": "1e1" } },
			  { "op": "setTimer", "elementName": "Timer1", "timer": { "schedule": "day", "at": "08:00", "repeatOnMisfire": "false" } },
			  { "op": "setTimer", "elementName": "Timer1", "timer": { "schedule": "day", "at": "08:00", "repeatOnMisfire": 1 } },
			  { "op": "setTimer", "elementName": "Timer1", "timer": { "schedule": "year", "month": "3", "dayOfMonth": "1", "at": "08:00", "start": "2026-01-01", "end": null, "timeZone": "UTC" } },
			  { "op": "setTimer", "elementName": "Timer1", "timer": { "schedule": "cron", "cron": "0 0 8 * * ?" } },
			  { "op": "setTimer", "elementName": "Timer1", "timer": { "schedule": "year", "month": 3, "weekday": { "position": "first", "day": "mon" } } },
			  { "op": "setTimer", "elementName": "Timer1", "timer": { "schedule": "week", "daysOfWeek": [ "mon" ], "every": null } },
			  { "op": "setTimer", "elementName": "Timer1", "timer": null } ]
			""";

		// Act
		ProcessBlockKeyCheckResult result = CheckOperations(operations);

		// Assert
		result.Should().BeSameAs(ProcessBlockKeyCheckResult.Clean,
			because: "every member has a shape the server's serializer reads, and the schedule rules are the server's");
	}

	[Test]
	[Description("Every key set mirrors its server request contract in the bundled CrtProcessBuilder exactly - its keys plus the members clio sets from a tool argument - so a new server member is never refused here by a stale list and a key the server lacks is never accepted.")]
	public void KeySets_Should_EqualTheMembersOfTheBundledServerContracts() {
		// Arrange
		string archive = BundledProcessBuilderSource.ReadAsText();

		// Act / Assert
		ProcessBlockKeyCheck.All.Should().HaveCountGreaterThan(40, because: "anti-vacuity: the whole tree was walked");
		foreach (ProcessBlockKeyCheck.KeySet set in ProcessBlockKeyCheck.All) {
			List<string> members = [.. BundledProcessBuilderSource.DataMemberNames(archive, set.ContractType)];
			if (set.ContractType == "FilterDescriptor") {
				members.AddRange(BundledProcessBuilderSource.DataMemberNames(archive, "FilterGroupDescriptor"));
			}
			members.Should().NotBeEmpty(because: $"{set.ContractType} must exist in the bundled archive");
			set.Keys.Concat(set.ArgumentOwned.Keys).Should().BeEquivalentTo(members,
				because: $"{set.Label} mirrors {set.ContractType}");
			set.ArgumentOwned.Keys.Should().NotIntersectWith(set.Keys,
				because: $"a member clio sets from an argument is never also accepted in the {set.Label} payload");
			set.Pointers.Keys.Should().NotIntersectWith(members,
				because: $"a pointer on {set.Label} must never shadow a key the server accepts");
		}
	}

	[Test]
	[Description("The write confirmations clio sends from its own arguments are members of the bundled server's request contracts: both on a modify, only the signal-throw one on a new version, so neither is ever sent to a server that refuses it as undeclared.")]
	public void ConsentMembers_Should_BeDeclaredByTheBundledServerRequests() {
		// Arrange
		string archive = BundledProcessBuilderSource.ReadAsText();

		// Act
		IReadOnlyList<string> build = BundledProcessBuilderSource.DataMemberNames(archive, "BuildProcessRequest");
		IReadOnlyList<string> modify = BundledProcessBuilderSource.DataMemberNames(archive, "ModifyProcessRequest");
		IReadOnlyList<string> version =
			BundledProcessBuilderSource.DataMemberNames(archive, "ModifyProcessAsNewVersionRequest");

		// Assert
		build.Should().Contain(ProcessWriteConsent.SignalThrowMember,
			because: "create-business-process sends confirmSignalThrow");
		modify.Should().Contain([ProcessWriteConsent.SignalThrowMember, ProcessWriteConsent.RunningInstancesMember],
			because: "modify-business-process sends both confirmations");
		version.Should().Contain(ProcessWriteConsent.SignalThrowMember,
				because: "modify-process-as-new-version sends confirmSignalThrow")
			.And.NotContain(ProcessWriteConsent.RunningInstancesMember,
				because: "a new version never removes anything from the running one, so it has no running-instances flag");
	}

	[Test]
	[Description("Every tolerated read-back field is one describe-business-process really emits for that block and one the write contract lacks - so the tolerance cannot hide a misspelled write key.")]
	public void ReadBackFields_Should_BeDescribeOnlyMembers() {
		// Arrange
		string archive = BundledProcessBuilderSource.ReadAsText();

		// Act / Assert
		foreach (ProcessBlockKeyCheck.KeySet set in ProcessBlockKeyCheck.All.Where(set => set.ReadBack.Count > 0)) {
			set.DescribeType.Should().NotBeNull(because: $"{set.Label} tolerates read-back fields of a describe type");
			IReadOnlyList<string> described = BundledProcessBuilderSource.DataMemberNames(archive, set.DescribeType);
			set.ReadBack.Should().BeSubsetOf(described, because: $"{set.DescribeType} emits each tolerated field");
			set.ReadBack.Should().NotIntersectWith(set.Keys, because: "a write key is never treated as read-back");
		}
	}

	[TestCase("name")]
	[TestCase("signalName")]
	[TestCase("CustomSignal")]
	[TestCase("MESSAGE")]
	[TestCase("waitingRandomSignal")]
	[Description("A signal start whose 'signal' block names a custom signal is refused, before anything is sent, as a custom-signal start that is not buildable - with the package's own sentence, not as an unknown key the caller should rename")]
	public void Check_Should_RefuseACustomSignalStart_AsNotBuildable(string key) {
		// Arrange
		string element = $$"""{ "name": "Start1", "type": "signalStart", "signal": { "{{key}}": "UsrMySignal" } }""";

		// Act
		ProcessBlockKeyCheckResult result = CheckElements(element);

		// Assert
		result.Error.Should().StartWith("Nothing was sent",
			because: "the refusal is clio's, made before the request reaches the server");
		result.Error.Should().Contain($"'signal.{key}' names a custom signal, which asks for a custom-signal start",
			because: "the refusal says what the key asks for, in any letter case");
		result.Error.Should().Contain("are not buildable yet: tell the user they can add them in the classic process designer",
			because: "the agent tells the user instead of looking for another key");
		result.Error.Should().Contain("use a signalWait element with a 'signalWait' block ('name')",
			because: "the refusal names the buildable way to wait for a custom signal");
		result.Error.Should().NotContain("is not a key of",
			because: "an unknown-key refusal would send the caller looking for a key that does not exist");
	}

	[Test]
	[Description("setSignal on a signal start the same batch adds, with a custom signal name and no record, is refused as a custom-signal start")]
	public void Check_Should_RefuseACustomSignalInSetSignal_WhenTheBatchAddsTheSignalStart() {
		// Act
		ProcessBlockKeyCheckResult result = CheckOperations("""
			[ { "op": "addElement", "element": { "name": "Start1", "type": "signalStart" } },
			  { "op": "setSignal", "elementName": "start1", "signal": { "name": "UsrMySignal" } } ]
			""");

		// Assert
		result.Error.Should().Contain("'signal.name' names a custom signal",
			because: "setSignal configures that signal start's block, found by name in any letter case");
	}

	[TestCase("""{ "op": "addElement", "element": { "name": " Start1 ", "type": " SignalStart " } }""",
		"""{ "op": "setSignal", "elementName": "start1 ", "signal": { "name": "UsrS" } }""", true,
		TestName = "Check_Should_FindTheSetSignalTarget_ByTrimmedNameInAnyCase")]
	[TestCase("""{ "op": "addElement", "element": { "name": "Start1", "type": "signalStart" } }""",
		"""{ "op": "setSignal", "elementName": "Start1", "signal": { "entity": "Contact", "name": "UsrS" } }""", false,
		TestName = "Check_Should_RefuseANameInSetSignal_AsAnOrdinaryKey_WhenTheBlockNamesARecord")]
	[TestCase("""{ "op": "addElement", "element": { "name": "Start1", "type": "signalStart" } }""",
		"""{ "op": "setSignal", "elementName": "Start1", "signal": { "entity": " ", "name": "UsrS" } }""", true,
		TestName = "Check_Should_RefuseACustomSignalInSetSignal_WhenTheEntityIsBlank")]
	[TestCase("""{ "op": "removeElement", "elementName": "Start1" }""",
		"""{ "op": " setSignal ", "elementName": "", "signal": { "name": "UsrS" } }""", false,
		TestName = "Check_Should_RefuseANameInSetSignal_AsAnOrdinaryKey_WhenTheTargetIsBlank")]
	[Description("A setSignal's owner is read from the batch: names trimmed and in any case, a record block or a blank target gets the ordinary refusal, a blank entity counts as no record")]
	public void Check_Should_AnswerACustomSignalInSetSignal_ByItsBatchOwner(string first, string setSignal,
		bool notBuildable) {
		// Act
		ProcessBlockKeyCheckResult result = CheckOperations($"[ {first}, {setSignal} ]");

		// Assert
		result.Error.Should().NotBeNull(because: "a custom signal name is never a key of the 'signal' block");
		result.Error.Contains("names a custom signal").Should().Be(notBuildable,
			because: "only a signal start with no record asks for a custom-signal start");
	}

	[Test]
	[Description("A signal start the batch adds does not make a later setSignal on another, stored element a signal start")]
	public void Check_Should_LeaveASetSignalOnAnotherElement_ToTheServer_AfterASignalStartIsAdded() {
		// Act
		ProcessBlockKeyCheckResult result = CheckOperations("""
			[ { "op": "addElement", "element": { "name": "Start1", "type": "signalStart" } },
			  { "op": "setSignal", "elementName": "Start2", "signal": { "name": "UsrS" } } ]
			""");

		// Assert
		result.Error.Should().BeNull(because: "the owner of Start2's block is the stored process's, which only the server reads");
	}

	[Test]
	[Description("setSignal on a signal start an earlier removeElement of the batch removed gets the ordinary refusal")]
	public void Check_Should_RefuseACustomSignalInSetSignal_AsAnOrdinaryKey_WhenTheBatchRemovedTheTarget() {
		// Act
		ProcessBlockKeyCheckResult result = CheckOperations("""
			[ { "op": "addElement", "element": { "name": "Start1", "type": "signalStart" } },
			  { "op": "removeElement", "elementName": "Start1" },
			  { "op": "setSignal", "elementName": "Start1", "signal": { "name": "UsrMySignal" } } ]
			""");

		// Assert
		result.Error.Should().Contain("is not a key of",
			because: "the target is gone by then, so nothing asks for a custom-signal start");
		result.Error.Should().NotContain("names a custom signal",
			because: "the not-buildable sentence answers only a signal start");
	}

	[Test]
	[Description("setSignal placed before the addElement of its target leaves a custom signal name to the server, which reads the stored process")]
	public void Check_Should_LeaveACustomSignalInSetSignal_ToTheServer_WhenItsAddElementComesLater() {
		// Act
		ProcessBlockKeyCheckResult result = CheckOperations("""
			[ { "op": "setSignal", "elementName": "Start1", "signal": { "name": "UsrMySignal" } },
			  { "op": "addElement", "element": { "name": "Start1", "type": "signalStart" } } ]
			""");

		// Assert
		result.Error.Should().BeNull(because: "only earlier operations of the batch tell the target's type");
	}

	[Test]
	[Description("setSignal whose target the batch does not add leaves a custom signal name to the server, which reads the stored element's type")]
	public void Check_Should_LeaveACustomSignalInSetSignal_ToTheServer_WhenTheTargetIsStored() {
		// Act
		ProcessBlockKeyCheckResult result = CheckOperations(
			"""[ { "op": "setSignal", "elementName": "Start1", "signal": { "name": "UsrMySignal" } } ]""");

		// Assert
		result.Error.Should().BeNull(
			because: "clio cannot tell a stored signal start from a stored wait, and the server answers each its own way");
	}

	[Test]
	[Description("setSignal on a message start the same batch adds, with a message name, is refused and pointed at the messageStart block of that addElement: setSignal serves a signal start only")]
	public void Check_Should_PointSetSignalAtTheMessageStartBlock_WhenTheBatchAddsTheMessageStart() {
		// Arrange
		const string operations = """
			[ { "op": "addElement", "element": { "name": "Start2", "type": "messageStart", "messageStart": { "name": "UsrM" } } },
			  { "op": "setSignal", "elementName": "Start2", "signal": { "message": "UsrN" } } ]
			""";

		// Act
		ProcessBlockKeyCheckResult result = CheckOperations(operations);

		// Assert
		result.Error.Should().Contain("this batch adds the messageStart itself, so put its message name in that "
			+ "addElement's 'messageStart' block ('name')",
			because: "the message of a start this batch adds belongs in the element it adds");
	}

	[Test]
	[Description("setSignal whose target the batch does not add refuses a custom signal name beside a record, which the server refuses for every owner")]
	public void Check_Should_RefuseACustomSignalInSetSignal_WhenTheTargetIsStoredAndTheBlockNamesARecord() {
		// Act
		ProcessBlockKeyCheckResult result = CheckOperations("""
			[ { "op": "setSignal", "elementName": "StoredStart",
			    "signal": { "entity": "Contact", "on": "added", "name": "UsrSig" } } ]
			""");

		// Assert
		result.Error.Should().Contain("'signal.name' is not a key of",
			because: "a block that names a record asks for no custom-signal start, whatever the stored element is");
		result.Error.Should().NotContain("names a custom signal",
			because: "the not-buildable sentence answers only a signal start whose block names no record");
	}

	[TestCase("""{ "name": "Wait1", "type": "signalWait", "signal": { "name": "UsrS" } }""",
		"a signalWait element takes its signal name in its own 'signalWait' block ('name'), not in 'signal'",
		TestName = "Check_Should_PointASignalWaitAtItsOwnBlock")]
	[TestCase("""{ "name": "Throw1", "type": "SignalThrow", "signal": { "signalName": "UsrS" } }""",
		"a signalThrow element takes its signal name in its own 'signalThrow' block ('name'), not in 'signal'",
		TestName = "Check_Should_PointASignalThrowAtItsOwnBlock")]
	[TestCase("""{ "name": "Wait1", "type": "messageWait", "signal": { "message": "UsrM" } }""",
		"a messageWait element takes its message name in its own 'messageWait' block ('name'), not in 'signal'",
		TestName = "Check_Should_PointAMessageWaitAtItsOwnBlock")]
	[TestCase("""{ "name": "Start2", "type": "messageStart", "signal": { "name": "UsrM" } }""",
		"a messageStart element takes its message name in its own 'messageStart' block ('name'), not in 'signal'",
		TestName = "Check_Should_PointAMessageStartAtItsOwnBlock")]
	[TestCase("""{ "name": "Start1", "type": "signalStart", "signal": { "entity": "Contact", "name": "UsrS" } }""",
		"Accepted",
		TestName = "Check_Should_RefuseANameAsAnOrdinaryKey_WhenTheSignalStartNamesARecord")]
	[Description("A custom signal name in the 'signal' block of anything but a record-less signal start is an ordinary unknown key, and a wait, a throw or a message start is pointed at its own block")]
	public void Check_Should_RefuseACustomSignalName_AsAnOrdinaryKey_OutsideARecordlessSignalStart(string element,
		string expected) {
		// Act
		ProcessBlockKeyCheckResult result = CheckElements(element);

		// Assert
		result.Error.Should().Contain("is not a key of",
			because: "only a signal start with no record asks for a custom-signal start");
		result.Error.Should().Contain(expected, because: "the refusal says where the name belongs");
		result.Error.Should().NotContain("names a custom signal",
			because: "the not-buildable sentence would tell the user to use the classic designer for a buildable element");
	}

	[Test]
	[Description("setSignal on a wait the same batch adds is told to put the name in that addElement's own block")]
	public void Check_Should_PointSetSignalOnAWaitTheBatchAdds_AtItsAddElement() {
		// Act
		ProcessBlockKeyCheckResult result = CheckOperations("""
			[ { "op": "addElement", "element": { "name": "Wait1", "type": "signalWait", "signalWait": { "name": "UsrS" } } },
			  { "op": "setSignal", "elementName": "Wait1", "signal": { "name": "UsrS" } } ]
			""");

		// Assert
		result.Error.Should().Contain("'setSignal' reconfigures a signalStart only: this batch adds the signalWait "
			+ "itself, so put its signal name in that addElement's 'signalWait' block ('name')",
			because: "the wait this batch adds takes its name in its own block");
		result.Error.Should().NotContain("names a custom signal",
			because: "the target is a wait, not a signal start");
	}

	[Test]
	[Description("A signal block with several custom-signal keys gets the custom-signal sentence once, not once per key")]
	public void Check_Should_RefuseACustomSignalStartOnce_WhenSeveralKeysNameIt() {
		// Act
		ProcessBlockKeyCheckResult result = CheckElements(
			"""{ "name": "Start1", "type": "signalStart", "signal": { "name": "UsrX", "signalName": "UsrX" } }""");

		// Assert
		result.Error.Split("names a custom signal").Length.Should().Be(2,
			because: "a second key asks the same question, and the sentence is long");
	}

	[Test]
	[Description("A record signal's own keys are still accepted beside the custom-signal check")]
	public void Check_Should_AcceptARecordSignalStart() {
		// Act
		ProcessBlockKeyCheckResult result = CheckElements(
			"""{ "name": "Start1", "type": "signalStart", "signal": { "entity": "Contact", "on": "added" } }""");

		// Assert
		result.Error.Should().BeNull(because: "entity and on are the record signal's keys");
	}
}
