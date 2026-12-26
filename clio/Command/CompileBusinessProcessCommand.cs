using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Clio.Common;
using Clio.UserEnvironment;

namespace Clio.Command;

/// <summary>
/// Options for compiling the package a business process lives in, via the ProcessDesignService package.
/// Consumed by the MCP <c>compile-creatio</c> tool's <c>process-name</c> mode, which sets these properties
/// directly.
/// </summary>
// CompileProcess first ships working in the 1.6.6.33 archive (1.6.6.32 was a local cut that answered "nothing to
// compile" for a process the runtime does not interpret); an older package answers the route with a 404 rather
// than a contract error, and the literal turns that into "your package is behind".
[RequiresPackage(BundledPackages.ProcessBuilderPackageName, "1.6.6.33",
	Hint = BundledPackages.ProcessBuilderInstallHint)]
public sealed class CompileBusinessProcessOptions : EnvironmentOptions {
	/// <summary>Schema name (code) of the process.</summary>
	public string ProcessName { get; set; } = string.Empty;
}

/// <summary>
/// Compiles the package a business process lives in via the ProcessDesignService package.
/// </summary>
public interface ICompileBusinessProcessService {
	/// <summary>
	/// Compiles the package of the named process when the process carries C#, and reports the compiler errors.
	/// </summary>
	/// <param name="environmentName">Registered clio environment name.</param>
	/// <param name="request">Identity of the process.</param>
	/// <returns>What the server compiled and what the compiler reported.</returns>
	CompileBusinessProcessResult Compile(string environmentName, CompileBusinessProcessRequest request);
}

