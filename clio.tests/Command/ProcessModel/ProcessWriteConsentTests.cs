using Clio.Command.ProcessModel;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.ProcessModel;

[TestFixture]
[Property("Module", "ProcessModel")]
[Category("Unit")]
public sealed class ProcessWriteConsentTests {

	[TestCase("signal-throw-confirmation-required", null, true)]
	[TestCase("running-instances-confirmation-required", "", true)]
	[TestCase("name-taken", null, false)]
	[TestCase("deactivation-confirmation-required", null, false)]
	[TestCase("signal-throw-confirmation-required", "5c58c4c4-134b-4744-9c67-96d9c69c9d55", false)]
	[TestCase("internal-error", null, false)]
	[TestCase("write-failed", null, false)]
	[TestCase("case-exists", null, false)]
	[TestCase("settings-conflict", null, false)]
	[TestCase("filter-required", null, false)]
	[TestCase("filter-overlap", null, false)]
	[TestCase("unfiltered-case-exists", null, false)]
	[TestCase("version-number-taken", null, false)]
	[TestCase("Signal-Throw-Confirmation-Required", null, false)]
	[TestCase(null, null, false)]
	[Description("A refusal proves nothing was written only for the two process confirmation codes, which the package gives before the save, and only when the answer names no saved schema; the codes of its other write families prove nothing here")]
	public void IsRefusedBeforeWrite_ShouldHoldOnlyForAPreWriteCodeWithNoSavedSchema(string errorCode,
		string savedSchemaUId, bool expected) {
		// Act
		bool refusedBeforeWrite = ProcessWriteConsent.IsRefusedBeforeWrite(errorCode, savedSchemaUId);

		// Assert
		refusedBeforeWrite.Should().Be(expected,
			because: "codes raised after a save, codes of other write families, other spellings and answers that "
				+ "name a saved schema prove nothing");
	}

	[TestCase("{\"elements\":[{\"name\":\"T\",\"type\":\"signalThrow\"}]}", true)]
	[TestCase("{\"elements\":[{\"name\":\"T\",\"type\":\"SignalThrow\"}]}", true)]
	[TestCase("{\"elements\":[{\"name\":\"T\",\"type\":\" signalThrow \"}]}", true)]
	[TestCase("{\"elements\":[{\"name\":\"W\",\"type\":\"signalWait\"}]}", false)]
	[TestCase("{\"elements\":[]}", false)]
	[TestCase("not json", false)]
	[TestCase("", false)]
	[Description("A create descriptor adds a signal throw only when an element's type is signalThrow, in any letter case; an unreadable descriptor answers false")]
	public void AddsSignalThrow_ShouldFindASignalThrowElement(string descriptor, bool expected) {
		// Act
		bool adds = ProcessWriteConsent.AddsSignalThrow(descriptor);

		// Assert
		adds.Should().Be(expected, because: "only a signalThrow element makes the write ask for the user's yes");
	}
}
