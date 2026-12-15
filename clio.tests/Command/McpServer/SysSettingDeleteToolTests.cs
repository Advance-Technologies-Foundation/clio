using System;
using System.Reflection;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using ModelContextProtocol.Server;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>ENG-108501: the MCP surface of delete-sys-setting.</summary>
[TestFixture]
[Property("Module", "McpServer")]
[Category("Unit")]
public sealed class SysSettingDeleteToolTests {

	[Test]
	[Description("The tool is marked destructive, not read-only and not idempotent, so hosts ask before running it.")]
	public void DeleteSysSetting_ShouldBeMarkedDestructive_WhenDiscovered() {
		// Arrange
		MethodInfo method = typeof(SysSettingDeleteTool).GetMethod(nameof(SysSettingDeleteTool.DeleteSysSetting));

		// Act
		McpServerToolAttribute attribute = method!.GetCustomAttribute<McpServerToolAttribute>();

		// Assert
		attribute!.Name.Should().Be("delete-sys-setting", because: "agents call it by this name");
		attribute.Destructive.Should().BeTrue(because: "the delete cannot be undone");
		attribute.ReadOnly.Should().BeFalse(because: "the confirmed call writes");
		attribute.Idempotent.Should().BeFalse(because: "a repeated delete answers differently");
	}

	[Test]
	[Description("The tool resolves the deletion for the requested environment and returns its result unchanged.")]
	public void DeleteSysSetting_ShouldReturnTheDeletionResult_WhenTheEnvironmentResolves() {
		// Arrange
		ISysSettingDeletion deletion = Substitute.For<ISysSettingDeletion>();
		DeleteSysSettingArgs args = new("dev", "UsrA");
		SysSettingDeleteResult expected = new(false, SysSettingDeleteStatuses.NeedsUserConfirmation, "UsrA");
		deletion.Delete(args).Returns(expected);
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<ISysSettingDeletion>(Arg.Is<EnvironmentOptions>(options => options.Environment == "dev"))
			.Returns(deletion);
		SysSettingDeleteTool tool = new(resolver,
			new SysSettingFailureClassifier(Substitute.For<ILogger>(), new OperationCorrelationIdProvider()));

		// Act
		SysSettingDeleteResult result = tool.DeleteSysSetting(args);

		// Assert
		result.Should().BeSameAs(expected, because: "the tool adds nothing to the deletion's answer");
	}

	[Test]
	[Description("An environment that cannot be resolved answers unavailable with a classified failure instead of throwing.")]
	public void DeleteSysSetting_ShouldReturnUnavailable_WhenTheEnvironmentCannotBeResolved() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<ISysSettingDeletion>(Arg.Any<EnvironmentOptions>())
			.Returns(_ => throw new InvalidOperationException("Environment 'nope' is not registered."));
		SysSettingDeleteTool tool = new(resolver,
			new SysSettingFailureClassifier(Substitute.For<ILogger>(), new OperationCorrelationIdProvider()));

		// Act
		SysSettingDeleteResult result = tool.DeleteSysSetting(new DeleteSysSettingArgs("nope", "UsrA"));

		// Assert
		result.Success.Should().BeFalse(because: "nothing could be read or deleted");
		result.Status.Should().Be(SysSettingDeleteStatuses.Unavailable, because: "the environment was not reached");
		result.Deleted.Should().BeFalse(because: "no write was sent");
		result.CorrelationId.Should().NotBeNullOrWhiteSpace(because: "a failure always carries a correlation id");
	}
}
