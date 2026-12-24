using System;
using System.Net.Http;
using Clio.Command;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests
{
    [TestFixture]
    [Category("Unit")]
    [Property("Module", "Core")]
    [Description("Unit tests confirming RemoteCommand no longer self-gates on cliogate; package requirements are now declarative ([RequiresPackage]) and enforced at the dispatch chokepoints, not inside RemoteCommand.Execute.")]
    public class RemoteCommandCliogateTests
    {
        private class TestOptions : RemoteCommandOptions { }

        private class TestRemoteCommand : RemoteCommand<TestOptions>
        {
            public bool RemoteCommandExecuted { get; private set; }

            public TestRemoteCommand(string servicePath, IClioGateway clioGateway)
            {
                ServicePath = servicePath;
                ClioGateWay = clioGateway;
                Logger = Substitute.For<ILogger>();
            }

            protected override void ExecuteRemoteCommand(TestOptions options) => RemoteCommandExecuted = true;
            protected override void ProceedResponse(string response, TestOptions options) { }
            protected override string ServicePath { get; set; }
        }

        [Test]
        [Description("RemoteCommand.Execute must run the remote command even for a cliogate ServicePath when no gateway is present, because the cliogate requirement is now enforced declaratively by [RequiresPackage] at the dispatch chokepoint, not inside RemoteCommand.")]
        public void Execute_ShouldRunRemoteCommand_WhenCliogateServicePathAndNoGateway()
        {
            // Arrange
            var cmd = new TestRemoteCommand("/rest/CreatioApiGateway/GetSysInfo", clioGateway: null);

            // Act
            var result = cmd.Execute(new TestOptions());

            // Assert
            result.Should().Be(0,
                because: "RemoteCommand no longer self-gates on cliogate; it must proceed regardless of gateway presence");
            cmd.RemoteCommandExecuted.Should().BeTrue(
                because: "the remote command must be dispatched without an inline cliogate pre-check");
        }

        [Test]
        [Description("RemoteCommand.Execute must never call IClioGateway.CheckCompatibleVersion, because the legacy inline version gate has been removed in favour of [RequiresPackage].")]
        public void Execute_ShouldNotCallCheckCompatibleVersion_WhenGatewayPresent()
        {
            // Arrange
            var gateway = Substitute.For<IClioGateway>();
            var cmd = new TestRemoteCommand("/rest/CreatioApiGateway/GetSysInfo", gateway);

            // Act
            cmd.Execute(new TestOptions());

            // Assert
            gateway.DidNotReceive().CheckCompatibleVersion(Arg.Any<string>());
        }

        [Test]
        [Description("RemoteCommand.Execute must run a non-cliogate ServicePath command as before, confirming the removed gate did not change the happy path.")]
        public void Execute_ShouldRunRemoteCommand_WhenServicePathDoesNotRequireCliogate()
        {
            // Arrange
            var cmd = new TestRemoteCommand("/api/SomeOtherService", clioGateway: null);

            // Act
            var result = cmd.Execute(new TestOptions());

            // Assert
            result.Should().Be(0,
                because: "a non-cliogate ServicePath was never gated and must still execute");
            cmd.RemoteCommandExecuted.Should().BeTrue(
                because: "the remote command must be dispatched normally");
        }
    }

    [TestFixture]
    [Category("Unit")]
    [Property("Module", "Command")]
    [Description("Reflection tests asserting the cliogate package requirement migrated from the legacy RemoteCommand gate onto the command options classes via [RequiresPackage].")]
    public class CliogateRequiresPackageAttributeTests
    {
        private const string ExpectedCliogateHint =
            ClioGateInstallHint.Text;

        private static RequiresPackageAttribute GetCliogateRequirement(Type optionsType)
            => (RequiresPackageAttribute[])optionsType.GetCustomAttributes(typeof(RequiresPackageAttribute), inherit: false)
                is { Length: > 0 } attrs
                ? System.Array.Find(attrs, a => string.Equals(a.Name, "cliogate", System.StringComparison.OrdinalIgnoreCase))
                : null;

        [Test]
        [Description("The shared cliogate hint names install-gate and the site restart and asks for the user's go-ahead, so every gate-dependent refusal leads an agent to offer the install and ask first (APD-21218).")]
        public void ClioGateInstallHint_ShouldNameInstallGate_AndWarnAboutTheRestart()
        {
            // Arrange & Act
            string hint = ClioGateInstallHint.Text;

            // Assert
            hint.Should().Contain("install-gate",
                because: "the refusal must name the tool that fixes it");
            hint.Should().Contain("restarts the site",
                because: "the user has to hear the cost before agreeing to the install");
            hint.Should().Contain("ask the user before installing",
                because: "a refusal means the install is needed, never that the user approved it");
            hint.Should().NotContain("retry",
                because: "the package checker already ends its message with retry, so the hint must not repeat it");
        }

        [Test]
        [Description("restore-workspace must stay without a [RequiresPackage] gate: the packages do not need cliogate, only their Autogenerated folders do, and ApplicationDownloader skips those with a warning. A gate would also refuse a workspace with no eligible packages and the create-workspace fallback.")]
        public void RestoreWorkspaceOptions_ShouldNotDeclareCliogateRequirement_BecauseTheRestoreWorksWithoutIt()
        {
            // Arrange & Act
            RequiresPackageAttribute requirement = GetCliogateRequirement(typeof(RestoreWorkspaceOptions));

            // Assert
            requirement.Should().BeNull(
                because: "a class-level gate turns a restore that works without cliogate into a refusal");
        }

        [TestCase(typeof(LockPackageOptions), "2.0.0.42")]
        [TestCase(typeof(Clio.Command.SqlScriptCommand.ExecuteSqlScriptOptions), "2.0.0.41")]
        [Test]
        [Description("Each migrated versioned command options class must declare [RequiresPackage(\"cliogate\", <version>)] so the requirement is enforced at the dispatch chokepoint.")]
        public void OptionsType_ShouldDeclareVersionedCliogateRequirement_WhenCommandWasMigrated(
            Type optionsType, string expectedVersion)
        {
            // Arrange & Act
            RequiresPackageAttribute requirement = GetCliogateRequirement(optionsType);

            // Assert
            requirement.Should().NotBeNull(
                because: $"{optionsType.Name} must carry the declarative cliogate requirement after migration");
            requirement!.Version.Should().Be(expectedVersion,
                because: "the migrated version must match the legacy ClioGateMinVersion value");
            requirement.Hint.Should().Be(ExpectedCliogateHint,
                because: "the cliogate install hint must be restored so the unmet-requirement error tells the user to run install-gate");
        }

        [Test]
        [Description("unlock-package requires the cliogate version that prevents SysPackage.Description overflow.")]
        public void UnlockPackageOptions_ShouldRequireCliogateVersion_AfterDescriptionOverflowFix()
        {
            // Arrange & Act
            RequiresPackageAttribute requirement = GetCliogateRequirement(typeof(UnlockPackageOptions));

            // Assert
            requirement.Should().NotBeNull(
                because: "unlock-package must reject a gate version that can overflow SysPackage.Description");
            requirement!.Version.Should().Be("2.0.0.48",
                because: "cliogate 2.0.0.48 introduced the bounded unlock description format");
            requirement.Hint.Should().Be(ExpectedCliogateHint,
                because: "the version failure must tell the user how to update cliogate");
        }

        [Test]
        [Description("import-schema requires the cliogate version that can call the schema importer of Creatio 10.3.1146 and later.")]
        public void ImportSchemaOptions_ShouldRequireCliogateVersion_AfterImporterContractFix()
        {
            // Arrange & Act
            RequiresPackageAttribute requirement = GetCliogateRequirement(typeof(ImportSchemaOptions));

            // Assert
            requirement.Should().NotBeNull(
                because: "import-schema must reject a gate that cannot bind the current platform importer");
            requirement!.Version.Should().Be("2.0.0.54",
                because: "older gates fail every import on Creatio 10.3.1146+ with a message that does not say to update cliogate");
            requirement.Hint.Should().Be(ExpectedCliogateHint,
                because: "the version failure must tell the user how to update cliogate");
        }

        [Test]
        [Description("show-package-file-content requires the path-confinement fix introduced in cliogate 2.0.0.47.")]
        public void ShowPackageFileContentOptions_ShouldDeclareVersionedCliogateRequirement_AfterPathConfinementFix()
        {
            // Arrange & Act
            RequiresPackageAttribute requirement = GetCliogateRequirement(typeof(ShowPackageFileContentOptions));

            // Assert
            requirement.Should().NotBeNull(
                because: "show-package-file-content requires cliogate to be installed");
            requirement!.Version.Should().Be("2.0.0.47",
                because: "older cliogate versions do not confine package file paths to the package Files directory");
            requirement.Hint.Should().Be(ExpectedCliogateHint,
                because: "the cliogate install hint must explain how to satisfy the versioned requirement");
        }

        [Test]
        [Description("get-info must NOT carry [RequiresPackage] because it degrades gracefully to ApplicationInfoService when cliogate is absent or old, instead of hard-failing.")]
        public void GetCreatioInfoCommandOptions_ShouldNotDeclareCliogateRequirement_BecauseItDegradesGracefully()
        {
            // Arrange & Act
            RequiresPackageAttribute requirement = GetCliogateRequirement(typeof(GetCreatioInfoCommandOptions));

            // Assert
            requirement.Should().BeNull(
                because: "get-info must stay reachable without cliogate and fall back to ApplicationInfoService");
        }
    }

    [TestFixture]
    [Category("Unit")]
    [Property("Module", "Core")]
    [Description("Unit tests for ServiceUri property in RemoteCommand.")]
    public class RemoteCommandServiceUriTests
    {
        private class TestOptions : RemoteCommandOptions { }

        private class TestRemoteCommand : RemoteCommand<TestOptions>
        {
            public TestRemoteCommand(EnvironmentSettings environmentSettings, string servicePath)
            {
                EnvironmentSettings = environmentSettings;
                ServicePath = servicePath;
                Logger = Substitute.For<ILogger>();
            }

            // Expose ServiceUri for testing
            public string GetServiceUri() => ServiceUri;

            protected override void ExecuteRemoteCommand(TestOptions options) { }
            protected override void ProceedResponse(string response, TestOptions options) { }
            protected override string ServicePath { get; set; }
        }

        [Test]
        [Description("ServiceUri should return absolute HTTP URL when ServicePath is absolute HTTP URL.")]
        public void ServiceUri_ShouldReturnAbsoluteUrl_WhenServicePathIsAbsoluteHttpUrl()
        {
            // Arrange
            var environmentSettings = new EnvironmentSettings
            {
                Uri = "http://localhost",
                IsNetCore = true
            };
            var servicePath = "http://example.com/api/service";
            var cmd = new TestRemoteCommand(environmentSettings, servicePath);

            // Act
            var result = cmd.GetServiceUri();

            // Assert
            result.Should().Be("http://example.com/api/service", "absolute HTTP URLs should be returned as-is");
        }

        [Test]
        [Description("ServiceUri should return absolute HTTPS URL when ServicePath is absolute HTTPS URL.")]
        public void ServiceUri_ShouldReturnAbsoluteUrl_WhenServicePathIsAbsoluteHttpsUrl()
        {
            // Arrange
            var environmentSettings = new EnvironmentSettings
            {
                Uri = "http://localhost",
                IsNetCore = true
            };
            var servicePath = "https://example.com/api/service";
            var cmd = new TestRemoteCommand(environmentSettings, servicePath);

            // Act
            var result = cmd.GetServiceUri();

            // Assert
            result.Should().Be("https://example.com/api/service", "absolute HTTPS URLs should be returned as-is");
        }

        [Test]
        [Description("ServiceUri should combine RootPath and ServicePath when ServicePath is relative and IsNetCore is true.")]
        public void ServiceUri_ShouldCombineRootPathAndServicePath_WhenServicePathIsRelativeAndIsNetCore()
        {
            // Arrange
            var environmentSettings = new EnvironmentSettings
            {
                Uri = "http://localhost:8080",
                IsNetCore = true
            };
            var servicePath = "/api/service";
            var cmd = new TestRemoteCommand(environmentSettings, servicePath);

            // Act
            var result = cmd.GetServiceUri();

            // Assert
            result.Should().Be("http://localhost:8080/api/service", "relative paths should be combined with RootPath for NetCore");
        }

        [Test]
        [Description("ServiceUri should combine RootPath with /0 and ServicePath when ServicePath is relative and IsNetCore is false.")]
        public void ServiceUri_ShouldCombineRootPathWithZeroAndServicePath_WhenServicePathIsRelativeAndIsNotNetCore()
        {
            // Arrange
            var environmentSettings = new EnvironmentSettings
            {
                Uri = "http://localhost:8080",
                IsNetCore = false
            };
            var servicePath = "/api/service";
            var cmd = new TestRemoteCommand(environmentSettings, servicePath);

            // Act
            var result = cmd.GetServiceUri();

            // Assert
            result.Should().Be("http://localhost:8080/0/api/service", "relative paths should be combined with RootPath/0 for non-NetCore");
        }

        [Test]
        [Description("ServiceUri should handle ServicePath without leading slash when IsNetCore is true.")]
        public void ServiceUri_ShouldHandleServicePathWithoutLeadingSlash_WhenIsNetCore()
        {
            // Arrange
            var environmentSettings = new EnvironmentSettings
            {
                Uri = "http://localhost:8080",
                IsNetCore = true
            };
            var servicePath = "api/service";
            var cmd = new TestRemoteCommand(environmentSettings, servicePath);

            // Act
            var result = cmd.GetServiceUri();

            // Assert
            result.Should().Be("http://localhost:8080api/service", "ServicePath without leading slash should be appended directly to RootPath");
        }

        [Test]
        [Description("ServiceUri should handle ServicePath without leading slash when IsNetCore is false.")]
        public void ServiceUri_ShouldHandleServicePathWithoutLeadingSlash_WhenIsNotNetCore()
        {
            // Arrange
            var environmentSettings = new EnvironmentSettings
            {
                Uri = "http://localhost:8080",
                IsNetCore = false
            };
            var servicePath = "api/service";
            var cmd = new TestRemoteCommand(environmentSettings, servicePath);

            // Act
            var result = cmd.GetServiceUri();

            // Assert
            result.Should().Be("http://localhost:8080/0api/service", "ServicePath without leading slash should be appended directly to RootPath/0");
        }

        [Test]
        [Description("ServiceUri should handle Uri with trailing slash and ServicePath with leading slash for NetCore.")]
        public void ServiceUri_ShouldHandleTrailingAndLeadingSlashes_WhenIsNetCore()
        {
            // Arrange
            var environmentSettings = new EnvironmentSettings
            {
                Uri = "http://localhost:8080/",
                IsNetCore = true
            };
            var servicePath = "/api/service";
            var cmd = new TestRemoteCommand(environmentSettings, servicePath);

            // Act
            var result = cmd.GetServiceUri();

            // Assert
            result.Should().Be("http://localhost:8080//api/service", "trailing and leading slashes should result in double slash");
        }

        [Test]
        [Description("ServiceUri should handle Uri with trailing slash and ServicePath with leading slash for non-NetCore.")]
        public void ServiceUri_ShouldHandleTrailingAndLeadingSlashes_WhenIsNotNetCore()
        {
            // Arrange
            var environmentSettings = new EnvironmentSettings
            {
                Uri = "http://localhost:8080/",
                IsNetCore = false
            };
            var servicePath = "/api/service";
            var cmd = new TestRemoteCommand(environmentSettings, servicePath);

            // Act
            var result = cmd.GetServiceUri();

            // Assert
            result.Should().Be("http://localhost:8080//0/api/service", "trailing slash on Uri should be preserved");
        }

        [Test]
        [Description("ServiceUri should not treat FTP URLs as absolute URLs.")]
        public void ServiceUri_ShouldNotTreatFtpAsAbsolute_WhenServicePathIsFtpUrl()
        {
            // Arrange
            var environmentSettings = new EnvironmentSettings
            {
                Uri = "http://localhost",
                IsNetCore = true
            };
            var servicePath = "ftp://example.com/file";
            var cmd = new TestRemoteCommand(environmentSettings, servicePath);

            // Act
            var result = cmd.GetServiceUri();

            // Assert
            result.Should().Be("http://localhostftp://example.com/file", "FTP URLs should not be treated as absolute and should be appended to RootPath");
        }

        [Test]
        [Description("ServiceUri should handle empty ServicePath for NetCore.")]
        public void ServiceUri_ShouldHandleEmptyServicePath_WhenIsNetCore()
        {
            // Arrange
            var environmentSettings = new EnvironmentSettings
            {
                Uri = "http://localhost:8080",
                IsNetCore = true
            };
            var servicePath = "";
            var cmd = new TestRemoteCommand(environmentSettings, servicePath);

            // Act
            var result = cmd.GetServiceUri();

            // Assert
            result.Should().Be("http://localhost:8080", "empty ServicePath should return RootPath for NetCore");
        }

        [Test]
        [Description("ServiceUri should handle empty ServicePath for non-NetCore.")]
        public void ServiceUri_ShouldHandleEmptyServicePath_WhenIsNotNetCore()
        {
            // Arrange
            var environmentSettings = new EnvironmentSettings
            {
                Uri = "http://localhost:8080",
                IsNetCore = false
            };
            var servicePath = "";
            var cmd = new TestRemoteCommand(environmentSettings, servicePath);

            // Act
            var result = cmd.GetServiceUri();

            // Assert
            result.Should().Be("http://localhost:8080/0", "empty ServicePath should return RootPath/0 for non-NetCore");
        }

        [Test]
        [Description("ServiceUri should handle complex relative paths with query strings for NetCore.")]
        public void ServiceUri_ShouldHandleComplexRelativePathsWithQueryStrings_WhenIsNetCore()
        {
            // Arrange
            var environmentSettings = new EnvironmentSettings
            {
                Uri = "https://example.com",
                IsNetCore = true
            };
            var servicePath = "/api/service?param1=value1&param2=value2";
            var cmd = new TestRemoteCommand(environmentSettings, servicePath);

            // Act
            var result = cmd.GetServiceUri();

            // Assert
            result.Should().Be("https://example.com/api/service?param1=value1&param2=value2", "query strings should be preserved in relative paths");
        }

        [Test]
        [Description("ServiceUri should handle complex relative paths with query strings for non-NetCore.")]
        public void ServiceUri_ShouldHandleComplexRelativePathsWithQueryStrings_WhenIsNotNetCore()
        {
            // Arrange
            var environmentSettings = new EnvironmentSettings
            {
                Uri = "https://example.com",
                IsNetCore = false
            };
            var servicePath = "/api/service?param1=value1&param2=value2";
            var cmd = new TestRemoteCommand(environmentSettings, servicePath);

            // Act
            var result = cmd.GetServiceUri();

            // Assert
            result.Should().Be("https://example.com/0/api/service?param1=value1&param2=value2", "query strings should be preserved in relative paths for non-NetCore");
        }

        [Test]
        [Description("ServiceUri should handle absolute URLs with port numbers.")]
        public void ServiceUri_ShouldHandleAbsoluteUrlsWithPortNumbers()
        {
            // Arrange
            var environmentSettings = new EnvironmentSettings
            {
                Uri = "http://localhost",
                IsNetCore = true
            };
            var servicePath = "http://example.com:8080/api/service";
            var cmd = new TestRemoteCommand(environmentSettings, servicePath);

            // Act
            var result = cmd.GetServiceUri();

            // Assert
            result.Should().Be("http://example.com:8080/api/service", "absolute URLs with port numbers should be returned as-is");
        }

        [Test]
        [Description("ServiceUri should handle absolute URLs with authentication.")]
        public void ServiceUri_ShouldHandleAbsoluteUrlsWithAuthentication()
        {
            // Arrange
            var environmentSettings = new EnvironmentSettings
            {
                Uri = "http://localhost",
                IsNetCore = true
            };
            var servicePath = "http://user:pass@example.com/api/service";
            var cmd = new TestRemoteCommand(environmentSettings, servicePath);

            // Act
            var result = cmd.GetServiceUri();

            // Assert
            result.Should().Be("http://user:pass@example.com/api/service", "absolute URLs with authentication should be returned as-is");
        }

        [Test]
        [Description("ServiceUri should handle absolute URLs with fragments.")]
        public void ServiceUri_ShouldHandleAbsoluteUrlsWithFragments()
        {
            // Arrange
            var environmentSettings = new EnvironmentSettings
            {
                Uri = "http://localhost",
                IsNetCore = true
            };
            var servicePath = "https://example.com/api/service#section";
            var cmd = new TestRemoteCommand(environmentSettings, servicePath);

            // Act
            var result = cmd.GetServiceUri();

            // Assert
            result.Should().Be("https://example.com/api/service#section", "absolute URLs with fragments should be returned as-is");
        }
    }
}