/// <summary>
/// Default ProcessDesignService-backed implementation of <see cref="ICompileBusinessProcessService"/>.
/// </summary>
public sealed class CompileBusinessProcessService(
	ISettingsRepository settingsRepository,
	IApplicationClientFactory applicationClientFactory,
	IServiceUrlBuilder serviceUrlBuilder,
	ILogger logger)
	: ICompileBusinessProcessService {
	/// <summary>
	/// Bounds the single process compile POST. A general package rebuilds the shared configuration assembly.
	/// Allow time for that build, without waiting an hour for an answer that may have been lost during reload.
	/// </summary>
	/// <remarks>
	/// On .NET Framework 4.8, 52-74 s from request to answer on a full 10.2.825 configuration (494 packages, 12,070
	/// schemas) on a fast 32-thread host. The longest process compile seen is 3 min 21 s, on a slower local 10.1.37
	/// stand; how that time was taken was not recorded. A slow or heavily loaded server was not measured. See
	/// <c>docs/knowledge/platform/a-server-side-process-save-is-invisible-to-the-optimized-compile.md</c>.
	/// </remarks>
	internal static readonly int CompileTimeoutMs = (int)TimeSpan.FromMinutes(10).TotalMilliseconds;

	private static readonly JsonSerializerOptions JsonOptions = new() {
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		PropertyNameCaseInsensitive = true
	};

	/// <inheritdoc />
	public CompileBusinessProcessResult Compile(string environmentName, CompileBusinessProcessRequest request) {
		if (string.IsNullOrWhiteSpace(environmentName)) {
			throw new ArgumentException("Environment name is required.", nameof(environmentName));
		}

		ArgumentNullException.ThrowIfNull(request);
		if (string.IsNullOrWhiteSpace(request.ProcessName)) {
			throw new ArgumentException("A process name is required.", nameof(request));
		}

		EnvironmentSettings environmentSettings = settingsRepository.FindEnvironment(environmentName)
			?? throw new InvalidOperationException(
				EnvironmentNotFoundError.Build(environmentName, settingsRepository));

		var requestObject = new JsonObject { ["name"] = request.ProcessName };

		using IOwnedApplicationClient client = applicationClientFactory.CreateOwnedEnvironmentClient(environmentSettings);
		string url = serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.CompileProcess, environmentSettings);
		// ProcessDesignService uses BodyStyle=Wrapped: the request is wrapped under a "request" property.
		string requestBody = new JsonObject { ["request"] = requestObject }.ToJsonString();
		// The cost depends on the host: only .NET Framework reloads on a compile; a .NET (Core) host reloads nothing
		// until the restart the compiled code then needs.
		logger.WriteInfo(environmentSettings.IsNetCore
			? $"Compiling the package of process '{request.ProcessName}' on '{environmentName}'. A compile usually takes a "
				+ "few minutes; on this .NET (Core) host, if it compiles anything, that code then runs only after an "
				+ "application restart, which reloads the application for every user..."
			: $"Compiling the package of process '{request.ProcessName}' on '{environmentName}'. A compile reloads the "
				+ "runtime for every user of the environment and usually takes a few minutes...");

		string responseBody;
		try {
			responseBody = client.ExecutePostRequest(url, requestBody, CompileTimeoutMs);
		} catch (Exception exception) when (IsTransportFault(exception)) {
			// No HTTP status is classified here, because none arrives: Creatio.Client's POST reads the body without
			// checking the status (docs/knowledge/Command/creatio-client-returns-error-bodies-without-status.md),
			// so a 4xx comes back as an HTML or error body and is classified below, after the call returned.
			// A timeout or a dropped connection mid-compile says nothing about the compile itself, and a retry
			// while it still runs is refused by the platform rather than queued - so the caller is told so. The
			// transport's own text is fenced: it routinely carries the request URI, and a proxy's answer is third-
			// party prose, and this line reaches an agent through the MCP result and the compile-status tail.
			throw new CompileRequestUnconfirmedException(
				"CompileProcess did not answer, so whether the package was compiled is UNKNOWN - the compile may "
				+ "still be running on the server. Call compile-status for the environment's compilation-history "
				+ "rows and their times, or read last-compilation-log for this "
				+ "environment - its verdict carries no time and can be an earlier compile's, so report it as "
				+ "unconfirmed - and ask the user before compiling again. Transport detail: "
				+ (UntrustedText.Fenced(exception.GetReadableMessageException()) ?? "none reported"),
				exception);
		}
		if (string.IsNullOrWhiteSpace(responseBody)) {
			// Not a parser question: Deserialize throws ArgumentNullException on a null body, which reached the
			// caller as a bare "Value cannot be null" without the one thing it needs to know.
			throw new CompileRequestUnconfirmedException(
				"CompileProcess returned an empty body, so whether the package was compiled is UNKNOWN. Call "
				+ "compile-status for dated compilation history before compiling again. The undated "
				+ "last-compilation-log may show a previous compile.");
		}
		bool isErrorPage = CreatioResponseError.TryClassifyMarkupError(responseBody, out int? pageStatus);
		if (isErrorPage && pageStatus is 401 or 404) {
			// An authentication refusal or an unrouted request: the web server answered before the process builder
			// ran, so this outcome is known. A 403 is not: a gateway that inspects responses answers 403 after the
			// backend ran, and any other page - a 500 among them - can come after the compile too.
			throw new InvalidOperationException(
				$"CompileProcess was answered with an HTTP {pageStatus} error page: the request did not reach the "
				+ "process builder, so nothing was compiled. "
				+ (pageStatus == 404
					? "The route was not found: check the environment's URL and its IsNetCore setting, and that "
						+ "CrtProcessBuilder is installed and compiled there ("
						+ BundledPackages.ProcessBuilderInstallRemedy + ")."
					: "Check the environment's credentials.")
				+ " Ask the user again before compiling.");
		}
		if (!(isErrorPage && pageStatus >= 500) && ReauthExecutor.IsSessionExpiredResponse(responseBody)) {
			// The sign-in page or the JSON 401 envelope: authentication refused the request before routing, so
			// the process builder never ran. Not on a 5xx page, which can link the sign-in page and come after the
			// compile. Where the client can, it has already signed in again and replayed the call once.
			throw new InvalidOperationException(
				"CompileProcess was refused by the sign-in check, so the request did not reach the process builder "
				+ "and nothing was compiled. Verify the environment's credentials (clio reg-web-app --check-login), "
				+ "then ask the user again before compiling.");
		}
		ResponseEnvelope? envelope;
		try {
			envelope = JsonSerializer.Deserialize<ResponseEnvelope>(responseBody, JsonOptions);
		} catch (JsonException exception) {
			// The same guard its siblings carry: a body that is not this envelope makes the parser throw about a
			// .NET type and a byte offset. Here the unknown is whether a compile RAN, so the message says where to
			// read that rather than inviting a retry the platform would refuse while a compile is running.
			throw new CompileRequestUnconfirmedException(
				"CompileProcess returned a response clio could not read, so whether the package was compiled is "
				+ "UNKNOWN. Check dated history with compile-status before compiling again. The undated last-compilation-log may show a previous compile.",
				exception);
		}

		// Not the envelope: a JSON error body (a fault, a refusal before the handler ran) parses into one with no
		// result. The outcome is as open as for a body that does not parse at all.
		ResultDto result = envelope?.Result ?? throw DescribeMissingResult(responseBody);
		return new CompileBusinessProcessResult(
			result.Success,
			result.ErrorMessage,
			result.ProcessName,
			result.PackageName,
			result.PackageType,
			result.CompileRequired,
			result.Compiled,
			result.DurationMs,
			(result.Errors ?? [])
				.Select(error => new CompileBusinessProcessError(error.FileName, error.Line, error.Column,
					error.Code, error.Message, error.InThisProcess))
				.ToList(),
			result.ErrorCount,
			IsRestartRequired(result, environmentSettings),
			IsRestartUnknown(result, environmentSettings));
	}

	// The fallback above can only say "no restart" for an environment registered without IsNetCore, which may still
	// be a .NET (Core) host. The answer then says that nobody established it, instead of a bare "verify on a run".
	private static bool IsRestartUnknown(ResultDto result, EnvironmentSettings environmentSettings) =>
		result.RestartRequired is null && result.Success && result.Compiled && !environmentSettings.IsNetCore;

	// CrtProcessBuilder 1.6.6.145+ says it. A package that does not - rarely reached, since the package requirement
	// refuses one older than the bundled version before the compile runs, but possible for a cut of a parallel branch
	// stamped at or above it - leaves the environment's registration to decide: on a .NET (Core) host the running application keeps the configuration assembly it loaded at startup
	// whatever the package version (measured on a 10.2.1024 .NET 8 stand, ENG-105744), so the fallback is the same
	// rule the package applies, keyed on what clio knows about the host.
	private static bool IsRestartRequired(ResultDto result, EnvironmentSettings environmentSettings) =>
		result.RestartRequired
		?? (result.Success && result.Compiled && environmentSettings.IsNetCore);

	// A Creatio error body answers in place of the result, and the process builder reports its own failures INSIDE
	// the result, so the error came from the platform around it - before the handler (a permission refusal, which
	// compiled nothing) or after it (a response the service could not write), and the body does not say which. The
	// server's wording is not reproduced: a service body is not trusted text in an MCP transcript. Its numeric
	// code is, because clio reads it as a number. last-compilation-log shows the LATEST compile, which may be an
	// earlier one, so the caller is told to check its time rather than to read it as this call's outcome.
	private static CompileRequestUnconfirmedException DescribeMissingResult(string responseBody) {
		string? code = null;
		bool isErrorBody = false;
		try {
			using JsonDocument document = JsonDocument.Parse(responseBody);
			JsonElement root = document.RootElement;
			isErrorBody = CreatioResponseError.TryClassify(root, CreatioResponseContext.Service, out bool _);
			// Either spelling, as the detector reads it; a code that is not an integer is left out rather than shown.
			JsonElement codeElement = default;
			bool hasCode = isErrorBody && root.ValueKind == JsonValueKind.Object
				&& (root.TryGetProperty("Code", out codeElement) || root.TryGetProperty("code", out codeElement));
			if (hasCode && codeElement.ValueKind == JsonValueKind.Number && codeElement.TryGetInt32(out int number)) {
				code = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
			}
		} catch (JsonException) {
			// Deserialize parsed it a moment ago; a body that still refuses is described as one without a result.
		}
		if (!isErrorBody) {
			return new CompileRequestUnconfirmedException(
				"CompileProcess returned a response without its result, so whether the package was compiled is "
				+ "UNKNOWN. Check dated history with compile-status before compiling again. The undated last-compilation-log may show a previous compile.");
		}
		string codeText = code == null ? string.Empty : $" (code {code})";
		return new CompileRequestUnconfirmedException(
			$"CompileProcess answered with a Creatio error{codeText} instead of its result, so whether the package "
			+ "was compiled is UNKNOWN. The process builder reports its own failures inside that result, so this "
			+ "error came from the platform around it: a refusal before the builder ran compiled nothing, but a "
			+ "failure after the compile looks the same. The server's wording is not reproduced here. Before "
			+ "compiling again, check dated history with compile-status. The last-compilation-log shows the latest finished compile and carries no time, "
			+ "so it may be an earlier one - report it to the user as unconfirmed and ask before compiling again.");
	}

	// Only a call that did not come back leaves the compile's fate open. Creatio's client reads Task.Result, so
	// an HttpClient timeout, a dropped connection or a recycled app pool arrives wrapped in AggregateException
	// (docs/knowledge/Common/webexception-derives-from-invalidoperationexception.md): unwrap it recursively,
	// and let an empty aggregate - which names no fault - surface as itself.
	private static bool IsTransportFault(Exception exception) {
		if (exception is AggregateException aggregate) {
			ReadOnlyCollection<Exception> inner = aggregate.Flatten().InnerExceptions;
			return inner.Count > 0 && inner.All(IsTransportFault);
		}
		return exception is WebException or HttpRequestException or IOException or SocketException
			or TimeoutException or OperationCanceledException;
	}

	private sealed class ResponseEnvelope {
		[JsonPropertyName("CompileProcessResult")]
		public ResultDto? Result { get; set; }
	}

	private sealed class ResultDto {
		[JsonPropertyName("success")]
		public bool Success { get; set; }

		[JsonPropertyName("errorMessage")]
		public string? ErrorMessage { get; set; }

		[JsonPropertyName("processName")]
		public string? ProcessName { get; set; }

		[JsonPropertyName("packageName")]
		public string? PackageName { get; set; }

		[JsonPropertyName("packageType")]
		public string? PackageType { get; set; }

		[JsonPropertyName("compileRequired")]
		public bool CompileRequired { get; set; }

		[JsonPropertyName("compiled")]
		public bool Compiled { get; set; }

		[JsonPropertyName("durationMs")]
		public long DurationMs { get; set; }

		[JsonPropertyName("errors")]
		public List<ErrorDto>? Errors { get; set; }

		[JsonPropertyName("errorCount")]
		public int ErrorCount { get; set; }

		// Nullable: absent from the answer of a package older than 1.6.6.145, which is not the same as false.
		[JsonPropertyName("restartRequired")]
		public bool? RestartRequired { get; set; }
	}

	private sealed class ErrorDto {
		[JsonPropertyName("fileName")]
		public string? FileName { get; set; }

		[JsonPropertyName("line")]
		public int Line { get; set; }

		[JsonPropertyName("column")]
		public int Column { get; set; }

		[JsonPropertyName("code")]
		public string? Code { get; set; }

		[JsonPropertyName("message")]
		public string? Message { get; set; }

		[JsonPropertyName("inThisProcess")]
		public bool InThisProcess { get; set; }
	}
}

