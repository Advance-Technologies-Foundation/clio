using System;
using System.Collections.Generic;
using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
internal sealed class EntitySchemaDefaultValueSourceResolverTests
{
	private IRemoteEntitySchemaDesignerClient _designerClient = null!;
	private IEntitySchemaDefaultValueSourceResolver _resolver = null!;

	[SetUp]
	public void Setup() {
		_designerClient = Substitute.For<IRemoteEntitySchemaDesignerClient>();
		_resolver = new EntitySchemaDefaultValueSourceResolver(_designerClient);
	}

	[Test]
	[Description("Resolves SystemValue aliases like CurrentDateTime to canonical GUID values before persisting defaults.")]
	public void Resolve_SystemValueAlias_Should_Map_To_Guid() {
		// Arrange
		_designerClient.GetSystemValues(
				Arg.Any<Guid>(),
				Arg.Any<RemoteCommandOptions>())
			.Returns(new[] {
				new SystemValueLookupValueDto {
					Value = Guid.Parse("d7c295d3-3146-4ee1-ac49-3a7bd0edc45d"),
					DisplayValue = "Current Time and Date"
				}
			});

		// Act
		EntitySchemaDefaultValueConfig result = _resolver.Resolve(
			new EntitySchemaDefaultValueConfig {
				Source = "SystemValue",
				ValueSource = "CurrentDateTime"
			},
			dataValueType: 7,
			context: "Column 'UsrStartDate'",
			options: new RemoteCommandOptions());

		// Assert
		result.ValueSource.Should().Be("d7c295d3-3146-4ee1-ac49-3a7bd0edc45d",
			because: "SystemValue aliases must be normalized to canonical GUID values before save");
		result.ResolvedValueSource.Should().Be("d7c295d3-3146-4ee1-ac49-3a7bd0edc45d",
			because: "readback should include the stable resolved identifier for API callers");
	}

	[TestCase(8, "CurrentDate", "603d4960-a1a2-45e9-b232-206a54421b01", "91bd3856-9686-4eb2-9e7c-99f1e6ca0f02")]
	[TestCase(9, "CurrentTime", "04cc757b-8f06-482c-8a1a-0c0e171d2410", "0ec58691-f653-4c6b-927e-7cd26f7f5511")]
	[Description("Asks the site for the system values of the column's own temporal type, so a Date or Time column can default to the current date or time.")]
	public void Resolve_SystemValueAlias_Should_Use_The_Platform_Type_Of_Date_And_Time(
		int dataValueType, string alias, string expectedTypeUId, string expectedValueUId) {
		// Arrange
		_designerClient.GetSystemValues(Guid.Parse(expectedTypeUId), Arg.Any<RemoteCommandOptions>())
			.Returns(new[] {
				new SystemValueLookupValueDto { Value = Guid.Parse(expectedValueUId), DisplayValue = "Current value" }
			});

		// Act
		EntitySchemaDefaultValueConfig result = _resolver.Resolve(
			new EntitySchemaDefaultValueConfig { Source = "SystemValue", ValueSource = alias },
			dataValueType,
			context: "Column 'UsrStart'",
			options: new RemoteCommandOptions());

		// Assert
		result.ValueSource.Should().Be(expectedValueUId,
			because: "the site lists system values by the UId of the column type");
	}

	[Test]
	[Description("Resolves SystemValue defaults from display captions to canonical GUID values.")]
	public void Resolve_SystemValueCaption_Should_Map_To_Guid() {
		// Arrange
		_designerClient.GetSystemValues(
				Arg.Any<Guid>(),
				Arg.Any<RemoteCommandOptions>())
			.Returns(new[] {
				new SystemValueLookupValueDto {
					Value = Guid.Parse("d7c295d3-3146-4ee1-ac49-3a7bd0edc45d"),
					DisplayValue = "Current Time and Date"
				}
			});

		// Act
		EntitySchemaDefaultValueConfig result = _resolver.Resolve(
			new EntitySchemaDefaultValueConfig {
				Source = "SystemValue",
				ValueSource = "Current Time and Date"
			},
			dataValueType: 7,
			context: "Column 'UsrStartDate'",
			options: new RemoteCommandOptions());

		// Assert
		result.ValueSource.Should().Be("d7c295d3-3146-4ee1-ac49-3a7bd0edc45d",
			because: "display captions should be accepted as user-friendly system value selectors");
	}

