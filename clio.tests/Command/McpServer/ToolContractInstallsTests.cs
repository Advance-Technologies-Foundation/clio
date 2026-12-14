using System;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using System.Text;
using System.Text.Json;
using Clio.Command;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Project.NuGet;
using Clio.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// The <c>installs</c> field of the <c>install-process-builder</c> and <c>install-dashboards-migrator</c>
/// contracts: what package the tool installs, in which version, from where, so a host's approval card can name
/// it. The version is read from <see cref="IBundledPackageCatalog"/> when the contract is served, never from a
/// constant (spec/adr/adr-bundled-package-version-source-of-truth.md).
/// </summary>
[TestFixture]
[Property("Module", "McpServer")]
public sealed class ToolContractInstallsTests {

	private static readonly string[] ReadableInstallKeys = ["package", "version", "source", "clio-version"];

	private static readonly string[] UnreadableInstallKeys =
		["package", "version", "source", "clio-version", "version-unreadable"];

	private static IBundledPackageCatalog CatalogReading(string version) {
		IBundledPackageCatalog catalog = Substitute.For<IBundledPackageCatalog>();
		catalog.IsBundled(Arg.Any<string>()).Returns(call =>
			call.Arg<string>() is BundledPackages.ProcessBuilderPackageName
				or BundledPackages.DashboardsMigratorPackageName);
		catalog.ArchiveExists(Arg.Any<string>()).Returns(true);
		catalog.TryGetVersion(Arg.Any<string>(), out Arg.Any<PackageVersion>(), out Arg.Any<string>())
			.Returns(call => {
				call[1] = PackageVersion.ParseVersion(version);
				call[2] = null;
				return true;
			});
		return catalog;
	}

	private static IBundledPackageCatalog CatalogFailingWith(string diagnosis) {
		IBundledPackageCatalog catalog = Substitute.For<IBundledPackageCatalog>();
		catalog.IsBundled(Arg.Any<string>()).Returns(true);
		catalog.ArchiveExists(Arg.Any<string>()).Returns(false);
		catalog.TryGetVersion(Arg.Any<string>(), out Arg.Any<PackageVersion>(), out Arg.Any<string>())
			.Returns(call => {
				call[1] = null;
				call[2] = diagnosis;
				return false;
			});
		return catalog;
	}

