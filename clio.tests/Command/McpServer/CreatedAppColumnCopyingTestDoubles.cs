using Clio.Command;
using Clio.Command.McpServer.Tools;
using NSubstitute;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// Test doubles for the column-copying step that <c>create-app</c> runs after CreateApp (APD-20255).
/// </summary>
internal static class CreatedAppColumnCopyingTestDoubles {

	/// <summary>
	/// Makes <paramref name="commandResolver"/> resolve a column-copying step that returns the created
	/// application unchanged, so a test of the tool's mapping sees the service result as it is.
	/// </summary>
	/// <returns>The substitute the resolver returns, for tests that assert on it.</returns>
	public static ICreatedAppColumnCopying PassCreatedAppThroughColumnCopying(this IToolCommandResolver commandResolver) {
		ICreatedAppColumnCopying columnCopying = Substitute.For<ICreatedAppColumnCopying>();
		columnCopying.SwitchOnCopying(Arg.Any<ApplicationInfoResult>(), Arg.Any<ApplicationOptionalTemplateData>(),
				Arg.Any<EnvironmentOptions>())
			.Returns(call => call.Arg<ApplicationInfoResult>());
		commandResolver.Resolve<ICreatedAppColumnCopying>(Arg.Any<EnvironmentOptions>()).Returns(columnCopying);
		return columnCopying;
	}
}