	[Test]
	[Description("Uses entity-schema runtime mapping for Text500 (30) when requesting available system values.")]
	public void Resolve_SystemValue_Should_Use_EntitySchemaRuntimeMap_For_Text500() {
		// Arrange
		Guid expectedDataValueTypeUId = Guid.Parse("5ca35f10-a101-4c67-a96a-383da6afacfc");
		_designerClient.GetSystemValues(expectedDataValueTypeUId, Arg.Any<RemoteCommandOptions>())
			.Returns(new[] {
				new SystemValueLookupValueDto {
					Value = Guid.Parse("d7c295d3-3146-4ee1-ac49-3a7bd0edc45d"),
					DisplayValue = "Current Time and Date"
				}
			});

		// Act
		EntitySchemaDefaultValueConfig result = _resolver.Resolve(
			new EntitySchemaDefaultValueConfig {
				Source = "SystemValue",
				ValueSource = "CurrentDateTime"
			},
			dataValueType: 30,
			context: "Column 'UsrLongText'",
			options: new RemoteCommandOptions());

		// Assert
		_designerClient.Received(1).GetSystemValues(expectedDataValueTypeUId, Arg.Any<RemoteCommandOptions>());
		result.ValueSource.Should().Be("d7c295d3-3146-4ee1-ac49-3a7bd0edc45d",
			because: "Text500 (dataValueType 30) runtime map resolves to the Text500 UId which matches CurrentDateTime system value");
	}

	[Test]
	[Description("Uses entity-schema runtime mapping for Currency3 (50) when requesting available system values.")]
	public void Resolve_SystemValue_Should_Use_EntitySchemaRuntimeMap_For_Currency3() {
		// Arrange
		Guid expectedDataValueTypeUId = Guid.Parse("969093e2-2b4e-463b-883a-3d3b8c61f0cd");
		_designerClient.GetSystemValues(expectedDataValueTypeUId, Arg.Any<RemoteCommandOptions>())
			.Returns(new[] {
				new SystemValueLookupValueDto {
					Value = Guid.Parse("d7c295d3-3146-4ee1-ac49-3a7bd0edc45d"),
					DisplayValue = "Current Time and Date"
				}
			});

		// Act
		EntitySchemaDefaultValueConfig result = _resolver.Resolve(
			new EntitySchemaDefaultValueConfig {
				Source = "SystemValue",
				ValueSource = "CurrentDateTime"
			},
			dataValueType: 50,
			context: "Column 'UsrAmount'",
			options: new RemoteCommandOptions());

		// Assert
		_designerClient.Received(1).GetSystemValues(expectedDataValueTypeUId, Arg.Any<RemoteCommandOptions>());
		result.ValueSource.Should().Be("d7c295d3-3146-4ee1-ac49-3a7bd0edc45d",
			because: "Currency3 (dataValueType 50) runtime map resolves to the Currency UId which matches CurrentDateTime system value");
	}

	[Test]
	[Description("Resolves Settings defaults from code, name, and id to canonical setting code values.")]
	public void Resolve_Settings_Should_Accept_Code_Name_And_Id() {
		// Arrange
		SysSettingsSelectQueryRowDto row = new() {
			Id = Guid.Parse("11111111-1111-1111-1111-111111111111"),
			Code = "UsrDefaultStartDate",
			Name = "Default Start Date",
			ValueTypeName = "DateTime"
		};
		_designerClient.GetSysSettingsByValueTypeName("DateTime", Arg.Any<RemoteCommandOptions>())
			.Returns(new[] { row });

		// Act
		EntitySchemaDefaultValueConfig fromCode = _resolver.Resolve(
			new EntitySchemaDefaultValueConfig {
				Source = "Settings",
				ValueSource = "UsrDefaultStartDate"
			},
			dataValueType: 7,
			context: "Column 'UsrStartDate'",
			options: new RemoteCommandOptions());
		EntitySchemaDefaultValueConfig fromName = _resolver.Resolve(
			new EntitySchemaDefaultValueConfig {
				Source = "Settings",
				ValueSource = "Default Start Date"
			},
			dataValueType: 7,
			context: "Column 'UsrStartDate'",
			options: new RemoteCommandOptions());
		EntitySchemaDefaultValueConfig fromId = _resolver.Resolve(
			new EntitySchemaDefaultValueConfig {
				Source = "Settings",
				ValueSource = "11111111-1111-1111-1111-111111111111"
			},
			dataValueType: 7,
			context: "Column 'UsrStartDate'",
			options: new RemoteCommandOptions());

		// Assert
		fromCode.ValueSource.Should().Be("UsrDefaultStartDate",
			because: "setting codes are already canonical and should pass through unchanged");
		fromName.ValueSource.Should().Be("UsrDefaultStartDate",
			because: "setting names should resolve to canonical setting codes before save");
		fromId.ValueSource.Should().Be("UsrDefaultStartDate",
			because: "setting ids should resolve to canonical setting codes before save");
		fromId.ResolvedValueSource.Should().Be("UsrDefaultStartDate",
			because: "readback should expose stable setting codes for resolved defaults");
	}

