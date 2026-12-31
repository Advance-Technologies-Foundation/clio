using System.Collections.Generic;
using System.IO.Abstractions.TestingHelpers;
using Clio.Command;
using Clio.Command.ChainItems;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Workspace;
using Clio.Workspaces;
using ErrorOr;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.ChainItems;

/// <summary>Where the configuration download that follows <c>add-package</c> takes its files from.</summary>
[TestFixture]
[Property("Module", "Command")]
public sealed class DconfChainItemTests : BaseClioModuleTests {

	private readonly IApplicationDownloader _site = Substitute.For<IApplicationDownloader>();
	private readonly IZipBasedApplicationDownloader _build = Substitute.For<IZipBasedApplicationDownloader>();
	private readonly ICredentialPassthroughToolGuard _guard = Substitute.For<ICredentialPassthroughToolGuard>();

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		_site.ClearReceivedCalls();
		_build.ClearReceivedCalls();
		containerBuilder.AddSingleton(_site);
		containerBuilder.AddSingleton(_build);
		containerBuilder.AddSingleton(_guard);
	}

	public override void Setup() {
		base.Setup();
		FileSystem.AddFile(Container.GetRequiredService<IWorkspacePathBuilder>().WorkspaceSettingsPath,
			new MockFileData("""{"Packages":["UsrProbe"]}"""));
	}

	[TestCase(true, 1)]
	[TestCase(false, 0)]
	[Description("A request that brings its own credentials names no environment and still gets the configuration of its site; a caller without a site gets none.")]
	public void Execute_ShouldDownloadFromTheSiteOfTheRequest_WhenNoEnvironmentIsNamed(bool isPassthrough, int downloads) {
		// Arrange
		_guard.IsPassthroughActive.Returns(isPassthrough);

		// Act
		ErrorOr<int> result = Resolve().Execute(new Dictionary<string, object>());

		// Assert
		result.Value.Should().Be(0, because: "a package can be added with and without a site");
		_site.ReceivedWithAnyArgs(downloads).Download();
	}

	[Test]
	[Description("A build the request names is where its configuration comes from.")]
	public void Execute_ShouldDownloadFromTheBuild_WhenTheRequestNamesOne() {
		// Arrange
		_guard.IsPassthroughActive.Returns(true);
		string build = FileSystem.Path.Combine(FileSystem.Path.GetTempPath(), "creatio.zip");
		FileSystem.AddFile(build, new MockFileData("build"));

		// Act
		Resolve().Execute(new Dictionary<string, object> { [nameof(AddPackageOptions.BuildZipPath)] = build });

		// Assert
		_build.Received(1).DownloadFromPath(build);
		_site.DidNotReceiveWithAnyArgs().Download();
	}

	private IFollowupUpChainItem Resolve() =>
		Container.GetRequiredKeyedService<IFollowupUpChainItem>(nameof(DconfChainItem));
}
