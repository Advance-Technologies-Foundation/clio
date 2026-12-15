using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command;
using Clio.Common;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>
/// ENG-108501: which package data bindings ship a system setting, by the rules package install applies.
/// </summary>
[TestFixture]
[Property("Module", "Command")]
[Category("Unit")]
public sealed class SysSettingBindingMatcherTests {

	private const string Code = "UsrDeliveryMode";
	private const string StandCode = "13aad544-ec30-4e76-a373-f0cff3202e24";
	private const string CoreCode = "1D97DA59-626D-4908-94B3-473B3EA1E3C6";
	private const string IdColumn = "ae0e45ca-c495-4fe7-a39d-3ab7278e1617";
	private const string SettingColumn = "0fde6f1e-22c5-48c7-9c89-6f0031e270de";
	private static readonly Guid SettingId = new("5bfd3cbe-0000-4000-8000-000000000001");
	private static readonly Guid ValueRowId = new("5bfd3cbe-0000-4000-8000-000000000002");

	[Test]
	[Description("A definition row whose code equals the setting's, ignoring case, matches by code whatever Id it carries.")]
	public void Match_ShouldMatchByCode_WhenADefinitionRowHasTheCode() {
		// Arrange
		Guid otherId = Guid.NewGuid();
		DecodedPackageBinding binding = Binding("UsrPkg", "SysSettings_UsrDeliveryMode",
			Row((IdColumn, otherId.ToString()), (StandCode, "usrdeliverymode")));

		// Act
		IReadOnlyList<SysSettingBindingMatch> matches = Match([binding], []);

		// Assert
		matches.Should().ContainSingle(because: "install matches a definition row by its code").Which
			.Should().BeEquivalentTo(new {
				Schema = SysSettingBindingMatcher.DefinitionSchema,
				MatchedBy = SysSettingDeleteMatchKinds.Code,
				RowsInBinding = 1,
				MatchedRowIds = new[] { otherId.ToString() }
			}, because: "the match names the schema, how it matched and which rows");
	}

	[Test]
	[Description("The code column declared in Creatio Core is recognised as well as the one measured on stands.")]
	public void Match_ShouldMatchByCode_WhenTheCoreCodeColumnIsUsed() {
		// Arrange
		DecodedPackageBinding binding = Binding("UsrPkg", "Settings",
			Row((IdColumn, Guid.NewGuid().ToString()), (CoreCode.ToLowerInvariant(), Code)));

		// Act
		IReadOnlyList<SysSettingBindingMatch> matches = Match([binding], []);

		// Assert
		matches.Should().ContainSingle(because: "a binding made on another environment may use the other code column");
	}

	[Test]
	[Description("A definition row with no code cell matches by the setting's Id.")]
	public void Match_ShouldMatchById_WhenTheRowHasNoCodeCell() {
		// Arrange
		DecodedPackageBinding binding = Binding("UsrPkg", "Settings", Row((IdColumn, SettingId.ToString())));

		// Act
		IReadOnlyList<SysSettingBindingMatch> matches = Match([binding], []);

		// Assert
		matches.Should().ContainSingle(because: "a row with only the Id still installs this setting").Which.MatchedBy
			.Should().Be(SysSettingDeleteMatchKinds.Id, because: "the Id was the key that matched");
	}

	[Test]
	[Description("A definition row of another setting is not matched, even when it carries this setting's Id: install matches by code.")]
	public void Match_ShouldNotMatch_WhenTheCodeIsAnotherSettings() {
		// Arrange
		DecodedPackageBinding binding = Binding("UsrPkg", "Settings",
			Row((IdColumn, SettingId.ToString()), (StandCode, "Maintainer")));

		// Act
		IReadOnlyList<SysSettingBindingMatch> matches = Match([binding], []);

		// Assert
		matches.Should().BeEmpty(because: "a row with a code installs the setting with that code");
	}

	[Test]
	[Description("A value row whose SysSettings cell is the setting's Id matches by setting-id.")]
	public void Match_ShouldMatchValueRowBySettingId_WhenItPointsAtTheSetting() {
		// Arrange
		DecodedPackageBinding binding = Binding("UsrPkg", "SysSettingsValue_UsrDeliveryMode",
			Row((IdColumn, Guid.NewGuid().ToString()), (SettingColumn, SettingId.ToString())));

		// Act
		IReadOnlyList<SysSettingBindingMatch> matches = Match([], [binding]);

		// Assert
		matches.Should().ContainSingle(because: "the value row lands on this setting").Which
			.Should().BeEquivalentTo(new {
				Schema = SysSettingBindingMatcher.ValueSchema,
				MatchedBy = SysSettingDeleteMatchKinds.SettingId
			}, because: "the match names the value schema and the key");
	}

