using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Xml;
using Clio.Common;
using Clio.Package;
using Clio.Workspace;
using Clio.Workspaces;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;
using AbstractionsFileSystem = System.IO.Abstractions.FileSystem;

namespace Clio.Tests.Package;

/// <summary>
/// Exercises <see cref="UiProjectCreator"/> against the <b>real</b> shipped templates
/// (<c>tpl/esproj.tpl</c>, <c>tpl/ui-project</c>, <c>tpl/workspace/MainSolution.slnx</c>) and a real
/// filesystem in a temp workspace, then asserts the four esproj-integration artifacts on disk.
/// This is the test that catches a malformed template or a not-copied-to-output template.
/// </summary>
[TestFixture]
[Category("Integration")]
[Property("Module", "Package")]
public class UiProjectCreatorIntegrationTests {

	#region Constants: Private

	private const string ProjectName = "rss_reader";
	private const string PackageName = "UsrRssReader";
	private const string VendorPrefix = "usr";

	#endregion

	#region Fields: Private

	private string _tempDir;
	private UiProjectCreator _creator;
	private IWorkingDirectoriesProvider _workingDirectoriesProvider;

	#endregion

	#region Methods: Public

	[SetUp]
	public void SetUp() {
		_tempDir = Path.Combine(Path.GetTempPath(), "clio-tests", Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(_tempDir);

		AbstractionsFileSystem abstractionsFileSystem = new();
		IFileSystem fileSystem = new FileSystem(abstractionsFileSystem);
		ILogger logger = Substitute.For<ILogger>();
		IWorkingDirectoriesProvider workingDirectoriesProvider = new WorkingDirectoriesProvider(logger, abstractionsFileSystem);
		_workingDirectoriesProvider = workingDirectoriesProvider;
		ITemplateProvider templateProvider = new TemplateProvider(workingDirectoriesProvider, fileSystem);
		ISolutionCreator solutionCreator = new SolutionCreator(fileSystem, logger, templateProvider);

		IWorkspacePathBuilder pathBuilder = Substitute.For<IWorkspacePathBuilder>();
		pathBuilder.IsWorkspace.Returns(true);
		pathBuilder.RootPath.Returns(_tempDir);
		pathBuilder.PackagesFolderPath.Returns(Path.Combine(_tempDir, "packages"));
		pathBuilder.ProjectsFolderPath.Returns(Path.Combine(_tempDir, "projects"));
		pathBuilder.MainSolutionFolderPath.Returns(_tempDir);
		pathBuilder.MainSolutionPath.Returns(Path.Combine(_tempDir, "MainSolution.slnx"));

		_creator = new UiProjectCreator(
			new EnvironmentSettings(),
			Substitute.For<IWorkspace>(),
			Substitute.For<IApplicationPackageListProvider>(),
			Substitute.For<IPackageCreator>(),
			Substitute.For<IPackageDownloader>(),
			pathBuilder,
			templateProvider,
			workingDirectoriesProvider,
			fileSystem,
			solutionCreator,
			logger);
	}

	[TearDown]
	public void TearDown() {
		if (Directory.Exists(_tempDir)) {
			Directory.Delete(_tempDir, true);
		}
	}

	[Test]
	[Description("Preserves the complete existing package tree while scaffolding a UI project that targets it.")]
	public void Create_ShouldPreserveExistingPackageContent_WhenPackageIsReused() {
		// Arrange
		string packagePath = Path.Combine(_tempDir, "packages", PackageName);
		string descriptorPath = Path.Combine(packagePath, CreatioPackage.DescriptorName);
		string descriptorContent =
			$"{{\"Descriptor\":{{\"Name\":\"{PackageName}\",\"UId\":\"{Guid.NewGuid()}\",\"PackageVersion\":\"1.2.3\"}}}}";
		Dictionary<string, byte[]> originalPackageFiles = new() {
			[descriptorPath] = System.Text.Encoding.UTF8.GetBytes(descriptorContent),
			[Path.Combine(packagePath, "Schemas", "ExistingSchema", "schema.json")] =
				System.Text.Encoding.UTF8.GetBytes("{\"existing\":true}"),
			[Path.Combine(packagePath, "Data", "ExistingData", "data.json")] =
				System.Text.Encoding.UTF8.GetBytes("{\"rows\":[1]}"),
			[Path.Combine(packagePath, "DataBinding", "ExistingBinding", "binding.json")] =
				System.Text.Encoding.UTF8.GetBytes("{\"bound\":true}"),
			[Path.Combine(packagePath, "Files", "existing.bin")] = [0x00, 0xFF, 0x10, 0x80]
		};
		foreach ((string path, byte[] content) in originalPackageFiles) {
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			File.WriteAllBytes(path, content);
		}

		// Act
		_creator.Create(ProjectName, PackageName, VendorPrefix, true, string.Empty, _ => false);

		// Assert
		string[] actualPackageFiles = Directory.GetFiles(packagePath, "*", SearchOption.AllDirectories);
		actualPackageFiles.Should().BeEquivalentTo(originalPackageFiles.Keys,
			because: "reusing a package must neither add nor remove package content");
		foreach ((string path, byte[] content) in originalPackageFiles) {
			File.ReadAllBytes(path).Should().Equal(content,
				because: "every existing package file must remain byte-for-byte equivalent");
		}
		File.Exists(Path.Combine(_tempDir, "projects", ProjectName, "package.json")).Should().BeTrue(
			because: "the Angular project should still be scaffolded when its host package already exists");
		string angularJsonPath = Path.Combine(_tempDir, "projects", ProjectName, "angular.json");
		JsonObject angularJson = JsonNode.Parse(File.ReadAllText(angularJsonPath)).AsObject();
		string outputPath = angularJson["projects"]?[ProjectName]?["architect"]?["build"]?["options"]?
			["outputPath"]?.GetValue<string>();
		outputPath.Should().Be($"../../packages/{PackageName}/Files/src/js/{ProjectName}",
			because: "the empty project must emit its bundle into the reused package");
	}

	[Test]
	[Description("Generates all four esproj-integration artifacts from the real shipped templates.")]
	public void Create_Should_Produce_All_Esproj_Artifacts_From_Real_Templates() {
		// Act
		_creator.Create(ProjectName, PackageName, VendorPrefix, false, string.Empty, _ => false);

		// Assert — 1. esproj wrapper
		string esprojPath = Path.Combine(_tempDir, "projects", ProjectName, $"{ProjectName}.esproj");
		File.Exists(esprojPath).Should().BeTrue("the .esproj wrapper must be written next to package.json");
		string esprojContent = File.ReadAllText(esprojPath);
		esprojContent.Should().NotContain("<%", "all template tokens must be substituted");
		XmlDocument esprojDoc = new();
		Action loadEsproj = () => esprojDoc.LoadXml(esprojContent);
		loadEsproj.Should().NotThrow("the generated .esproj must be valid XML");
		esprojDoc.DocumentElement.GetAttribute("Sdk").Should()
			.Be("Microsoft.VisualStudio.JavaScript.Sdk", "the Sdk reference must be version-less (version lives in global.json)");
		// Forward slashes are used on every platform (POSIX-native, normalized by MSBuild on Windows).
		esprojContent.Should().Contain($"../../packages/{PackageName}/Files/src/js/{ProjectName}");

		// Assert — 2. global.json pins the JavaScript SDK
		string globalJsonPath = Path.Combine(_tempDir, "global.json");
		File.Exists(globalJsonPath).Should().BeTrue();
		JsonObject globalJson = JsonNode.Parse(File.ReadAllText(globalJsonPath)).AsObject();
		globalJson["msbuild-sdks"]["Microsoft.VisualStudio.JavaScript.Sdk"].GetValue<string>()
			.Should().Be("1.0.5581896");

		// Assert — 3. MainSolution.slnx has the esproj with a <Build /> element
		string solutionPath = Path.Combine(_tempDir, "MainSolution.slnx");
		File.Exists(solutionPath).Should().BeTrue();
		XmlDocument solutionDoc = new();
		solutionDoc.Load(solutionPath);
		// The .slnx stores the path produced by Path.GetRelativePath, which uses the OS separator
		// (backslash on Windows, forward slash on POSIX). Compare in C# rather than embedding a fixed
		// separator in an XPath predicate so the assertion holds on every platform.
		string expectedRelativePath = Path.Combine("projects", ProjectName, $"{ProjectName}.esproj");
		XmlNode esprojNode = FindProjectNode(solutionDoc, expectedRelativePath);
		esprojNode.Should().NotBeNull("the esproj must be registered in the main solution");
		esprojNode.SelectSingleNode("Build").Should()
			.NotBeNull("the empty <Build /> element forces participation in every solution configuration");

		// Assert — 4. package.json has a clean script with the substituted bundle path
		string packageJsonPath = Path.Combine(_tempDir, "projects", ProjectName, "package.json");
		File.Exists(packageJsonPath).Should().BeTrue();
		JsonObject packageJson = JsonNode.Parse(File.ReadAllText(packageJsonPath)).AsObject();
		string cleanScript = packageJson["scripts"]["clean"].GetValue<string>();
		cleanScript.Should().NotContain("<%distPath%>", "the dist path token must be substituted");
		cleanScript.Should().Contain("packages/UsrRssReader/Files/src/js/rss_reader");
	}

	[TestCase(false)]
	[TestCase(true)]
	[Description("Delegates Angular test-environment initialization to the configured Jest builder for every shipped UI template.")]
	public void Create_ShouldDelegateAngularTestEnvironmentSetupToJestBuilder_WhenTemplateIsScaffolded(
		bool isEmpty) {
		// Arrange
		string projectPath = Path.Combine(_tempDir, "projects", ProjectName);

		// Act
		_creator.Create(ProjectName, PackageName, VendorPrefix, isEmpty, string.Empty, _ => false);

		// Assert
		string setupContent = File.ReadAllText(Path.Combine(projectPath, "setup-jest.ts"));
		setupContent.ReplaceLineEndings("\n").Trim().Should().Be(
			"// The @angular-builders/jest runner initializes Angular's test environment. Use npm test or ng test.\n" +
			"import '@angular/compiler';",
			because: "the generated setup should retain only project-specific compiler setup and document its runner-owned test environment");

		string jestConfig = File.ReadAllText(Path.Combine(projectPath, "jest.config.ts"));
		jestConfig.ReplaceLineEndings("\n").Trim().Should().Be(
			"import type { Config } from 'jest';\n\n" +
			"export default {\n" +
			"  preset: 'jest-preset-angular',\n" +
			"  setupFilesAfterEnv: ['<rootDir>/setup-jest.ts'],\n" +
			"} satisfies Config;",
			because: "the generated project should retain exactly one project-specific Jest setup extension point");

		JsonObject packageJson = JsonNode.Parse(File.ReadAllText(Path.Combine(projectPath, "package.json"))).AsObject();
		string testScript = packageJson["scripts"]?["test"]?.GetValue<string>();
		testScript.Should().Be("ng test",
			because: "the documented zero-spec exit behavior requires the package script to preserve Jest's default result");

		JsonObject angularJson = JsonNode.Parse(File.ReadAllText(Path.Combine(projectPath, "angular.json"))).AsObject();
		JsonNode testTarget = angularJson["projects"]?[ProjectName]?["architect"]?["test"];
		string testBuilder = testTarget?["builder"]?.GetValue<string>();
		string configPath = testTarget?["options"]?["config"]?.GetValue<string>();
		string testTsConfig = testTarget?["options"]?["tsConfig"]?.GetValue<string>();
		testBuilder.Should().Be("@angular-builders/jest:run",
			because: "the builder must remain the single owner of Angular test-environment initialization");
		configPath.Should().Be("jest.config.ts",
			because: "the builder must load the project-specific setup extension point");
		testTsConfig.Should().Be("tsconfig.spec.json",
			because: "the builder must compile specs with the generated test TypeScript configuration");
	}


	[TestCase(true)]
	[TestCase(false)]
	[Description("Scaffolds the current shipped template, not a legacy snapshot, when Creatio 10.0.0 is requested.")]
	public void Create_ShouldScaffoldCurrentTemplate_WhenCreatio10IsRequested(bool isEmpty) {
		// Arrange
		string templateFolderName = isEmpty ? "ui-project-Empty" : "ui-project";
		string shippedPackageJsonPath = Path.Combine(
			_workingDirectoriesProvider.GetTemplateFolderPath(templateFolderName), "package.json");
		JsonNode shippedDependencies = JsonNode.Parse(File.ReadAllText(shippedPackageJsonPath))?["dependencies"];
		shippedDependencies.Should().NotBeNull(
			because: "the comparison below is meaningful only when the shipped template declares dependencies");

		// Act
		_creator.Create(ProjectName, PackageName, VendorPrefix, isEmpty, "10.0.0", _ => false);

		// Assert
		string projectPath = Path.Combine(_tempDir, "projects", ProjectName);
		JsonNode generatedDependencies =
			JsonNode.Parse(File.ReadAllText(Path.Combine(projectPath, "package.json")))?["dependencies"];
		JsonNode.DeepEquals(generatedDependencies, shippedDependencies).Should().BeTrue(
			because: "Creatio 10.0.0 is newer than every legacy snapshot, so it must get the current template's SDK and Angular line");
	}

	[TestCase("10.1", true)]
	[TestCase("10.1", false)]
	[TestCase("10.2.565", false)]
	[TestCase("10.0.0", true)]
	[TestCase("10.0.0", false)]
	[TestCase("8.3.4", false)]
	[TestCase("", false)]
	[Description("Declares and locks @creatio-devkit/common and @creatio/interface-designer ^0.1001.0 for Creatio 10.1 and later, and keeps ^0.1000.3 for Creatio 8.3.4, 10.0 and an omitted version; the transitive @creatio/base is locked on the same line.")]
	public void Create_ShouldPinDevkitLineByCreatioVersion_WhenCurrentTemplateIsUsed(string creatioVersion, bool isEmpty) {
		// Arrange
		Version requested = string.IsNullOrEmpty(creatioVersion) ? null : Version.Parse(creatioVersion);
		bool expectsDevkit1001 = requested is not null && requested >= new Version(10, 1);
		string expectedRange = expectsDevkit1001 ? "^0.1001.0" : "^0.1000.3";
		string expectedLockedVersion = expectsDevkit1001 ? "0.1001.0" : "0.1000.3";

		// Act
		_creator.Create(ProjectName, PackageName, VendorPrefix, isEmpty, creatioVersion, _ => false);

		// Assert
		string projectPath = Path.Combine(_tempDir, "projects", ProjectName);
		JsonNode dependencies = JsonNode.Parse(File.ReadAllText(Path.Combine(projectPath, "package.json")))?["dependencies"];
		string lockContent = File.ReadAllText(Path.Combine(projectPath, "package-lock.json"));
		JsonNode lockPackages = JsonNode.Parse(lockContent)?["packages"];
		foreach (string sdkPackage in new[] { "@creatio-devkit/common", "@creatio/interface-designer" }) {
			string declaredRange = dependencies?[sdkPackage]?.GetValue<string>();
			string lockRootRange = lockPackages?[""]?["dependencies"]?[sdkPackage]?.GetValue<string>();
			string lockedVersion = lockPackages?[$"node_modules/{sdkPackage}"]?["version"]?.GetValue<string>();
			declaredRange.Should().Be(expectedRange,
				because: "Creatio 10.1+ needs the devkit line that ships the styling and token AI guides, while 8.3.4 and 10.0 keep the 0.1000 line");
			lockRootRange.Should().Be(expectedRange,
				because: "the lockfile root must declare the same range as package.json, or npm ci refuses the project");
			lockedVersion.Should().Be(expectedLockedVersion,
				because: "the lockfile must resolve the declared range so npm ci installs the intended devkit");
		}
		string lockedBaseVersion = lockPackages?["node_modules/@creatio/base"]?["version"]?.GetValue<string>();
		lockedBaseVersion.Should().Be(expectedLockedVersion,
			because: "@creatio/base is a transitive dependency of the SDK packages and must stay on the same devkit line, or interface-designer runs against a mismatched base");
		lockContent.Should().NotContain("<%", because: "every template token in the lockfile must be substituted");
		string lockRootName = lockPackages?[""]?["name"]?.GetValue<string>();
		lockRootName.Should().Be(ProjectName, because: "the lockfile root must carry the generated project name");
		File.Exists(Path.Combine(projectPath, "angular.json")).Should().BeTrue(
			because: "the overlay replaces only the dependency files and keeps the rest of the current template");
	}

	[TestCase("ui-project")]
	[TestCase("ui-project-Empty")]
	[Description("Keeps the devkit 0.1001 overlay package.json and package-lock.json (every packages entry) identical to the current template except for the SDK packages, so neither a template dependency bump nor a lockfile-only change can silently skip Creatio 10.1+ projects.")]
	public void Devkit1001Overlay_ShouldDifferFromCurrentTemplateOnlyInSdkPackages(string templateFolderName) {
		// Arrange
		string templatePath = _workingDirectoriesProvider.GetTemplateFolderPath(templateFolderName);
		string overlayPath = _workingDirectoriesProvider.GetTemplateFolderPath("ui-project-devkit-0.1001");
		JsonObject templatePackageJson = JsonNode.Parse(File.ReadAllText(Path.Combine(templatePath, "package.json"))).AsObject();
		JsonObject overlayPackageJson = JsonNode.Parse(File.ReadAllText(Path.Combine(overlayPath, "package.json"))).AsObject();
		JsonObject templateLock = JsonNode.Parse(File.ReadAllText(Path.Combine(templatePath, "package-lock.json"))).AsObject();
		JsonObject overlayLock = JsonNode.Parse(File.ReadAllText(Path.Combine(overlayPath, "package-lock.json"))).AsObject();
		string[] sdkPackages = ["@creatio-devkit/common", "@creatio/interface-designer"];
		string[] sdkLockEntries = ["node_modules/@creatio-devkit/common", "node_modules/@creatio/interface-designer",
			"node_modules/@creatio/base"];

		// Act
		foreach (string sdkPackage in sdkPackages) {
			templatePackageJson["dependencies"]!.AsObject().Remove(sdkPackage);
			overlayPackageJson["dependencies"]!.AsObject().Remove(sdkPackage);
			templateLock["packages"]![""]!["dependencies"]!.AsObject().Remove(sdkPackage);
			overlayLock["packages"]![""]!["dependencies"]!.AsObject().Remove(sdkPackage);
		}
		foreach (string lockEntry in sdkLockEntries) {
			templateLock["packages"]!.AsObject().Remove(lockEntry);
			overlayLock["packages"]!.AsObject().Remove(lockEntry);
		}

		// Assert
		JsonNode.DeepEquals(overlayPackageJson, templatePackageJson).Should().BeTrue(
			because: "a dependency change in the current template must be repeated in the overlay, or Creatio 10.1+ projects keep the old set");
		JsonNode.DeepEquals(overlayLock, templateLock).Should().BeTrue(
			because: "the overlay lockfile must be the template lockfile regenerated only for the SDK packages; a lockfile-only change in the template (for example npm audit fix) must be repeated in the overlay");
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("Scaffolds a current-template project that bootstraps with zoneless change detection and ships no zone.js.")]
	public void Create_ShouldScaffoldZonelessProject_WhenCurrentTemplateIsUsed(bool isEmpty) {
		// Act
		_creator.Create(ProjectName, PackageName, VendorPrefix, isEmpty, string.Empty, _ => false);

		// Assert
		string projectPath = Path.Combine(_tempDir, "projects", ProjectName);
		JsonObject packageJson = JsonNode.Parse(File.ReadAllText(Path.Combine(projectPath, "package.json"))).AsObject();
		packageJson["dependencies"]?["zone.js"].Should().BeNull(
			because: "Creatio never loads a remote's polyfills, so a zone.js dependency would only mislead");
		packageJson["devDependencies"]?["zone.js"].Should().BeNull(
			because: "the generated tests run zoneless as well");

		JsonObject angularJson = JsonNode.Parse(File.ReadAllText(Path.Combine(projectPath, "angular.json"))).AsObject();
		JsonArray polyfills = angularJson["projects"]?[ProjectName]?["architect"]?["build"]?["options"]?
			["polyfills"]?.AsArray();
		polyfills.Should().NotBeNull().And.BeEmpty(
			because: "the build must not bundle zone.js as a polyfill");

		string remoteAppContext = File.ReadAllText(Path.Combine(projectPath, "src", "app", "remote-app-context.ts"));
		remoteAppContext.Should().Contain("provideZonelessChangeDetection()",
			because: "the remote module must render on a Creatio page that runs without zone.js");
	}

	[TestCase("8.0.10")]
	[TestCase("8.0.8")]
	[TestCase("8.0.3")]
	[Description("Points every legacy empty template's Angular build output at the hosting package, like the full template does.")]
	public void Create_ShouldEmitLegacyEmptyBundleIntoPackage_WhenLegacyCreatioVersionIsRequested(
		string creatioVersion) {
		// Arrange
		string expectedOutputPath = $"../../packages/{PackageName}/Files/src/js/{ProjectName}";

		// Act
		_creator.Create(ProjectName, PackageName, VendorPrefix, true, creatioVersion, _ => false);

		// Assert
		string angularJsonPath = Path.Combine(_tempDir, "projects", ProjectName, "angular.json");
		JsonObject angularJson = JsonNode.Parse(File.ReadAllText(angularJsonPath)).AsObject();
		string outputPath = angularJson["projects"]?[ProjectName]?["architect"]?["build"]?["options"]?
			["outputPath"]?.GetValue<string>();
		outputPath.Should().Be(expectedOutputPath,
			because: "the esproj BuildOutputFolder and the package deploy read the bundle from the hosting package, not from dist");
	}

	#endregion

	#region Methods: Private

	private static XmlNode FindProjectNode(XmlDocument solutionDoc, string relativePath) {
		foreach (XmlNode project in solutionDoc.SelectNodes("Solution/Project")) {
			if (project.Attributes?["Path"]?.Value == relativePath) {
				return project;
			}
		}
		return null;
	}

	#endregion

}