	[TestCase(5, "Float")]
	[TestCase(6, "Float")]
	[TestCase(31, "Float")]
	[TestCase(32, "Float")]
	[TestCase(33, "Float")]
	[TestCase(34, "Float")]
	[TestCase(40, "Float")]
	[TestCase(47, "Float")]
	[TestCase(48, "Float")]
	[TestCase(49, "Float")]
	[TestCase(50, "Float")]
	[TestCase(5, "Money")]
	[TestCase(6, "Money")]
	[TestCase(31, "Money")]
	[TestCase(32, "Money")]
	[TestCase(33, "Money")]
	[TestCase(34, "Money")]
	[TestCase(40, "Money")]
	[TestCase(47, "Money")]
	[TestCase(48, "Money")]
	[TestCase(49, "Money")]
	[TestCase(50, "Money")]
	[TestCase(8, "Date")]
	[TestCase(9, "Time")]
	[TestCase(0, "Guid")]
	[TestCase(1, "Text")]
	[TestCase(4, "Integer")]
	[TestCase(7, "DateTime")]
	[TestCase(10, "Lookup")]
	[TestCase(12, "Boolean")]
	[TestCase(24, "SecureText")]
	[TestCase(27, "ShortText")]
	[TestCase(27, "Text")]
	[TestCase(28, "MediumText")]
	[TestCase(28, "Text")]
	[TestCase(29, "MaxSizeText")]
	[TestCase(29, "Text")]
	[TestCase(30, "LongText")]
	[TestCase(30, "Text")]
	[TestCase(42, "Text")]
	[TestCase(43, "Text")]
	[TestCase(44, "Text")]
	[TestCase(45, "Text")]
	[Description("Accepts a Settings default whose setting is stored under a value type name compatible with the column type.")]
	public void Resolve_Settings_Should_Accept_Setting_Of_Compatible_Stored_Type(int dataValueType, string storedTypeName) {
		// Arrange
		ArrangeStoredSetting("UsrDefault", storedTypeName);

		// Act
		EntitySchemaDefaultValueConfig result = ResolveSettingsDefault("UsrDefault", dataValueType);

		// Assert
		result.ResolvedValueSource.Should().Be("UsrDefault",
			because: $"a column of dataValueType {dataValueType} can take its default from a {storedTypeName} setting");
	}

	[TestCase(32, "Integer", "Float, Money")]
	[TestCase(6, "Text", "Float, Money")]
	[TestCase(4, "Float", "Integer")]
	[TestCase(8, "DateTime", "Date")]
	[TestCase(9, "DateTime", "Time")]
	[Description("Refuses a setting of an incompatible type and names the setting types the column accepts when no compatible setting exists.")]
	public void Resolve_Settings_Should_Name_Accepted_Types_When_No_Compatible_Setting_Exists(
		int dataValueType, string storedTypeName, string acceptedTypes) {
		// Arrange
		ArrangeStoredSetting("UsrDefault", storedTypeName);

		// Act
		Action act = () => ResolveSettingsDefault("UsrDefault", dataValueType);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage($"Column 'UsrColumn' *value type: {acceptedTypes}.*",
				because: "the caller needs the accepted setting types to pick or create a usable setting");
	}

	[TestCase("UsrCount")]
	[TestCase("33333333-3333-3333-3333-333333333333")]
	[Description("Names the accepted setting types when compatible settings exist but the requested one is not among them.")]
	public void Resolve_Settings_Should_Name_Accepted_Types_When_Requested_Setting_Is_Not_Compatible(string valueSource) {
		// Arrange
		ArrangeStoredSetting("UsrRate", "Float");

		// Act
		Action act = () => ResolveSettingsDefault(valueSource, dataValueType: 32);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage($"*'{valueSource}'*value type: Float, Money.*",
				because: "a setting of another type is reported as not found, so the message must say which types are searched");
	}