	private static JsonElement ServeContract(IBundledPackageCatalog catalog, string toolName, string? detail) {
		ToolContractGetTool tool = new(null, bundledPackageCatalog: catalog);
		ToolContractGetResponse response = tool.GetToolContracts(new ToolContractGetArgs([toolName], detail));
		response.Success.Should().BeTrue(because: $"{toolName} has a curated contract");
		using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(response));
		return document.RootElement.GetProperty("tools")[0].Clone();
	}

	private static string[] KeysOf(JsonElement element) =>
		element.EnumerateObject().Select(property => property.Name).ToArray();

	[TestCase(InstallProcessBuilderTool.InstallProcessBuilderToolName, BundledPackages.ProcessBuilderPackageName, null)]
	[TestCase(InstallProcessBuilderTool.InstallProcessBuilderToolName, BundledPackages.ProcessBuilderPackageName, "full")]
	[TestCase(InstallProcessBuilderTool.InstallProcessBuilderToolName, BundledPackages.ProcessBuilderPackageName, "short")]
	[TestCase(InstallDashboardsMigratorTool.InstallDashboardsMigratorToolName, BundledPackages.DashboardsMigratorPackageName, null)]
	[TestCase(InstallDashboardsMigratorTool.InstallDashboardsMigratorToolName, BundledPackages.DashboardsMigratorPackageName, "full")]
	[TestCase(InstallDashboardsMigratorTool.InstallDashboardsMigratorToolName, BundledPackages.DashboardsMigratorPackageName, "short")]
	[Category("Unit")]
	[Description("The contract of a tool that installs a bundled package names the package, the catalog's version, source bundled and clio's version under installs, in the default, full and short forms alike.")]
	public void GetToolContracts_ShouldNameTheBundledPackage_WhenTheToolInstallsOne(
		string toolName, string packageName, string? detail) {
		// Arrange
		IBundledPackageCatalog catalog = CatalogReading("9.9.9.9");

		// Act
		JsonElement contract = ServeContract(catalog, toolName, detail);

		// Assert
		contract.TryGetProperty("installs", out JsonElement installs).Should().BeTrue(
			because: "a host shows the approval card from the contract, so the contract must say what gets installed");
		installs.GetArrayLength().Should().Be(1, because: "each of these tools installs exactly one package");
		JsonElement install = installs[0];
		KeysOf(install).Should().Equal(ReadableInstallKeys,
			because: "the wire names are the agreed shape and version-unreadable appears only when the version could not be read");
		install.GetProperty("package").GetString().Should().Be(packageName);
		install.GetProperty("version").GetString().Should().Be("9.9.9.9",
			because: "the version comes from the catalog at lookup time; 9.9.9.9 is in no archive and no constant");
		install.GetProperty("source").GetString().Should().Be("bundled");
		install.GetProperty("clio-version").GetString().Should().Be(ClioAssemblyVersion.Current,
			because: "the host names the clio build that carries the archive");
		if (detail == ToolContractShortForm.ShortDetail) {
			contract.GetProperty("detail").GetString().Should().Be(ToolContractShortForm.ShortDetail,
				because: "anti-vacuity: this case must exercise the short form");
		}
	}

	[Test]
	[Category("Unit")]
	[Description("The installs version follows the catalog on every lookup: a second lookup after the catalog answers differently reports the new version, so no static cache pins the first one.")]
	public void GetToolContracts_ShouldReadTheVersionOnEveryLookup_WhenTheCatalogAnswerChanges() {
		// Arrange
		IBundledPackageCatalog catalog = CatalogReading("9.9.9.9");
		string toolName = InstallProcessBuilderTool.InstallProcessBuilderToolName;
		JsonElement first = ServeContract(catalog, toolName, null);
		catalog.TryGetVersion(Arg.Any<string>(), out Arg.Any<PackageVersion>(), out Arg.Any<string>())
			.Returns(call => {
				call[1] = PackageVersion.ParseVersion("9.9.9.10");
				call[2] = null;
				return true;
			});

		// Act
		JsonElement second = ServeContract(catalog, toolName, null);

		// Assert
		first.GetProperty("installs")[0].GetProperty("version").GetString().Should().Be("9.9.9.9");
		second.GetProperty("installs")[0].GetProperty("version").GetString().Should().Be("9.9.9.10",
			because: "the archive can be swapped without a rebuild, so the contract must report the catalog's current answer");
	}

	[TestCase(InstallProcessBuilderTool.InstallProcessBuilderToolName, BundledPackages.ProcessBuilderPackageName, null)]
	[TestCase(InstallProcessBuilderTool.InstallProcessBuilderToolName, BundledPackages.ProcessBuilderPackageName, "short")]
	[TestCase(InstallDashboardsMigratorTool.InstallDashboardsMigratorToolName, BundledPackages.DashboardsMigratorPackageName, null)]
	[TestCase(InstallDashboardsMigratorTool.InstallDashboardsMigratorToolName, BundledPackages.DashboardsMigratorPackageName, "short")]
	[Category("Unit")]
	[Description("When the archive is missing or its descriptor unreadable, installs keeps the package with version null and carries the catalog's diagnosis in version-unreadable.")]
	public void GetToolContracts_ShouldCarryTheCatalogDiagnosis_WhenTheVersionIsUnreadable(
		string toolName, string packageName, string? detail) {
		// Arrange
		string diagnosis = $"This clio installation does not carry the bundled {packageName} archive. Reinstall or update clio itself.";
		IBundledPackageCatalog catalog = CatalogFailingWith(diagnosis);

		// Act
		JsonElement contract = ServeContract(catalog, toolName, detail);

		// Assert
		JsonElement install = contract.GetProperty("installs")[0];
		KeysOf(install).Should().Equal(UnreadableInstallKeys,
			because: "version stays on the wire as null and version-unreadable joins it only in this case");
		install.GetProperty("package").GetString().Should().Be(packageName);
		install.GetProperty("version").ValueKind.Should().Be(JsonValueKind.Null,
			because: "a version the archive does not back must not be shown to the user");
		install.GetProperty("version-unreadable").GetString().Should().Be(diagnosis,
			because: "the catalog's diagnosis is the user-facing explanation, passed through unchanged");
		install.GetProperty("source").GetString().Should().Be("bundled");
	}

	[Test]
	[Category("Unit")]
	[Description("A catalog that throws does not fail the contract lookup and does not leak the exception text: version is null and version-unreadable says the version could not be read.")]
	public void GetToolContracts_ShouldNotLeakExceptionText_WhenTheCatalogThrows() {
		// Arrange
		IBundledPackageCatalog catalog = Substitute.For<IBundledPackageCatalog>();
		catalog.IsBundled(Arg.Any<string>()).Returns(true);
		catalog.TryGetVersion(Arg.Any<string>(), out Arg.Any<PackageVersion>(), out Arg.Any<string>())
			.Returns(_ => throw new InvalidOperationException("secret-stack-detail"));

		// Act
		JsonElement contract = ServeContract(catalog, InstallProcessBuilderTool.InstallProcessBuilderToolName, null);

		// Assert
		JsonElement install = contract.GetProperty("installs")[0];
		install.GetProperty("version").ValueKind.Should().Be(JsonValueKind.Null);
		string reason = install.GetProperty("version-unreadable").GetString();
		reason.Should().Contain(BundledPackages.ProcessBuilderPackageName);
		reason.Should().NotContain("secret-stack-detail",
			because: "the field is shown to a user; a raw exception message is not an explanation");
	}

	[TestCase(null)]
	[TestCase("full")]
	[TestCase("short")]
	[Category("Unit")]
	[Description("A contract of a tool that installs no bundled package carries no installs field, even when the catalog is available.")]
	public void GetToolContracts_ShouldOmitInstalls_WhenTheToolInstallsNoBundledPackage(string? detail) {
		// Arrange
		IBundledPackageCatalog catalog = CatalogReading("9.9.9.9");

		// Act
		JsonElement contract = ServeContract(catalog, InstallApplicationTool.InstallApplicationToolName, detail);

		// Assert
		contract.TryGetProperty("installs", out _).Should().BeFalse(
			because: "install-application installs what the caller names, not a package clio carries, and every other "
				+ "contract's wire shape stays unchanged");
	}

	[Test]
	[Category("Unit")]
	[Description("The installs field fits the inline reply budget for a default lookup even with a long unreadable diagnosis.")]
	public void GetToolContracts_ShouldFitTheInlineBudget_WhenTheDiagnosisIsLong() {
		// Arrange
		string diagnosis = "The bundled CrtProcessBuilder archive at '" + new string('x', 400)
			+ "/CrtProcessBuilder.gz' could not be read. Reinstall or update clio itself.";
		ToolContractGetTool tool = new(null, bundledPackageCatalog: CatalogFailingWith(diagnosis));

		// Act
		string[] toolNames = [
			InstallProcessBuilderTool.InstallProcessBuilderToolName,
			InstallDashboardsMigratorTool.InstallDashboardsMigratorToolName
		];
		int[] sizes = toolNames.Select(name => Encoding.UTF8.GetByteCount(
			JsonSerializer.Serialize(tool.GetToolContracts(new ToolContractGetArgs([name]))))).ToArray();

		// Assert
		sizes.Should().OnlyContain(size => size <= ToolContractShortForm.InlineReplyBudgetBytes,
			because: "a default named lookup must stay inline");
	}

	[Test]
	[Category("Unit")]
	[Description("get-tool-contract resolved from the DI graph is handed the bundled-package catalog, so a served install-process-builder contract carries installs.")]
	public void Register_ShouldHandTheCatalogToGetToolContract_WhenResolvedFromTheContainer() {
		// Arrange
		MockFileSystem fileSystem = TestFileSystem.MockFileSystem();
		using ServiceProvider provider = (ServiceProvider)new BindingsModule(fileSystem)
			.Register(profile: BindingsModuleRegistrationProfile.Bootstrap, registerMcpHost: true);
		ToolContractGetTool tool = provider.GetRequiredService<ToolContractGetTool>();

		// Act
		ToolContractDefinition contract = tool.GetToolContracts(
				new ToolContractGetArgs([InstallProcessBuilderTool.InstallProcessBuilderToolName]))
			.Tools!.Single();

		// Assert
		contract.Installs.Should().ContainSingle(because: "the container must hand the catalog to the tool")
			.Which.Package.Should().Be(BundledPackages.ProcessBuilderPackageName);
		ToolContractInstall install = contract.Installs!.Single();
		(install.Version is not null ^ install.VersionUnreadable is not null).Should().BeTrue(
			because: "either the version was read or the reason it was not is given, never both and never neither");
	}
}
