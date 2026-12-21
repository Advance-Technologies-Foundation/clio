using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Command.RuntimeVerification;
using Clio.Common;
using Clio.Common.BrowserSession;
using FluentAssertions;
using ModelContextProtocol.Server;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>ENG-103032: page-smoke's argument contract, its mapping to the runner, and its curated contract.</summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class PageSmokeToolTests {

	private const string RecordId = "8D6A5C4E-0F1B-4D6F-9D0A-2B9C1E7F3A10";

	// The retry rule d-krestov asked for on #1812, word for word in both the description and the contract.
	private const string SuccessFalseClause = "success=false: the page did not open, or the click was not made "
		+ "(click.outcome says which); with click.outcome=unknown the button may have been pressed, so read "
		+ "click.created before retrying";

	private const string BrowserExecutable = "/opt/chrome";

	private static IPageSmokeBrowserResolver ReadyBrowser() {
		IPageSmokeBrowserResolver browser = Substitute.For<IPageSmokeBrowserResolver>();
		browser.ResolveAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
			.Returns(new PageSmokeBrowserResolution(BrowserExecutable, null, null, null));
		return browser;
	}

	// The mode resolver of an environment whose pages are all form pages, for calls that do not name a mode. A plain fake,
	// not a substitute: NSubstitute cannot configure one substitute inside another's Returns().
	private static IPageSmokeModeResolver FormPages() => new AllFormPages();

	private sealed class AllFormPages : IPageSmokeModeResolver {
		public PageSmokeModeDecision Resolve(string page) => new(PageSmokeModes.Form, null);
	}

	private static PageSmokeArgs Args(string page = "UsrOrders_FormPage", string recordId = null, int? timeout = null,
		string click = null, int? clickWait = null, string[] watch = null,
		Dictionary<string, JsonElement> extension = null, string mode = null) => new() {
		EnvironmentName = "dev",
		Page = page,
		RecordId = recordId,
		Timeout = timeout,
		Click = click,
		ClickWait = clickWait,
		Watch = watch,
		ExtensionData = extension,
		Mode = mode
	};

	[TestCase("bad page", null, null, null, null, null, "page must be a Freedom UI page schema name")]
	[TestCase("UsrOrders_FormPage", "not-a-guid", null, null, null, null, "record-id must be a GUID")]
	[TestCase("UsrOrders_FormPage", null, 2, null, null, null, "timeout must be between 5 and 45")]
	[TestCase("UsrOrders_FormPage", null, 46, null, null, null, "timeout must be between 5 and 45")]
	[TestCase("UsrOrders_FormPage", null, null, "  ", null, null, "click must be a button caption")]
	[TestCase("UsrOrders_FormPage", null, null, null, 5, null, "click-wait applies only with click")]
	[TestCase("UsrOrders_FormPage", null, null, "Save", 21, null, "click-wait must be between 1 and 20")]
	[TestCase("UsrOrders_FormPage", null, null, null, null, "UsrOrders", "watch applies only with click")]
	[TestCase("UsrOrders_FormPage", null, null, "Save", null, "Usr Orders", "watch takes 1-5 entity schema names")]
	[Description("Arguments outside the contract are refused with a message naming the rule.")]
	public void Validate_Should_Refuse_Arguments_Outside_The_Contract(string page, string recordId, int? timeout,
		string click, int? clickWait, string watch, string expected) {
		// Arrange
		PageSmokeArgs args = Args(page, recordId, timeout, click, clickWait, watch is null ? null : [watch]);

		// Act
		string error = PageSmokeTool.Validate(args);

		// Assert
		error.Should().Contain(expected, because: "the argument is outside the contract");
	}

	[Test]
	[Description("A valid read-only call and a valid click call pass validation.")]
	public void Validate_Should_Accept_Valid_Calls() {
		// Arrange
		PageSmokeArgs readOnly = Args(recordId: RecordId, timeout: 45);
		PageSmokeArgs click = Args(click: "Save", clickWait: 20, watch: ["UsrOrders"]);

		// Act
		string readOnlyError = PageSmokeTool.Validate(readOnly);
		string clickError = PageSmokeTool.Validate(click);

		// Assert
		readOnlyError.Should().BeNull(because: "every argument is inside the contract");
		clickError.Should().BeNull(because: "a click with its wait and watch is inside the contract");
	}

	[Test]
	[Description("A predictable wrong spelling is answered with a rename, and the runner is never resolved.")]
	public async Task Run_Should_Answer_An_Alias_With_A_Rename() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		PageSmokeTool tool = new(resolver, new OperationCorrelationIdProvider(), ReadyBrowser());
		Dictionary<string, JsonElement> extension = new() { ["schema-name"] = JsonSerializer.SerializeToElement("X") };

		// Act
		PageSmokeResponse response = await tool.Run(Args(extension: extension));

		// Assert
		response.Success.Should().BeFalse(because: "an unknown argument is refused");
		response.Error.Should().Contain("'schema-name' -> 'page'", because: "the caller is told the right name");
		response.CorrelationId.Should().NotBeNullOrWhiteSpace(because: "every reply carries a correlation id");
		resolver.DidNotReceiveWithAnyArgs().Resolve<IPageSmokeRunner>(default(EnvironmentOptions));
	}

	[Test]
	[Description("A valid call resolves the runner for the named environment and passes the normalized request, applying the defaults.")]
	public async Task Run_Should_Map_The_Arguments_To_The_Runner() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		IPageSmokeRunner runner = Substitute.For<IPageSmokeRunner>();
		PageSmokeRequest seen = null;
		runner.RunAsync(Arg.Do<PageSmokeRequest>(request => seen = request), Arg.Any<CancellationToken>())
			.Returns(new PageSmokeResult { Success = true, Ready = true, Mode = "edit" });
		resolver.Resolve<IPageSmokeRunner>(Arg.Is<EnvironmentOptions>(options => options.Environment == "dev")).Returns(runner);
		PageSmokeTool tool = new(resolver, new OperationCorrelationIdProvider(), ReadyBrowser());

		resolver.Resolve<IPageSmokeModeResolver>(Arg.Any<EnvironmentOptions>()).Returns(FormPages());

		// Act
		PageSmokeResponse response = await tool.Run(Args(page: " UsrOrders_FormPage ", recordId: RecordId, click: " Save "));

		// Assert
		response.Success.Should().BeTrue(because: "the runner succeeded");
		response.Warnings.Should().BeNull(because: "an empty warning list is omitted");
		seen.Page.Should().Be("UsrOrders_FormPage", because: "the page name is trimmed");
		seen.RecordId.Should().Be(RecordId.ToLowerInvariant(), because: "the record id is normalized");
		seen.Click.Should().Be("Save", because: "the caption is trimmed");
		seen.TimeoutSeconds.Should().Be(PageSmokeRunner.DefaultTimeoutSeconds, because: "the default applies");
		seen.ClickWaitSeconds.Should().Be(PageSmokeRunner.DefaultClickWaitSeconds, because: "the default applies");
	}

	[Test]
	[Description("An unexpected failure is answered as a redacted error, not thrown.")]
	public async Task Run_Should_Redact_An_Unexpected_Failure() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IPageSmokeRunner>(Arg.Any<EnvironmentOptions>())
			.Returns(_ => throw new InvalidOperationException("Unknown environment at http://user:pw@host:88/x"));
		PageSmokeTool tool = new(resolver, new OperationCorrelationIdProvider(), ReadyBrowser());

		// Act
		PageSmokeResponse response = await tool.Run(Args());

		// Assert
		response.Success.Should().BeFalse(because: "the runner could not be resolved");
		response.Error.Should().NotContain("pw@host", because: "credentials in a message are redacted");
	}

	[Test]
	[Description("page-smoke is advertised as a destructive write, like trigger-smoke, because its click can delete or change records; it is a worker-cohort member (so it really runs in a worker), shares the browser-session cache, is not resident, and says that success=false after a click may follow a press.")]
	public void Tool_Should_Be_A_Long_Tail_Destructive_Write() {
		// Arrange
		MethodInfo method = typeof(PageSmokeTool).GetMethod(nameof(PageSmokeTool.Run))!;

		// Act
		McpServerToolAttribute tool = method.GetCustomAttribute<McpServerToolAttribute>()!;
		McpToolExecutionAttribute execution = method.GetCustomAttribute<McpToolExecutionAttribute>()!;
		string description = method.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description;

		// Assert
		tool.Name.Should().Be("page-smoke", because: "the name is the contract");
		tool.ReadOnly.Should().BeFalse(because: "the opt-in click can write");
		tool.Destructive.Should().BeTrue(because: "click can press Delete or Save, and the annotation is the only signal an auto-approving host sees");
		execution.SharedFileResource.Should().Be(McpToolSharedFileResource.BrowserSessionCache,
			because: "it reads the cached browser session get-browser-session writes");
		description.Should().Contain("is a WRITE", because: "the click must be flagged as a write");
		description.Should().Contain(SuccessFalseClause,
			because: "an agent that reads success=false after a click as 'nothing happened' may press Save twice");
		execution.Location.Should().Be(McpToolExecutionLocation.Worker, because: "a headless browser never lives in the host");
		McpWorkerCohort.ShippedNames.Should().Contain("page-smoke",
			because: "the router relays only cohort members, so without membership the Worker declaration is not where it runs");
		McpCoreToolProfile.CoreToolTypes.Should().NotContain(typeof(PageSmokeTool),
			because: "a long-tail tool must not grow the resident tools/list");
	}

	[Test]
	[Description("The curated contract names the required fields, flags the click as a write, warns that success is not error-free, and states the success=false retry rule in its description and its success field.")]
	public void Contract_Should_Flag_The_Click_As_A_Write() {
		// Arrange
		ToolContractGetTool tool = new();

		// Act
		ToolContractDefinition contract = tool.GetToolContracts(new ToolContractGetArgs([PageSmokeTool.ToolName])).Tools!.Single();

		// Assert
		contract.InputSchema.Required.Should().Equal(["environment-name", "page"],
			because: "the contract lists exactly the arguments the tool refuses to run without");
		contract.InputSchema.Properties.Select(field => field.Name).Should().BeEquivalentTo(
			["environment-name", "page", "record-id", "mode", "timeout", "click", "click-wait", "watch", "browser", "browser-path"],
			because: "the contract fields are the tool's own arguments");
		contract.Description.Should().Contain("relay browserConsent.question to the user verbatim, never answer it for them",
			because: "the consent rule is stated where an agent reads the contract");
		contract.Description.Should().Contain("click is a WRITE", because: "the agent must know a click can create records");
		contract.Description.Should().Contain("never cleaned up", because: "the agent owns the cleanup of what a click created");
		contract.Description.Should().Contain(SuccessFalseClause,
			because: "the contract states the same retry rule as the tool description");
		contract.OutputContract.Fields.Single(field => field.Name == "success").Description
			.Should().Contain("click.outcome=unknown the button may have been pressed, so read click.created before retrying",
				because: "the success field itself carries the retry rule");
		contract.AntiPatterns!.Select(pattern => pattern.Pattern).Should().Contain(pattern => pattern.Contains("Playwright"),
			because: "the tool exists to replace hand-written Playwright scripts");
	}
	[TestCase("yes", null, "browser must be existing, download or none")]
	[TestCase("download", "/opt/chrome", "browser-path applies only with browser=existing")]
	[TestCase(null, "/opt/chrome", "browser-path applies only with browser=existing")]
	[TestCase("existing", null, "browser=existing needs browser-path")]
	[Description("A browser answer outside the three choices, a browser-path without browser=existing, or browser=existing without the chosen browser-path is refused before any browser is resolved.")]
	public void Validate_Should_Refuse_A_Browser_Answer_Outside_The_Choices(string browser, string browserPath, string expected) {
		// Arrange
		PageSmokeArgs args = Args() with { Browser = browser, BrowserPath = browserPath };

		// Act
		string error = PageSmokeTool.Validate(args);

		// Assert
		error.Should().Contain(expected, because: "only the user's answer to the question is accepted");
	}

	[Test]
	[Description("With no browser decision, the call is refused with code browser-consent-required and the question to relay, and no browser is started.")]
	public async Task Run_Should_Refuse_With_The_Browser_Question_When_The_User_Has_Not_Chosen() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		IPageSmokeRunner runner = Substitute.For<IPageSmokeRunner>();
		resolver.Resolve<IPageSmokeRunner>(Arg.Any<EnvironmentOptions>()).Returns(runner);
		IPageSmokeBrowserResolver browser = Substitute.For<IPageSmokeBrowserResolver>();
		PageSmokeBrowserConsent consent = new() {
			Why = PageSmokeBrowserResolver.Why,
			Question = "Which should it use?",
			Choices = [new PageSmokeBrowserChoice { Browser = "none", Description = "No" }]
		};
		browser.ResolveAsync(null, null, Arg.Any<CancellationToken>()).Returns(new PageSmokeBrowserResolution(null,
			PageSmokeBrowserResolver.ConsentRequiredCode, "relay it", consent));
		resolver.Resolve<IPageSmokeModeResolver>(Arg.Any<EnvironmentOptions>()).Returns(FormPages());
		PageSmokeTool tool = new(resolver, new OperationCorrelationIdProvider(), browser);

		// Act
		PageSmokeResponse response = await tool.Run(Args());

		// Assert
		response.Success.Should().BeNull(because: "a question is not a failure, so clio-run keeps the browser paths in it");
		response.Message.Should().Be("relay it", because: "the instruction reaches the agent");
		response.Code.Should().Be("browser-consent-required", because: "the agent must tell this apart from a failure");
		response.BrowserConsent.Should().BeSameAs(consent, because: "the question and its choices reach the agent");
		await runner.DidNotReceiveWithAnyArgs().RunAsync(default, default);
	}

	[Test]
	[Description("The environment is resolved before the browser (a mistyped environment fails before any download), the user's answer is passed to the resolver, and the browser it resolves is the one the runner launches.")]
	public async Task Run_Should_Pass_The_Users_Answer_And_Launch_The_Resolved_Browser() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		IPageSmokeRunner runner = Substitute.For<IPageSmokeRunner>();
		PageSmokeRequest seen = null;
		runner.RunAsync(Arg.Do<PageSmokeRequest>(request => seen = request), Arg.Any<CancellationToken>())
			.Returns(new PageSmokeResult { Success = true, Ready = true });
		resolver.Resolve<IPageSmokeRunner>(Arg.Any<EnvironmentOptions>()).Returns(runner);
		IPageSmokeBrowserResolver browser = ReadyBrowser();
		PageSmokeTool tool = new(resolver, new OperationCorrelationIdProvider(), browser);

		resolver.Resolve<IPageSmokeModeResolver>(Arg.Any<EnvironmentOptions>()).Returns(FormPages());

		// Act
		await tool.Run(Args() with { Browser = "existing", BrowserPath = "/Applications/Edge" });

		// Assert
		Received.InOrder(() => {
			resolver.Resolve<IPageSmokeRunner>(Arg.Any<EnvironmentOptions>());
			browser.ResolveAsync("existing", "/Applications/Edge", Arg.Any<CancellationToken>());
		});
		seen.BrowserPath.Should().Be(BrowserExecutable, because: "the runner starts only the browser the resolver chose");
	}

	[TestCase("grid")]
	[TestCase("")]
	[Description("A mode other than form or list is refused, so a typo never opens the wrong route.")]
	public void Validate_Should_Refuse_An_Unknown_Mode(string mode) {
		// Arrange
		PageSmokeArgs args = Args(mode: mode);

		// Act
		string error = PageSmokeTool.Validate(args);

		// Assert
		error.Should().Be("mode must be form or list.", because: "only the two page kinds exist");
	}

	[Test]
	[Description("An explicit list mode with a record id is refused: a list page takes no record and opens nothing.")]
	public void Validate_Should_Refuse_An_Explicit_List_With_A_Record() {
		// Arrange
		PageSmokeArgs args = Args(recordId: RecordId, mode: "list");

		// Act
		string error = PageSmokeTool.Validate(args);

		// Assert
		error.Should().Be("record-id applies only to a form page; list mode opens #Section/<page> and takes no record.",
			because: "the caller must learn that the record cannot go with a list page");
	}

	[Test]
	[Description("An explicit list mode without a record id passes validation, and so does an explicit form mode with one.")]
	public void Validate_Should_Accept_An_Explicit_Mode_Inside_The_Contract() {
		// Arrange
		PageSmokeArgs list = Args(page: "ConfActivityLog_ListPage", mode: " List ");
		PageSmokeArgs form = Args(recordId: RecordId, mode: "form");

		// Act
		string listError = PageSmokeTool.Validate(list);
		string formError = PageSmokeTool.Validate(form);

		// Assert
		listError.Should().BeNull(because: "a list page takes no record and the mode is trimmed and case-insensitive");
		formError.Should().BeNull(because: "a form page takes an optional record");
	}

	[Test]
	[Description("An explicit mode that agrees with the page is used as given, with no warning.")]
	public async Task Run_Should_Use_An_Explicit_Mode_That_Agrees_With_The_Page() {
		// Arrange
		(PageSmokeTool tool, IPageSmokeRunner runner, Func<PageSmokeRequest> seen) = ToolReading(PageSmokeModes.List);

		// Act
		PageSmokeResponse response = await tool.Run(Args(page: "ConfActivityLog_ListPage", mode: "list"));

		// Assert
		response.Success.Should().BeTrue(because: "the runner succeeded");
		seen().Mode.Should().Be(PageSmokeModes.List, because: "the explicit mode reaches the runner");
		seen().ModeNote.Should().BeNull(because: "the explicit mode agrees with the page");
		seen().RecordId.Should().BeNull(because: "a list page takes no record");
	}

	[Test]
	[Description("mode=list on a page that reads as a form opens the list route as asked, with a warning that it contradicts the page.")]
	public async Task Run_Should_Warn_When_An_Explicit_Mode_Contradicts_The_Page() {
		// Arrange
		(PageSmokeTool tool, IPageSmokeRunner runner, Func<PageSmokeRequest> seen) = ToolReading(PageSmokeModes.Form);

		// Act
		PageSmokeResponse response = await tool.Run(Args(page: "Tasks_FormPage", mode: "list"));

		// Assert
		response.Success.Should().BeTrue(because: "a read-only call on the asked route is still made");
		seen().Mode.Should().Be(PageSmokeModes.List, because: "the explicit mode wins for a read-only call");
		seen().ModeNote.Should().Contain("reads as a form page",
			because: "the caller must learn that the page is not what the mode says");
	}

	[Test]
	[Description("mode=list on a page that reads as a form, with click, is refused and opens nothing, so the click cannot change a record on the wrong route.")]
	public async Task Run_Should_Refuse_A_Click_When_An_Explicit_Mode_Contradicts_The_Page() {
		// Arrange
		(PageSmokeTool tool, IPageSmokeRunner runner, Func<PageSmokeRequest> _) = ToolReading(PageSmokeModes.Form);

		// Act
		PageSmokeResponse response = await tool.Run(Args(page: "Tasks_FormPage", mode: "list", click: "Save"));

		// Assert
		response.Success.Should().BeFalse(because: "a click on a contradicted route could change a real record");
		response.Error.Should().Contain("use mode=form", because: "the error names the mode the page reads as");
		await runner.DidNotReceiveWithAnyArgs().RunAsync(default, default);
	}

	[Test]
	[Description("An explicit mode whose page lookup failed opens the asked route read-only, with a warning that the mode was not checked.")]
	public async Task Run_Should_Warn_When_An_Explicit_Mode_Could_Not_Be_Checked() {
		// Arrange
		(PageSmokeTool tool, IPageSmokeRunner _, Func<PageSmokeRequest> seen) =
			ToolReading(PageSmokeModes.Form, "Could not read page 'Tasks_ListPage' to tell its mode (timeout).");

		// Act
		PageSmokeResponse response = await tool.Run(Args(page: "Tasks_ListPage", mode: "list"));

		// Assert
		response.Success.Should().BeTrue(because: "a read-only call on the asked route is still made");
		seen().Mode.Should().Be(PageSmokeModes.List, because: "the explicit mode is used when it cannot be checked");
		seen().ModeNote.Should().Contain("was not checked",
			because: "the caller must learn that the lookup failed and the mode is unverified");
	}

	[Test]
	[Description("An explicit mode whose page lookup failed, with click, is refused and opens nothing, so the click cannot act on an unverified route.")]
	public async Task Run_Should_Refuse_A_Click_When_An_Explicit_Mode_Could_Not_Be_Checked() {
		// Arrange
		(PageSmokeTool tool, IPageSmokeRunner runner, Func<PageSmokeRequest> _) =
			ToolReading(PageSmokeModes.Form, "Could not read page 'Tasks_ListPage' to tell its mode (timeout).");

		// Act
		PageSmokeResponse response = await tool.Run(Args(page: "Tasks_ListPage", mode: "list", click: "Save"));

		// Assert
		response.Success.Should().BeFalse(because: "a click on a route nobody could confirm could change a real record");
		response.Error.Should().Contain("With click it is refused", because: "the error says why the click was not made");
		await runner.DidNotReceiveWithAnyArgs().RunAsync(default, default);
	}

	[Test]
	[Description("A page the mode lookup refuses (not on the environment, or mobile) fails at once, with or without a mode, and no browser is resolved.")]
	public async Task Run_Should_Fail_Fast_On_A_Refused_Page() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		IPageSmokeRunner runner = Substitute.For<IPageSmokeRunner>();
		resolver.Resolve<IPageSmokeRunner>(Arg.Any<EnvironmentOptions>()).Returns(runner);
		IPageSmokeModeResolver modes = Substitute.For<IPageSmokeModeResolver>();
		modes.Resolve(Arg.Any<string>()).Returns(new PageSmokeModeDecision(PageSmokeModes.Form, null, "not found"));
		resolver.Resolve<IPageSmokeModeResolver>(Arg.Any<EnvironmentOptions>()).Returns(modes);
		IPageSmokeBrowserResolver browser = ReadyBrowser();
		PageSmokeTool tool = new(resolver, new OperationCorrelationIdProvider(), browser);

		// Act
		PageSmokeResponse auto = await tool.Run(Args(page: "configactivitylog_listpage"));
		PageSmokeResponse explicitMode = await tool.Run(Args(page: "configactivitylog_listpage", mode: "list"));

		// Assert
		auto.Success.Should().BeFalse(because: "a refused page would only wait out the timeout");
		auto.Error.Should().Be("not found", because: "the refusal is the error");
		explicitMode.Error.Should().Be("not found", because: "an explicit mode does not skip the lookup");
		await runner.DidNotReceiveWithAnyArgs().RunAsync(default, default);
		_ = browser.DidNotReceiveWithAnyArgs().ResolveAsync(default(string), default(string), default(CancellationToken));
	}

	private static (PageSmokeTool Tool, IPageSmokeRunner Runner, Func<PageSmokeRequest> Seen) ToolReading(string readMode,
		string readWarning = null) {
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		IPageSmokeRunner runner = Substitute.For<IPageSmokeRunner>();
		PageSmokeRequest seen = null;
		runner.RunAsync(Arg.Do<PageSmokeRequest>(request => seen = request), Arg.Any<CancellationToken>())
			.Returns(new PageSmokeResult { Success = true, Ready = true });
		resolver.Resolve<IPageSmokeRunner>(Arg.Any<EnvironmentOptions>()).Returns(runner);
		IPageSmokeModeResolver modes = Substitute.For<IPageSmokeModeResolver>();
		modes.Resolve(Arg.Any<string>()).Returns(new PageSmokeModeDecision(readMode, readWarning));
		resolver.Resolve<IPageSmokeModeResolver>(Arg.Any<EnvironmentOptions>()).Returns(modes);
		return (new PageSmokeTool(resolver, new OperationCorrelationIdProvider(), ReadyBrowser()), runner, () => seen);
	}

		[Test]
		[Description("An explicit mode with stray spaces and capitals is trimmed before routing, so ' List ' opens the list route and not the form.")]
		public async Task Run_Should_Trim_An_Explicit_Mode_Before_Routing() {
			// Arrange
			IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
			IPageSmokeRunner runner = Substitute.For<IPageSmokeRunner>();
			PageSmokeRequest seen = null;
			runner.RunAsync(Arg.Do<PageSmokeRequest>(request => seen = request), Arg.Any<CancellationToken>())
				.Returns(new PageSmokeResult { Success = true, Ready = true });
			resolver.Resolve<IPageSmokeRunner>(Arg.Any<EnvironmentOptions>()).Returns(runner);
			IPageSmokeModeResolver modes = Substitute.For<IPageSmokeModeResolver>();
			modes.Resolve(Arg.Any<string>()).Returns(new PageSmokeModeDecision(PageSmokeModes.List, null));
			resolver.Resolve<IPageSmokeModeResolver>(Arg.Any<EnvironmentOptions>()).Returns(modes);
			PageSmokeTool tool = new(resolver, new OperationCorrelationIdProvider(), ReadyBrowser());

			// Act
			PageSmokeResponse response = await tool.Run(Args(page: "ConfActivityLog_ListPage", mode: " List "));

			// Assert
			response.Success.Should().BeTrue(because: "the runner succeeded");
			seen.Mode.Should().Be(PageSmokeModes.List, because: "the padded, capitalised mode is read as list");
			seen.RecordId.Should().BeNull(because: "a list page takes no record");
	}

	[Test]
	[Description("Without a mode, a page detected as a list page opens on its section route with no record, and the result says list.")]
	public async Task Run_Should_Open_A_Detected_List_Page_Without_A_Record() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		IPageSmokeRunner runner = Substitute.For<IPageSmokeRunner>();
		PageSmokeRequest seen = null;
		runner.RunAsync(Arg.Do<PageSmokeRequest>(request => seen = request), Arg.Any<CancellationToken>())
			.Returns(new PageSmokeResult { Success = true, Ready = true, Mode = PageSmokeModes.List });
		resolver.Resolve<IPageSmokeRunner>(Arg.Is<EnvironmentOptions>(options => options.Environment == "dev")).Returns(runner);
		IPageSmokeModeResolver modes = Substitute.For<IPageSmokeModeResolver>();
		modes.Resolve("ConfActivityLog_ListPage").Returns(new PageSmokeModeDecision(PageSmokeModes.List, null));
		resolver.Resolve<IPageSmokeModeResolver>(Arg.Is<EnvironmentOptions>(options => options.Environment == "dev")).Returns(modes);
		PageSmokeTool tool = new(resolver, new OperationCorrelationIdProvider(), ReadyBrowser());

		// Act
		PageSmokeResponse response = await tool.Run(Args(page: "ConfActivityLog_ListPage"));

		// Assert
		response.Success.Should().BeTrue(because: "the runner succeeded");
		response.Mode.Should().Be(PageSmokeModes.List, because: "the detected mode is reported");
		seen.Mode.Should().Be(PageSmokeModes.List, because: "the detected mode reaches the runner");
		seen.RecordId.Should().BeNull(because: "a list page takes no record");
	}

	[Test]
	[Description("A detected list page with a record id is refused before the browser question, and nothing is opened.")]
	public async Task Run_Should_Refuse_A_Detected_List_Page_With_A_Record_And_Open_Nothing() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		IPageSmokeRunner runner = Substitute.For<IPageSmokeRunner>();
		resolver.Resolve<IPageSmokeRunner>(Arg.Any<EnvironmentOptions>()).Returns(runner);
		IPageSmokeModeResolver modes = Substitute.For<IPageSmokeModeResolver>();
		modes.Resolve("ConfActivityLog_ListPage").Returns(new PageSmokeModeDecision(PageSmokeModes.List, null));
		resolver.Resolve<IPageSmokeModeResolver>(Arg.Any<EnvironmentOptions>()).Returns(modes);
		IPageSmokeBrowserResolver browser = ReadyBrowser();
		PageSmokeTool tool = new(resolver, new OperationCorrelationIdProvider(), browser);

		// Act
		PageSmokeResponse response = await tool.Run(Args(page: "ConfActivityLog_ListPage", recordId: RecordId));

		// Assert
		response.Success.Should().BeFalse(because: "the record cannot go with a list page");
		response.Error.Should().Be("record-id applies only to a form page; list mode opens #Section/<page> and takes no record.",
			because: "the caller is told why the call was refused");
		await runner.DidNotReceiveWithAnyArgs().RunAsync(default, default);
		await browser.DidNotReceive().ResolveAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
	}

	[Test]
	[Description("A mode the resolver could not read is opened as a form, and its warning is handed to the runner with the request.")]
	public async Task Run_Should_Carry_The_Mode_Warning_Into_The_Result() {
		// Arrange
		const string warning = "Could not read page 'ConfActivityLog_ListPage' to tell its mode (the query failed); it is opened as a form page.";
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		IPageSmokeRunner runner = Substitute.For<IPageSmokeRunner>();
		PageSmokeRequest seen = null;
		runner.RunAsync(Arg.Do<PageSmokeRequest>(request => seen = request), Arg.Any<CancellationToken>())
			.Returns(new PageSmokeResult { Success = true, Ready = true, Mode = "add", Warnings = ["the browser is headless"] });
		resolver.Resolve<IPageSmokeRunner>(Arg.Any<EnvironmentOptions>()).Returns(runner);
		IPageSmokeModeResolver modes = Substitute.For<IPageSmokeModeResolver>();
		modes.Resolve("ConfActivityLog_ListPage").Returns(new PageSmokeModeDecision(PageSmokeModes.Form, warning));
		resolver.Resolve<IPageSmokeModeResolver>(Arg.Any<EnvironmentOptions>()).Returns(modes);
		PageSmokeTool tool = new(resolver, new OperationCorrelationIdProvider(), ReadyBrowser());

		// Act
		PageSmokeResponse response = await tool.Run(Args(page: "ConfActivityLog_ListPage"));

		// Assert
		seen.Mode.Should().Be(PageSmokeModes.Form, because: "the fallback opens the form path");
		seen.ModeNote.Should().Be(warning, because: "the mode warning travels with the request, so the runner adds it before the reply is fitted to size");
		response.Warnings.Should().Contain("the browser is headless", because: "the runner's own warnings are kept");
	}

	[Test]
	[Description("A mode lookup that runs past its own budget does not hold the call: the page opens as a form with a warning, and the runner still runs.")]
	public async Task Run_Should_Open_A_Form_With_A_Warning_When_The_Mode_Lookup_Outlives_Its_Budget() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		IPageSmokeRunner runner = Substitute.For<IPageSmokeRunner>();
		PageSmokeRequest seen = null;
		runner.RunAsync(Arg.Do<PageSmokeRequest>(request => seen = request), Arg.Any<CancellationToken>())
			.Returns(new PageSmokeResult { Success = true, Ready = true });
		resolver.Resolve<IPageSmokeRunner>(Arg.Any<EnvironmentOptions>()).Returns(runner);
		using ManualResetEventSlim release = new(false);
		IPageSmokeModeResolver modes = Substitute.For<IPageSmokeModeResolver>();
		modes.Resolve(Arg.Any<string>()).Returns(_ => {
			release.Wait(TimeSpan.FromSeconds(10));
			return new PageSmokeModeDecision(PageSmokeModes.List, null);
		});
		resolver.Resolve<IPageSmokeModeResolver>(Arg.Any<EnvironmentOptions>()).Returns(modes);
		PageSmokeTool tool = new(resolver, new OperationCorrelationIdProvider(), ReadyBrowser()) {
			ModeLookupBudget = TimeSpan.FromMilliseconds(100)
		};

		// Act
		PageSmokeResponse response = await tool.Run(Args(page: "ConfActivityLog_ListPage"));
		release.Set();

		// Assert
		response.Success.Should().BeTrue(because: "the runner still runs when the lookup is late");
		seen.Mode.Should().Be(PageSmokeModes.Form, because: "a lookup that did not answer in time opens the page as a form");
		seen.ModeNote.Should().Contain("within 0.1 s",
			because: "the caller is told the lookup ran past its budget");
	}

	[Test]
	[Description("A call cancelled during a mode lookup stops at once, so the lookup does not hold the call until its budget runs out.")]
	public async Task Run_Should_Stop_A_Mode_Lookup_When_The_Call_Is_Cancelled() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		using ManualResetEventSlim release = new(false);
		IPageSmokeModeResolver modes = Substitute.For<IPageSmokeModeResolver>();
		modes.Resolve(Arg.Any<string>()).Returns(_ => {
			release.Wait(TimeSpan.FromSeconds(10));
			return new PageSmokeModeDecision(PageSmokeModes.List, null);
		});
		resolver.Resolve<IPageSmokeModeResolver>(Arg.Any<EnvironmentOptions>()).Returns(modes);
		PageSmokeTool tool = new(resolver, new OperationCorrelationIdProvider(), ReadyBrowser());
		using CancellationTokenSource cancellation = new(TimeSpan.FromMilliseconds(50));

		// Act
		Func<Task> run = () => tool.Run(Args(page: "ConfActivityLog_ListPage"), cancellation.Token);

		// Assert
		await run.Should().ThrowAsync<OperationCanceledException>(because: "the caller cancelled the call during the lookup");
		release.Set();
	}
}