	private void ArrangeStoredSetting(string code, string storedTypeName) {
		_designerClient.GetSysSettingsByValueTypeName(Arg.Any<string>(), Arg.Any<RemoteCommandOptions>())
			.Returns([]);
		_designerClient.GetSysSettingsByValueTypeName(storedTypeName, Arg.Any<RemoteCommandOptions>())
			.Returns([
				new SysSettingsSelectQueryRowDto {
					Id = Guid.Parse("11111111-1111-1111-1111-111111111111"),
					Code = code,
					Name = "Default value",
					ValueTypeName = storedTypeName
				}
			]);
	}

	private EntitySchemaDefaultValueConfig ResolveSettingsDefault(string valueSource, int dataValueType) =>
		_resolver.Resolve(
			new EntitySchemaDefaultValueConfig {
				Source = "Settings",
				ValueSource = valueSource
			},
			dataValueType,
			context: "Column 'UsrColumn'",
			options: new RemoteCommandOptions());

	[Test]
	[Description("Fails with explicit disambiguation guidance when a setting name matches multiple records.")]
	public void Resolve_SettingsName_Should_Throw_When_Ambiguous() {
		// Arrange
		_designerClient.GetSysSettingsByValueTypeName("DateTime", Arg.Any<RemoteCommandOptions>())
			.Returns(new[] {
				new SysSettingsSelectQueryRowDto {
					Id = Guid.Parse("11111111-1111-1111-1111-111111111111"),
					Code = "UsrSettingA",
					Name = "Default Start Date",
					ValueTypeName = "DateTime"
				},
				new SysSettingsSelectQueryRowDto {
					Id = Guid.Parse("22222222-2222-2222-2222-222222222222"),
					Code = "UsrSettingB",
					Name = "Default Start Date",
					ValueTypeName = "DateTime"
				}
			});

		// Act
		Action act = () => _resolver.Resolve(
			new EntitySchemaDefaultValueConfig {
				Source = "Settings",
				ValueSource = "Default Start Date"
			},
			dataValueType: 7,
			context: "Column 'UsrStartDate'",
			options: new RemoteCommandOptions());

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*matched multiple setting name values*",
				because: "ambiguous setting names must fail fast instead of persisting unstable defaults");
	}

	[Test]
	[Description("Fails with explicit disambiguation guidance when a setting code matches multiple records.")]
	public void Resolve_SettingsCode_Should_Throw_When_Ambiguous() {
		// Arrange
		_designerClient.GetSysSettingsByValueTypeName("Text", Arg.Any<RemoteCommandOptions>())
			.Returns(new[] {
				new SysSettingsSelectQueryRowDto {
					Id = Guid.Parse("11111111-1111-1111-1111-111111111111"),
					Code = "SiteUrl",
					Name = "Website URL",
					ValueTypeName = "Text"
				},
				new SysSettingsSelectQueryRowDto {
					Id = Guid.Parse("22222222-2222-2222-2222-222222222222"),
					Code = "SiteUrl",
					Name = "Website URL (duplicate)",
					ValueTypeName = "Text"
				}
			});

		// Act
		Action act = () => _resolver.Resolve(
			new EntitySchemaDefaultValueConfig {
				Source = "Settings",
				ValueSource = "SiteUrl"
			},
			dataValueType: 1,
			context: "Column 'UsrWebsiteUrl'",
			options: new RemoteCommandOptions());

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*matched multiple setting code values*",
				because: "ambiguous setting codes should not fall through to the setting-name branch");
	}

	[Test]
	[Description("Fails with actionable guidance when no system variable can be resolved from the provided selector.")]
	public void Resolve_SystemValue_Should_Throw_When_NotFound() {
		// Arrange
		_designerClient.GetSystemValues(Arg.Any<Guid>(), Arg.Any<RemoteCommandOptions>())
			.Returns(Array.Empty<SystemValueLookupValueDto>());

		// Act
		Action act = () => _resolver.Resolve(
			new EntitySchemaDefaultValueConfig {
				Source = "SystemValue",
				ValueSource = "UnknownAlias"
			},
			dataValueType: 7,
			context: "Column 'UsrStartDate'",
			options: new RemoteCommandOptions());

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*has no system variables available*",
				because: "missing system value options should produce a direct error for the caller");
	}

	[Test]
	[Description("Rejects a lookup Const default whose referenced record does not exist (DRAFT-AC-06).")]
	public void Resolve_LookupConst_Should_Throw_When_RecordNotFound() {
		// Arrange
		Guid recordId = Guid.Parse("d1a6ea58-6a88-4cb7-bfea-7a41caa0ae50");
		_designerClient.CheckRecordExists("UsrEng91318Color", recordId, Arg.Any<RemoteCommandOptions>())
			.Returns(LookupRecordExistence.NotFound);

		// Act
		Action act = () => _resolver.Resolve(
			new EntitySchemaDefaultValueConfig {
				Source = "Const",
				Value = recordId.ToString("D")
			},
			dataValueType: 10,
			context: "Column 'UsrColor'",
			options: new RemoteCommandOptions(),
			referenceSchemaName: "UsrEng91318Color");

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*was not found in referenced schema 'UsrEng91318Color'*",
				because: "a Const lookup default pointing at a nonexistent record must be rejected before save");
	}

	[Test]
	[Description("Accepts a lookup Const default whose referenced record exists, returning the config unchanged.")]
	public void Resolve_LookupConst_Should_ReturnConfig_When_RecordExists() {
		// Arrange
		Guid recordId = Guid.Parse("d1a6ea58-6a88-4cb7-bfea-7a41caa0ae50");
		_designerClient.CheckRecordExists("UsrEng91318Color", recordId, Arg.Any<RemoteCommandOptions>())
			.Returns(LookupRecordExistence.Exists);

		// Act
		EntitySchemaDefaultValueConfig result = _resolver.Resolve(
			new EntitySchemaDefaultValueConfig {
				Source = "Const",
				Value = recordId.ToString("D")
			},
			dataValueType: 10,
			context: "Column 'UsrColor'",
			options: new RemoteCommandOptions(),
			referenceSchemaName: "UsrEng91318Color");

		// Assert
		result.Value.Should().Be(recordId.ToString("D"),
			because: "an existing referenced record passes validation and the Const config is returned unchanged");
	}

	[Test]
	[Description("Accepts a lookup Const default when existence cannot be verified, so an unverifiable check never blocks a write.")]
	public void Resolve_LookupConst_Should_NotThrow_When_ExistenceUnknown() {
		// Arrange
		Guid recordId = Guid.Parse("d1a6ea58-6a88-4cb7-bfea-7a41caa0ae50");
		_designerClient.CheckRecordExists(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<RemoteCommandOptions>())
			.Returns(LookupRecordExistence.Unknown);

		// Act
		Action act = () => _resolver.Resolve(
			new EntitySchemaDefaultValueConfig {
				Source = "Const",
				Value = recordId.ToString("D")
			},
			dataValueType: 10,
			context: "Column 'UsrColor'",
			options: new RemoteCommandOptions(),
			referenceSchemaName: "UsrEng91318Color");

		// Assert
		act.Should().NotThrow(
			because: "an unverifiable existence check (e.g. no read access) must degrade to acceptance, not block the write");
	}

	[Test]
	[Description("Does not probe record existence for a lookup Const default whose value is not a GUID.")]
	public void Resolve_LookupConst_Should_NotCheckExistence_When_ValueIsNotGuid() {
		// Act
		EntitySchemaDefaultValueConfig result = _resolver.Resolve(
			new EntitySchemaDefaultValueConfig {
				Source = "Const",
				Value = "Draft"
			},
			dataValueType: 10,
			context: "Column 'UsrColor'",
			options: new RemoteCommandOptions(),
			referenceSchemaName: "UsrEng91318Color");

		// Assert
		result.Value.Should().Be("Draft",
			because: "a non-GUID Const value cannot identify a referenced record, so it passes through unvalidated");
		_designerClient.DidNotReceive()
			.CheckRecordExists(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<RemoteCommandOptions>());
	}

	[Test]
	[Description("Does not check record existence for a Const default when no reference schema is supplied.")]
	public void Resolve_Const_Should_NotCheckExistence_When_NoReferenceSchema() {
		// Act
		EntitySchemaDefaultValueConfig result = _resolver.Resolve(
			new EntitySchemaDefaultValueConfig {
				Source = "Const",
				Value = "Vehicle"
			},
			dataValueType: 27,
			context: "Column 'Name'",
			options: new RemoteCommandOptions());

		// Assert
		result.Value.Should().Be("Vehicle",
			because: "a non-lookup Const default passes through unchanged with no existence query");
		_designerClient.DidNotReceive()
			.CheckRecordExists(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<RemoteCommandOptions>());
	}
}
