using System;
using System.Collections.Generic;
using Clio.Command;
using Clio.Command.RuntimeVerification;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.RuntimeVerification;

/// <summary>A failed list-pages lookup falls back to a form page with a warning, never a thrown error.</summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class PageSmokeModeResolverTests {

	[Test]
	[Description("When the list-pages lookup fails, the page is opened as a form page and the warning says the mode could not be read and why.")]
	public void DecideWith_Should_Open_As_A_Form_And_Warn_When_The_Lookup_Fails() {
		// Arrange
		Func<string, IReadOnlyList<PageListItem>> failing = _ => throw new PageSmokeModeLookupException("the query failed");

		// Act
		PageSmokeModeDecision decision = PageSmokeModeResolver.DecideWith("ConfActivityLog_ListPage", failing);

		// Assert
		decision.Mode.Should().Be(PageSmokeModes.Form, because: "the mode is unknown, so the existing form path is kept");
		decision.Warning.Should().Be(
			"Could not read page 'ConfActivityLog_ListPage' to tell its mode (the query failed); it is opened as a form page.",
			because: "the caller must be told the mode was a fallback and why");
	}
}
