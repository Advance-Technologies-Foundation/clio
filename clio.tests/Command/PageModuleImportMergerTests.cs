using System;
using Clio.Command;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>
/// How an append merge carries the fragment's module imports (<c>SCHEMA_DEPS</c> and <c>SCHEMA_ARGS</c>)
/// into the page.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class PageModuleImportMergerTests {

	private const string SdkDeps = "[\"@creatio-devkit/common\"]";

	private const string NewHandler =
		"[{ request: \"usr.New\", handler: async (request, next) => next?.handle(request) }]";

	private static string Body(string deps, string argsSection, string handlers = "[]") =>
		"define(\"Test\", /**SCHEMA_DEPS*/" + deps + "/**SCHEMA_DEPS*/, function" + argsSection + " { return { " +
		"viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, " +
		"viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, " +
		"modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, " +
		"handlers: /**SCHEMA_HANDLERS*/" + handlers + "/**SCHEMA_HANDLERS*/, " +
		"converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, " +
		"validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	private static string Args(string args) => "/**SCHEMA_ARGS*/" + args + "/**SCHEMA_ARGS*/";

	private static string Fragment(string deps, string args) =>
		Body(deps, Args(args), NewHandler);

	private static (string Deps, string Args) MergeImports(string currentDeps, string currentArgs,
		string incomingDeps, string incomingArgs) =>
		ReadImports(PageBodyMerger.Merge(
			Body(currentDeps, Args(currentArgs)), Fragment(incomingDeps, incomingArgs)));

	private static (string Deps, string Args) ReadImports(string body) {
		PageSchemaSectionReader.TryRead(body, out string deps, "SCHEMA_DEPS")
			.Should().BeTrue(because: "the merge must keep the SCHEMA_DEPS marker pair");
		PageSchemaSectionReader.TryRead(body, out string args, "SCHEMA_ARGS")
			.Should().BeTrue(because: "the merge must keep the SCHEMA_ARGS marker pair");
		return (deps, args);
	}

	[Test]
	[Description("A page without imports gets the module and the argument the appended handlers call")]
	public void Merge_ShouldAddTheImport_WhenThePageHasNone() {
		// Act
		(string deps, string args) = MergeImports("[]", "()", SdkDeps, "(sdk)");

		// Assert
		deps.Should().Be(SdkDeps, because: "the appended handler needs the module its alias comes from");
		args.Should().Be("(sdk)", because: "without the argument the appended handler throws a ReferenceError");
	}

	[TestCase("[\"A\"]", "(a)", "[\"B\"]", "(b)", "[\"A\", \"B\"]", "(a, b)",
		TestName = "Merge_ShouldAppendTheImport_WhenThePageHasAnother")]
	[TestCase("[\"A\"]", "(a)", "[\"B\", \"A\"]", "(b, a)", "[\"A\", \"B\"]", "(a, b)",
		TestName = "Merge_ShouldKeepASharedImportOnce_WhenTheFragmentListsItInAnotherOrder")]
	[TestCase("[\"A\", \"css!X\"]", "(a)", "[\"B\"]", "(b)", "[\"A\", \"B\", \"css!X\"]", "(a, b)",
		TestName = "Merge_ShouldPlaceTheImportBeforeModulesWithoutAnArgument")]
	[TestCase("[\"A\"]", "(a)", "[\"css!X\"]", "()", "[\"A\", \"css!X\"]", "(a)",
		TestName = "Merge_ShouldAddAModuleWithoutAnArgumentAtTheEnd")]
	[TestCase("[\"css!X\", \"B\"]", "()", "[\"B\"]", "(b)", "[\"B\", \"css!X\"]", "(b)",
		TestName = "Merge_ShouldBindAnArgument_WhenThePageLoadsTheModuleWithoutOne")]
	[TestCase("[]", "()", "['A', /* second */ 'B']", "(a, b)", "[\"A\", \"B\"]", "(a, b)",
		TestName = "Merge_ShouldReadSingleQuotesAndComments")]
	[Description("The merged dependency list is a union in which every argument still matches its own module")]
	public void Merge_ShouldKeepArgumentsAlignedWithModules(string currentDeps, string currentArgs,
		string incomingDeps, string incomingArgs, string expectedDeps, string expectedArgs) {
		// Act
		(string deps, string args) = MergeImports(currentDeps, currentArgs, incomingDeps, incomingArgs);

		// Assert
		deps.Should().Be(expectedDeps, because: "define() passes modules to arguments by position");
		args.Should().Be(expectedArgs, because: "each argument must stay at the position of its module");
	}

	[TestCase("[]", "()", TestName = "Merge_ShouldLeaveImportsUnchanged_WhenTheFragmentHasNone")]
	[TestCase("['A']", "(a)", TestName = "Merge_ShouldLeaveImportsUnchanged_WhenThePageHasTheSameImport")]
	[TestCase("['A']", "()", TestName = "Merge_ShouldLeaveImportsUnchanged_WhenTheFragmentNeedsNoArgument")]
	[Description("A fragment that brings no new import leaves the page's deps and args text as it is")]
	public void Merge_ShouldLeaveImportsUnchanged(string incomingDeps, string incomingArgs) {
		// Arrange
		const string currentDeps = "[ 'A',  /* kept */ 'css!X' ]";

		// Act
		(string deps, string args) = MergeImports(currentDeps, "( a )", incomingDeps, incomingArgs);

		// Assert
		deps.Should().Be(currentDeps, because: "nothing is added, so the page's own text must survive");
		args.Should().Be("( a )", because: "nothing is added, so the page's own text must survive");
	}

	[Test]
	[Description("A fragment without the deps and args marker pairs keeps the page's imports")]
	public void Merge_ShouldLeaveImportsUnchanged_WhenTheFragmentHasNoImportMarkers() {
		// Arrange
		const string fragment =
			"handlers: /**SCHEMA_HANDLERS*/[{ request: \"usr.New\", handler: () => {} }]/**SCHEMA_HANDLERS*/";

		// Act
		(string deps, string args) = ReadImports(PageBodyMerger.Merge(Body(SdkDeps, Args("(sdk)")), fragment));

		// Assert
		deps.Should().Be(SdkDeps, because: "a section-only fragment does not speak about imports");
		args.Should().Be("(sdk)", because: "a section-only fragment does not speak about imports");
	}

	[Test]
	[Description("A page whose parentheses stand outside the SCHEMA_ARGS pair keeps that form")]
	public void Merge_ShouldKeepParenthesesOutsideTheMarkers_WhenThePageStoresThemThere() {
		// Act
		string merged = PageBodyMerger.Merge(Body("[]", "(" + Args("") + ")"), Fragment(SdkDeps, "(sdk)"));

		// Assert
		merged.Should().Contain("function(/**SCHEMA_ARGS*/sdk/**SCHEMA_ARGS*/)",
			because: "a second pair of parentheses inside the markers would be a syntax error");
	}

	[TestCase("[\"A\"]", "(a)", "[\"A\"]", "(other)", "*'A'*'a'*'other'*",
		TestName = "Merge_ShouldRefuse_WhenOneModuleHasTwoAliases")]
	[TestCase("[\"A\"]", "(a)", "[\"B\"]", "(a)", "*'a'*'A'*'B'*",
		TestName = "Merge_ShouldRefuse_WhenOneAliasNamesTwoModules")]
	[TestCase("[]", "()", "[]", "(sdk)", "*fragment*more arguments*",
		TestName = "Merge_ShouldRefuse_WhenTheFragmentHasMoreArgumentsThanModules")]
	[TestCase("[]", "(sdk)", "[\"B\"]", "(b)", "*stored body*more arguments*",
		TestName = "Merge_ShouldRefuse_WhenThePageHasMoreArgumentsThanModules")]
	[TestCase("[]", "()", "[moduleName]", "(a)", "*fragment*SCHEMA_DEPS*",
		TestName = "Merge_ShouldRefuse_WhenADependencyIsNotAString")]
	[TestCase("[]", "()", "[\"A\"", "(a)", "*fragment*SCHEMA_DEPS*",
		TestName = "Merge_ShouldRefuse_WhenDependenciesAreNotAnArray")]
	[TestCase("[]", "()", "[\"A\"]", "({ a })", "*fragment*SCHEMA_ARGS*",
		TestName = "Merge_ShouldRefuse_WhenAnArgumentIsNotAName")]
	[TestCase("[]", "()", "[\"A\"]", "(a", "*fragment*SCHEMA_ARGS*",
		TestName = "Merge_ShouldRefuse_WhenArgumentsCannotBeParsed")]
	[Description("Imports that contradict the page or cannot be read fail the merge with the reason instead of being dropped")]
	public void Merge_ShouldRefuseImportsItCannotMerge(string currentDeps, string currentArgs,
		string incomingDeps, string incomingArgs, string expectedMessage) {
		// Act
		Action act = () => MergeImports(currentDeps, currentArgs, incomingDeps, incomingArgs);

		// Assert
		act.Should().Throw<InvalidOperationException>(
				because: "saving would leave a handler with a missing or wrong module")
			.WithMessage(expectedMessage, because: "the caller needs to know which import to correct");
	}

	[Test]
	[Description("A stored body without the SCHEMA_DEPS pair refuses a fragment that brings an import")]
	public void Merge_ShouldRefuse_WhenThePageHasNoDependencyMarkers() {
		// Arrange
		string current = Body("[]", Args("()")).Replace("/**SCHEMA_DEPS*/", string.Empty);

		// Act
		Action act = () => PageBodyMerger.Merge(current, Fragment(SdkDeps, "(sdk)"));

		// Assert
		act.Should().Throw<PageModuleImportException>(
				because: "the import has no place to go, and this type keeps the general marker hint out of the error")
			.WithMessage("*SCHEMA_DEPS*replace*", because: "the caller must switch to replace mode");
	}

	[Test]
	[Description("A module without an argument is added to a stored body that has no SCHEMA_ARGS pair")]
	public void Merge_ShouldAddAModuleWithoutAnArgument_WhenThePageHasNoArgumentMarkers() {
		// Arrange
		string current = Body("[]", Args("()")).Replace("/**SCHEMA_ARGS*/", string.Empty);

		// Act
		string merged = PageBodyMerger.Merge(current, Fragment(SdkDeps, "()"));

		// Assert
		merged.Should().Contain($"/**SCHEMA_DEPS*/{SdkDeps}/**SCHEMA_DEPS*/",
			because: "the page only has to load the module, so no argument has to be written");
	}

	[Test]
	[Description("A stored body without the SCHEMA_ARGS pair refuses a fragment whose import has an argument")]
	public void Merge_ShouldRefuse_WhenThePageHasNoArgumentMarkers() {
		// Arrange
		string current = Body("[]", Args("()")).Replace("/**SCHEMA_ARGS*/", string.Empty);

		// Act
		Action act = () => PageBodyMerger.Merge(current, Fragment(SdkDeps, "(sdk)"));

		// Assert
		act.Should().Throw<PageModuleImportException>(because: "the handler's argument has no place to go")
			.WithMessage("*SCHEMA_ARGS*replace*", because: "the caller must switch to replace mode");
	}

	[TestCase("(/**SCHEMA_ARGS*/sdk)", TestName = "Merge_ShouldRefuse_WhenTheFragmentArgumentHasOnlyTheOpeningMarker")]
	[TestCase("(sdk/**SCHEMA_ARGS*/)", TestName = "Merge_ShouldRefuse_WhenTheFragmentArgumentHasOnlyTheClosingMarker")]
	[Description("A fragment with only one SCHEMA_ARGS marker is refused instead of losing the argument")]
	public void Merge_ShouldRefuse_WhenTheFragmentArgumentMarkerHasNoPair(string argsSection) {
		// Act
		Action act = () => PageBodyMerger.Merge(Body("[]", Args("()")), Body(SdkDeps, argsSection, NewHandler));

		// Assert
		act.Should().Throw<PageModuleImportException>(
				because: "the page would load the module while its handler calls an undeclared argument")
			.WithMessage("*fragment*incomplete SCHEMA_ARGS*", because: "the caller needs to know which marker to correct");
	}

	[TestCase("function(sdk)")]
	[TestCase("function(/* a ) in a comment */ sdk)")]
	[TestCase("/* (note) */ function(sdk)")]
	[TestCase("(sdk) =>")]
	[Description("An argument the fragment declares without any SCHEMA_ARGS marker still reaches the page")]
	public void Merge_ShouldAddTheArgument_WhenTheFragmentDeclaresItWithoutMarkers(string factory) {
		// Arrange
		string fragment = Body(SdkDeps, "(sdk)", NewHandler).Replace("function(sdk)", factory);

		// Act
		(string deps, string args) = ReadImports(PageBodyMerger.Merge(Body("[]", Args("()")), fragment));

		// Assert
		deps.Should().Be(SdkDeps, because: "the appended handler needs the module");
		args.Should().Be("(sdk)", because: "the appended handler calls the argument the fragment's define() declares");
	}

	[TestCase("pageFactory); function pageFactory(sdk) {", "}; }",
		TestName = "Merge_ShouldRefuse_WhenTheFragmentPassesANamedFactory")]
	[TestCase("function(sdk {", "}; });",
		TestName = "Merge_ShouldRefuse_WhenTheFragmentFactoryCannotBeParsed")]
	[Description("A fragment whose define() arguments cannot be read without SCHEMA_ARGS markers is refused instead of losing them")]
	public void Merge_ShouldRefuse_WhenTheFragmentFactoryArgumentsCannotBeRead(string factoryStart, string ending) {
		// Arrange
		string fragment = Body(SdkDeps, "(sdk)", NewHandler)
			.Replace("function(sdk) {", factoryStart)
			.Replace("}; });", ending);

		// Act
		Action act = () => PageBodyMerger.Merge(Body("[]", Args("()")), fragment);

		// Assert
		act.Should().Throw<PageModuleImportException>(
				because: "the page would load the module while its handler calls an undeclared argument")
			.WithMessage("*fragment*cannot read*SCHEMA_ARGS*", because: "the caller needs to know how to declare the arguments");
	}

	[Test]
	[Description("An import alias that the stored factory already declares is refused instead of saving a page that does not parse")]
	public void Merge_ShouldRefuse_WhenTheImportAliasIsAlreadyDeclaredInThePageFactory() {
		// Arrange
		string page = Body("[]", Args("()")).Replace(" { return { ", " { const sdk = 1; return { ");

		// Act
		Action act = () => PageBodyMerger.Merge(page, Fragment(SdkDeps, "(sdk)"));

		// Assert
		act.Should().Throw<PageModuleImportException>(because: "the merged factory would declare sdk twice")
			.WithMessage("*sdk*already been declared*alias*", because: "the caller needs the conflicting name to pick another alias");
	}

	[Test]
	[Description("A fragment with only one SCHEMA_DEPS marker is refused instead of losing the module")]
	public void Merge_ShouldRefuse_WhenTheFragmentDependencyMarkerHasNoPair() {
		// Arrange
		string fragment = Body(SdkDeps, "()", NewHandler).Replace(SdkDeps + "/**SCHEMA_DEPS*/", SdkDeps);

		// Act
		Action act = () => PageBodyMerger.Merge(Body("[]", Args("()")), fragment);

		// Assert
		act.Should().Throw<PageModuleImportException>(because: "the module would not reach the page")
			.WithMessage("*fragment*incomplete SCHEMA_DEPS*", because: "the caller needs to know which marker to correct");
	}

	[Test]
	[Description("A fragment that declares no argument may leave the SCHEMA_ARGS pair out")]
	public void Merge_ShouldAddAModuleWithoutAnArgument_WhenTheFragmentHasNoArgumentMarkers() {
		// Act
		(string deps, string args) = ReadImports(
			PageBodyMerger.Merge(Body("[]", Args("()")), Body(SdkDeps, "( /* none */ )", NewHandler)));

		// Assert
		deps.Should().Be(SdkDeps, because: "the page only has to load the module");
		args.Should().Be("()", because: "the fragment declares no argument, so nothing is lost");
	}

	[Test]
	[Description("A stored body with only one SCHEMA_ARGS marker refuses a fragment whose import has an argument")]
	public void Merge_ShouldRefuse_WhenThePageArgumentMarkerHasNoPair() {
		// Act
		Action act = () => PageBodyMerger.Merge(Body("[]", "(/**SCHEMA_ARGS*/)"), Fragment(SdkDeps, "(sdk)"));

		// Assert
		act.Should().Throw<PageModuleImportException>(because: "the handler's argument has no place to go")
			.WithMessage("*SCHEMA_ARGS*replace*", because: "the caller must switch to replace mode");
	}
}
