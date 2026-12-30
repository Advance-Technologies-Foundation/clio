using System;
using System.Text.RegularExpressions;
using Clio.Common;
using Clio.Package;

namespace Clio.Command;

/// <summary>
/// What happens after a user task was saved: the text that names the compile it still needs, and the build the
/// CLI verbs run themselves.
/// </summary>
internal static partial class UserTaskCompilation {

	// The name can come from the environment and goes into a command that an agent runs, so prose must not fit.
	[GeneratedRegex(@"^[\p{L}\p{N}_][\p{L}\p{N}_.\-]{0,127}\z", RegexOptions.CultureInvariant)]
	private static partial Regex PackageNamePattern();

	/// <summary>
	/// The exception that every answer naming the package compile of a user task has to state, because clio does not
	/// read the core version.
	/// </summary>
	internal const string OlderCoreAdvice =
		"on a core older than 10.2.261 call `compile-creatio` without `package-name` and `changed-only` instead";

	private static readonly TimeSpan BuildTimeout =
		TimeSpan.FromSeconds(CompilePackageOptions.DefaultWaitTimeoutSeconds);

	/// <summary>Says that a saved user task still needs a compile, and which call does it.</summary>
	/// <param name="packageName">Package that owns the task.</param>
	/// <param name="isNetCore">Whether the environment runs on .NET, where a compile needs a restart to take effect.</param>
	/// <returns>The text for the caller.</returns>
	/// <remarks>
	/// The sentence about older cores is always there, because clio does not read the core version here.
	/// </remarks>
	internal static string DescribeOwedCompile(string packageName, bool isNetCore) {
		string package = PackageNamePattern().IsMatch(packageName ?? string.Empty) ? packageName : "<package of the task>";
		string text = $"The user task cannot run {McpServer.Tools.CommandExecutionResult.CompileRequiredWarningMarker}: "
			+ $"call `compile-creatio package-name={package} changed-only=true` (CLI: `clio compile-package {package} "
			+ "--changed-only --wait`); " + OlderCoreAdvice + ".";
		return isNetCore
			? text + " This environment runs on .NET: after the compile the application must also be restarted "
				+ "(ask the user, then `restart-by-environment-name`); until then it runs the code it loaded at startup."
			: text + " After the build the site reloads by itself, usually within a few minutes; without `changed-only` it "
				+ "first rebuilds all its client content, which can take 15 minutes or more. Until then a new task fails with \"Could not load type\" and a changed task runs its "
				+ "previous code: wait and run again, do not repair the code for it.";
	}

	/// <summary>Builds the package of a saved user task and reports a failure without hiding that the task exists.</summary>
	/// <param name="packageBuilder">Builder that waits for the environment's verdict.</param>
	/// <param name="logger">Command output.</param>
	/// <param name="packageName">Package that owns the task.</param>
	/// <param name="taskName">The saved task.</param>
	/// <param name="isNetCore">Whether the environment runs on .NET, where the new code waits for a restart.</param>
	/// <returns><see langword="true"/> when the environment reported a successful build.</returns>
	internal static bool TryBuild(IPackageBuilder packageBuilder, ILogger logger, string packageName, string taskName,
		bool isNetCore) {
		logger.WriteInfo($"Building package '{packageName}'...");
		try {
			packageBuilder.Build([packageName], new PackageCompilationWaitOptions(BuildTimeout));
			if (isNetCore) {
				logger.WriteWarning("This environment runs on .NET: restart the application (`clio restart`) before you run "
					+ $"the user task '{taskName}'. Until then it runs the code it loaded at startup.");
			}
			return true;
		} catch (PackageCompilationException exception) {
			logger.WriteError($"{exception.Message} The user task '{taskName}' is saved. If its code does not compile, "
				+ "the configuration of this environment does not build for anybody: fix the code with "
				+ $"`clio update-schema --schema-name {taskName}` and compile again, or delete the task.");
			return false;
		} catch (Exception exception) when (SchemaDesignerHelper.IsTransportFailure(exception)
			|| exception is InvalidOperationException) {
			logger.WriteError($"The user task '{taskName}' is saved, but the result of the build of '{packageName}' is "
				+ $"unknown: {DescribeLostResult(exception)} Check `clio last-compilation-log` before you run "
				+ "the task or compile again.");
			return false;
		}
	}

	// Text that clio wrote is shown. Any other text can quote the environment, so only the type of that failure is shown.
	private static string DescribeLostResult(Exception exception) {
		bool isOwnText = exception is TimeoutException or PackageBuildNotConfirmedException;
		string text = isOwnText
			? exception.Message.TrimEnd('.')
			: "the build could not be followed";
		Exception cause = exception.GetBaseException();
		return isOwnText && ReferenceEquals(cause, exception) ? $"{text}." : $"{text} ({cause.GetType().Name}).";
	}
}
