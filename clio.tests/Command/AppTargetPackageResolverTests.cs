using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command;
using Clio.Common;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>
/// Unit coverage for <see cref="IAppTargetPackageResolver"/> (ENG-107381): the read-only prediction of the package
/// <c>AppManager.GetOrInitAppCurrentPackage</c> uses for an installed application, the editable current package
/// get-app-info falls back to, and the landing package read from the <c>SysModuleEntity_&lt;Code&gt;</c> binding.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class AppTargetPackageResolverTests : BaseClioModuleTests {
	private const string SelectUrl = "https://example.invalid/DataService/json/SyncReply/SelectQuery";
	private const string ApplicationId = "6e9f0c8d-2f86-4b0b-8a43-8f0a8e1b6f10";
	private const string Maintainer = "Customer";

	private IApplicationClient _client = null!;
	private IServiceUrlBuilder _serviceUrlBuilder = null!;
	private ISysSettingsManager _sysSettingsManager = null!;
	private IAppTargetPackageResolver _sut = null!;
	private readonly List<string> _requestBodies = [];

	[SetUp]
	public void SetUpResolver() {
		// Arrange
		_client = Substitute.For<IApplicationClient>();
		_serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Select).Returns(SelectUrl);
		_sysSettingsManager = Substitute.For<ISysSettingsManager>();
		_sysSettingsManager.GetSysSettingValueByCode("Maintainer").Returns(Maintainer);
		_sysSettingsManager.GetSysSettingValueByCode("BaseApplication").Returns(string.Empty);
		_requestBodies.Clear();
		_sut = Container.GetRequiredService<IAppTargetPackageResolver>();
	}

	[TearDown]
	public void TearDownResolver() {
		_client.ClearReceivedCalls();
		_sysSettingsManager.ClearReceivedCalls();
	}

	[Test]
	[Description("The BaseApplication app is predicted from the CurrentPackageId setting, resolved by SysPackage UId, without reading the app's package links.")]
	public void Predict_ShouldUseCurrentPackageIdPackage_WhenApplicationIsBaseApplication() {
		// Arrange
		const string currentPackageUId = "a00051f4-cde3-4f3f-b08e-c5ad1a5c735a";
		_sysSettingsManager.GetSysSettingValueByCode("BaseApplication").Returns(ApplicationId);
		_sysSettingsManager.GetSysSettingValueByCode("CurrentPackageId").Returns(currentPackageUId);
		RespondToSelects(sysPackageRows: $$"""[{"UId":"{{currentPackageUId}}","Name":"Custom"}]""");

		// Act
		AppTargetPackagePrediction prediction = Predict();

		// Assert
		prediction.Kind.Should().Be(AppTargetPackageKind.BaseApplicationCurrent,
			because: "the platform uses the CurrentPackageId package for the base application");
		prediction.PackageName.Should().Be("Custom",
			because: "the CurrentPackageId setting holds a SysPackage UId that resolves to this package");
		_requestBodies.Should().ContainSingle(body => body.Contains("\"rootSchemaName\":\"SysPackage\"", StringComparison.Ordinal)
				&& body.Contains("\"columnPath\":\"UId\"", StringComparison.Ordinal),
			because: "the setting must be resolved by UId, not by row Id");
		_requestBodies.Should().NotContain(body => body.Contains("SysPackageInInstalledApp", StringComparison.Ordinal),
			because: "the base application never consults its own package links");
	}

	[Test]
	[Description("An editable package linked as Current is the deterministic prediction, ahead of an editable primary package.")]
	public void Predict_ShouldReturnCurrentPackage_WhenEditableCurrentLinkExists() {
		// Arrange
		RespondToSelects(links: Links(
			Link("primary-uid", "UsrPrimary", primary: true),
			Link("current-uid", "UsrCurrent", current: true)));

		// Act
		AppTargetPackagePrediction prediction = Predict();

		// Assert
		prediction.Kind.Should().Be(AppTargetPackageKind.Current,
			because: "the platform returns the editable current link before looking at primary packages");
		prediction.PackageName.Should().Be("UsrCurrent", because: "that is the package linked as Current");
		prediction.IsDeterministic.Should().BeTrue(because: "exactly one package is predicted");
	}

	[Test]
	[Description("Several editable Current links resolve to the one that is also primary, as AppPackagesRepository.GetAppCurrentPackage keeps it and clears the others.")]
	public void Predict_ShouldReturnPrimaryCurrentPackage_WhenSeveralEditableCurrentLinksExist() {
		// Arrange
		RespondToSelects(links: Links(
			Link("other-uid", "UsrOther", current: true),
			Link("main-uid", "UsrMain", primary: true, current: true)));

		// Act
		AppTargetPackagePrediction prediction = Predict();

		// Assert
		prediction.Kind.Should().Be(AppTargetPackageKind.Current,
			because: "the platform keeps the primary package among several current links");
		prediction.PackageName.Should().Be("UsrMain", because: "it is the only current link that is also primary");
	}

	[Test]
	[Description("Several editable Current links with no single primary among them are ambiguous, because the platform then picks by row order.")]
	public void Predict_ShouldBeAmbiguous_WhenSeveralEditableCurrentLinksHaveNoSinglePrimary() {
		// Arrange
		RespondToSelects(links: Links(
			Link("first-uid", "UsrFirst", current: true),
			Link("second-uid", "UsrSecond", current: true)));

		// Act
		AppTargetPackagePrediction prediction = Predict();

		// Assert
		prediction.Kind.Should().Be(AppTargetPackageKind.Ambiguous,
			because: "row order, which clio cannot know, decides between equal current links");
		prediction.Candidates.Should().BeEquivalentTo(["UsrFirst", "UsrSecond"],
			because: "the refusal lists every candidate the platform could pick");
	}

	[Test]
	[Description("A Current link to a foreign (vendor-maintained or locked) package is ignored, so the editable primary package is predicted.")]
	public void Predict_ShouldIgnoreForeignCurrentPackage_WhenCurrentLinkIsNotEditable() {
		// Arrange
		RespondToSelects(links: Links(
			Link("work-uid", "Work", current: true, maintainer: "Terrasoft", installType: 1),
			Link("primary-uid", "UsrPrimary", primary: true)));

		// Act
		AppTargetPackagePrediction prediction = Predict();

		// Assert
		prediction.Kind.Should().Be(AppTargetPackageKind.Primary,
			because: "a foreign current package is not editable, so the platform falls through to the primary package");
		prediction.PackageName.Should().Be("UsrPrimary", because: "it is the only editable primary package");
	}

	[Test]
	[Description("Without an editable current link, a single editable primary package is the deterministic prediction.")]
	public void Predict_ShouldReturnPrimaryPackage_WhenSingleEditablePrimaryExists() {
		// Arrange
		RespondToSelects(links: Links(
			Link("primary-uid", "UsrPrimary", primary: true),
			Link("other-uid", "UsrOther")));

		// Act
		AppTargetPackagePrediction prediction = Predict();

		// Assert
		prediction.Kind.Should().Be(AppTargetPackageKind.Primary,
			because: "the platform picks the editable primary package before any other editable package");
		prediction.PackageUId.Should().Be("primary-uid", because: "the prediction carries the package UId too");
	}

	[Test]
	[Description("Without current or primary editable links, a single editable package is the deterministic prediction.")]
	public void Predict_ShouldReturnOnlyEditablePackage_WhenSingleEditablePackageExists() {
		// Arrange
		RespondToSelects(links: Links(
			Link("vendor-uid", "Work", primary: true, maintainer: "Terrasoft", installType: 1),
			Link("own-uid", "UsrOwn")));

		// Act
		AppTargetPackagePrediction prediction = Predict();

		// Assert
		prediction.Kind.Should().Be(AppTargetPackageKind.OnlyEditable,
			because: "the vendor primary package is not editable and only one editable package remains");
		prediction.PackageName.Should().Be("UsrOwn", because: "it is the only editable package of the app");
	}

	[Test]
	[Description("Several editable candidates without a current or primary link make the prediction ambiguous and list the candidates.")]
	public void Predict_ShouldBeAmbiguous_WhenSeveralEditablePackagesQualify() {
		// Arrange
		RespondToSelects(links: Links(Link("b-uid", "UsrBeta"), Link("a-uid", "UsrAlpha")));

		// Act
		AppTargetPackagePrediction prediction = Predict();

		// Assert
		prediction.Kind.Should().Be(AppTargetPackageKind.Ambiguous,
			because: "the platform picks the first editable package in storage order, which clio cannot predict");
		prediction.IsDeterministic.Should().BeFalse(because: "no single package can be named");
		prediction.Candidates.Should().Equal(["UsrAlpha", "UsrBeta"],
			because: "the refusal must name every package the platform could choose, in a stable order");
	}

	[Test]
	[Description("An application with no editable package predicts that the platform creates a new package.")]
	public void Predict_ShouldReturnNewPackage_WhenNoPackageIsEditable() {
		// Arrange
		RespondToSelects(links: Links(
			Link("work-uid", "Work", maintainer: "Terrasoft", installType: 1),
			Link("locked-uid", "UsrLocked", installType: 1)));

		// Act
		AppTargetPackagePrediction prediction = Predict();

		// Assert
		prediction.Kind.Should().Be(AppTargetPackageKind.NewPackage,
			because: "a vendor package and a locked package are both foreign to the platform");
		prediction.Describe().Should().Contain("new package",
			because: "a refusal must say the platform would create a new package");
	}

	[Test]
	[Description("A Maintainer system setting with trailing spaces still matches the package maintainer, because app creation trims both values, unlike the exact rule of the package-data commands.")]
	public void Predict_ShouldReturnCurrentPackage_WhenSystemMaintainerHasTrailingSpaces() {
		// Arrange
		_sysSettingsManager.GetSysSettingValueByCode("Maintainer").Returns($"{Maintainer}  ");
		RespondToSelects(links: Links(Link("current-uid", "UsrCurrent", current: true)));

		// Act
		AppTargetPackagePrediction prediction = Predict();

		// Assert
		prediction.Kind.Should().Be(AppTargetPackageKind.Current,
			because: "the setting is trimmed before it is compared, so the package stays editable");
		prediction.PackageName.Should().Be("UsrCurrent", because: "that is the editable package linked as Current");
	}

	[Test]
	[Description("A package maintainer with surrounding spaces still matches the Maintainer system setting, because app creation trims both values.")]
	public void Predict_ShouldReturnCurrentPackage_WhenPackageMaintainerHasSurroundingSpaces() {
		// Arrange
		RespondToSelects(links: Links(Link("current-uid", "UsrCurrent", current: true, maintainer: $" {Maintainer} ")));

		// Act
		AppTargetPackagePrediction prediction = Predict();

		// Assert
		prediction.Kind.Should().Be(AppTargetPackageKind.Current,
			because: "the package maintainer is trimmed before it is compared, so the package stays editable");
		prediction.PackageName.Should().Be("UsrCurrent", because: "that is the editable package linked as Current");
	}

	[Test]
	[Description("A blank Maintainer system setting makes nothing editable instead of matching every package with a blank maintainer.")]
	public void Predict_ShouldReturnNewPackage_WhenSystemMaintainerIsBlank() {
		// Arrange
		_sysSettingsManager.GetSysSettingValueByCode("Maintainer").Returns(string.Empty);
		RespondToSelects(links: Links(Link("blank-uid", "UsrBlank", maintainer: string.Empty)));

		// Act
		AppTargetPackagePrediction prediction = Predict();

		// Assert
		prediction.Kind.Should().Be(AppTargetPackageKind.NewPackage,
			because: "an unknown system maintainer cannot prove any package editable");
	}

	[Test]
	[Description("The prediction is read-only: every request is a DataService SelectQuery, so GetAppCurrentPackage (which initializes the current package) is never called.")]
	public void Predict_ShouldOnlySendSelectQueries_WhenPredicting() {
		// Arrange
		RespondToSelects(links: Links(Link("own-uid", "UsrOwn", current: true)));

		// Act
		_ = Predict();

		// Assert
		_client.Received().ExecutePostRequest(SelectUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(),
			Arg.Any<int>());
		_client.DidNotReceive().ExecutePostRequest(Arg.Is<string>(url => url != SelectUrl), Arg.Any<string>(),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("FindEditableCurrentPackage returns the editable Current link and ignores a foreign one.")]
	public void FindEditableCurrentPackage_ShouldReturnEditableCurrentLink_WhenOneExists() {
		// Arrange
		RespondToSelects(links: Links(
			Link("work-uid", "Work", current: true, maintainer: "Terrasoft", installType: 1),
			Link("own-uid", "UsrOwn", current: true)));

		// Act
		AppPackageReference? package = _sut.FindEditableCurrentPackage(_client, _serviceUrlBuilder,
			_sysSettingsManager, ApplicationId);

		// Assert
		package.Should().Be(new AppPackageReference("own-uid", "UsrOwn"),
			because: "only the editable current package can stand in for a missing primary package");
	}

	[Test]
	[Description("FindEditableCurrentPackage returns the base application's CurrentPackageId package without a Current link.")]
	public void FindEditableCurrentPackage_ShouldReturnCurrentPackageIdPackage_WhenBaseApplicationHasNoCurrentLink() {
		// Arrange
		const string currentPackageUId = "a00051f4-cde3-4f3f-b08e-c5ad1a5c735a";
		_sysSettingsManager.GetSysSettingValueByCode("BaseApplication").Returns(ApplicationId);
		_sysSettingsManager.GetSysSettingValueByCode("CurrentPackageId").Returns(currentPackageUId);
		RespondToSelects(sysPackageRows: $$"""[{"UId":"{{currentPackageUId}}","Name":"Custom","Maintainer":"{{Maintainer}}","InstallType":0}]""");

		// Act
		AppPackageReference? package = _sut.FindEditableCurrentPackage(_client, _serviceUrlBuilder,
			_sysSettingsManager, ApplicationId);

		// Assert
		package.Should().Be(new AppPackageReference(currentPackageUId, "Custom"),
			because: "the base application gets its current package from the system setting without a Current link");
	}

	[Test]
	[Description("FindEditableCurrentPackage agrees with Predict when exactly one of several editable Current links is also primary.")]
	public void FindEditableCurrentPackage_ShouldReturnPrimaryCurrentLink_WhenSeveralCurrentLinksExist() {
		// Arrange
		RespondToSelects(links: Links(
			Link("other-uid", "UsrOther", current: true),
			Link("main-uid", "UsrMain", primary: true, current: true)));
		AppTargetPackagePrediction prediction = Predict();

		// Act
		AppPackageReference? package = _sut.FindEditableCurrentPackage(_client, _serviceUrlBuilder,
			_sysSettingsManager, ApplicationId);

		// Assert
		package.Should().Be(new AppPackageReference("main-uid", "UsrMain"),
			because: "the platform keeps the only primary link among the editable current links");
		package.Should().Be(new AppPackageReference(prediction.PackageUId!, prediction.PackageName!),
			because: "get-app-info and create-app-section must agree on the current package");
	}

	[Test]
	[Description("A blank or unparseable CurrentPackageId setting on the base application cannot be predicted: Predict throws AppTargetPackageNotPredictableException and FindEditableCurrentPackage returns null.")]
	[TestCase("")]
	[TestCase("not-a-guid")]
	[TestCase("00000000-0000-0000-0000-000000000000")]
	public void Predict_ShouldThrowNotPredictable_WhenBaseApplicationCurrentPackageIdIsBlank(string currentPackageId) {
		// Arrange
		_sysSettingsManager.GetSysSettingValueByCode("BaseApplication").Returns(ApplicationId);
		_sysSettingsManager.GetSysSettingValueByCode("CurrentPackageId").Returns(currentPackageId);
		RespondToSelects();

		// Act
		Action predict = () => Predict();
		AppPackageReference? package = _sut.FindEditableCurrentPackage(_client, _serviceUrlBuilder,
			_sysSettingsManager, ApplicationId);

		// Assert
		predict.Should().Throw<AppTargetPackageNotPredictableException>(
				because: "a setting that names no package leaves nothing to predict")
			.WithMessage("*CurrentPackageId*does not point at a package*");
		package.Should().BeNull(because: "get-app-info reports a missing current package, not a crash");
		_requestBodies.Should().BeEmpty(because: "nothing is read when the setting names no package");
	}

	[Test]
	[Description("A CurrentPackageId setting on the base application that points at a missing package cannot be predicted: Predict throws AppTargetPackageNotPredictableException and FindEditableCurrentPackage returns null.")]
	public void Predict_ShouldThrowNotPredictable_WhenBaseApplicationCurrentPackageIdIsNotFound() {
		// Arrange
		const string currentPackageUId = "a00051f4-cde3-4f3f-b08e-c5ad1a5c735a";
		_sysSettingsManager.GetSysSettingValueByCode("BaseApplication").Returns(ApplicationId);
		_sysSettingsManager.GetSysSettingValueByCode("CurrentPackageId").Returns(currentPackageUId);
		RespondToSelects(sysPackageRows: "[]");

		// Act
		Action predict = () => Predict();
		AppPackageReference? package = _sut.FindEditableCurrentPackage(_client, _serviceUrlBuilder,
			_sysSettingsManager, ApplicationId);

		// Assert
		predict.Should().Throw<AppTargetPackageNotPredictableException>(
				because: "the setting points at a package that does not exist")
			.WithMessage($"*{currentPackageUId}*was not found*");
		package.Should().BeNull(because: "get-app-info reports a missing current package, not a crash");
	}

	[Test]
	[Description("FindEditableCurrentPackage lets a failed SysPackageInInstalledApp read propagate instead of reporting it as no editable current package.")]
	public void FindEditableCurrentPackage_ShouldPropagateReadFailure_WhenPackageLinkReadFails() {
		// Arrange
		_client.ExecutePostRequest(SelectUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success":false,"errorInfo":{"message":"Access denied to SysPackageInInstalledApp"}}""");

		// Act
		Action act = () => _sut.FindEditableCurrentPackage(_client, _serviceUrlBuilder, _sysSettingsManager,
			ApplicationId);

		// Assert
		InvalidOperationException exception = act.Should().Throw<InvalidOperationException>(
				because: "a failed read must not look like an application without an editable current package")
			.Which;
		exception.Should().NotBeOfType<AppTargetPackageNotPredictableException>(
			because: "only a configuration that names no package is reported as unpredictable");
		exception.Message.Should().Contain("Access denied", because: "the read failure reaches the caller unchanged");
	}

	[Test]
	[Description("Several editable primary packages without an editable current link make the prediction ambiguous and list them; FindEditableCurrentPackage returns null.")]
	public void Predict_ShouldBeAmbiguous_WhenSeveralEditablePrimaryPackagesQualify() {
		// Arrange
		RespondToSelects(links: Links(
			Link("b-uid", "UsrBeta", primary: true),
			Link("a-uid", "UsrAlpha", primary: true),
			Link("c-uid", "UsrGamma")));

		// Act
		AppTargetPackagePrediction prediction = Predict();
		AppPackageReference? package = _sut.FindEditableCurrentPackage(_client, _serviceUrlBuilder,
			_sysSettingsManager, ApplicationId);

		// Assert
		prediction.Kind.Should().Be(AppTargetPackageKind.Ambiguous,
			because: "the platform picks the first editable primary package in storage order");
		prediction.Candidates.Should().Equal(["UsrAlpha", "UsrBeta"],
			because: "only the primary packages are candidates, the non-primary editable package is not");
		package.Should().BeNull(because: "an ambiguous outcome is not an editable current package");
	}

	[Test]
	[Description("FindSectionPackage uses the supplied timeout for the SysModuleEntity_<Code> binding and app-package link reads and returns the package that ships the binding.")]
	public void FindSectionPackage_ShouldReturnBindingPackage_WhenBindingExists() {
		// Arrange
		const int requestTimeout = 2_000;
		RespondToSelects(links: Links(Link("land-uid", "UsrEng107381", current: true)),
			bindingRows: """[{"Name":"SysModuleEntity_UsrOrders","PackageUId":"land-uid","PackageName":"UsrEng107381"}]""");

		// Act
		AppPackageReference? package = _sut.FindSectionPackage(_client, _serviceUrlBuilder, "UsrOrders", ApplicationId,
			null, requestTimeout);

		// Assert
		package.Should().Be(new AppPackageReference("land-uid", "UsrEng107381"),
			because: "the binding's package is where the platform put the section");
		_requestBodies.Should().ContainSingle(body => body.Contains("\"rootSchemaName\":\"SysPackageSchemaData\"", StringComparison.Ordinal)
				&& body.Contains("SysModuleEntity_UsrOrders", StringComparison.Ordinal),
			because: "the binding is always named after the section code, even when the section reuses an object");
		_client.Received(2).ExecutePostRequest(SelectUrl, Arg.Any<string>(), requestTimeout, Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("FindSectionPackage prefers the predicted package when several packages ship a binding of the same name, and returns null when none does yet.")]
	public void FindSectionPackage_ShouldPreferPredictedPackage_WhenSeveralBindingsMatch() {
		// Arrange
		RespondToSelects(links: Links(Link("other-uid", "UsrOther"), Link("land-uid", "UsrLand", current: true)),
			bindingRows: """[{"Name":"SysModuleEntity_UsrOrders","PackageUId":"other-uid","PackageName":"UsrOther"},{"Name":"SysModuleEntity_UsrOrders","PackageUId":"land-uid","PackageName":"UsrLand"}]""");

		// Act
		AppPackageReference? preferred = _sut.FindSectionPackage(_client, _serviceUrlBuilder, "UsrOrders", ApplicationId, "LAND-UID");

		// Assert
		preferred!.Name.Should().Be("UsrLand",
			because: "the binding name is not unique across packages, so the predicted package wins a tie");
	}

	[Test]
	[Description("FindSectionPackage returns null while the section's binding does not exist yet.")]
	public void FindSectionPackage_ShouldReturnNull_WhenNoBindingExists() {
		// Arrange
		RespondToSelects(bindingRows: "[]");

		// Act
		AppPackageReference? package = _sut.FindSectionPackage(_client, _serviceUrlBuilder, "UsrOrders", ApplicationId, null);

		// Assert
		package.Should().BeNull(because: "the caller polls again until the binding appears");
	}

	[Test]
	[Description("FindSectionPackage ignores a same-named binding in a package that is not linked to the application, such as SysModuleEntity_Contact shipped by a platform package.")]
	public void FindSectionPackage_ShouldIgnoreBinding_WhenItsPackageIsNotInTheApplication() {
		// Arrange
		RespondToSelects(links: Links(Link("app-uid", "UsrApp", current: true)),
			bindingRows: """[{"Name":"SysModuleEntity_Contact","PackageUId":"crtbase-uid","PackageName":"CrtBase"}]""");

		// Act
		AppPackageReference? package = _sut.FindSectionPackage(_client, _serviceUrlBuilder, "Contact", ApplicationId, null);

		// Assert
		package.Should().BeNull(
			because: "a binding outside the application's packages belongs to another section, so polling must continue");
	}

	[Test]
	[Description("FindSectionPackage accepts a binding in the predicted package even when that package is not linked to the application, as for the base application's CurrentPackageId package.")]
	public void FindSectionPackage_ShouldAcceptPredictedPackage_WhenItIsNotLinkedToTheApplication() {
		// Arrange
		RespondToSelects(bindingRows: """[{"Name":"SysModuleEntity_UsrOrders","PackageUId":"custom-uid","PackageName":"Custom"}]""");

		// Act
		AppPackageReference? package = _sut.FindSectionPackage(_client, _serviceUrlBuilder, "UsrOrders", ApplicationId, "custom-uid");

		// Assert
		package.Should().Be(new AppPackageReference("custom-uid", "Custom"),
			because: "the predicted package is where the platform puts the section even without an app link");
	}

	[Test]
	[Description("ReadApplicationPackages groups links whose package names differ only in case into one package and asks SysPackageInInstalledApp by the application id.")]
	public void ReadApplicationPackages_ShouldGroupNamesThatDifferOnlyInCase() {
		// Arrange
		RespondToSelects(links: Links(
			Link("hr-uid", "UsrHrDocument", primary: true),
			Link("hr-uid-2", "usrhrdocument"),
			Link("other-uid", "UsrOther")));

		// Act
		IReadOnlyList<AppPackageReference> packages =
			_sut.ReadApplicationPackages(_client, _serviceUrlBuilder, ApplicationId);

		// Assert
		packages.Should().Equal(new AppPackageReference("hr-uid", "UsrHrDocument"),
			new AppPackageReference("other-uid", "UsrOther"));
		_requestBodies.Should().ContainSingle(body => body.Contains("\"rootSchemaName\":\"SysPackageInInstalledApp\"", StringComparison.Ordinal)
			&& body.Contains("\"columnPath\":\"SysInstalledApp\"", StringComparison.Ordinal)
			&& body.Contains(ApplicationId, StringComparison.Ordinal));
	}

	[Test]
	[Description("ReadApplicationPackages drops links without a package name, editable or not.")]
	public void ReadApplicationPackages_ShouldDropBlankPackageNames() {
		// Arrange
		RespondToSelects(links: Links(
			Link("blank-uid", " "),
			Link("foreign-uid", "CrtBase", maintainer: "Creatio", installType: 1)));

		// Act
		IReadOnlyList<AppPackageReference> packages =
			_sut.ReadApplicationPackages(_client, _serviceUrlBuilder, ApplicationId);

		// Assert
		packages.Should().Equal(new AppPackageReference("foreign-uid", "CrtBase"));
	}

	private AppTargetPackagePrediction Predict() =>
		_sut.Predict(_client, _serviceUrlBuilder, _sysSettingsManager, ApplicationId);

	private void RespondToSelects(string links = "[]", string sysPackageRows = "[]", string bindingRows = "[]") {
		_client.ExecutePostRequest(SelectUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(callInfo => {
				string body = callInfo.ArgAt<string>(1);
				_requestBodies.Add(body);
				string rows = body.Contains("\"rootSchemaName\":\"SysPackageInInstalledApp\"", StringComparison.Ordinal)
					? links
					: body.Contains("\"rootSchemaName\":\"SysPackageSchemaData\"", StringComparison.Ordinal)
						? bindingRows
						: sysPackageRows;
				return $$"""{"success":true,"rows":{{rows}}}""";
			});
	}

	private static string Links(params string[] rows) => "[" + string.Join(",", rows) + "]";

	private static string Link(string uId, string name, bool primary = false, bool current = false,
		string maintainer = Maintainer, int installType = 0) =>
		$$"""{"PackageUId":"{{uId}}","PackageName":"{{name}}","PackageMaintainer":"{{maintainer}}","InstallType":{{installType}},"Primary":{{primary.ToString().ToLowerInvariant()}},"Current":{{current.ToString().ToLowerInvariant()}}}""";
}
