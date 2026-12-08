using System.Collections.Generic;
using Acornima.Ast;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// The inputs of <see cref="PageBodyAstLinter.Lint(Script, PageLintOptions)"/> that only some callers have. The default
/// is what the save path knows: no request list, no page object beyond the body, no imported modules, a capped report.
/// </summary>
internal sealed record PageLintOptions {

	/// <summary>The options of a caller that knows nothing beyond the body.</summary>
	public static PageLintOptions Default { get; } = new();

	/// <summary>
	/// True to keep every finding. validate-page and the save warnings cap the report
	/// (<see cref="PageBodyAstLinter.MaxFindingsPerRule"/>, <see cref="PageBodyAstLinter.MaxFindingsTotal"/>);
	/// <c>lint-page</c> does not, because its caller decides on every finding.
	/// </summary>
	public bool Uncapped { get; init; }

	/// <summary>
	/// The <c>crt.*Request</c> names the platform documents for the target version. Null skips
	/// <c>undocumented-platform-api</c>: without the list nothing can be called undocumented.
	/// </summary>
	public IReadOnlySet<string> DocumentedRequests { get; init; }

	/// <summary>
	/// The entity the page opens records of. Null reads it from the body: the <c>entitySchemaName</c> of the primary
	/// data source in <c>modelConfig</c> / <c>modelConfigDiff</c>.
	/// </summary>
	public string PageEntity { get; init; }

	/// <summary>
	/// True for a list page: it opens no record, so a widget filtered to one record of the page's object is no pin.
	/// </summary>
	public bool ListPage { get; init; }

	/// <summary>
	/// The client modules the page imports, by their <c>define</c> name; null when they are not known (validate-page and
	/// the save paths). <c>field-change-saves-record</c> follows a call into one of them only when it is here, and
	/// <c>request-without-sender</c> runs only when this is set (an empty map means the page imports none).
	/// </summary>
	public IReadOnlyDictionary<string, Script> Modules { get; init; }
}
