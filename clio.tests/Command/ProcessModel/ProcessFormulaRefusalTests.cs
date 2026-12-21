using Clio.Command.ProcessModel;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.ProcessModel;

/// <summary>
/// The remedy clio adds after the platform refuses a process formula for a name its engine does not know (APD-21134).
/// The two messages are the ones the D&amp;M rehearsal got from the site on 20 Dec 2026.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "ProcessModel")]
public sealed class ProcessFormulaRefusalTests {

	internal const string TimeZoneRefusal =
		"Process validation failed: ChicagoTodayParameter [Error while executing expression "
		+ "\"TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow, \"Central Standard Time\").Date\": "
		+ "Formula value error: Parameter \"TimeZoneInfo\" not found]";

	internal const string DayOfWeekRefusal =
		"Process validation failed: ComputeReminderThreshold.Body [Error while executing expression "
		+ "\"DateTime.UtcNow.AddHours(ChicagoOffsetParameter).DayOfWeek == DayOfWeek.Monday ? -3 : -1\": "
		+ "Formula value error: Parameter \"DayOfWeek\" not found]";

	[Test]
	[Description("DayOfWeek.Monday refused: the remedy gives the two comparisons that work in the engine")]
	public void WithRemedy_ShouldGiveTheWorkingComparisons_WhenDayOfWeekIsUnknown() {
		// Act
		string message = ProcessFormulaRefusal.WithRemedy(DayOfWeekRefusal);

		// Assert
		message.Should().StartWith(DayOfWeekRefusal,
			because: "the platform's own verdict leads, and clio only adds to it");
		message.Should().Contain("d.DayOfWeek.ToString() == \"Monday\"",
			because: "comparing by name works without the enum type");
		message.Should().Contain("((int)d.DayOfWeek) == 1",
			because: "the number form works only with the outer parentheses, so the remedy writes them");
		message.Should().EndWith(ProcessFormulaRefusal.UsableNamesSentence,
			because: "the caller needs the names a formula can use, not only what it cannot");
	}

	[Test]
	[Description("TimeZoneInfo refused: the remedy says a formula cannot convert time zones and a script task can")]
	public void WithRemedy_ShouldPointToAScriptTask_WhenTimeZoneInfoIsUnknown() {
		// Act
		string message = ProcessFormulaRefusal.WithRemedy(TimeZoneRefusal);

		// Assert
		message.Should().Contain("cannot convert between time zones",
			because: "no formula form reaches a time zone, so the caller must not keep trying formulas");
		message.Should().Contain("script task",
			because: "a script task is compiled C# and can use TimeZoneInfo");
		message.Should().Contain(ProcessFormulaRefusal.UsableNamesSentence);
	}

	[TestCase("StringComparison", "if it is a process parameter, write [#StringComparison#]. If it means the .NET type StringComparison, the formula engine does not load it.")]
	[TestCase("Version", "if it is a process parameter, write [#Version#]. If it means the .NET type Version")]
	[TestCase("Regex", "if it is a process parameter, write [#Regex#].")]
	[TestCase("AmountParameter", "if it is a process parameter, write [#AmountParameter#]")]
	[Description("Any other unknown name may be a parameter written bare, so it always gets the [#X#] hint; a name that is also a .NET type gets one more sentence")]
	public void WithRemedy_ShouldDescribeOtherUnknownNames(string name, string expected) {
		// Arrange
		string refusal = $"Process validation failed: P [Error while executing expression \"x\": Formula value error: "
			+ $"Parameter \"{name}\" not found]";

		// Act
		string message = ProcessFormulaRefusal.WithRemedy(refusal);

		// Assert
		message.Should().Contain(expected);
	}

	[Test]
	[Description("A name the platform reports for two parameters gets one remedy, and the usable names follow once")]
	public void WithRemedy_ShouldDescribeEachNameOnce() {
		// Act
		string message = ProcessFormulaRefusal.WithRemedy(DayOfWeekRefusal + " " + DayOfWeekRefusal);

		// Assert
		message.Split(ProcessFormulaRefusal.DayOfWeekRemedy).Length.Should().Be(2,
			because: "repeating the same remedy adds nothing for the caller");
		message.Split(ProcessFormulaRefusal.UsableNamesSentence).Length.Should().Be(2);
	}

	[TestCase("Process validation failed: Sum [Error while executing expression \"1.5m\": Formula value error: Cannot convert type \"Decimal\" to \"Int32\"]")]
	[TestCase("Element 'Start1' has no outgoing flow")]
	[TestCase("")]
	[Description("A refusal that is not about an unknown name comes back unchanged")]
	public void WithRemedy_ShouldLeaveOtherRefusalsUnchanged(string refusal) {
		// Act
		string message = ProcessFormulaRefusal.WithRemedy(refusal);

		// Assert
		message.Should().Be(refusal);
	}
}