internal sealed class CompileRequestUnconfirmedException(string message, Exception? innerException = null)
	: InvalidOperationException(message, innerException);

/// <summary>
/// Compiles the package a business process lives in and prints what the compiler reported.
/// </summary>
public class CompileBusinessProcessCommand(
	ICompileBusinessProcessService compileBusinessProcessService,
	ILogger logger)
	: Command<CompileBusinessProcessOptions> {

	/// <summary>
	/// The words of the compile warning that says a .NET (Core) host must restart before the compiled code runs.
	/// The bundled package's compile demands, the run-process hint and the published guidance quote them, so
	/// they change only together with those texts.
	/// </summary>
	internal const string RestartRequiredMarker = "does NOT run the compiled code yet";

	/// <summary>
	/// True when the last <see cref="Execute"/> failed because the compile request got no usable reply, so the
	/// compile itself may still have run on the environment. The MCP compile tool reads it to report the outcome
	/// as unconfirmed; the CLI only sees the error message and exit code 1.
	/// </summary>
	internal bool LastOutcomeUnconfirmed { get; private set; }

	/// <inheritdoc />
	public override int Execute(CompileBusinessProcessOptions options) {
		LastOutcomeUnconfirmed = false;
		try {
			ArgumentNullException.ThrowIfNull(options);
			if (string.IsNullOrWhiteSpace(options.Environment)) {
				throw new InvalidOperationException("Environment name is required.");
			}

			if (string.IsNullOrWhiteSpace(options.ProcessName)) {
				throw new InvalidOperationException("process-name is required.");
			}

			CompileBusinessProcessResult result = compileBusinessProcessService.Compile(options.Environment,
				new CompileBusinessProcessRequest(options.ProcessName));
			if (!result.Success) {
				ReportFailure(result);
				return 1;
			}

			if (!result.CompileRequired) {
				logger.WriteInfo(
					$"Process '{ServerName(result.ProcessName)}' carries no C# (no script task and no process methods), so "
					+ "nothing was compiled and nothing needs to be.");
				return 0;
			}

			string compiled = $"Compiled package '{ServerName(result.PackageName)}' "
				+ $"({DescribePackageType(result.PackageType)}) in {DescribeDuration(result.DurationMs)}.";
			if (!result.RestartRequired) {
				// .NET Framework: the reload the package triggers after a clean compile makes the process run the new
				// code with no restart (measured).
				logger.WriteInfo($"{compiled} Verify on a run that process '{ServerName(result.ProcessName)}' "
					+ "executes the saved code."
					+ (result.RestartUnknown
						? " The package did not say whether this host must restart first, and the environment is not "
							+ "registered as .NET (Core): if it is a .NET (Core) host, the code runs only after an "
							+ "application restart - ask the user, then run restart-by-environment-name - before that run."
						: string.Empty));
				return 0;
			}
			// .NET (Core): the compile succeeded, but the running application keeps the configuration assembly it
			// loaded at startup. Measured on a 10.2.1024 .NET 8 stand (ENG-105744): a NEW process started by a signal
			// before the restart was refused in the server log only and its instance was left Running (ENG-105872);
			// after the restart the process completed. The platform's start check looks only for the wrapper type,
			// so a process loaded at startup is not refused: it runs its previous code, and one that gained a script
			// task since it was loaded fails when the flow reaches that element (traced in source) - which is why a
			// run before the restart proves nothing. A warning, not an error: the compile did what it was asked to do.
			logger.WriteWarning($"{compiled} The process {RestartRequiredMarker}: this .NET (Core) host "
				+ "keeps the configuration assembly it loaded at startup, so the code runs only after the application "
				+ $"restarts. Ask the user, then run restart-by-environment-name for '{options.Environment}' - it "
				+ $"reloads the application for every user. Until then process '{ServerName(result.ProcessName)}' runs "
				+ "its PREVIOUS code if the application loaded it at startup (and fails at a script task added since), "
				+ "and otherwise refuses to start (\"Publish the ... process before starting it\"; a signal start is "
				+ "left Running in the process log without running), so a run before the restart proves nothing. "
				+ "After the restart, verify on a run that the process executes the saved code.");
			return 0;
		} catch (Exception exception) {
			LastOutcomeUnconfirmed = exception is CompileRequestUnconfirmedException;
			logger.WriteError(exception.Message);
			return 1;
		}
	}

	// A process or package name the server echoes back: shown as it is when it has the shape of a schema or package
	// code, and fenced otherwise, because the server authored it and the line reaches an agent.
	private static string ServerName(string? name) =>
		name is not null && SchemaCode.IsMatch(name) ? name : UntrustedText.Fenced(name) ?? "(unnamed)";

	private static readonly Regex SchemaCode = new(@"\A[A-Za-z_][A-Za-z0-9_]{0,127}\z",
		RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

	// The server's number, so it is not trusted to fit a TimeSpan: an out-of-range one would throw after a compile
	// that succeeded and report it as a failure.
	private static string DescribeDuration(long durationMs) =>
		durationMs is >= 0 and <= 86_400_000
			? TimeSpan.FromMilliseconds(durationMs).ToString(@"m\:ss", System.Globalization.CultureInfo.InvariantCulture)
			: "an unreported time";

	private static string DescribePackageType(string? packageType) =>
		string.Equals(packageType, "assembly", StringComparison.OrdinalIgnoreCase)
			? "its own assembly"
			: "the shared configuration assembly";

	/// <summary>
	/// The most lines one failed run writes, the service's progress line included. compile-status keeps the LAST
	/// lines of a run, and a test holds its cap at or above this budget, so the summary and the process's OWN
	/// errors - which come first - stay in the tail instead of another schema's.
	/// </summary>
	internal const int MaxOutputLines = 50;

	// Written around the list: the service's progress line before the server answers, then the summary, the "more
	// not listed" line and the consent line below. The test that fills the list counts what is actually written.
	private const int LinesAroundTheList = 4;

	/// <summary>The errors listed one per line: what <see cref="MaxOutputLines"/> leaves after the lines around them.</summary>
	internal const int MaxListedErrors = MaxOutputLines - LinesAroundTheList;

	// One line per error, the process's own first (the server orders them), so the caller reads what it has to
	// fix before what another schema of the package broke. Every server-authored segment is FENCED, not only
	// sanitized: the compile covers the whole package, so a message can be another author's #error text, and these
	// lines reach an agent through the MCP result and the compile-status tail
	// (docs/knowledge/Common/server-prose-never-reaches-a-non-debug-diagnostic-field.md). clio's own words stay
	// outside the fence.
	private void ReportFailure(CompileBusinessProcessResult result) {
		logger.WriteError("CompileProcess failed: "
			+ (UntrustedText.Fenced(result.ErrorMessage) ?? "the server reported no detail."));
		List<CompileBusinessProcessError> listed = result.Errors.Take(MaxListedErrors).ToList();
		foreach (CompileBusinessProcessError error in listed) {
			string where = error.InThisProcess ? string.Empty : " [another schema of the package]";
			// Two fences, because each is capped: one fence over the location and the message cut a long CS1503
			// message short.
			string location = UntrustedText.Fenced($"{error.FileName}({error.Line},{error.Column}): {error.Code}")
				?? "(no location)";
			string message = UntrustedText.Fenced(error.Message) ?? "(no message)";
			logger.WriteError($"{location} {message}{where}");
		}
		int omitted = Math.Max(result.ErrorCount, result.Errors.Count) - listed.Count;
		if (omitted > 0) {
			logger.WriteError($"... and {omitted} more error(s) not listed.");
		}
		// Measured in a manual run (ENG-92711 TC-06): after a failed compile the agent fixed its code and compiled
		// again on the strength of the first answer. Each compile reloads the runtime for every user, so the
		// consent covers one call; the failure says so where the retry is decided.
		if (result.Compiled) {
			logger.WriteError("Fix what the errors above name, then ask the user again before the next compile: their "
				+ "answer covered this compile only, and every compile reloads the runtime for every user of the "
				+ "environment.");
		}
	}
}

/// <summary>
/// Request payload for compiling the package of one business process.
/// </summary>
/// <param name="ProcessName">Schema name (code) of the process.</param>
public sealed record CompileBusinessProcessRequest(string ProcessName);

/// <summary>
/// One compiler error, with the server's path stripped from the file.
/// </summary>
/// <param name="FileName">The generated file's name.</param>
/// <param name="Line">1-based line.</param>
/// <param name="Column">1-based column.</param>
/// <param name="Code">The compiler's code, for example <c>CS0103</c>.</param>
/// <param name="Message">The compiler's message.</param>
/// <param name="InThisProcess">True when the error is in the file generated for the requested process.</param>
public sealed record CompileBusinessProcessError(string? FileName, int Line, int Column, string? Code,
	string? Message, bool InThisProcess);

/// <summary>
/// What the server compiled for a process and what the compiler reported.
/// </summary>
/// <param name="Success">True when the compile succeeded, or the process needed no compile.</param>
/// <param name="ErrorMessage">Why the call failed.</param>
/// <param name="ProcessName">The process resolved.</param>
/// <param name="PackageName">The package compiled.</param>
/// <param name="PackageType"><c>general</c> or <c>assembly</c>.</param>
/// <param name="CompileRequired">False when the process carries no C#.</param>
/// <param name="Compiled">True when a compile ran.</param>
/// <param name="DurationMs">How long the compile took.</param>
/// <param name="Errors">The compiler errors reported, the process's own first; capped by the server.</param>
/// <param name="ErrorCount">The total number of errors, including any past the cap.</param>
/// <param name="RestartRequired">True when the compile succeeded but the compiled code runs only after the
/// application restarts - a .NET (Core) host. Reported by CrtProcessBuilder 1.6.6.145+, and derived from the
/// environment's <c>IsNetCore</c> registration when the package does not say.</param>
/// <param name="RestartUnknown">True when the package did not say whether a restart is needed and the
/// environment is not registered as .NET (Core): the fallback answered "no restart" without knowing the host.</param>
public sealed record CompileBusinessProcessResult(bool Success, string? ErrorMessage, string? ProcessName,
	string? PackageName, string? PackageType, bool CompileRequired, bool Compiled, long DurationMs,
	IReadOnlyList<CompileBusinessProcessError> Errors, int ErrorCount, bool RestartRequired = false,
	bool RestartUnknown = false);
