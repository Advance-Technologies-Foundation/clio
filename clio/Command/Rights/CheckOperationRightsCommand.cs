using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text.RegularExpressions;
using Clio.Common;

namespace Clio.Command.Rights;

/// <summary>
/// Options for the MCP-only <c>check-operation-rights</c> operation.
/// </summary>
[SuppressMessage("Minor Code Smell", "S2094:Classes should not be empty",
	Justification = "Options carrier for the command; it inherits every argument it needs from EnvironmentOptions. "
		+ "Matches the other argument-free *Options types in clio/Command.")]
public class CheckOperationRightsOptions : EnvironmentOptions
{
}

/// <summary>
/// Reports, for each named system operation, whether the environment's user may execute it, through the native
/// <c>RightsService.GetCanExecuteOperation</c> endpoint. Reads only; it changes nothing on the site.
/// </summary>
public class CheckOperationRightsCommand : Command<CheckOperationRightsOptions>
{
	/// <summary>The most operation codes one call may ask about.</summary>
	internal const int MaxCodes = 20;

	private static readonly Regex CodePattern = new(@"\A[A-Za-z][A-Za-z0-9_]{1,63}\z", RegexOptions.CultureInvariant,
		TimeSpan.FromMilliseconds(100));

	/// <summary>
	/// The time one call may take for all its codes together: inside the parent's kill of a worker call, so a slow
	/// site ends as a structured failure, not a killed worker. As <c>odata-delete</c> bounds its call.
	/// </summary>
	internal static readonly TimeSpan CallBudget = TimeSpan.FromSeconds(100);

	private readonly ICreatioRightsClient _rightsClient;
	private readonly ILogger _logger;
	private readonly TimeProvider _clock;

	/// <summary>
	/// Initializes a new instance of the <see cref="CheckOperationRightsCommand"/> class.
	/// </summary>
	public CheckOperationRightsCommand(ICreatioRightsClient rightsClient, ILogger logger, TimeProvider? clock = null) {
		_rightsClient = rightsClient;
		_logger = logger;
		_clock = clock ?? TimeProvider.System;
	}

	/// <summary>
	/// Checks that <paramref name="codes"/> can be asked about: 1 to <see cref="MaxCodes"/> codes, each a letter
	/// followed by 1 to 63 letters, digits or underscores.
	/// </summary>
	/// <param name="codes">The operation codes as the caller sent them.</param>
	/// <returns>The refusal text, or <see langword="null"/> when every code is valid.</returns>
	public static string? Validate(IReadOnlyList<string?>? codes) {
		if (codes is null || codes.Count == 0) {
			return "codes is required: name 1 to " + MaxCodes + " system operation codes, for example CanManageSolution.";
		}
		if (codes.Count > MaxCodes) {
			return $"codes names {codes.Count} operations; ask about at most {MaxCodes} in one call.";
		}
		string[] invalid = codes.Where(code => code is null || !CodePattern.IsMatch(code))
			.Select(code => code is null ? "(null)" : $"'{Shorten(code)}'")
			.ToArray();
		return invalid.Length == 0
			? null
			: $"Not a system operation code: {string.Join(", ", invalid)}. A code is a letter followed by 1 to 63 "
				+ "letters, digits or underscores, for example CanManageSolution.";
	}

	/// <summary>
	/// Asks the site, for each distinct code, whether the environment's user may execute that operation.
	/// </summary>
	/// <param name="codes">Validated operation codes; see <see cref="Validate"/>.</param>
	/// <returns>Each distinct code, in the order first named, with the site's answer.</returns>
	public virtual IReadOnlyDictionary<string, bool> GetOperationRights(IReadOnlyList<string> codes) {
		string? refusal = Validate(codes);
		if (refusal is not null) {
			throw new ArgumentException(refusal, nameof(codes));
		}
		// One deadline for every code: each request's timeout is cut to what is left, and a request that would start
		// after it is not sent (TimeoutException), so the call answers success:false in time.
		CreatioRequestOptions requestOptions = new() { Deadline = new RequestDeadline(CallBudget, _clock) };
		// The site matches operation codes case-sensitively (a lowercase known code is refused), so only an exact
		// repeat is the same question.
		Dictionary<string, bool> rights = new(StringComparer.Ordinal);
		foreach (string code in codes.Distinct(StringComparer.Ordinal)) {
			// A reply without the answer throws: "the site did not answer" must never read as "no right".
			rights[code] = _rightsClient.GetCanExecuteOperationOrThrow(code, requestOptions);
		}
		return rights;
	}

	/// <inheritdoc />
	public override int Execute(CheckOperationRightsOptions options) {
		_logger.WriteError("check-operation-rights is available through the clio MCP server only.");
		return 1;
	}

	private static string Shorten(string code) => code.Length <= 40 ? code : code[..40] + "…";
}
