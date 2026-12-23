using System;
using System.Text.Json;
using Clio.Command;
using Clio.Common;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Property("Module", "Command")]
public sealed class PackageEditabilityCheckTests : BaseClioModuleTests {
	private const string SelectUrl = "http://localhost/select";
	private const string Maintainer = "Customer";

	private IApplicationClient _applicationClient;
	private IServiceUrlBuilder _serviceUrlBuilder;
	private IPackageEditabilityCheck _check;

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		_applicationClient = Substitute.For<IApplicationClient>();
		_serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Select).Returns(SelectUrl);
		containerBuilder.AddSingleton(_applicationClient);
		containerBuilder.AddSingleton(_serviceUrlBuilder);
	}

	[SetUp]
	public override void Setup() {
		base.Setup();
		_check = Container.GetRequiredService<IPackageEditabilityCheck>();
	}

	[TearDown]
	public override void TearDown() {
		_applicationClient.ClearReceivedCalls();
		_serviceUrlBuilder.ClearReceivedCalls();
		base.TearDown();
	}

	private void ArrangeSettingRows(params string[] values) {
		string body = JsonSerializer.Serialize(new {
			success = true,
			rows = System.Array.ConvertAll(values, value => new { TextValue = value })
		});
		_applicationClient.ExecutePostRequest(SelectUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(body);
	}

	[Test]
	[Description("A package whose maintainer equals the Maintainer setting exactly and whose install type is 0 is editable.")]
	public void Evaluate_Should_Accept_An_Exact_Maintainer_With_Install_Type_Zero() {
		// Arrange
		const string packageName = "UsrTarget";

		// Act
		PackageEditability result = _check.Evaluate(packageName, Maintainer, 0, Maintainer);

		// Assert
		result.IsEditable.Should().BeTrue(because: "an exact maintainer match on a package not installed from an archive is editable");
		result.Reason.Should().BeEmpty(because: "an editable package carries no reason");
	}

	[TestCase("customer")]
	[TestCase("CUSTOMER")]
	[TestCase(" Customer")]
	[TestCase("Customer ")]
	[TestCase("Other")]
	[TestCase(null)]
	[TestCase("")]
	[Description("The maintainer is compared exactly, as the platform does: a value that differs by case or surrounding spaces is a foreign package, and the reason names both values.")]
	public void Evaluate_Should_Refuse_A_Maintainer_That_Is_Not_Exactly_Equal(string packageMaintainer) {
		// Arrange
		const string packageName = "UsrTarget";

		// Act
		PackageEditability result = _check.Evaluate(packageName, packageMaintainer, 0, Maintainer);

		// Assert
		result.IsEditable.Should().BeFalse(because: "the platform compares SysPackage.Maintainer with the setting exactly");
		result.Reason.Should().Contain(packageName, because: "the reason names the package");
		result.Reason.Should().Contain($"'{Maintainer}'", because: "the reason names the Maintainer setting value it was compared with");
		result.Reason.Should().Contain("maintainer", because: "the reason names the maintainer mismatch as the cause");
	}

	[TestCase(null)]
	[TestCase("")]
	[Description("An unset Maintainer setting makes no package editable, even one whose own maintainer is blank, and the reason says the setting is not set.")]
	public void Evaluate_Should_Refuse_Every_Package_When_The_Setting_Is_Unset(string systemMaintainer) {
		// Arrange
		const string packageName = "UsrTarget";

		// Act
		PackageEditability blank = _check.Evaluate(packageName, systemMaintainer, 0, systemMaintainer);
		PackageEditability named = _check.Evaluate(packageName, Maintainer, 0, systemMaintainer);

		// Assert
		blank.IsEditable.Should().BeFalse(because: "a blank package maintainer must not match a blank setting");
		named.IsEditable.Should().BeFalse(because: "without the setting no package can be proven editable");
		named.Reason.Should().Contain("Maintainer system setting is not set", because: "the reason names the missing setting as the cause");
	}

	[TestCase(1)]
	[TestCase(2)]
	[TestCase(3)]
	[Description("A package whose install type is not 0 is not editable even with the right maintainer, and the reason names the install type.")]
	public void Evaluate_Should_Refuse_An_Install_Type_Other_Than_Zero(int installType) {
		// Arrange
		const string packageName = "UsrTarget";

		// Act
		PackageEditability result = _check.Evaluate(packageName, Maintainer, installType, Maintainer);

		// Assert
		result.IsEditable.Should().BeFalse(because: "a package installed from an archive or by a third party is not editable");
		result.Reason.Should().Contain($"InstallType {installType}", because: "the reason names the install type as the cause");
		result.Reason.Should().Contain(packageName, because: "the reason names the package");
	}

	[Test]
	[Description("A package whose install type the environment did not return is not editable, and the reason says it could not be read.")]
	public void Evaluate_Should_Refuse_A_Package_Whose_Install_Type_Was_Not_Read() {
		// Arrange
		const string packageName = "UsrTarget";

		// Act
		PackageEditability result = _check.Evaluate(packageName, Maintainer, PackageEditabilityCheck.UnknownInstallType,
			Maintainer);

		// Assert
		result.IsEditable.Should().BeFalse(because: "a missing install type must not read as 0, the editable value");
		result.Reason.Should().Contain("could not be read", because: "the reason names the missing value as the cause");
		result.Reason.Should().Contain(packageName, because: "the reason names the package");
	}

	[TestCase("Customer", 0, "Customer", true)]
	[TestCase("customer", 0, "Customer", false)]
	[TestCase("Customer ", 0, "Customer", false)]
	[TestCase("Customer", 1, "Customer", false)]
	[TestCase("Customer", null, "Customer", false)]
	[TestCase("", 0, "", false)]
	[TestCase(null, 0, null, false)]
	[Description("The static rule shared by every caller is an exact maintainer match, install type 0 and a set system maintainer.")]
	public void IsEditable_Should_Apply_The_Shared_Rule(string packageMaintainer, int? installType, string systemMaintainer,
		bool expected) {
		// Arrange
		bool actual;

		// Act
		actual = PackageEditabilityCheck.IsEditable(packageMaintainer, installType, systemMaintainer);

		// Assert
		actual.Should().Be(expected, because: "the rule is exact maintainer, install type 0 and a set setting");
	}

	[Test]
	[Description("ReadSystemMaintainer reads the Maintainer setting through one DataService select of SysSettingsValue and returns the value as stored.")]
	public void ReadSystemMaintainer_Should_Return_The_Stored_Value() {
		// Arrange
		ArrangeSettingRows(" Customer ");

		// Act
		string value = _check.ReadSystemMaintainer();

		// Assert
		value.Should().Be(" Customer ", because: "the value is returned as stored, never trimmed, so the compare stays exact");
		_applicationClient.Received(1).ExecutePostRequest(SelectUrl,
			Arg.Is<string>(body => body.Contains("SysSettingsValue") && body.Contains("Maintainer") && body.Contains("TextValue")),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("ReadSystemMaintainer cuts the request to the time its caller has left and sends nothing once that is spent.")]
	public void ReadSystemMaintainer_Should_Stay_Within_The_Deadline() {
		// Arrange
		ArrangeSettingRows(Maintainer);
		TimeSpan elapsed = TimeSpan.FromSeconds(50);
		CreatioRequestOptions options = new() { MaxAttempts = 1, Deadline = new RequestDeadline(TimeSpan.FromSeconds(53), () => elapsed) };

		// Act
		string value = _check.ReadSystemMaintainer(options);
		elapsed = TimeSpan.FromSeconds(53);
		Action late = () => _check.ReadSystemMaintainer(options);

		// Assert
		value.Should().Be(Maintainer, because: "there was time left for the read");
		late.Should().Throw<TimeoutException>(because: "the caller has no time left");
		_applicationClient.Received(1).ExecutePostRequest(SelectUrl, Arg.Any<string>(), 3000, 1, Arg.Any<int>());
	}

	[Test]
	[Description("ReadSystemMaintainer skips an empty value and returns the first non-empty one.")]
	public void ReadSystemMaintainer_Should_Skip_An_Empty_Value() {
		// Arrange
		ArrangeSettingRows("", Maintainer);

		// Act
		string value = _check.ReadSystemMaintainer();

		// Assert
		value.Should().Be(Maintainer, because: "an empty row is not a set value");
	}

	[Test]
	[Description("ReadSystemMaintainer returns null when the setting has no value, so Evaluate refuses every package.")]
	public void ReadSystemMaintainer_Should_Return_Null_When_The_Setting_Is_Unset() {
		// Arrange
		ArrangeSettingRows();

		// Act
		string value = _check.ReadSystemMaintainer();
		PackageEditability result = _check.Evaluate("UsrTarget", Maintainer, 0, value);

		// Assert
		value.Should().BeNull(because: "no row holds a value");
		result.IsEditable.Should().BeFalse(because: "an unset setting fails the check");
	}
}