	[Test]
	[Description("A value row that points at the Id a bound definition row of this code carries matches, because install remaps it through that definition.")]
	public void Match_ShouldMatchValueRowThroughTheBoundDefinitionId_WhenTheIdsDiffer() {
		// Arrange
		Guid boundId = Guid.NewGuid();
		DecodedPackageBinding definition = Binding("UsrPkg", "SysSettings_UsrDeliveryMode",
			Row((IdColumn, boundId.ToString()), (StandCode, Code)));
		DecodedPackageBinding value = Binding("UsrPkg", "SysSettingsValue_UsrDeliveryMode",
			Row((IdColumn, Guid.NewGuid().ToString()), (SettingColumn, boundId.ToString())));

		// Act
		IReadOnlyList<SysSettingBindingMatch> matches = Match([definition], [value]);

		// Assert
		matches.Select(match => match.Schema).Should().Equal(
			[SysSettingBindingMatcher.ValueSchema, SysSettingBindingMatcher.DefinitionSchema],
			because: "both ship the setting, and value bindings are listed first because they must go first");
	}

	[Test]
	[Description("A value row whose Id is one of the setting's value rows matches by value-row-id.")]
	public void Match_ShouldMatchValueRowByItsId_WhenItIsOneOfTheSettingsRows() {
		// Arrange
		DecodedPackageBinding binding = Binding("UsrPkg", "Values",
			Row((IdColumn, ValueRowId.ToString()), (SettingColumn, Guid.NewGuid().ToString())));

		// Act
		IReadOnlyList<SysSettingBindingMatch> matches = Match([], [binding]);

		// Assert
		matches.Should().ContainSingle(because: "install writes that row by its Id").Which.MatchedBy
			.Should().Be(SysSettingDeleteMatchKinds.ValueRowId, because: "the row Id was the key that matched");
	}

	[Test]
	[Description("A value row of another setting is not matched.")]
	public void Match_ShouldNotMatchValueRow_WhenItBelongsToAnotherSetting() {
		// Arrange
		DecodedPackageBinding binding = Binding("UsrPkg", "Values",
			Row((IdColumn, Guid.NewGuid().ToString()), (SettingColumn, Guid.NewGuid().ToString())));

		// Act
		IReadOnlyList<SysSettingBindingMatch> matches = Match([], [binding]);

		// Assert
		matches.Should().BeEmpty(because: "neither key points at this setting");
	}

	[Test]
	[Description("Matches of each schema are ordered by package and then binding name, ignoring case.")]
	public void Match_ShouldOrderByPackageThenBinding_WhenSeveralMatch() {
		// Arrange
		DecodedPackageBinding second = Binding("zPkg", "A", Row((StandCode, Code)));
		DecodedPackageBinding first = Binding("aPkg", "B", Row((StandCode, Code)));

		// Act
		IReadOnlyList<SysSettingBindingMatch> matches = Match([second, first], []);

		// Assert
		matches.Select(match => match.Binding.PackageName).Should().Equal(["aPkg", "zPkg"],
			because: "a stable order keeps the plan-checksum and the user's reading stable");
	}

	[TestCase("SysSettings_UsrDeliveryMode", true)]
	[TestCase("sysSettingsValue_usrdeliverymode", true)]
	[TestCase("SysSettings_UsrDeliveryModeOld", false)]
	[TestCase("Settings", false)]
	[Description("A binding is named for the setting when it carries the name the designer and create-data-binding-db give.")]
	public void IsNamedFor_ShouldRecogniseTheDesignerName_WhenGivenABinding(string name, bool expected) {
		// Arrange
		PackageBindingRow binding = new(Guid.NewGuid(), name, null, "UsrPkg", "Customer", 0, false);

		// Act
		bool named = SysSettingBindingMatcher.IsNamedFor(binding, Code);

		// Assert
		named.Should().Be(expected, because: "an unreadable binding with this name blocks the delete");
	}

	private static IReadOnlyList<SysSettingBindingMatch> Match(IReadOnlyList<DecodedPackageBinding> definitions,
		IReadOnlyList<DecodedPackageBinding> values) =>
		SysSettingBindingMatcher.Match(Code, SettingId, [ValueRowId], definitions, values,
			SysSettingBindingColumns.Known);

	private static DecodedPackageBinding Binding(string package, string name,
		params IReadOnlyList<BindingCell>[] rows) =>
		new(new PackageBindingRow(Guid.NewGuid(), name, "{}", package, "Customer", 0, false), rows);

	private static IReadOnlyList<BindingCell> Row(params (string Column, string Value)[] cells) =>
		cells.Select(cell => new BindingCell(cell.Column, cell.Value)).ToArray();
}
