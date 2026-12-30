using Clio.Command.ProcessModel;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.ProcessModel;

/// <summary>
/// Covers what <see cref="BlockExpectationJson"/> reads from a caller's payload about the elements the payload adds.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "ProcessModel")]
public class BlockExpectationJsonTests {

	[TestCase("""{"elements":[{"type":"startEvent"},{"type":"userTask"}]}""", true,
		TestName = "BringsElementOfType_ShouldBeTrue_WhenDescriptorHasTheElement")]
	[TestCase("""[{"op":"removeElement","elementName":"A"},{"op":"addElement","element":{"type":"USERTASK"}}]""", true,
		TestName = "BringsElementOfType_ShouldBeTrue_WhenOperationAddsTheElementInAnotherCase")]
	[TestCase("""{"elements":[{"type":"scriptTask","name":"userTask"}],"flows":[{"type":"userTask"}]}""", false,
		TestName = "BringsElementOfType_ShouldBeFalse_WhenOnlyOtherFieldsHaveTheWord")]
	[TestCase("""[{"op":"setElement","elementName":"userTask","elementUpdate":{"type":"userTask"}}]""", false,
		TestName = "BringsElementOfType_ShouldBeFalse_WhenOperationNamesAnExistingElement")]
	[TestCase("""{"elements":[null,1,{"type":5},{}]}""", false,
		TestName = "BringsElementOfType_ShouldBeFalse_WhenEntriesAreMalformed")]
	[TestCase("""[null,"userTask",{"element":"userTask"}]""", false,
		TestName = "BringsElementOfType_ShouldBeFalse_WhenOperationsAreMalformed")]
	[TestCase("""{"elements":"userTask"}""", false, TestName = "BringsElementOfType_ShouldBeFalse_WhenElementsIsNotAnArray")]
	[TestCase("not json", false, TestName = "BringsElementOfType_ShouldBeFalse_WhenPayloadIsNotJson")]
	[TestCase("", false, TestName = "BringsElementOfType_ShouldBeFalse_WhenPayloadIsEmpty")]
	[Description("Only an element that the payload itself adds counts, by its type and without regard to case; a payload that cannot be read adds nothing and does not throw.")]
	public void BringsElementOfType_ShouldFindOnlyAddedElements(string payload, bool expected) {
		// Act
		bool brings = BlockExpectationJson.BringsElementOfType(payload, "userTask");

		// Assert
		brings.Should().Be(expected,
			because: "the answer decides whether the caller is told about the compile of a user task");
	}
}
