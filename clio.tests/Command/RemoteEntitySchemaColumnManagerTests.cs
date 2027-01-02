using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using Clio.Command.Localization;
using Clio.Common;
using Clio.Common.EntitySchema;
using Clio.Common.Responses;
using Clio.Package;
using FluentAssertions;
using NSubstitute;
using NSubstitute.Core;
using NUnit.Framework;
using Terrasoft.Core.Entities;

namespace Clio.Tests.Command;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
[NonParallelizable]
internal class RemoteEntitySchemaColumnManagerTests
{
	private static readonly Guid PackageUId = Guid.Parse("11111111-1111-1111-1111-111111111111");
	private static readonly Guid IdColumnUId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
	private static readonly Guid NameColumnUId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
	private static readonly Guid CodeColumnUId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");

	private IApplicationPackageListProvider _packageListProvider;
	private IEntitySchemaDefaultValueSourceResolver _defaultValueSourceResolver;
	private IRemoteEntitySchemaDesignerClient _designerClient;
	private Clio.Common.EntitySchema.IRuntimeEntitySchemaReader _runtimeEntitySchemaReader;
	private FindEntitySchemaCommand _findEntitySchemaCommand;
	private ILookupDefaultDisplayValueResolver _lookupDefaultDisplayValueResolver;
	private IEntitySchemaCaptionCultureResolver _captionCultureResolver;
	private ICreatioCultureCatalog _cultureCatalog;
	private IEntitySchemaDependencyResolver _dependencyResolver;
	private IEntitySchemaPublisher _entitySchemaPublisher;
	private ILogger _logger;
	private RemoteEntitySchemaColumnManager _manager;
	private EntityDesignSchemaDto _loadedSchema;
	private EntityDesignSchemaDto _savedSchema;
	private (bool Operations, bool Columns, bool Records)? _savedSwitches;

	// Reads the publisher's recorded PublishSavedChanges calls so each expectation below reads as a
	// plain assertion on observed values instead of an NSubstitute Received() verification.
	private IReadOnlyList<(string SchemaName, string SavedContext, ODataContractImpact Impact)> PublishedChanges() =>
		_entitySchemaPublisher.ReceivedCalls()
			.Where(call => call.GetMethodInfo().Name == nameof(IEntitySchemaPublisher.PublishSavedChanges))
			.Select(call => {
				object[] arguments = call.GetArguments();
				return ((string)arguments[1], (string)arguments[2], (ODataContractImpact)arguments[3]);
			})
			.ToList();

	[SetUp]
	public void Setup() {
		_packageListProvider = Substitute.For<IApplicationPackageListProvider>();
		_defaultValueSourceResolver = Substitute.For<IEntitySchemaDefaultValueSourceResolver>();
		_designerClient = Substitute.For<IRemoteEntitySchemaDesignerClient>();
		_runtimeEntitySchemaReader = Substitute.For<Clio.Common.EntitySchema.IRuntimeEntitySchemaReader>();
		_lookupDefaultDisplayValueResolver = Substitute.For<ILookupDefaultDisplayValueResolver>();
		// Default: enrichment is a no-op (both fields null) so existing readbacks stay GUID-only;
		// the dedicated lookup-Const enrichment test re-stubs this to assert display-value mapping.
		_lookupDefaultDisplayValueResolver
			.Resolve(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<RemoteCommandOptions>())
			.Returns(new LookupDefaultResolution(null, null));
		_findEntitySchemaCommand = Substitute.For<FindEntitySchemaCommand>(Substitute.For<IApplicationClient>(),
			Substitute.For<IServiceUrlBuilder>(), Substitute.For<ILogger>());
		SetupPackagesWithALayer("BasePkg", "UsrPkg");
		_logger = Substitute.For<ILogger>();
		_captionCultureResolver = Substitute.For<IEntitySchemaCaptionCultureResolver>();
		// Default: effective culture is the en-US fallback (parity with the previous default behavior on
		// CI). Tests that exercise the resolved-profile path re-stub this to return uk-UA.
		_captionCultureResolver
			.ResolveEffectiveCulture(Arg.Any<EnvironmentOptions>(), Arg.Any<string?>())
			.Returns("en-US");
		_cultureCatalog = Substitute.For<ICreatioCultureCatalog>();
		// Default: every culture the existing cases write is an active SysCulture row, so the pre-save
		// culture check is transparent to them; es-ES is present but inactive for the warning case.
		_cultureCatalog.GetCultures().Returns([
			new CreatioCulture("en-US", true), new CreatioCulture("uk-UA", true),
			new CreatioCulture("de-DE", true), new CreatioCulture("es-ES", false)
		]);
		_dependencyResolver = Substitute.For<IEntitySchemaDependencyResolver>();
		// Stubbed here, not per test: an unstubbed member returning a reference type answers with null, and a
		// null resolution would fail the load path with a NullReferenceException before any assertion runs.
		_dependencyResolver.Resolve(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>())
			.Returns(EntitySchemaDependencyResolution.None);
		_entitySchemaPublisher = Substitute.For<IEntitySchemaPublisher>();
		_savedSchema = null;
		_savedSwitches = null;
		_loadedSchema = null;
		_packageListProvider.GetPackages().Returns(new[] {
			new PackageInfo(new PackageDescriptor {
				Name = "UsrPkg",
				UId = PackageUId
			}, string.Empty, Enumerable.Empty<string>())
		});
		_designerClient.SaveSchema(Arg.Any<EntityDesignSchemaDto>(), Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(callInfo => {
				_savedSchema = callInfo.ArgAt<EntityDesignSchemaDto>(0);
				_savedSwitches = (_savedSchema.AdministratedByOperations, _savedSchema.AdministratedByColumns,
					_savedSchema.AdministratedByRecords);
				return new Clio.Command.EntitySchemaDesigner.SaveDesignItemDesignerResponse {
					Success = true,
					SchemaUId = _savedSchema.UId
				};
			});
		_designerClient.SaveSchemaDbStructure(Arg.Any<Guid>(), Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(new BaseResponse {
				Success = true
			});
		_designerClient.GetRuntimeEntitySchema(Arg.Any<Guid>(), Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(callInfo => new RuntimeEntitySchemaResponse {
				Success = true,
				Schema = new RuntimeEntitySchemaDto {
					UId = callInfo.ArgAt<Guid>(0),
					Name = (_savedSchema ?? _loadedSchema)?.Name ?? "UsrVehicle"
				}
			});
		_designerClient.GetAvailableReferenceSchemas(Arg.Any<GetAvailableSchemasRequestDto>(), Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(new AvailableEntitySchemasResponse {
				Success = true,
				Items = [
					new ManagerItemDto {
						UId = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd"),
						Name = "Contact",
						Caption = "Contact"
					}
				]
			});
		_designerClient.GetSystemValues(Arg.Any<Guid>(), Arg.Any<RemoteCommandOptions>())
			.Returns(new[] {
				new SystemValueLookupValueDto {
					Value = Guid.Parse("d7c295d3-3146-4ee1-ac49-3a7bd0edc45d"),
					DisplayValue = "Current Time and Date"
				}
			});
		_defaultValueSourceResolver
			.Resolve(Arg.Any<EntitySchemaDefaultValueConfig>(), Arg.Any<int>(), Arg.Any<string>(),
				Arg.Any<RemoteCommandOptions>(), Arg.Any<string?>())
			.Returns(callInfo =>
				new EntitySchemaDefaultValueSourceResolver(_designerClient).Resolve(
					callInfo.ArgAt<EntitySchemaDefaultValueConfig>(0),
					callInfo.ArgAt<int>(1),
					callInfo.ArgAt<string>(2),
					callInfo.ArgAt<RemoteCommandOptions>(3),
					callInfo.ArgAt<string?>(4)));
		MissingReferenceSchemaExplainer missingReferenceExplainer = new(_designerClient, _dependencyResolver, _logger);
		_manager = new RemoteEntitySchemaColumnManager(
			_packageListProvider,
			new EntitySchemaColumnResolvers(
				_defaultValueSourceResolver,
				_lookupDefaultDisplayValueResolver,
				_captionCultureResolver,
				new CultureAvailabilityGuard(_cultureCatalog, _logger),
				new InheritedLookupOverride(_designerClient, Substitute.For<IRetryDelay>(), missingReferenceExplainer),
				new ReplacingLayerPermissionSwitches(_findEntitySchemaCommand, _runtimeEntitySchemaReader,
					Substitute.For<IRetryDelay>()),
				missingReferenceExplainer),
			_designerClient,
			_runtimeEntitySchemaReader,
			_dependencyResolver,
			_entitySchemaPublisher,
			_logger);
	}

	[Test]
	[Description("Adds a new own column and assigns it as primary display column when the schema has no display column yet.")]
	public void ModifyColumn_AddsOwnColumn_AndSetsPrimaryDisplayColumn() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "Name",
			Type = "Text",
			Title = "Vehicle name",
			Description = "Display caption"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		_savedSchema.Should().NotBeNull(because: "successful mutations should save the adjusted schema");
		_savedSchema.Columns.Should().ContainSingle(column => column.Name == "Name",
			because: "the new own column must be appended to the schema");
		EntitySchemaColumnDto addedColumn = _savedSchema.Columns.Single(column => column.Name == "Name");
		addedColumn.DataValueType.Should().Be(1, because: "Text should map to the supported designer value");
		addedColumn.Caption.Single().Value.Should().Be("Vehicle name", because: "title should be stored as caption");
		addedColumn.Description.Single().Value.Should().Be("Display caption",
			because: "description should be stored as a localizable designer field");
		_savedSchema.PrimaryDisplayColumn.Name.Should().Be("Name",
			because: "the first text column should become primary display when none exists");
		_designerClient.Received(1).SaveSchemaDbStructure(_savedSchema.UId, Arg.Any<Clio.Command.RemoteCommandOptions>());
		PublishedChanges().Should().Equal(
			[("UsrVehicle", "columns were saved", ODataContractImpact.Changed)],
			because: "adding a column changes the OData property list, so the publisher must be asked to rebuild");
		_designerClient.DidNotReceive().GetRuntimeEntitySchema(Arg.Any<Guid>(), Arg.Any<Clio.Command.RemoteCommandOptions>());
		// because: publishing already refreshes the schema manager; a separate runtime-availability probe is not taken on the normal path
	}

	[Test]
	[Description("The first column a package adds to an object of another package creates a replacing layer; it is saved with the switches of the running object, not those the designer returned.")]
	public void ModifyColumn_ShouldSaveTheRuntimeSwitches_WhenItCreatesAReplacingLayer() {
		// Arrange
		SetupReplacingLayer("BasePkg");

		// Act
		_manager.ModifyColumn(AddNoteColumn());

		// Assert
		_savedSwitches.Should().Be((false, false, true),
			because: "adding a column must not change the permissions the object has on the site");
	}

	[Test]
	[Description("A column added to a replacing layer the package already holds leaves the layer's stored switches alone.")]
	public void ModifyColumn_ShouldKeepTheStoredSwitches_WhenThePackageHoldsTheLayer() {
		// Arrange
		SetupReplacingLayer("BasePkg", "UsrPkg");

		// Act
		_manager.ModifyColumn(AddNoteColumn());

		// Assert
		_savedSwitches.Should().Be((true, true, false),
			because: "the stored switches of an existing layer may have been set on purpose");
	}

	[Test]
	[Description("A schema property set on an object of another package creates the replacing layer with the switches of the running object too.")]
	public void SetSchemaProperties_ShouldSaveTheRuntimeSwitches_WhenItCreatesAReplacingLayer() {
		// Arrange
		SetupReplacingLayer("BasePkg");

		// Act
		_manager.SetSchemaProperties(new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", UseLiveEditing = true
		});

		// Assert
		_savedSwitches.Should().Be((false, false, true),
			because: "both writes of the column manager go through the same save");
	}

	[Test]
	[Description("When the running object cannot be read, a new replacing layer is not saved.")]
	public void ModifyColumn_ShouldSaveNothing_WhenTheRunningObjectOfANewLayerCannotBeRead() {
		// Arrange
		SetupReplacingLayer("BasePkg");
		_runtimeEntitySchemaReader.GetByName("UsrVehicle", Arg.Any<int>())
			.Returns(_ => throw new InvalidOperationException("the read failed"));

		// Act
		Action act = () => _manager.ModifyColumn(AddNoteColumn());

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(because: "the designer's switches must not be saved instead")
			.WithMessage("Nothing was saved:*", because: "the caller must learn the outcome");
		_savedSchema.Should().BeNull(because: "the check runs before the save");
	}

	private void SetupPackagesWithALayer(params string[] packages) =>
		_findEntitySchemaCommand.FindSchemas(Arg.Any<FindEntitySchemaOptions>(), Arg.Any<int>())
			.Returns(Array.ConvertAll(packages,
				package => new EntitySchemaSearchResult("UsrVehicle", package, "Maintainer", "BaseEntity")));

	private void SetupReplacingLayer(params string[] packagesWithALayer) {
		_loadedSchema = CreateSchema(columns: [], primaryDisplayColumn: null);
		_loadedSchema.ExtendParent = true;
		_loadedSchema.AdministratedByOperations = true;
		_loadedSchema.AdministratedByColumns = true;
		SetupLoadedSchema();
		SetupPackagesWithALayer(packagesWithALayer);
		_runtimeEntitySchemaReader.GetByName("UsrVehicle", Arg.Any<int>())
			.Returns(new Clio.Common.EntitySchema.RuntimeEntitySchemaResult(Guid.NewGuid(), "UsrVehicle", IdColumnUId,
				null, null, [], AdministratedByOperations: false, AdministratedByColumns: false,
				AdministratedByRecords: true));
	}

	private static ModifyEntitySchemaColumnOptions AddNoteColumn() => new() {
		Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "add", ColumnName = "UsrNote", Type = "Text",
		Title = "Note"
	};

	[Test]
	[Description("An ordinary Guid column that becomes the key, because the old key is removed, stops being copied.")]
	public void ModifyColumn_TurnsTheCopyFlagOff_WhenAColumnBecomesTheKey() {
		// Arrange
		EntitySchemaColumnDto newKey = CreateGuidColumn("UsrKey", NameColumnUId);
		newKey.IsValueCloneable = true;
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), newKey]);
		SetupLoadedSchema();

		// Act
		_manager.ModifyColumn(new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "remove", ColumnName = "Id"
		});

		// Assert
		_savedSchema.PrimaryColumn.Name.Should().Be("UsrKey", because: "the remaining Guid column becomes the key");
		_savedSchema.Columns.Single().IsValueCloneable.Should().BeFalse(
			because: "a copied primary key would collide with the original record");
	}

	[TestCase(false, null, false, false)]
	[TestCase(true, null, true, true)]
	[TestCase(true, false, false, false)]
	[TestCase(false, true, false, true)]
	[Description("A modify keeps the stored copy flag unless the call names it, also when the new default would make a new column uncopied.")]
	public void ModifyColumn_KeepsTheStoredCopyFlag_UnlessRequested(bool stored, bool? requested, bool autoNumbered,
		bool expected) {
		// Arrange
		EntitySchemaColumnDto column = CreateTextColumn("UsrField", NameColumnUId);
		column.IsValueCloneable = stored;
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), column]);
		SetupLoadedSchema();
		ModifyEntitySchemaColumnOptions options = new() {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "modify",
			ColumnName = "UsrField",
			Title = "Renamed",
			Cloneable = requested,
			DefaultValueConfig = autoNumbered
				? new EntitySchemaDefaultValueConfig { Source = "Sequence", SequencePrefix = "R-", SequenceNumberOfChars = 5 }
				: null
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		_savedSchema.Columns.Single(saved => saved.UId == NameColumnUId).IsValueCloneable.Should().Be(expected,
			because: "the default for a new column must not touch one that already exists");
	}

	[TestCase(null, false, true)]
	[TestCase(false, false, false)]
	[TestCase(null, true, false)]
	[TestCase(true, true, true)]
	[Description("An added column keeps Creatio's default, a value that is copied with the record, unless the call says otherwise; an auto-numbered one is not copied unless asked.")]
	public void ModifyColumn_SetsTheCopyFlagOfAnAddedColumn(bool? requested, bool autoNumbered, bool expected) {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		ModifyEntitySchemaColumnOptions options = new() {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "UsrField",
			Type = "Text",
			Cloneable = requested,
			DefaultValueConfig = autoNumbered
				? new EntitySchemaDefaultValueConfig { Source = "Sequence", SequencePrefix = "R-", SequenceNumberOfChars = 5 }
				: null
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		_savedSchema.Columns.Single(column => column.Name == "UsrField").IsValueCloneable.Should().Be(expected,
			because: "the designer service stores the flag as it is sent, so it must be right here");
	}

	[Test]
	[Description("REFUSES an add whose column name already exists on the COMPILED schema but not in this package's layer of it: another package contributes it, and a duplicate member breaks code generation for that schema across the whole environment rather than only for this package.")]
	public void ModifyColumn_RefusesAdd_WhenAnotherPackageAlreadyContributesTheName() {
		// Arrange — this package's design layer knows only Id; the merged runtime schema carries UsrColumn40
		// from a sibling package, which is the collision the design-item read structurally cannot see.
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		_runtimeEntitySchemaReader.GetByName("UsrVehicle").Returns(CreateMergedRuntimeSchema());
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "UsrColumn40",
			Type = "Text"
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(
				because: "attempting it would break the schema for every package, which is far beyond what a caller "
					+ "adding one column is choosing to risk")
			.WithMessage("*UsrColumn40*")
			.And.Message.Should().Contain("WHOLE environment",
				because: "the refusal has to state the blast radius, or a reader will treat it as a naming nit and retry");
		_designerClient.DidNotReceiveWithAnyArgs().SaveSchemaDbStructure(default, default);
	}

	[Test]
	[Description("Still adds the column when the merged runtime schema cannot be read: an unreadable or absent runtime form is 'no cross-layer collision is knowable', and a guard against breaking the environment must not become the thing that blocks a legitimate first add.")]
	public void ModifyColumn_AddsColumn_WhenTheMergedRuntimeSchemaCannotBeRead() {
		// Arrange — the runtime read throws, as it does for a schema with no compiled form yet
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		// A BARE transport fault (the wrapped form is covered by the TestCase above): Creatio's client wraps most
		// faults, but not every path does, and this one must warn rather than pass for the not-compiled reason.
		_runtimeEntitySchemaReader.GetByName("UsrVehicle")
			.Returns(_ => throw new System.Net.WebException("connection reset"));
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "UsrBrandNew",
			Type = "Text"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		_savedSchema.Should().NotBeNull(because: "the add must still happen — the check degrades, it does not refuse");
		_savedSchema.Columns.Should().ContainSingle(column => column.Name == "UsrBrandNew",
			because: "a schema with no runtime form cannot have a column contributed by another layer");
		_logger.Received().WriteWarning(Arg.Is<string>(text => text.Contains("cross-package column-name")));
	}

	[Test]
	[Description("Adds the column when the merged runtime schema is readable and the name is free there — the guard's ALLOW path, which nothing exercised while the reader was left unstubbed and every add exited through the unknown-runtime branch.")]
	public void ModifyColumn_AddsColumn_WhenTheNameIsFreeOnTheCompiledSchema() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "UsrFreeName",
			Type = "Text"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		_savedSchema.Should().NotBeNull(because: "a free name must be added, not refused");
		_savedSchema.Columns.Should().ContainSingle(column => column.Name == "UsrFreeName",
			because: "the guard may only refuse a name the compiled schema already carries from another layer");
		_logger.DidNotReceive().WriteWarning(Arg.Is<string>(text => text.Contains("cross-package")));
	}

	[Test]
	[Description("Adds a column whose name this package's own layer carried when the batch STARTED, even though the compiled schema still shows it: remove-then-re-add in one batch is a supported workflow, and the compiled view cannot yet know about the removal because nothing is saved until the batch ends.")]
	public void ModifyColumns_ShouldNotRefuseReAdd_WhenTheCompiledSchemaStillCarriesThisPackagesOwnColumn() {
		// Arrange — the column exists in this package's layer AND on the compiled schema, which is exactly the
		// state a remove-then-re-add batch is in when the add runs.
		const string columnName = "UsrExternalRecordId";
		_loadedSchema = CreateSchema(columns: [
			CreateGuidColumn("Id", IdColumnUId),
			CreateGuidColumn(columnName, CodeColumnUId)
		]);
		SetupLoadedSchema();
		ModifyEntitySchemaColumnOptions[] batch = [
			new() { Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "remove", ColumnName = columnName },
			new() {
				Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "add", ColumnName = columnName,
				Type = "Guid", Title = "External record Id"
			}
		];

		// Act
		Action act = () => _manager.ModifyColumns(batch);

		// Assert
		act.Should().NotThrow(
			because: "the name belongs to this package, so the compiled hit is its own column mid-batch — refusing "
				+ "here would break a supported workflow AND blame a package that is not involved");
		_savedSchema.Columns.Should().ContainSingle(column => column.Name == columnName,
			because: "the re-added column must survive to the save");
	}

	[Test]
	[Description("Adds a column whose name a RENAME freed earlier in the same batch: the compiled schema still shows the old name, and it is still this package's own.")]
	public void ModifyColumns_ShouldNotRefuseReAdd_WhenAnEarlierRenameFreedTheNameInTheSameBatch() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [
			CreateGuidColumn("Id", IdColumnUId),
			CreateGuidColumn("UsrFoo", CodeColumnUId)
		]);
		SetupLoadedSchema();
		ModifyEntitySchemaColumnOptions[] batch = [
			new() {
				Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "modify", ColumnName = "UsrFoo",
				NewName = "UsrBar"
			},
			new() {
				Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "add", ColumnName = "UsrFoo", Type = "Text"
			}
		];

		// Act
		Action act = () => _manager.ModifyColumns(batch);

		// Assert
		act.Should().NotThrow(
			because: "a rename frees the old name inside the batch, and the name was this package's own to begin with");
		_savedSchema.Columns.Select(column => column.Name).Should().Contain("UsrBar",
			because: "the rename must have applied");
		_savedSchema.Columns.Select(column => column.Name).Should().Contain("UsrFoo",
			because: "and the re-added column must be there too");
	}

	[TestCase(typeof(System.Net.WebException))]
	[TestCase(typeof(System.Net.Sockets.SocketException))]
	[TestCase(typeof(System.IO.IOException))]
	[Description("Skips the cross-package check and still adds the column when the runtime read fails with a TRANSPORT fault, wrapped or bare: Creatio's client runs via Task.Result, so a DNS, TLS or reset failure arrives as an AggregateException — a narrower catch would abort the whole command over a check that is allowed to be skipped.")]
	public void ModifyColumn_AddsColumn_WhenTheRuntimeReadFailsWithATransportFault(Type faultType) {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		Exception inner = Activator.CreateInstance(faultType) as Exception;
		inner.Should().NotBeNull(because: "the TestCase types must be constructible exception types, or the arrange proves nothing");
		_runtimeEntitySchemaReader.GetByName("UsrVehicle")
			.Returns(_ => throw new AggregateException(inner));
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "UsrAfterTransportFault",
			Type = "Text"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		_savedSchema.Columns.Should().ContainSingle(column => column.Name == "UsrAfterTransportFault",
			because: "a transport fault must skip the check, never fail the add — the guard exists to prevent an "
				+ "environment-wide break, not to become one");
		_logger.Received().WriteWarning(Arg.Is<string>(text => text.Contains("cross-package column-name")));
	}

	[TestCase(typeof(RuntimeEntitySchemaNotFoundException))]
	[TestCase(typeof(InvalidOperationException))]
	[Description("Says NOTHING when the schema simply has no compiled form yet: that is an ordinary state for a schema created moments earlier, and one warning per add on an otherwise correct batch would train the reader to ignore the channel.")]
	public void ModifyColumn_AddsColumnSilently_WhenTheSchemaHasNoRuntimeFormYet(Type answer) {
		// Arrange — both are the reader's own "no runtime schema came back" signals
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		_runtimeEntitySchemaReader.GetByName("UsrVehicle")
			.Returns(_ => throw (Exception)Activator.CreateInstance(answer,
				"Runtime schema 'UsrVehicle' was not returned by Creatio."));
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "UsrOnFreshSchema",
			Type = "Text"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		_savedSchema.Columns.Should().ContainSingle(column => column.Name == "UsrOnFreshSchema",
			because: "a schema with no compiled form cannot host a cross-layer collision");
		_logger.DidNotReceive().WriteWarning(Arg.Is<string>(text => text.Contains("cross-package column-name")));
	}

	[Test]
	[Description("Adds a Color column as data value type 18 and does not treat it as the primary display column (Color is not text-like).")]
	public void ModifyColumn_AddsColorColumn_WhenTypeIsColor() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "Highlight",
			Type = "Color",
			Title = "Highlight color"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		_savedSchema.Should().NotBeNull(because: "adding a Color column should save the adjusted schema");
		EntitySchemaColumnDto addedColumn = _savedSchema.Columns.Single(column => column.Name == "Highlight");
		addedColumn.DataValueType.Should().Be(18,
			because: "the Color token must map to the platform Color data value type 18");
		_savedSchema.PrimaryDisplayColumn.Should().BeNull(
			because: "a Color column is not text-like, so it must not be auto-assigned as the primary display column");
	}

	[Test]
	[Description("Rejects text-only options on a Color column because Color is not a text-like type.")]
	public void ModifyColumn_Throws_WhenColorColumnUsesTextOnlyOption() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "Highlight",
			Type = "Color",
			Title = "Highlight color",
			Masked = true
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*Masked*",
				because: "text-only options like masked must not be accepted on a Color column");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	[Test]
	[Description("Materializes the DB structure before asking the publisher to publish the saved column, in that order, since the publisher's rebuild only makes sense once the DB structure exists.")]
	public void ModifyColumn_CallsPublisher_AfterSavingDbStructure() {
		// Arrange — capture the order the designer client and publisher are called in.
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		List<string> calls = [];
		_designerClient.When(c => c.SaveSchemaDbStructure(Arg.Any<Guid>(), Arg.Any<Clio.Command.RemoteCommandOptions>()))
			.Do(_ => calls.Add("save-db"));
		_entitySchemaPublisher.When(p => p.PublishSavedChanges(
				Arg.Any<Clio.Command.RemoteCommandOptions>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ODataContractImpact>()))
			.Do(_ => calls.Add("publish"));
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "add", ColumnName = "Name", Type = "Text", Title = "Vehicle name"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		calls.Should().Equal(["save-db", "publish"],
			because: "the DB structure must exist before the publisher publishes and decides whether to rebuild the OData entities");
	}

	[Test]
	[Description("Asks the publisher to publish exactly once for a multi-operation (add + modify) batch, not once per operation, with the batch-wide impact.")]
	public void ModifyColumns_CallsPublisherOnce_ForMultiOperationBatch() {
		// Arrange
		_loadedSchema = CreateSchema(
			columns: [CreateGuidColumn("Id", IdColumnUId), CreateTextColumn("Status", CodeColumnUId)],
			primaryDisplayColumn: null);
		SetupLoadedSchema();
		ModifyEntitySchemaColumnOptions[] batch = [
			new() { Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "add", ColumnName = "Name", Type = "Text", Title = "Vehicle name" },
			new() { Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "modify", ColumnName = "Status", Title = "Vehicle status" }
		];

		// Act
		_manager.ModifyColumns(batch);

		// Assert
		PublishedChanges().Should().Equal(
			[("UsrVehicle", "columns were saved", ODataContractImpact.Changed)],
			because: "a multi-column batch must publish exactly once, not once per operation, and the add in the batch changes the OData contract");
	}

	[Test]
	[Description("Resolves the OData contract impact as Changed when a column is added, since adding a column changes the OData property list.")]
	public void ModifyColumn_ResolvesChangedImpact_WhenColumnIsAdded() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "add", ColumnName = "UsrProbe", Type = "Text"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		PublishedChanges().Should().Equal(
			[("UsrVehicle", "columns were saved", ODataContractImpact.Changed)],
			because: "adding a column changes the OData property list");
	}

	[Test]
	[Description("Resolves the OData contract impact as Changed when a column is removed, since removing a column changes the OData property list.")]
	public void ModifyColumn_ResolvesChangedImpact_WhenColumnIsRemoved() {
		// Arrange
		const string columnName = "UsrProbe";
		_loadedSchema = CreateSchema(columns: [
			CreateGuidColumn("Id", IdColumnUId),
			CreateGuidColumn(columnName, CodeColumnUId)
		], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "remove", ColumnName = columnName
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		PublishedChanges().Should().Equal(
			[("UsrVehicle", "columns were saved", ODataContractImpact.Changed)],
			because: "removing a column changes the OData property list");
	}

	[Test]
	[Description("Resolves the OData contract impact as Changed when a modify supplies a new type, since changing a column's type changes its EDM type in the contract.")]
	public void ModifyColumn_ResolvesChangedImpact_WhenModifySuppliesType() {
		// Arrange
		EntitySchemaColumnDto column = CreateTextColumn("Status", CodeColumnUId);
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), column], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "modify", ColumnName = "Status", Type = "Integer"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		PublishedChanges().Should().Equal(
			[("UsrVehicle", "columns were saved", ODataContractImpact.Changed)],
			because: "changing a column's type changes its EDM type in the OData contract");
	}

	[Test]
	[Description("Resolves the OData contract impact as Changed when a modify supplies a reference schema, since changing a lookup's reference schema changes a navigation property in the contract.")]
	public void ModifyColumn_ResolvesChangedImpact_WhenModifySuppliesReferenceSchema() {
		// Arrange
		EntitySchemaColumnDto column = CreateLookupColumn("Owner", NameColumnUId, "Account");
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), column], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "modify", ColumnName = "Owner", ReferenceSchemaName = "Contact"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		PublishedChanges().Should().Equal(
			[("UsrVehicle", "columns were saved", ODataContractImpact.Changed)],
			because: "changing a lookup's reference schema changes a navigation property in the OData contract");
	}

	[Test]
	[Description("Resolves the OData contract impact as Changed when a modify renames the column, since the property name is what the OData contract publishes.")]
	public void ModifyColumn_ResolvesChangedImpact_WhenModifyRenamesColumn() {
		// Arrange
		EntitySchemaColumnDto column = CreateTextColumn("Status", CodeColumnUId);
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), column], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "modify", ColumnName = "Status", NewName = "UsrStatus"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		PublishedChanges().Should().Equal(
			[("UsrVehicle", "columns were saved", ODataContractImpact.Changed)],
			because: "the property name is the first thing the OData contract carries, so a rename leaves the old name published until the entities assembly is rebuilt");
	}

	[TestCase(nameof(ModifyEntitySchemaColumnOptions.Title), "Vehicle status")]
	[TestCase(nameof(ModifyEntitySchemaColumnOptions.Description), "Status description")]
	[TestCase(nameof(ModifyEntitySchemaColumnOptions.DefaultValue), "1")]
	[TestCase(nameof(ModifyEntitySchemaColumnOptions.Masked), true)]
	[TestCase(nameof(ModifyEntitySchemaColumnOptions.UsageType), "Advanced")]
	[TestCase(nameof(ModifyEntitySchemaColumnOptions.Required), true)]
	[Description("Resolves the OData contract impact as Unchanged when a modify touches only a designer-level property absent from the OData contract: caption, description, default value, mask, usage type, or required.")]
	public void ModifyColumn_ResolvesUnchangedImpact_ForDesignerOnlyProperty(string propertyName, object value) {
		// Arrange
		EntitySchemaColumnDto column = CreateTextColumn("Status", CodeColumnUId);
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), column], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "modify", ColumnName = "Status"
		};
		typeof(ModifyEntitySchemaColumnOptions).GetProperty(propertyName)!.SetValue(options, value);

		// Act
		_manager.ModifyColumn(options);

		// Assert
		PublishedChanges().Should().Equal(
			[("UsrVehicle", "columns were saved", ODataContractImpact.Unchanged)],
			because: "a caption, description, default value, mask, usage type, or required flag is absent from the published OData contract");
	}

	[Test]
	[Description("Verifies the final batch state when an ordered remove is followed by an add of the same column name.")]
	public void ModifyColumns_ShouldVerifyFinalState_WhenRemovedColumnIsReaddedInSameBatch() {
		// Arrange
		const string columnName = "UsrExternalRecordId";
		_loadedSchema = CreateSchema(columns: [
			CreateGuidColumn("Id", IdColumnUId),
			CreateGuidColumn(columnName, CodeColumnUId)
		]);
		SetupLoadedSchema();
		ModifyEntitySchemaColumnOptions[] batch = [
			new() {
				Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "remove", ColumnName = columnName
			},
			new() {
				Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "add", ColumnName = columnName,
				Type = "Guid", Title = "External record Id"
			}
		];

		// Act
		Action act = () => _manager.ModifyColumns(batch);

		// Assert
		act.Should().NotThrow(
			because: "verification must evaluate the final ordered batch state instead of requiring an intermediate removal to remain visible");
		_savedSchema.Columns.Should().ContainSingle(column => column.Name == columnName,
			because: "the later add should leave exactly one final column with the re-used name");
	}

	[Test]
	[Description("Propagates a publish failure raised by the publisher, since fault handling for the publish/rebuild pipeline lives entirely in IEntitySchemaPublisher and must not be duplicated or swallowed here.")]
	public void ModifyColumn_Throws_WhenPublisherThrows() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		_entitySchemaPublisher.When(p => p.PublishSavedChanges(
				Arg.Any<Clio.Command.RemoteCommandOptions>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ODataContractImpact>()))
			.Do(_ => throw new InvalidOperationException("Compilation failed."));
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "add", ColumnName = "Name", Type = "Text", Title = "Vehicle name"
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<InvalidOperationException>()
			.WithMessage("*Compilation failed.*",
				because: "a publish failure must surface to the caller, not be swallowed by the column manager");
	}

	[Test]
	[Description("Modifies an own lookup column, preserves unspecified fields, and updates the reference schema when requested.")]
	public void ModifyColumn_UpdatesOwnColumn_AndPreservesUnspecifiedFields() {
		// Arrange
		EntitySchemaColumnDto ownerColumn = CreateLookupColumn("Owner", NameColumnUId, "Account");
		ownerColumn.Indexed = true;
		ownerColumn.IsValueCloneable = true;
		ownerColumn.RequirementType = (int)EntitySchemaColumnRequirementType.ApplicationLevel;
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), ownerColumn]);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "modify",
			ColumnName = "Owner",
			NewName = "PrimaryOwner",
			Title = "Primary owner",
			Description = "Main owner reference",
			ReferenceSchemaName = "Contact"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto savedColumn = _savedSchema.Columns.Single(column => column.UId == NameColumnUId);
		savedColumn.Name.Should().Be("PrimaryOwner", because: "rename should update the column code");
		EntitySchemaDesignerSupport.GetLocalizableValue(savedColumn.Caption).Should().Be("Primary owner",
			because: "title should be updated for the effective current culture without assuming a single localization entry");
		EntitySchemaDesignerSupport.GetLocalizableValue(savedColumn.Description).Should().Be("Main owner reference",
			because: "description should be updated");
		savedColumn.ReferenceSchema.Name.Should().Be("Contact",
			because: "lookup reference changes must be reflected in the saved payload");
		savedColumn.Indexed.Should().BeTrue(because: "unspecified flags must be preserved");
		savedColumn.IsValueCloneable.Should().BeTrue(because: "unspecified flags must be preserved");
		savedColumn.RequirementType.Should().Be((int)EntitySchemaColumnRequirementType.ApplicationLevel,
			because: "unspecified required settings must be preserved");
		_designerClient.Received(1).SaveSchemaDbStructure(_savedSchema.UId, Arg.Any<Clio.Command.RemoteCommandOptions>());
		PublishedChanges().Should().Equal(
			[("UsrVehicle", "columns were saved", ODataContractImpact.Changed)],
			because: "changing a column's reference schema changes a navigation property in the OData contract");
		_designerClient.DidNotReceive().GetRuntimeEntitySchema(Arg.Any<Guid>(), Arg.Any<Clio.Command.RemoteCommandOptions>());
		// because: publishing already refreshes the schema manager; a separate runtime-availability probe is not taken on the normal path
	}

	[Test]
	[Description("Persists the requested UsageType ordinal when an add supplies usage-type Advanced.")]
	public void ModifyColumn_ShouldPersistUsageTypeAdvanced_WhenAddSuppliesUsageType() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "Name",
			Type = "Text",
			UsageType = "Advanced"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto addedColumn = _savedSchema.Columns.Single(column => column.Name == "Name");
		addedColumn.UsageType.Should().Be(1,
			because: "the friendly name Advanced must map to the backend UsageType ordinal 1 on add");
	}

	[Test]
	[Description("Defaults UsageType to General (ordinal 0) when an add omits usage-type, matching the backend default.")]
	public void ModifyColumn_ShouldPersistUsageTypeGeneral_WhenAddOmitsUsageType() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "Name",
			Type = "Text"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto addedColumn = _savedSchema.Columns.Single(column => column.Name == "Name");
		addedColumn.UsageType.Should().Be(0,
			because: "an add without usage-type must persist General (ordinal 0), matching the backend default");
	}

	[Test]
	[Description("Accepts usage-type on a column of any type (Boolean + None) without type-gating.")]
	public void ModifyColumn_ShouldAcceptUsageType_WhenColumnTypeIsNonTextNonDate() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "UsrActive",
			Type = "Boolean",
			UsageType = "None"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto addedColumn = _savedSchema.Columns.Single(column => column.Name == "UsrActive");
		addedColumn.UsageType.Should().Be(2,
			because: "UsageType is type-independent and must apply to a Boolean column just like any other type");
	}

	[Test]
	[Description("Leaves the stored UsageType unchanged when a modify changes only an unrelated property (starts from a non-General value).")]
	public void ModifyColumn_ShouldPreserveUsageType_WhenModifyDoesNotSupplyUsageType() {
		// Arrange
		EntitySchemaColumnDto nameColumn = CreateTextColumn("Name", NameColumnUId);
		nameColumn.UsageType = 2; // None — non-General so "preserved" cannot be confused with a reset to 0
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), nameColumn]);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "modify",
			ColumnName = "Name",
			Title = "Vehicle name"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto savedColumn = _savedSchema.Columns.Single(column => column.UId == NameColumnUId);
		savedColumn.UsageType.Should().Be(2,
			because: "a modify that does not supply usage-type must leave the stored value unchanged, not reset it to General");
	}

	[Test]
	[Description("Updates the stored UsageType when a modify supplies only usage-type.")]
	public void ModifyColumn_ShouldSetUsageType_WhenModifyOnlySuppliesUsageType() {
		// Arrange
		EntitySchemaColumnDto nameColumn = CreateTextColumn("Name", NameColumnUId);
		nameColumn.UsageType = 0;
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), nameColumn]);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "modify",
			ColumnName = "Name",
			UsageType = "None"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto savedColumn = _savedSchema.Columns.Single(column => column.UId == NameColumnUId);
		savedColumn.UsageType.Should().Be(2,
			because: "a supplied usage-type must overwrite the stored value on modify");
	}

	[Test]
	[Description("Throws a friendly error and saves nothing when usage-type is not one of General/Advanced/None.")]
	public void ModifyColumn_ShouldThrowAndNotSave_WhenUsageTypeIsInvalid() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "Name",
			Type = "Text",
			UsageType = "Foo"
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("usage-type must be one of: General, Advanced, None.",
				because: "an unrecognized usage-type must fail fast with the exact user-friendly message");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	[Test]
	[Description("Surfaces UsageType on the structured read model as a friendly, round-trippable name.")]
	public void GetColumnProperties_ShouldSurfaceUsageType_AsFriendlyName() {
		// Arrange
		EntitySchemaColumnDto nameColumn = CreateTextColumn("Name", NameColumnUId);
		nameColumn.UsageType = 1;
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), nameColumn]);
		SetupLoadedSchema();

		// Act
		EntitySchemaColumnPropertiesInfo result = _manager.GetColumnProperties(new GetEntitySchemaColumnPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			ColumnName = "Name"
		});

		// Assert
		result.UsageType.Should().Be("Advanced",
			because: "the read path must surface UsageType ordinal 1 as the friendly name Advanced for round-tripping");
	}

	[Test]
	[Description("Falls back to the column name when add requests an empty title so caption is never persisted as empty.")]
	public void ModifyColumn_AddsOwnColumn_UsesColumnName_WhenTitleIsEmpty() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "UsrVehicleStatus",
			Type = "Lookup",
			Title = string.Empty,
			ReferenceSchemaName = "Contact"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto addedColumn = _savedSchema.Columns.Single(column => column.Name == "UsrVehicleStatus");
		EntitySchemaDesignerSupport.GetLocalizableValue(addedColumn.Caption).Should().Be("UsrVehicleStatus",
			because: "empty add titles should fall back to the column code instead of storing an empty caption");
	}

	[Test]
	[Description("Saves only the provided en-US title localization without synthesizing extra culture entries when only en-US is given.")]
	public void ModifyColumn_AddsOwnColumn_SavesOnlyProvidedLocalizations_WhenOnlyEnUsTitleLocalizationIsProvided() {
		// Arrange
		using CultureScope cultureScope = new("uk-UA");
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "UsrVehicleStatus",
			Type = "Text",
			TitleLocalizations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
				["en-US"] = "Status"
			}
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto addedColumn = _savedSchema.Columns.Single(column => column.Name == "UsrVehicleStatus");
		addedColumn.Caption.Should().Contain(item => item.CultureName == "en-US" && item.Value == "Status",
			because: "the provided en-US title must be saved");
		addedColumn.Caption.Should().NotContain(item => item.CultureName == "uk-UA",
			because: "no uk-UA entry should be synthesized when only en-US was provided");
	}

	[Test]
	[Description("Falls back to the column name when add requests a whitespace title so caption is never persisted as empty.")]
	public void ModifyColumn_AddsOwnColumn_UsesColumnName_WhenTitleIsWhitespace() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "UsrVehicleStatus",
			Type = "Lookup",
			Title = "   ",
			ReferenceSchemaName = "Contact"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto addedColumn = _savedSchema.Columns.Single(column => column.Name == "UsrVehicleStatus");
		EntitySchemaDesignerSupport.GetLocalizableValue(addedColumn.Caption).Should().Be("UsrVehicleStatus",
			because: "whitespace add titles should fall back to the column code instead of storing an empty caption");
	}

	[Test]
	[Description("Keeps the existing caption when modify receives an empty title so blank payloads do not clear captions.")]
	public void ModifyColumn_PreservesCaption_WhenTitleIsEmpty() {
		// Arrange
		EntitySchemaColumnDto statusColumn = CreateTextColumn("UsrVehicleStatus", NameColumnUId);
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), statusColumn]);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "modify",
			ColumnName = "UsrVehicleStatus",
			Title = string.Empty
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto savedColumn = _savedSchema.Columns.Single(column => column.Name == "UsrVehicleStatus");
		EntitySchemaDesignerSupport.GetLocalizableValue(savedColumn.Caption).Should().Be("UsrVehicleStatus",
			because: "empty modify titles should be ignored and should not clear existing captions");
	}

	[Test]
	[Description("Trims caption updates when modify receives a title with surrounding spaces.")]
	public void ModifyColumn_UpdatesCaptionWithTrimmedValue_WhenTitleContainsWhitespacePadding() {
		// Arrange
		EntitySchemaColumnDto statusColumn = CreateTextColumn("UsrVehicleStatus", NameColumnUId);
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), statusColumn]);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "modify",
			ColumnName = "UsrVehicleStatus",
			Title = "  Vehicle Status  "
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto savedColumn = _savedSchema.Columns.Single(column => column.Name == "UsrVehicleStatus");
		EntitySchemaDesignerSupport.GetLocalizableValue(savedColumn.Caption).Should().Be("Vehicle Status",
			because: "modify title updates should trim accidental whitespace from caller payloads");
	}

	[Test]
	[Description("Saves only the provided en-US title localization without synthesizing extra culture entries when only en-US is given for modify.")]
	public void ModifyColumn_SavesOnlyProvidedLocalizations_WhenOnlyEnUsTitleLocalizationIsProvided() {
		// Arrange
		using CultureScope cultureScope = new("uk-UA");
		EntitySchemaColumnDto statusColumn = CreateTextColumn("UsrVehicleStatus", NameColumnUId);
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), statusColumn]);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "modify",
			ColumnName = "UsrVehicleStatus",
			TitleLocalizations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
				["en-US"] = "Vehicle Status"
			}
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto savedColumn = _savedSchema.Columns.Single(column => column.Name == "UsrVehicleStatus");
		savedColumn.Caption.Should().Contain(item => item.CultureName == "en-US" && item.Value == "Vehicle Status",
			because: "the provided en-US title localization must be saved");
		savedColumn.Caption.Should().NotContain(item => item.CultureName == "uk-UA",
			because: "no uk-UA entry should be synthesized when only en-US was explicitly provided");
		savedColumn.Caption.Select(item => item.CultureName).Should().OnlyHaveUniqueItems(
			because: "caption must not contain duplicate culture entries");
	}

	[Test]
	[Description("Anchors a written column caption to the resolved profile culture (uk-UA) when the resolver succeeds (AC-02, WRITE path).")]
	public void SetLocalizableValue_ShouldUseEffectiveCulture_WhenProfileResolved() {
		// Arrange — the profile culture resolves to uk-UA for this run.
		_captionCultureResolver
			.ResolveEffectiveCulture(Arg.Any<EnvironmentOptions>(), Arg.Any<string?>())
			.Returns("uk-UA");
		EntitySchemaColumnDto statusColumn = CreateTextColumn("UsrVehicleStatus", NameColumnUId);
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), statusColumn]);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "modify",
			ColumnName = "UsrVehicleStatus",
			Title = "Статус"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto savedColumn = _savedSchema.Columns.Single(column => column.Name == "UsrVehicleStatus");
		savedColumn.Caption.Should().Contain(item => item.CultureName == "uk-UA" && item.Value == "Статус",
			because: "a resolved profile culture must anchor the written column caption (AC-02)");
	}

	[Test]
	[Description("A package-layer column read takes the title and description from the connected user's profile culture, not from the machine that runs clio.")]
	public void GetColumnProperties_ShouldUseProfileCulture_WhenHostLocaleDiffers() {
		// Arrange
		using CultureScope cultureScope = new("de-DE");
		SetupProfileCulture("uk-UA");
		EntitySchemaColumnDto nameColumn = CreateTextColumn("Name", NameColumnUId);
		nameColumn.Caption = CreateTranslations("Name");
		nameColumn.Description = CreateTranslations("Hint");
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), nameColumn]);
		SetupLoadedSchema();
		GetEntitySchemaColumnPropertiesOptions options = new() {
			Environment = "dev", Package = "UsrPkg", SchemaName = "UsrVehicle", ColumnName = "Name"
		};

		// Act
		EntitySchemaColumnPropertiesInfo result = _manager.GetColumnProperties(options);

		// Assert
		result.Title.Should().Be("Name uk-UA",
			because: "the title must be the one the connected user sees on the site");
		result.Description.Should().Be("Hint uk-UA",
			because: "the description must not be in another language than the title");
		_captionCultureResolver.Received(1).ResolveEffectiveCulture(options, null);
	}

	[Test]
	[Description("A package-layer column read skips blank translations at every fallback step, as the merged read does.")]
	public void GetColumnProperties_ShouldSkipBlankTitles_WhenFallingBack(
		[Values(false, true)] bool englishIsBlank) {
		// Arrange
		SetupProfileCulture("uk-UA");
		EntitySchemaColumnDto nameColumn = CreateTextColumn("Name", NameColumnUId);
		nameColumn.Caption = CreateTranslations("Name");
		nameColumn.Caption.Single(caption => caption.CultureName == "uk-UA").Value = " ";
		if (englishIsBlank) {
			nameColumn.Caption.Single(caption => caption.CultureName == "en-US").Value = "";
		}
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), nameColumn]);
		SetupLoadedSchema();

		// Act
		EntitySchemaColumnPropertiesInfo result = _manager.GetColumnProperties(new GetEntitySchemaColumnPropertiesOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", ColumnName = "Name"
		});

		// Assert
		result.Title.Should().Be(englishIsBlank ? "Name de-DE" : "Name en-US",
			because: "a blank translation tells the caller nothing, so the next culture that has a title is used");
	}

	[Test]
	[Description("A merged column read asks the runtime reader for the connected user's profile culture.")]
	public void GetColumnProperties_ShouldReadProfileCulture_WhenPackageIsOmitted() {
		// Arrange
		SetupProfileCulture("uk-UA");
		_runtimeEntitySchemaReader.GetByName("Account", System.Threading.Timeout.Infinite, "uk-UA", false)
			.Returns(CreateMergedRuntimeSchema());

		// Act
		EntitySchemaColumnPropertiesInfo result = _manager.GetColumnProperties(new GetEntitySchemaColumnPropertiesOptions {
			SchemaName = "Account", ColumnName = "UsrColumn40"
		});

		// Assert
		result.Title.Should().Be("Contract",
			because: "the title must come from the read made in the profile culture");
	}

	[Test]
	[Description("A package-layer schema read takes every title and description from the profile culture when the caller opts in.")]
	public void GetSchemaProperties_ShouldUseProfileCulture_WhenPackageReadOptsIn() {
		// Arrange
		using CultureScope cultureScope = new("de-DE");
		SetupProfileCulture("uk-UA");
		SetupTranslatedSchema();

		// Act
		EntitySchemaPropertiesInfo result = _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", UseProfileCulture = true
		});

		// Assert
		result.Title.Should().Be("Vehicle uk-UA", because: "the object title must follow the profile culture");
		result.Columns!.Single(column => column.Name == "Name").Title.Should().Be("Name uk-UA",
			because: "column titles must be in the same language as the object title");
	}

	[Test]
	[Description("A merged schema read passes the profile culture and the caller's timeout to the runtime reader when the caller opts in.")]
	public void GetSchemaProperties_ShouldReadProfileCulture_WhenMergedReadOptsIn() {
		// Arrange
		SetupProfileCulture("uk-UA");
		_runtimeEntitySchemaReader.GetByName("Account", 10000, "uk-UA").Returns(CreateMergedRuntimeSchema());

		// Act
		EntitySchemaPropertiesInfo result = _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			SchemaName = "Account", UseProfileCulture = true, RuntimeReadTimeoutMilliseconds = 10000
		});

		// Assert
		result.Name.Should().Be("Account", because: "the result must come from the read made in the profile culture");
	}

	[Test]
	[Description("A schema read that does not opt in never resolves the profile culture, because its options may name no environment.")]
	public void GetSchemaProperties_ShouldNotResolveProfileCulture_WhenCallerDoesNotOptIn() {
		// Arrange
		using CultureScope cultureScope = new("de-DE");
		SetupTranslatedSchema();
		_runtimeEntitySchemaReader.GetByName("Account").Returns(CreateMergedRuntimeSchema());

		// Act
		EntitySchemaPropertiesInfo layer = _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle"
		});
		_manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions { SchemaName = "Account" });

		// Assert
		layer.Title.Should().Be("Vehicle de-DE", because: "internal callers keep reading the host culture");
		_captionCultureResolver.DidNotReceiveWithAnyArgs().ResolveEffectiveCulture(default!, default);
	}

	[TestCase("Базовий об'єкт", false, "Vehicle")]
	[TestCase("Транспорт", false, "Транспорт")]
	[TestCase("Базовий об'єкт", true, "Базовий об'єкт")]
	[Description("A package-layer schema read skips a profile-culture title the site copied from the parent, unless the layer replaces its parent.")]
	public void GetSchemaProperties_ShouldSkipTitleCopiedFromParent_WhenPackageLayerIsNotTranslated(
		string ukrainianTitle, bool extendParent, string expectedTitle) {
		// Arrange
		Guid parentUId = Guid.Parse("1bab9dcf-17d5-49f8-9536-8e0064f1dce0");
		SetupProfileCulture("uk-UA");
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)]);
		_loadedSchema.Caption = [
			new Clio.Command.EntitySchemaDesigner.LocalizableStringDto { CultureName = "en-US", Value = "Vehicle" },
			new Clio.Command.EntitySchemaDesigner.LocalizableStringDto { CultureName = "uk-UA", Value = ukrainianTitle }
		];
		_loadedSchema.ExtendParent = extendParent;
		_loadedSchema.ParentSchema = new EntityDesignSchemaDto { UId = parentUId, Name = "BaseEntity" };
		SetupLoadedSchema();
		_runtimeEntitySchemaReader.TryGetTitlesByUId(parentUId, 10000).Returns(new Clio.Common.EntitySchema.RuntimeEntitySchemaTitles(
			new Dictionary<string, string> { ["en-US"] = "Base object", ["uk-UA"] = "Базовий об'єкт" },
			new Dictionary<string, string>()));

		// Act
		EntitySchemaPropertiesInfo result = _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", UseProfileCulture = true, RuntimeReadTimeoutMilliseconds = 10000
		});

		// Assert
		result.Title.Should().Be(expectedTitle,
			because: "a title equal to the parent's belongs to the parent, unless the layer is the parent object itself");
	}

	[Test]
	[Description("A package-layer schema read keeps its titles when the parent's titles cannot be read.")]
	public void GetSchemaProperties_ShouldKeepTitle_WhenParentTitlesCannotBeRead() {
		// Arrange
		Guid parentUId = Guid.Parse("1bab9dcf-17d5-49f8-9536-8e0064f1dce0");
		SetupProfileCulture("uk-UA");
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)]);
		_loadedSchema.Caption = CreateTranslations("Vehicle");
		_loadedSchema.ParentSchema = new EntityDesignSchemaDto { UId = parentUId, Name = "BaseEntity" };
		SetupLoadedSchema();
		_runtimeEntitySchemaReader.TryGetTitlesByUId(parentUId, Arg.Any<int>())
			.Returns((Clio.Common.EntitySchema.RuntimeEntitySchemaTitles)null);

		// Act
		EntitySchemaPropertiesInfo result = _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", UseProfileCulture = true
		});

		// Assert
		result.Title.Should().Be("Vehicle uk-UA", because: "the parent read only refines the title");
		_runtimeEntitySchemaReader.Received(1).TryGetTitlesByUId(parentUId, 10_000);
	}

	[Test]
	[Description("A package-layer schema read that does not opt into the profile culture reads titles as stored and makes no parent read.")]
	public void GetSchemaProperties_ShouldNotReadParent_WhenCallerDoesNotOptIntoProfileCulture() {
		// Arrange
		using CultureScope cultureScope = new("uk-UA");
		Guid parentUId = Guid.Parse("1bab9dcf-17d5-49f8-9536-8e0064f1dce0");
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)]);
		_loadedSchema.Caption = CreateTranslations("Vehicle");
		_loadedSchema.ParentSchema = new EntityDesignSchemaDto { UId = parentUId, Name = "BaseEntity" };
		SetupLoadedSchema();

		// Act
		EntitySchemaPropertiesInfo result = _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle"
		});

		// Assert
		result.Title.Should().Be("Vehicle uk-UA", because: "internal callers keep reading the host culture as stored");
		_runtimeEntitySchemaReader.DidNotReceiveWithAnyArgs().TryGetTitlesByUId(default, default);
	}

	private void SetupProfileCulture(string cultureName) =>
		_captionCultureResolver.ResolveEffectiveCulture(Arg.Any<EnvironmentOptions>(), Arg.Any<string?>())
			.Returns(cultureName);

	private void SetupTranslatedSchema() {
		EntitySchemaColumnDto nameColumn = CreateTextColumn("Name", NameColumnUId);
		nameColumn.Caption = CreateTranslations("Name");
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), nameColumn]);
		_loadedSchema.Caption = CreateTranslations("Vehicle");
		SetupLoadedSchema();
	}

	private static List<Clio.Command.EntitySchemaDesigner.LocalizableStringDto> CreateTranslations(string text) =>
		new[] { "en-US", "uk-UA", "de-DE" }
			.Select(culture => new Clio.Command.EntitySchemaDesigner.LocalizableStringDto {
				CultureName = culture, Value = $"{text} {culture}"
			})
			.ToList();

	[Test]
	[Description("GetColumnProperties throws the enriched error when the schema is unavailable — the read path surfaces the diagnostic without any side effects (ENG-91314).")]
	public void GetColumnProperties_ShouldThrowEnrichedError_WhenSchemaIsUnavailable() {
		// Arrange
		SetupUnavailableSchema();

		// Act
		Action act = () => _manager.GetColumnProperties(new GetEntitySchemaColumnPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			ColumnName = "Name"
		});

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(
			because: "an unavailable schema on a read path must surface the enriched diagnostic, not silently succeed");
	}

	[Test]
	[Description("GetSchemaProperties throws the enriched error when the schema is unavailable — the read path surfaces the diagnostic without any side effects (ENG-91314).")]
	public void GetSchemaProperties_ShouldThrowEnrichedError_WhenSchemaIsUnavailable() {
		// Arrange
		SetupUnavailableSchema();

		// Act
		Action act = () => _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle"
		});

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(
			because: "an unavailable schema on a read path must surface the enriched diagnostic, not silently succeed");
	}

	[Test]
	[Description("Preserves all entity-level caption culture entries when a column mutation is applied, so that multi-language entity titles survive the LoadSchema-SaveSchema round-trip.")]
	public void ModifyColumn_PreservesAllEntityCultureCaptions_WhenSchemaHasMultiCultureEntityCaption() {
		// Arrange
		using CultureScope cultureScope = new("uk-UA");
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		_loadedSchema.Caption = [
			new Clio.Command.EntitySchemaDesigner.LocalizableStringDto { CultureName = "en-US", Value = "MyTest" },
			new Clio.Command.EntitySchemaDesigner.LocalizableStringDto { CultureName = "uk-UA", Value = "Об'єкт" }
		];
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "UsrStartDate",
			Type = "DateTime",
			TitleLocalizations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
				["en-US"] = "Start date"
			}
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		_savedSchema.Caption.Should().Contain(c => c.CultureName == "en-US" && c.Value == "MyTest",
			because: "the en-US entity caption must be preserved after a column mutation");
		_savedSchema.Caption.Should().Contain(c => c.CultureName == "uk-UA" && c.Value == "Об'єкт",
			because: "the uk-UA entity caption must also be preserved so that a round-trip through LoadSchema/SaveSchema does not wipe other-culture titles");
	}

	[Test]
	[Description("Removes an own column, reassigns display column fallback, and clears other schema-level references.")]
	public void ModifyColumn_RemovesOwnColumn_AndReassignsReferences() {
		// Arrange
		EntitySchemaColumnDto idColumn = CreateGuidColumn("Id", IdColumnUId);
		EntitySchemaColumnDto nameColumn = CreateTextColumn("Name", NameColumnUId);
		EntitySchemaColumnDto codeColumn = CreateTextColumn("Code", CodeColumnUId);
		_loadedSchema = CreateSchema(columns: [idColumn, nameColumn, codeColumn], primaryDisplayColumn: nameColumn);
		_loadedSchema.PrimaryImageColumn = nameColumn;
		_loadedSchema.PrimaryColorColumn = nameColumn;
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "remove",
			ColumnName = "Name"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		_savedSchema.Columns.Should().NotContain(column => column.Name == "Name",
			because: "the removed own column should not be persisted");
		_savedSchema.PrimaryDisplayColumn.Name.Should().Be("Code",
			because: "the next available text column should replace the display column");
		_savedSchema.PrimaryImageColumn.Should().BeNull(because: "non-required schema references should be cleared");
		_savedSchema.PrimaryColorColumn.Should().BeNull(because: "non-required schema references should be cleared");
	}

	[Test]
	[Description("Overrides an inherited column's caption in place on InheritedColumns, leaving uId/name/type unchanged and not moving it to own columns.")]
	public void ModifyColumn_ShouldOverrideInheritedCaptionInPlace_WhenModifyIsCaptionOnly() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)],
			inheritedColumns: [CreateTextColumn("Symptoms", NameColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrTickets",
			Action = "modify",
			ColumnName = "Symptoms",
			Title = "Description"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		_savedSchema.Should().NotBeNull(because: "a caption override of an inherited column should save the schema");
		_savedSchema.Columns.Should().NotContain(column => column.Name == "Symptoms",
			because: "the inherited column must not be redefined as an own column");
		EntitySchemaColumnDto inheritedColumn = _savedSchema.InheritedColumns.Single(column => column.Name == "Symptoms");
		inheritedColumn.UId.Should().Be(NameColumnUId, because: "the inherited column's uId must stay unchanged");
		inheritedColumn.DataValueType.Should().Be(1, because: "the inherited column's type must stay unchanged");
		EntitySchemaDesignerSupport.GetLocalizableValue(inheritedColumn.Caption, "en-US").Should().Be("Description",
			because: "the caption override must be applied in place on the inherited column");
	}

	[Test]
	[Description("Fails closed: every settable option on ModifyEntitySchemaColumnOptions other than caption, description, and reference schema must be rejected on an inherited column, so a newly added option cannot silently bypass the inherited read-only guard.")]
	public void ModifyColumn_ShouldRejectEveryNonCaptionOption_OnInheritedColumn() {
		// Arrange — the identity/target/culture and caption/description fields that are NOT column mutations.
		HashSet<string> allowedNonMutationOptions = new(StringComparer.Ordinal) {
			nameof(ModifyEntitySchemaColumnOptions.Package),
			nameof(ModifyEntitySchemaColumnOptions.PackageNameAlias),
			nameof(ModifyEntitySchemaColumnOptions.SchemaName),
			nameof(ModifyEntitySchemaColumnOptions.Action),
			nameof(ModifyEntitySchemaColumnOptions.ColumnName),
			nameof(ModifyEntitySchemaColumnOptions.CaptionCulture),
			nameof(ModifyEntitySchemaColumnOptions.Title),
			nameof(ModifyEntitySchemaColumnOptions.TitleLocalizations),
			nameof(ModifyEntitySchemaColumnOptions.Description),
			nameof(ModifyEntitySchemaColumnOptions.DescriptionLocalizations),
			nameof(ModifyEntitySchemaColumnOptions.ReferenceSchemaName)
		};
		PropertyInfo[] mutationProperties = typeof(ModifyEntitySchemaColumnOptions)
			.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
			.Where(property => property.CanWrite && !allowedNonMutationOptions.Contains(property.Name))
			.ToArray();
		mutationProperties.Should().NotBeEmpty(
			because: "the drift test must actually exercise the non-caption mutation options");

		foreach (PropertyInfo property in mutationProperties) {
			_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)],
				inheritedColumns: [CreateTextColumn("Symptoms", NameColumnUId)], primaryDisplayColumn: null);
			SetupLoadedSchema();
			_designerClient.ClearReceivedCalls();
			var options = new ModifyEntitySchemaColumnOptions {
				Package = "UsrPkg",
				SchemaName = "UsrTickets",
				Action = "modify",
				ColumnName = "Symptoms"
			};
			property.SetValue(options, CreateRepresentativeMutationValue(property.PropertyType, property.Name));

			// Act
			Action act = () => _manager.ModifyColumn(options);

			// Assert
			act.Should().Throw<EntitySchemaDesignerException>(
					because: $"the non-overridable option '{property.Name}' must be rejected on an inherited column so a new option cannot silently bypass the guard")
				.WithMessage("*inherited; only its caption, description, and (for a lookup) reference-schema-name can be overridden*");
			_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
				Arg.Any<Clio.Command.RemoteCommandOptions>());
		}
	}

	[Test]
	[Description("Verifies the inherited-caption readback against the effective-culture (non-en-US) entry of title-localizations, exercising ResolveExpectedCaption/FindCultureValue.")]
	public void ModifyColumn_ShouldVerifyInheritedCaptionOverride_ForNonEnUsEffectiveCulture() {
		// Arrange
		_captionCultureResolver.ResolveEffectiveCulture(Arg.Any<EnvironmentOptions>(), Arg.Any<string?>())
			.Returns("uk-UA");
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)],
			inheritedColumns: [CreateTextColumn("Symptoms", NameColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrTickets",
			Action = "modify",
			ColumnName = "Symptoms",
			TitleLocalizations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
				["en-US"] = "Description",
				["uk-UA"] = "Опис"
			}
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto inheritedColumn = _savedSchema.InheritedColumns.Single(column => column.Name == "Symptoms");
		EntitySchemaDesignerSupport.GetLocalizableValue(inheritedColumn.Caption, "uk-UA").Should().Be("Опис",
			because: "the effective-culture (uk-UA) caption override must be applied and pass readback verification");
		EntitySchemaDesignerSupport.GetLocalizableValue(inheritedColumn.Caption, "en-US").Should().Be("Description",
			because: "the en-US localization must also be persisted");
	}

	[Test]
	[Description("An inherited-caption override fails when the written culture reads back blank, even if the en-US caption equals the requested one.")]
	public void ModifyColumn_ShouldFail_WhenWrittenCultureReadsBackBlank() {
		// Arrange
		SetupProfileCulture("uk-UA");
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)],
			inheritedColumns: [CreateTextColumn("Symptoms", NameColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		_designerClient.When(client => client.SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
				Arg.Any<Clio.Command.RemoteCommandOptions>()))
			.Do(call => call.ArgAt<EntityDesignSchemaDto>(0).InheritedColumns
				.Single(column => column.Name == "Symptoms").Caption
				.Single(caption => caption.CultureName == "uk-UA").Value = "");
		ModifyEntitySchemaColumnOptions options = new() {
			Package = "UsrPkg", SchemaName = "UsrTickets", Action = "modify", ColumnName = "Symptoms",
			TitleLocalizations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
				["en-US"] = "Опис", ["uk-UA"] = "Опис"
			}
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(
				because: "the en-US caption must not stand in for a uk-UA caption that was not saved")
			.WithMessage("*was not persisted*");
	}

	[Test]
	[Description("Verifies the inherited-caption readback falls back to the en-US title-localization when the effective culture is absent from the map, exercising the ResolveExpectedCaption fallback tier.")]
	public void ModifyColumn_ShouldVerifyInheritedCaptionOverride_ViaEnUsFallback_WhenEffectiveCultureAbsent() {
		// Arrange
		_captionCultureResolver.ResolveEffectiveCulture(Arg.Any<EnvironmentOptions>(), Arg.Any<string?>())
			.Returns("de-DE");
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)],
			inheritedColumns: [CreateTextColumn("Symptoms", NameColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrTickets",
			Action = "modify",
			ColumnName = "Symptoms",
			TitleLocalizations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
				["en-US"] = "Description"
			}
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto inheritedColumn = _savedSchema.InheritedColumns.Single(column => column.Name == "Symptoms");
		EntitySchemaDesignerSupport.GetLocalizableValue(inheritedColumn.Caption, "en-US").Should().Be("Description",
			because: "with no de-DE entry, the readback verification must fall back to the en-US localization");
	}

	[Test]
	[Description("Overriding an inherited column caption saves only the child schema; the parent schema is never saved, so the parent's own caption is left untouched (AC-03 at the unit level).")]
	public void ModifyColumn_ShouldSaveOnlyChildSchema_WhenOverridingInheritedCaption() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)],
			inheritedColumns: [CreateTextColumn("Symptoms", NameColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "modify",
			ColumnName = "Symptoms",
			Title = "Registered on"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		_savedSchema.Should().NotBeNull(because: "the caption override must save the child schema");
		_savedSchema.Name.Should().Be("UsrVehicle",
			because: "only the child schema is ever saved — the parent schema is never loaded or saved");
		_savedSchema.InheritedColumns.Should().ContainSingle(column => column.Name == "Symptoms",
			because: "the override is applied in place on the child's inherited column, not on the parent");
		_designerClient.Received(1).SaveSchema(
			Arg.Is<EntityDesignSchemaDto>(schema => schema.Name == "UsrVehicle"),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
		_designerClient.DidNotReceive().SaveSchema(
			Arg.Is<EntityDesignSchemaDto>(schema => schema.Name != "UsrVehicle"),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	[Test]
	[Description("Allows a description-only override of an inherited column (no title), applied in place on InheritedColumns.")]
	public void ModifyColumn_ShouldOverrideInheritedDescriptionOnly_WhenNoTitleSupplied() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)],
			inheritedColumns: [CreateTextColumn("Symptoms", NameColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrTickets",
			Action = "modify",
			ColumnName = "Symptoms",
			Description = "Reported symptoms"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto inheritedColumn = _savedSchema.InheritedColumns.Single(column => column.Name == "Symptoms");
		EntitySchemaDesignerSupport.GetLocalizableValue(inheritedColumn.Description, "en-US").Should().Be("Reported symptoms",
			because: "a description-only override of an inherited column is allowed and applied in place");
	}

	[Test]
	[Description("Rejects the text-only multiline option on a Color column because Color is not a text-like type.")]
	public void ModifyColumn_ShouldThrow_WhenColorColumnUsesMultilineTextOption() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "Highlight",
			Type = "Color",
			Title = "Highlight color",
			MultilineText = true
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*Text-specific options*",
				because: "text-only options like multiline must not be accepted on a Color column");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	private static object CreateRepresentativeMutationValue(Type propertyType, string propertyName) {
		if (propertyType == typeof(string)) {
			return "changed";
		}
		if (propertyType == typeof(bool?)) {
			return true;
		}
		if (propertyType == typeof(EntitySchemaDefaultValueConfig)) {
			return new EntitySchemaDefaultValueConfig { Source = "Const", Value = "x" };
		}
		throw new InvalidOperationException(
			$"Drift test cannot build a representative value for the new option '{propertyName}' of type '{propertyType}'. " +
			"Add a case here (and ensure HasNonOverridableInheritedMutation covers the option) so the inherited guard stays fail-closed.");
	}

	[Test]
	[Description("Rejects a non-caption change to an inherited column and does not save the schema.")]
	public void ModifyColumn_ShouldThrow_WhenInheritedColumnMutationIsNotCaptionOnly() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)],
			inheritedColumns: [CreateTextColumn("Symptoms", NameColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrTickets",
			Action = "modify",
			ColumnName = "Symptoms",
			Required = true
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*inherited; only its caption, description, and (for a lookup) reference-schema-name can be overridden*",
				because: "name, type, and flags of an inherited column stay read-only");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	private static readonly Guid BaseItemInFolderUId = Guid.Parse("4f63bafb-e9e7-4082-b92e-66b97c14017c");
	private static readonly Guid BaseFolderUId = Guid.Parse("d602bf96-d029-4b07-9755-63c8f5cb5ed5");
	private static readonly Guid ContactFolderUId = Guid.Parse("8b5c01a2-59e9-40dc-855b-6e3bebddc6ee");
	private static readonly Guid FolderColumnUId = Guid.Parse("9e46bb69-9788-423c-b7cd-4c624081082d");

	private static EntityDesignSchemaDto CreateFolderChildSchema() {
		EntitySchemaColumnDto folder = CreateLookupColumn("Folder", FolderColumnUId, "BaseFolder");
		folder.ReferenceSchema.UId = BaseFolderUId;
		EntityDesignSchemaDto schema = CreateSchema(columns: [], inheritedColumns: [folder],
			primaryColumn: CreateGuidColumn("Id", IdColumnUId), primaryDisplayColumn: null);
		schema.Name = "UsrVehicleInFolder";
		schema.ParentSchema = new EntityDesignSchemaDto {
			UId = BaseItemInFolderUId,
			Name = "BaseItemInFolder",
			IsVirtual = true
		};
		return schema;
	}

	private void SetupFolderHierarchy() {
		_designerClient.GetAvailableReferenceSchemas(Arg.Any<GetAvailableSchemasRequestDto>(),
				Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(new AvailableEntitySchemasResponse {
				Success = true,
				Items = [
					new ManagerItemDto { UId = ContactFolderUId, Name = "ContactFolder", Caption = "Contact folder" }
				]
			});
		_designerClient.GetRuntimeEntitySchema(ContactFolderUId, Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(new RuntimeEntitySchemaResponse {
				Success = true,
				Schema = new RuntimeEntitySchemaDto { UId = ContactFolderUId, Name = "ContactFolder", ParentUId = BaseFolderUId }
			});
		EntitySchemaColumnDto parentFolder = CreateLookupColumn("Folder", FolderColumnUId, "BaseFolder");
		parentFolder.ReferenceSchema.UId = BaseFolderUId;
		_designerClient.GetSchemaDesignItem(
				Arg.Is<GetSchemaDesignItemRequestDto>(request => request.Name == "BaseItemInFolder" && request.UseFullHierarchy),
				Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto> {
				Success = true,
				Schema = new EntityDesignSchemaDto {
					UId = BaseItemInFolderUId, Name = "BaseItemInFolder", IsVirtual = true,
					Columns = [parentFolder], InheritedColumns = []
				}
			});
	}

	private static readonly Guid AccountFolderUId = Guid.Parse("a2a2a2a2-0000-4000-8000-000000000001");
	private static readonly Guid ContactUId = Guid.Parse("16be3651-8fe2-4159-8dd0-a803d4683dd3");

	// A Folder column already redirected to ContactFolder, with AccountFolder (a BaseFolder sibling of
	// ContactFolder) and Contact (outside BaseFolder) available as targets.
	private void SetupRedirectedFolder() {
		_loadedSchema = CreateFolderChildSchema();
		EntitySchemaColumnDto folder = _loadedSchema.InheritedColumns.Single();
		folder.ReferenceSchema = new EntityDesignSchemaDto { UId = ContactFolderUId, Name = "ContactFolder" };
		SetupLoadedSchema();
		SetupFolderHierarchy();
		_designerClient.GetAvailableReferenceSchemas(Arg.Any<GetAvailableSchemasRequestDto>(),
				Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(new AvailableEntitySchemasResponse {
				Success = true,
				Items = [
					new ManagerItemDto { UId = ContactFolderUId, Name = "ContactFolder", Caption = "Contact folder" },
					new ManagerItemDto { UId = AccountFolderUId, Name = "AccountFolder", Caption = "Account folder" },
					new ManagerItemDto { UId = ContactUId, Name = "Contact", Caption = "Contact" }
				]
			});
		_designerClient.GetRuntimeEntitySchema(AccountFolderUId, Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(new RuntimeEntitySchemaResponse {
				Success = true,
				Schema = new RuntimeEntitySchemaDto { UId = AccountFolderUId, Name = "AccountFolder", ParentUId = BaseFolderUId }
			});
		_designerClient.GetRuntimeEntitySchema(ContactUId, Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(new RuntimeEntitySchemaResponse {
				Success = true,
				Schema = new RuntimeEntitySchemaDto { UId = ContactUId, Name = "Contact", ParentUId = Guid.Empty }
			});
	}

	private static ModifyEntitySchemaColumnOptions RedirectFolder(string referenceSchemaName) => new() {
		Package = "UsrPkg",
		SchemaName = "UsrVehicleInFolder",
		Action = "modify",
		ColumnName = "Folder",
		ReferenceSchemaName = referenceSchemaName
	};

	[Test]
	[Description("Redirects an already redirected Folder to a sibling of its current reference, because the target is validated against the parent's BaseFolder.")]
	public void ModifyColumn_ShouldRedirectAgainToSibling_WhenTargetInheritsParentReference() {
		// Arrange
		SetupRedirectedFolder();

		// Act
		_manager.ModifyColumn(RedirectFolder("AccountFolder"));

		// Assert
		EntitySchemaColumnDto folder = _savedSchema.InheritedColumns.Single(column => column.Name == "Folder");
		folder.ReferenceSchema.UId.Should().Be(AccountFolderUId,
			because: "AccountFolder inherits from BaseFolder, the reference Folder has in the parent schema");
		_savedSchema.Columns.Should().BeEmpty(because: "a redirect must not add an own column");
	}

	[Test]
	[Description("Keeps refusing an already redirected Folder when the target does not inherit from the parent's BaseFolder.")]
	public void ModifyColumn_ShouldRefuseRedirect_WhenTargetDoesNotInheritParentReference() {
		// Arrange
		SetupRedirectedFolder();

		// Act
		Action act = () => _manager.ModifyColumn(RedirectFolder("Contact"));

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(because: "Contact is outside the BaseFolder hierarchy")
			.WithMessage("*'Contact' does not inherit from 'BaseFolder'*parent schema 'BaseItemInFolder'*",
				because: "the message must name the parent's reference");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	[Test]
	[Description("Applies a reference and a caption override of the same inherited lookup in one modify and verifies both.")]
	public void ModifyColumn_ShouldRedirectAndRecaption_WhenReferenceAndTitleAreSupplied() {
		// Arrange
		_loadedSchema = CreateFolderChildSchema();
		SetupLoadedSchema();
		SetupFolderHierarchy();
		ModifyEntitySchemaColumnOptions options = RedirectFolder("ContactFolder");
		options.TitleLocalizations = new Dictionary<string, string> { ["en-US"] = "Contact folder" };

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto folder = _savedSchema.InheritedColumns.Single(column => column.Name == "Folder");
		folder.ReferenceSchema.UId.Should().Be(ContactFolderUId, because: "the reference override is applied");
		EntitySchemaDesignerSupport.GetLocalizableValue(folder.Caption, "en-US").Should().Be("Contact folder",
			because: "the caption override is applied in the same save");
	}

	[Test]
	[Description("Refuses a modify redirect on a schema whose parent is not virtual, before saving.")]
	public void ModifyColumn_ShouldRefuseRedirect_WhenParentIsNotVirtual() {
		// Arrange
		_loadedSchema = CreateFolderChildSchema();
		_loadedSchema.ParentSchema.IsVirtual = false;
		SetupLoadedSchema();
		SetupFolderHierarchy();

		// Act
		Action act = () => _manager.ModifyColumn(RedirectFolder("ContactFolder"));

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(because: "a non-virtual parent silently drops the change")
			.WithMessage("*Parent schema 'BaseItemInFolder'*is not virtual*",
				because: "the message must name the parent precondition");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	[Test]
	[Description("Refuses a modify redirect on a schema that replaces its parent, before saving.")]
	public void ModifyColumn_ShouldRefuseRedirect_WhenSchemaReplacesParent() {
		// Arrange
		_loadedSchema = CreateFolderChildSchema();
		_loadedSchema.ExtendParent = true;
		SetupLoadedSchema();
		SetupFolderHierarchy();

		// Act
		Action act = () => _manager.ModifyColumn(RedirectFolder("ContactFolder"));

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(because: "a replacement schema silently drops the change")
			.WithMessage("*replaces its parent*", because: "the message must name the replacement precondition");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	[Test]
	[Description("Refuses a modify redirect to a schema the reference lookup does not list, before saving.")]
	public void ModifyColumn_ShouldRefuseRedirect_WhenTargetIsMissing() {
		// Arrange
		_loadedSchema = CreateFolderChildSchema();
		SetupLoadedSchema();
		SetupFolderHierarchy();

		// Act
		Action act = () => _manager.ModifyColumn(RedirectFolder("UsrMissingFolder"));

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(because: "a redirect needs an existing target")
			.WithMessage("*'UsrMissingFolder' was not found*", because: "the message must name the missing target");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	[Test]
	[Description("Redirects an inherited lookup with modify reference-schema-name in place on InheritedColumns and verifies the reloaded reference.")]
	public void ModifyColumn_ShouldRedirectInheritedLookup_WhenReferenceSchemaNameIsSupplied() {
		// Arrange
		_loadedSchema = CreateFolderChildSchema();
		SetupLoadedSchema();
		SetupFolderHierarchy();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicleInFolder",
			Action = "modify",
			ColumnName = "Folder",
			ReferenceSchemaName = "ContactFolder"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		_savedSchema.Should().NotBeNull(because: "a reference override of an inherited lookup saves the schema");
		_savedSchema.Columns.Should().BeEmpty(because: "the override must not add an own column");
		EntitySchemaColumnDto folder = _savedSchema.InheritedColumns.Single(column => column.Name == "Folder");
		folder.UId.Should().Be(FolderColumnUId, because: "the inherited column keeps its identity");
		folder.ReferenceSchema.UId.Should().Be(ContactFolderUId, because: "the reference must point at the requested schema");
		folder.ReferenceSchema.Name.Should().Be("ContactFolder", because: "the reference name must match the requested schema");
		EntitySchemaDesignerSupport.GetLocalizableValue(folder.Caption, "en-US").Should().Be("Folder",
			because: "a reference-only override must leave the inherited caption unchanged");
		PublishedChanges().Should().ContainSingle(because: "the save publishes once")
			.Which.Impact.Should().Be(ODataContractImpact.Changed,
				because: "a changed reference schema changes a navigation property of the OData contract");
	}

	[Test]
	[Description("Refuses a batch that redirects the same inherited lookup twice, before saving.")]
	public void ModifyColumns_ShouldRejectBatch_WhenSameInheritedLookupIsRedirectedTwice() {
		// Arrange
		_loadedSchema = CreateFolderChildSchema();
		SetupLoadedSchema();
		SetupFolderHierarchy();
		ModifyEntitySchemaColumnOptions[] operations = [
			new() {
				Package = "UsrPkg", SchemaName = "UsrVehicleInFolder", Action = "modify", ColumnName = "Folder",
				ReferenceSchemaName = "ContactFolder"
			},
			new() {
				Package = "UsrPkg", SchemaName = "UsrVehicleInFolder", Action = "modify", ColumnName = "folder",
				ReferenceSchemaName = "ContactFolder"
			}
		];

		// Act
		Action act = () => _manager.ModifyColumns(operations);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(because: "only one target per inherited column can be persisted")
			.WithMessage("*Inherited column 'Folder' is redirected more than once*");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	[Test]
	[Description("Keeps rejecting a required flag on the same inherited lookup that accepts a reference override.")]
	public void ModifyColumn_ShouldRejectRequired_OnInheritedLookup() {
		// Arrange
		_loadedSchema = CreateFolderChildSchema();
		SetupLoadedSchema();
		SetupFolderHierarchy();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicleInFolder",
			Action = "modify",
			ColumnName = "Folder",
			ReferenceSchemaName = "ContactFolder",
			Required = true
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(because: "required stays read-only on an inherited column")
			.WithMessage("*inherited; only its caption, description, and (for a lookup) reference-schema-name can be overridden*");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	[Test]
	[Description("Rejects a reference override on an inherited column that is not a lookup, before saving.")]
	public void ModifyColumn_ShouldRejectReferenceOverride_WhenInheritedColumnIsNotLookup() {
		// Arrange
		_loadedSchema = CreateFolderChildSchema();
		_loadedSchema.InheritedColumns = [CreateTextColumn("Notes", NameColumnUId)];
		SetupLoadedSchema();
		SetupFolderHierarchy();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicleInFolder",
			Action = "modify",
			ColumnName = "Notes",
			ReferenceSchemaName = "ContactFolder"
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(because: "only an inherited lookup has a reference to override")
			.WithMessage("*only the reference schema of an inherited Lookup column can be overridden*");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	[Test]
	[Description("Reports a reference override that the reloaded schema does not carry as a failure instead of success.")]
	public void ModifyColumn_ShouldThrow_WhenReloadedInheritedReferenceDiffers() {
		// Arrange
		_loadedSchema = CreateFolderChildSchema();
		SetupLoadedSchema();
		SetupFolderHierarchy();
		_designerClient.TryGetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(),
				Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(_ => new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto> {
				Success = true,
				Schema = _savedSchema == null ? _loadedSchema : CreateFolderChildSchema()
			});
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicleInFolder",
			Action = "modify",
			ColumnName = "Folder",
			ReferenceSchemaName = "ContactFolder"
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(
				because: "a reference change the server dropped must not be reported as success")
			.WithMessage("*Reference override of inherited column 'Folder' was not persisted*expected 'ContactFolder'*'BaseFolder'*");
	}

	[Test]
	[Description("Names the parent schema and the override form when an add reuses the name of an inherited column.")]
	public void AddColumn_ShouldNameParentAndOverrideForm_WhenNameIsInherited() {
		// Arrange
		_loadedSchema = CreateFolderChildSchema();
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicleInFolder",
			Action = "add",
			ColumnName = "Folder",
			Type = "Lookup",
			ReferenceSchemaName = "ContactFolder"
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(because: "an inherited name cannot be added again")
			.WithMessage("*inherited*from parent schema 'BaseItemInFolder'*\"override\":true*");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	[Test]
	[Description("Rejects removing an inherited column with a clear error and does not save the schema.")]
	public void ModifyColumn_ShouldThrow_WhenRemovingInheritedColumn() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)],
			inheritedColumns: [CreateTextColumn("Symptoms", NameColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrTickets",
			Action = "remove",
			ColumnName = "Symptoms"
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*inherited and cannot be removed*",
				because: "an inherited column cannot be removed from a child schema");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	[Test]
	[Description("Turns a silent no-op into a clear error when an inherited caption override is not reflected on readback.")]
	public void ModifyColumn_ShouldThrow_WhenInheritedCaptionOverrideNotPersisted() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)],
			inheritedColumns: [CreateTextColumn("Symptoms", NameColumnUId)], primaryDisplayColumn: null);
		// Simulate a server that ignores the inherited caption override: the reloaded inherited column keeps
		// its original caption, which the readback verification must catch.
		_designerClient.SaveSchema(Arg.Any<EntityDesignSchemaDto>(), Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(callInfo => {
				_savedSchema = callInfo.ArgAt<EntityDesignSchemaDto>(0);
				EntitySchemaColumnDto inherited = _savedSchema.InheritedColumns.Single(column => column.Name == "Symptoms");
				inherited.Caption = [new Clio.Command.EntitySchemaDesigner.LocalizableStringDto {
					CultureName = "en-US",
					Value = "Symptoms"
				}];
				return new Clio.Command.EntitySchemaDesigner.SaveDesignItemDesignerResponse {
					Success = true,
					SchemaUId = _savedSchema.UId
				};
			});
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrTickets",
			Action = "modify",
			ColumnName = "Symptoms",
			Title = "Description"
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*was not persisted*",
				because: "a caption override that the server did not persist must surface as a clear failure");
	}

	[Test]
	[Description("Rejects duplicate column names when adding a new own column.")]
	public void ModifyColumn_Throws_WhenAddingDuplicateColumnName() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), CreateTextColumn("Name", NameColumnUId)]);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "Name",
			Type = "Text"
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*already exists*",
				because: "column names must remain unique across the design schema");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	[Test]
	[Description("Rejects lookup creation when the required reference schema was not provided.")]
	public void ModifyColumn_Throws_WhenAddingLookupWithoutReferenceSchema() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)]);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "Owner",
			Type = "Lookup"
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*require --reference-schema*",
				because: "lookup columns cannot be created without a target schema");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	[Test]
	[Description("Rejects primary column removal when no remaining guid column can replace it.")]
	public void ModifyColumn_Throws_WhenRemovingPrimaryColumnWithoutGuidFallback() {
		// Arrange
		EntitySchemaColumnDto idColumn = CreateGuidColumn("Id", IdColumnUId);
		_loadedSchema = CreateSchema(columns: [idColumn, CreateTextColumn("Name", NameColumnUId)], primaryColumn: idColumn);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "remove",
			ColumnName = "Id"
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*no valid fallback exists*",
				because: "schemas must keep a valid primary guid column");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	[Test]
	[Description("Returns structured schema properties so CLI and MCP can share the same projection.")]
	public void GetSchemaProperties_ReturnsStructuredSchemaProperties() {
		// Arrange
		EntitySchemaColumnDto idColumn = CreateGuidColumn("Id", IdColumnUId);
		EntitySchemaColumnDto nameColumn = CreateTextColumn("Name", NameColumnUId);
		nameColumn.Description = [new Clio.Command.EntitySchemaDesigner.LocalizableStringDto {
			CultureName = "en-US",
			Value = "Vehicle name"
		}];
		nameColumn.Indexed = true;
		nameColumn.RequirementType = (int)EntitySchemaColumnRequirementType.ApplicationLevel;
		EntitySchemaColumnDto ownerColumn = CreateLookupColumn("Owner", CodeColumnUId, "Contact");
		ownerColumn.Description = [new Clio.Command.EntitySchemaDesigner.LocalizableStringDto {
			CultureName = "en-US",
			Value = "Owner lookup"
		}];
		_loadedSchema = CreateSchema(columns: [idColumn, nameColumn],
			inheritedColumns: [ownerColumn],
			primaryColumn: idColumn,
			primaryDisplayColumn: nameColumn);
		_loadedSchema.ParentSchema = new EntityDesignSchemaDto {
			Name = "BaseEntity"
		};
		_loadedSchema.ExtendParent = true;
		_loadedSchema.IsTrackChangesInDB = true;
		_loadedSchema.Indexes = [new object(), new object()];
		SetupLoadedSchema();

		// Act
		EntitySchemaPropertiesInfo result = _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle"
		});

		// Assert
		result.Name.Should().Be("UsrVehicle", because: "the schema name should be preserved in the structured result");
		result.ParentSchemaName.Should().Be("BaseEntity", because: "parent schema should be projected");
		result.OwnColumnCount.Should().Be(2, because: "own column count should be included in the structured result");
		result.InheritedColumnCount.Should().Be(1,
			because: "inherited column count should be included in the structured result");
		result.TrackChangesInDb.Should().BeTrue(
			because: "schema flags should remain available to both MCP and CLI formatters");
		result.Columns.Should().HaveCount(3,
			because: "the schema read model should expose both own and inherited columns for structured verification");
			result.Columns!.Select(column => column.Name).Should().Equal(["Id", "Name", "Owner"],
				because: "schema columns should keep designer order with own columns before inherited columns");
		result.Columns[1].Source.Should().Be("own",
			because: "columns loaded from schema.Columns should be marked as own");
		result.Columns[1].Title.Should().Be("Name",
			because: "localized captions should be projected into the compact schema column model");
		result.Columns[1].Description.Should().Be("Vehicle name",
			because: "localized descriptions should be projected into the compact schema column model");
		result.Columns[1].Type.Should().Be("Text",
			because: "friendly type aliases should be reused for schema column projections");
		result.Columns[1].Required.Should().BeTrue(
			because: "required flags should be projected through the shared schema read model");
		result.Columns[1].Indexed.Should().BeTrue(
			because: "indexed flags should be projected through the shared schema read model");
		result.Columns[2].Source.Should().Be("inherited",
			because: "columns loaded from schema.InheritedColumns should be marked as inherited");
		result.Columns[2].ReferenceSchemaName.Should().Be("Contact",
			because: "lookup columns should expose their reference schema in the schema read model");
	}

	private static readonly Guid AccountSchemaUId = Guid.Parse("99999999-9999-9999-9999-999999999999");
	private static readonly Guid MergedNameColumnUId = Guid.Parse("12121212-1212-1212-1212-121212121212");
	private static readonly Guid MergedContractColumnUId = Guid.Parse("34343434-3434-3434-3434-343434343434");
	private static readonly Guid MergedCreatedOnColumnUId = Guid.Parse("56565656-5656-5656-5656-565656565656");

	/// <summary>
	/// A merged runtime schema whose columns mirror the given design layer — the shape a real compiled schema
	/// has before a batch runs: it carries this package's own columns and nothing foreign.
	/// </summary>
	private static Clio.Common.EntitySchema.RuntimeEntitySchemaResult CreateRuntimeSchemaMirroring(
		EntityDesignSchemaDto schema) {
		List<Clio.Common.EntitySchema.RuntimeEntitySchemaColumnResult> columns = (schema?.Columns ?? [])
			.Concat(schema?.InheritedColumns ?? [])
			.Where(column => !string.IsNullOrWhiteSpace(column.Name))
			.Select(column => new Clio.Common.EntitySchema.RuntimeEntitySchemaColumnResult(
				column.UId, column.Name, column.Name, null, column.DataValueType ?? 1, false, false, null))
			.ToList();
		return new Clio.Common.EntitySchema.RuntimeEntitySchemaResult(
			UId: Guid.Parse("7b8f0c5e-1f42-4a1d-9f0e-6b7d2a3c4d5e"),
			Name: schema?.Name ?? "UsrVehicle",
			PrimaryColumnUId: IdColumnUId,
			PrimaryDisplayColumnName: null,
			PrimaryDisplayColumnUId: null,
			Columns: columns);
	}

	private static Clio.Common.EntitySchema.RuntimeEntitySchemaResult CreateMergedRuntimeSchema() =>
		new(
			UId: AccountSchemaUId,
			Name: "Account",
			Caption: "Account",
			Description: "Account schema",
			ParentUId: Guid.Parse("1bab9dcf-17d5-49f8-9536-8e0064f1dce0"),
			ExtendParent: true,
			IsDBView: false,
			IsTrackChangesInDB: true,
			IsVirtual: false,
			ShowInAdvancedMode: true,
			AdministratedByOperations: true,
			AdministratedByColumns: false,
			AdministratedByRecords: true,
			PrimaryColumnUId: MergedNameColumnUId,
			PrimaryDisplayColumnName: "Name",
			PrimaryDisplayColumnUId: MergedNameColumnUId,
			Columns: [
				new Clio.Common.EntitySchema.RuntimeEntitySchemaColumnResult(
					MergedNameColumnUId, "Name", "Name", null, 1, true, false, null, IsIndexed: true),
				new Clio.Common.EntitySchema.RuntimeEntitySchemaColumnResult(
					MergedContractColumnUId, "UsrColumn40", "Contract", "Contract lookup", 10, false, false,
					"Contract", IsIndexed: false, IsValueCloneable: true,
					DefaultValue: new Clio.Common.EntitySchema.RuntimeEntitySchemaDefaultValueResult(
						(int)EntitySchemaColumnDefSource.Const,
						JsonSerializer.SerializeToElement("d1a6ea58-6a88-4cb7-bfea-7a41caa0ae50"),
						null, null, 0),
					IsSimpleLookup: true, IsCascade: true, IsAccentInsensitive: true,
					IsMasked: true, IsFormatValidated: true, UseSeconds: true, UsageType: 2),
				new Clio.Common.EntitySchema.RuntimeEntitySchemaColumnResult(
					MergedCreatedOnColumnUId, "CreatedOn", "Created on", null, 7, false, true, null, IsIndexed: false)
			]);

	[TestCase(false)]
	[TestCase(true)]
	[Description("Returns the merged effective column set, including custom columns from other packages, when no package is supplied.")]
	public void GetSchemaProperties_ReturnsMergedColumnsAcrossPackages_WhenPackageIsOmitted(bool bounded) {
		// Arrange
		_runtimeEntitySchemaReader.GetByName("Account").Returns(CreateMergedRuntimeSchema());
		_runtimeEntitySchemaReader.GetByName("Account", 10000).Returns(CreateMergedRuntimeSchema());

		// Act
		EntitySchemaPropertiesInfo result = _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			SchemaName = "Account", RuntimeReadTimeoutMilliseconds = bounded ? 10000 : null
		});

		// Assert
		_runtimeEntitySchemaReader.ReceivedCalls().Single().GetArguments().Length.Should().Be(bounded ? 2 : 1,
			because: "only callers requesting a bounded read should select the timeout overload");
		result.Name.Should().Be("Account",
			because: "the merged read should preserve the runtime schema name");
		result.PackageName.Should().Be(RemoteEntitySchemaColumnManager.MergedSchemaPackageName,
			because: "the merged read is not scoped to one package and must signal that to the caller");
		result.Columns.Should().Contain(column => column.Name == "UsrColumn40" && column.Title == "Contract",
			because: "custom columns added in other packages must surface in the merged read so the agent does not conclude the field is missing");
		result.Columns!.First(column => column.Name == "UsrColumn40").Type.Should().Be("Lookup",
			because: "runtime data-value-type ids must be projected through the shared friendly type mapping");
		result.Columns.First(column => column.Name == "UsrColumn40").ReferenceSchemaName.Should().Be("Contract",
			because: "lookup reference schema names from the runtime payload must be preserved");
		result.Columns.Should().Contain(column => column.Name == "Name",
			because: "standard columns must remain present alongside customizations in a single response");
		result.OwnColumnCount.Should().Be(2,
			because: "non-inherited runtime columns should be counted as own columns");
		result.InheritedColumnCount.Should().Be(1,
			because: "inherited runtime columns should be counted separately");
		result.PrimaryColumnName.Should().Be("Name",
			because: "the primary column should be resolved from the runtime primary column identifier");
		_designerClient.DidNotReceiveWithAnyArgs().GetSchemaDesignItem(default, default);
	}

	[Test]
	[Description("Maps the per-column indexed flag and the own/inherited source from the runtime payload in the merged view.")]
	public void GetSchemaProperties_MapsColumnIndexedAndSource_WhenPackageIsOmitted() {
		// Arrange
		_runtimeEntitySchemaReader.GetByName("Account").Returns(CreateMergedRuntimeSchema());

		// Act
		EntitySchemaPropertiesInfo result = _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			SchemaName = "Account"
		});

		// Assert
		result.Columns!.First(column => column.Name == "Name").Indexed.Should().BeTrue(
			because: "the indexed flag must be projected from the runtime payload rather than hardcoded to false");
		result.Columns.First(column => column.Name == "UsrColumn40").Indexed.Should().BeFalse(
			because: "a non-indexed runtime column must report indexed=false");
		result.Columns.First(column => column.Name == "CreatedOn").Source.Should().Be("inherited",
			because: "runtime columns flagged IsInherited must be projected as the inherited source");
		result.Columns.First(column => column.Name == "Name").Source.Should().Be("own",
			because: "runtime columns not flagged IsInherited must be projected as the own source");
	}

	[Test]
	[Description("Maps the schema-level metadata exposed by the runtime endpoint in the merged view.")]
	public void GetSchemaProperties_MapsRuntimeSchemaLevelMetadata_WhenPackageIsOmitted() {
		// Arrange
		_runtimeEntitySchemaReader.GetByName("Account").Returns(CreateMergedRuntimeSchema());

		// Act
		EntitySchemaPropertiesInfo result = _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			SchemaName = "Account"
		});

		// Assert
		result.Title.Should().Be("Account",
			because: "the schema caption from the runtime payload must populate the title in the merged view");
		result.Description.Should().Be("Account schema",
			because: "the schema description from the runtime payload must be surfaced in the merged view");
		result.ExtendParent.Should().BeTrue(
			because: "extend-parent is exposed by the runtime endpoint and must be mapped");
		result.TrackChangesInDb.Should().BeTrue(
			because: "track-changes-in-db is exposed by the runtime endpoint and must be mapped");
		result.Virtual.Should().BeFalse(
			because: "the runtime payload reports a non-virtual schema");
		result.ShowInAdvancedMode.Should().BeTrue(
			because: "show-in-advanced-mode is exposed by the runtime endpoint and must be mapped");
		result.AdministratedByOperations.Should().BeTrue(
			because: "administration-by-operations is exposed by the runtime endpoint and must be mapped");
		result.AdministratedByRecords.Should().BeTrue(
			because: "administration-by-records is exposed by the runtime endpoint and must be mapped");
	}

	[Test]
	[Description("Reports null for the schema-level fields the by-name runtime endpoint does not expose, so a consumer can distinguish unavailable from a genuine value in the merged view.")]
	public void GetSchemaProperties_ReportsNullForUnavailableFields_WhenPackageIsOmitted() {
		// Arrange
		_runtimeEntitySchemaReader.GetByName("Account").Returns(CreateMergedRuntimeSchema());

		// Act
		EntitySchemaPropertiesInfo result = _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			SchemaName = "Account"
		});

		// Assert
		result.ParentSchemaName.Should().BeNull(
			because: "the by-name runtime endpoint exposes only the parent UId, so the parent name stays unresolved in the merged view");
		result.IndexesCount.Should().BeNull(
			because: "the by-name runtime endpoint does not return the index collection, so the count is null (unavailable) rather than a misleading zero");
		result.SspAvailable.Should().BeNull(
			because: "ssp-available is not exposed by the by-name runtime endpoint, so it must be null to avoid a false negative against the single-package read");
		result.UseRecordDeactivation.Should().BeNull(
			because: "use-record-deactivation is not exposed by the by-name runtime endpoint, so it must be null rather than a plausible false");
		result.UseDenyRecordRights.Should().BeNull(
			because: "use-deny-record-rights is not exposed by the by-name runtime endpoint, so it must be null rather than a plausible false");
		result.UseLiveEditing.Should().BeNull(
			because: "a caller that did not ask for the effective live-editing flag must not get a guessed value");
		_designerClient.DidNotReceiveWithAnyArgs().TryGetFullHierarchyLiveEditing(default, default);
	}

	[TestCase(true, true, true)]
	[TestCase(false, true, false)]
	[TestCase(true, false, null)]
	[Description("Resolves the effective Enable live data update flag from one full-hierarchy designer read of the runtime schema UId, and trusts neither answer without the full-hierarchy confirmation.")]
	public void GetSchemaProperties_ResolvesEffectiveLiveEditing_WhenMergedReadRequestsIt(bool useLiveEditing,
		bool isFullHierarchy, bool? expected) {
		// Arrange
		_runtimeEntitySchemaReader.GetByName("Account").Returns(CreateMergedRuntimeSchema());
		_designerClient.TryGetFullHierarchyLiveEditing(AccountSchemaUId, Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntitySchemaLiveEditingDto> {
				Success = true,
				Schema = new EntitySchemaLiveEditingDto {
					UseLiveEditing = useLiveEditing, IsFullHierarchyDesignSchema = isFullHierarchy
				}
			});

		// Act
		EntitySchemaPropertiesInfo result = _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			SchemaName = "Account", ResolveEffectiveLiveEditing = true
		});

		// Assert
		result.UseLiveEditing.Should().Be(expected,
			because: "a dependent package layer switches the flag off for the runtime, so a layer-only answer proves neither value and only the full-hierarchy confirmation makes it the effective one");
		_designerClient.Received(1).TryGetFullHierarchyLiveEditing(AccountSchemaUId,
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	[Test]
	[Description("Reports unknown (null) instead of false when the site answers false without composing the full hierarchy, as it does with Feature-AutoAddPackageDependencies off.")]
	public void GetSchemaProperties_ReportsNullLiveEditing_WhenSiteDidNotComposeFullHierarchy() {
		// Arrange
		_runtimeEntitySchemaReader.GetByName("Account").Returns(CreateMergedRuntimeSchema());
		_designerClient.TryGetFullHierarchyLiveEditing(AccountSchemaUId, Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntitySchemaLiveEditingDto> {
				Success = true,
				Schema = new EntitySchemaLiveEditingDto { UseLiveEditing = false, IsFullHierarchyDesignSchema = false }
			});

		// Act
		EntitySchemaPropertiesInfo result = _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			SchemaName = "Account", ResolveEffectiveLiveEditing = true
		});

		// Assert
		result.UseLiveEditing.Should().BeNull(
			because: "a layer-only answer can differ from the value the runtime composes, so reporting it would be a silently wrong value");
	}

	[Test]
	[Description("Keeps the merged read successful and reports unknown live editing when the full-hierarchy read answers with markup.")]
	public void GetSchemaProperties_ReportsNullLiveEditing_WhenFullHierarchyReadReturnsMarkup() {
		// Arrange
		_runtimeEntitySchemaReader.GetByName("Account").Returns(CreateMergedRuntimeSchema());
		_designerClient.TryGetFullHierarchyLiveEditing(AccountSchemaUId, Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns((Clio.Command.EntitySchemaDesigner.DesignerResponse<EntitySchemaLiveEditingDto>?)null);

		// Act
		EntitySchemaPropertiesInfo result = _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			SchemaName = "Account", ResolveEffectiveLiveEditing = true
		});

		// Assert
		result.UseLiveEditing.Should().BeNull(
			because: "a site that cannot answer the extra read leaves the flag unknown, never false");
		result.Columns.Should().NotBeEmpty(
			because: "the merged read itself must still succeed when the extra read is unavailable");
	}

	[Test]
	[Description("Keeps the merged read successful and reports unknown live editing when the full-hierarchy read fails.")]
	public void GetSchemaProperties_ReportsNullLiveEditing_WhenFullHierarchyReadFails() {
		// Arrange
		_runtimeEntitySchemaReader.GetByName("Account").Returns(CreateMergedRuntimeSchema());
		_designerClient.TryGetFullHierarchyLiveEditing(AccountSchemaUId, Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(_ => throw new InvalidOperationException("GetSchema failed: access denied."));

		// Act
		EntitySchemaPropertiesInfo result = _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			SchemaName = "Account", ResolveEffectiveLiveEditing = true
		});

		// Assert
		result.UseLiveEditing.Should().BeNull(
			because: "a failed extra read must degrade the flag to unknown instead of failing the whole merged read");
		result.Name.Should().Be("Account",
			because: "the merged read result must still be returned");
	}

	[Test]
	[Description("Keeps the merged read successful and reports unknown live editing when the full-hierarchy read times out or the transport fails.")]
	[TestCaseSource(nameof(FullHierarchyTransportFailures))]
	public void GetSchemaProperties_ReportsNullLiveEditing_WhenFullHierarchyTransportFails(Exception failure) {
		// Arrange
		_runtimeEntitySchemaReader.GetByName("Account").Returns(CreateMergedRuntimeSchema());
		_designerClient.TryGetFullHierarchyLiveEditing(AccountSchemaUId, Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(_ => throw failure);

		// Act
		EntitySchemaPropertiesInfo result = _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			SchemaName = "Account", ResolveEffectiveLiveEditing = true
		});

		// Assert
		result.UseLiveEditing.Should().BeNull(
			because: "a timed-out or unreachable extra read leaves the flag unknown instead of failing the merged read");
		result.Columns.Should().NotBeEmpty(because: "the merged columns must still be returned");
	}

	[Test]
	[Description("Does not swallow an aggregate from the full-hierarchy read that wraps an expired session or a failure outside the best-effort set.")]
	[TestCaseSource(nameof(FullHierarchyAggregatesThatMustPropagate))]
	public void GetSchemaProperties_Throws_WhenFullHierarchyAggregateHoldsNonBestEffortFailure(AggregateException failure) {
		// Arrange
		_runtimeEntitySchemaReader.GetByName("Account").Returns(CreateMergedRuntimeSchema());
		_designerClient.TryGetFullHierarchyLiveEditing(AccountSchemaUId, Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(_ => throw failure);

		// Act
		Action act = () => _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			SchemaName = "Account", ResolveEffectiveLiveEditing = true
		});

		// Assert
		act.Should().Throw<AggregateException>(
			because: "an aggregate is degraded to an unknown flag only when every inner failure is a best-effort read failure");
	}

	private static IEnumerable<TestCaseData> FullHierarchyAggregatesThatMustPropagate() {
		yield return new TestCaseData(new AggregateException(
				new SessionExpiredServiceResponseException("Session expired.")))
			.SetArgDisplayNames("ExpiredSessionAlone");
		yield return new TestCaseData(new AggregateException(
				new System.Threading.Tasks.TaskCanceledException("The request timed out."),
				new SessionExpiredServiceResponseException("Session expired.")))
			.SetArgDisplayNames("ExpiredSessionMixedWithTimeout");
		yield return new TestCaseData(new AggregateException(
				new System.Threading.Tasks.TaskCanceledException("The request timed out."),
				new NotSupportedException("Unexpected failure.")))
			.SetArgDisplayNames("NonBestEffortFailureMixedWithTimeout");
	}

	private static IEnumerable<Exception> FullHierarchyTransportFailures() {
		yield return new System.Threading.Tasks.TaskCanceledException("The request timed out.");
		yield return new HttpRequestException("Connection refused.");
		yield return new AggregateException(new System.Threading.Tasks.TaskCanceledException("The request timed out."));
	}

	[Test]
	[Description("Skips the full-hierarchy read and reports unknown live editing when the runtime read returned no schema UId.")]
	public void GetSchemaProperties_SkipsFullHierarchyRead_WhenRuntimeSchemaUIdIsEmpty() {
		// Arrange
		_runtimeEntitySchemaReader.GetByName("Account").Returns(CreateMergedRuntimeSchema() with { UId = Guid.Empty });

		// Act
		EntitySchemaPropertiesInfo result = _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			SchemaName = "Account", ResolveEffectiveLiveEditing = true
		});

		// Assert
		result.UseLiveEditing.Should().BeNull(because: "without a schema UId there is nothing to read the full hierarchy for");
		_designerClient.DidNotReceiveWithAnyArgs().TryGetFullHierarchyLiveEditing(default, default);
	}

	[Test]
	[Description("Does not swallow an expired session during the full-hierarchy read.")]
	public void GetSchemaProperties_Throws_WhenFullHierarchyReadFindsExpiredSession() {
		// Arrange
		_runtimeEntitySchemaReader.GetByName("Account").Returns(CreateMergedRuntimeSchema());
		_designerClient.TryGetFullHierarchyLiveEditing(AccountSchemaUId, Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(_ => throw new SessionExpiredServiceResponseException("Session expired."));

		// Act
		Action act = () => _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			SchemaName = "Account", ResolveEffectiveLiveEditing = true
		});

		// Assert
		act.Should().Throw<SessionExpiredServiceResponseException>(
			because: "an authentication failure is not an unknown flag and must reach the caller");
	}

	[Test]
	[Description("Never makes the full-hierarchy read on a package-scoped read, which returns the layer's own flag.")]
	public void GetSchemaProperties_DoesNotReadFullHierarchy_WhenPackageIsSupplied() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		_loadedSchema.UseLiveEditing = true;
		SetupLoadedSchema();
		GetEntitySchemaPropertiesOptions options = new() {
			SchemaName = "UsrVehicle", Package = "UsrPkg", ResolveEffectiveLiveEditing = true
		};

		// Act
		EntitySchemaPropertiesInfo result = _manager.GetSchemaProperties(options);

		// Assert
		result.UseLiveEditing.Should().BeTrue(because: "a package-scoped read reports the layer's own flag");
		_designerClient.DidNotReceiveWithAnyArgs().TryGetFullHierarchyLiveEditing(default, default);
	}

	[Test]
	[Description("Leaves the primary column name null in the merged view when the runtime primary column UId matches no returned column.")]
	public void GetSchemaProperties_LeavesPrimaryColumnNameNull_WhenPrimaryColumnUIdMatchesNoColumn() {
		// Arrange
		_runtimeEntitySchemaReader.GetByName("Account").Returns(new Clio.Common.EntitySchema.RuntimeEntitySchemaResult(
			UId: AccountSchemaUId,
			Name: "Account",
			PrimaryColumnUId: Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff"),
			PrimaryDisplayColumnName: null,
			PrimaryDisplayColumnUId: null,
			Columns: [
				new Clio.Common.EntitySchema.RuntimeEntitySchemaColumnResult(
					MergedNameColumnUId, "Name", "Name", null, 1, true, false, null, IsIndexed: true)
			]));

		// Act
		EntitySchemaPropertiesInfo result = _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			SchemaName = "Account"
		});

		// Assert
		result.PrimaryColumnName.Should().BeNull(
			because: "an unresolved primary column UId must surface as a null name rather than throw on the FirstOrDefault lookup");
		result.Columns.Should().ContainSingle(column => column.Name == "Name",
			because: "the rest of the merged projection must still be returned when the primary column cannot be resolved");
	}

	[Test]
	[Description("Returns zero own and inherited counts and an empty column list when the runtime schema has no columns.")]
	public void GetSchemaProperties_ReturnsEmptyCounts_WhenRuntimeSchemaHasNoColumns() {
		// Arrange
		_runtimeEntitySchemaReader.GetByName("Account").Returns(new Clio.Common.EntitySchema.RuntimeEntitySchemaResult(
			UId: AccountSchemaUId,
			Name: "Account",
			PrimaryColumnUId: Guid.Empty,
			PrimaryDisplayColumnName: null,
			PrimaryDisplayColumnUId: null,
			Columns: []));

		// Act
		EntitySchemaPropertiesInfo result = _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			SchemaName = "Account"
		});

		// Assert
		result.Columns.Should().BeEmpty(
			because: "an empty runtime column set must project to an empty column list, not throw");
		result.OwnColumnCount.Should().Be(0,
			because: "the own/inherited counting boundary must hold at zero columns");
		result.InheritedColumnCount.Should().Be(0,
			because: "the own/inherited counting boundary must hold at zero columns");
	}

	[TestCase(null, TestName = "GetSchemaProperties_RoutesToMergedRead_WhenPackageIsNull")]
	[TestCase("", TestName = "GetSchemaProperties_RoutesToMergedRead_WhenPackageIsEmpty")]
	[TestCase("   ", TestName = "GetSchemaProperties_RoutesToMergedRead_WhenPackageIsWhitespace")]
	[Description("Routes to the merged runtime read whenever the package is null, empty, or whitespace.")]
	public void GetSchemaProperties_RoutesToMergedRead_WhenPackageIsBlank(string package) {
		// Arrange
		_runtimeEntitySchemaReader.GetByName("Account").Returns(CreateMergedRuntimeSchema());

		// Act
		_manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			Package = package,
			SchemaName = "Account"
		});

		// Assert
		_runtimeEntitySchemaReader.Received(1).GetByName("Account");
		_designerClient.DidNotReceiveWithAnyArgs().GetSchemaDesignItem(default, default);
	}

	[Test]
	[Description("Trims the schema name before delegating the merged read to the runtime reader.")]
	public void GetSchemaProperties_TrimsSchemaName_WhenPackageIsOmitted() {
		// Arrange
		_runtimeEntitySchemaReader.GetByName("Account").Returns(CreateMergedRuntimeSchema());

		// Act
		_manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			SchemaName = "  Account  "
		});

		// Assert
		_runtimeEntitySchemaReader.Received(1).GetByName("Account");
	}

	[Test]
	[Description("Translates a runtime reader failure into the domain exception so the merged read surfaces a uniform exception type.")]
	public void GetSchemaProperties_ThrowsEntitySchemaDesignerException_WhenRuntimeReaderFails() {
		// Arrange
		_runtimeEntitySchemaReader.GetByName("Account")
			.Returns(_ => throw new InvalidOperationException("Runtime schema 'Account' was not returned by Creatio."));

		// Act
		Action act = () => _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			SchemaName = "Account"
		});

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(
				because: "low-level runtime reader failures must be translated to the domain exception used by the single-package path")
			.WithMessage("*was not returned by Creatio*",
				because: "the original failure message must be preserved for diagnostics");
	}

	private static IEnumerable<TestCaseData> RuntimeReaderTransportFailures() {
		yield return new TestCaseData(new System.Net.Http.HttpRequestException("network blip")).SetName(
			"GetSchemaProperties_TranslatesHttpRequestException_WhenPackageIsOmitted");
		yield return new TestCaseData(new System.Text.Json.JsonException("unexpected HTML error page")).SetName(
			"GetSchemaProperties_TranslatesJsonException_WhenPackageIsOmitted");
		yield return new TestCaseData(new System.Threading.Tasks.TaskCanceledException("request timed out")).SetName(
			"GetSchemaProperties_TranslatesTaskCanceledException_WhenPackageIsOmitted");
	}

	[TestCaseSource(nameof(RuntimeReaderTransportFailures))]
	[Description("Translates realistic transport/parse failures from the runtime reader into the domain exception, because the MCP merged-read path does not have the BaseTool catch-all to normalize raw faults.")]
	public void GetSchemaProperties_TranslatesTransportAndParseFailures_WhenPackageIsOmitted(Exception readerFailure) {
		// Arrange
		_runtimeEntitySchemaReader.GetByName("Account").Returns(_ => throw readerFailure);

		// Act
		Action act = () => _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			SchemaName = "Account"
		});

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(
				because: "transport and parse faults must reach the MCP surface as a normalized domain exception, not an unstructured fault")
			.WithInnerException(readerFailure.GetType(),
				because: "the original failure must be preserved as the inner exception for diagnostics");
	}

	[Test]
	[Description("Reads the single package layer slice through the designer client when a package is supplied.")]
	public void GetSchemaProperties_ReadsSinglePackageLayer_WhenPackageIsSupplied() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateTextColumn("Name", NameColumnUId)]);
		SetupLoadedSchema();

		// Act
		EntitySchemaPropertiesInfo result = _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle"
		});

		// Assert
		result.PackageName.Should().Be("UsrPkg",
			because: "a package-scoped read must report the requested package, not the merged-all-packages label");
		_designerClient.ReceivedWithAnyArgs(1).TryGetSchemaDesignItem(default, default);
		_runtimeEntitySchemaReader.DidNotReceiveWithAnyArgs().GetByName(default);
	}

	[Test]
	[Description("Returns structured column properties so CLI and MCP can share the same projection.")]
	public void GetColumnProperties_ReturnsStructuredColumnProperties() {
		// Arrange
		EntitySchemaColumnDto nameColumn = CreateTextColumn("Name", NameColumnUId);
		nameColumn.DataValueType = 27;
		nameColumn.Indexed = true;
		nameColumn.MultiLineText = true;
		nameColumn.LocalizableText = true;
		nameColumn.AccentInsensitive = true;
		nameColumn.DefValue = new EntitySchemaColumnDefValueDto {
			ValueSourceType = EntitySchemaColumnDefSource.Const,
			Value = "Vehicle"
		};
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), nameColumn]);
		SetupLoadedSchema();

		// Act
		EntitySchemaColumnPropertiesInfo result = _manager.GetColumnProperties(new GetEntitySchemaColumnPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			ColumnName = "Name"
		});

		// Assert
		result.ColumnName.Should().Be("Name", because: "the requested column name should be preserved");
		result.Source.Should().Be("own", because: "the result should indicate whether the column is own or inherited");
		result.Type.Should().Be("ShortText", because: "frontend-compatible aliases should be projected for supported designer text subtypes");
		result.DefaultValueSource.Should().Be("Const", because: "the structured result should preserve the explicit default source");
		result.DefaultValue.Should().Be("Vehicle", because: "default values should remain available in the structured result");
		result.DefaultValueConfig.Should().NotBeNull(
			because: "column readback should also expose the structured default value config");
		result.DefaultValueConfig!.Source.Should().Be("Const",
			because: "the structured default value config should preserve the explicit default source");
		result.DefaultValueConfig.Value.Should().Be("Vehicle",
			because: "the structured default value config should preserve the constant payload");
		result.MultilineText.Should().BeTrue(because: "text-specific flags should be projected");
		_runtimeEntitySchemaReader.DidNotReceiveWithAnyArgs().GetByName(default);
	}

	[Test]
	[Description("Returns rich merged runtime column metadata and explicit unknowns when package is omitted.")]
	public void GetColumnProperties_ReturnsMergedRuntimeColumn_WhenPackageIsOmitted() {
		// Arrange
		_runtimeEntitySchemaReader.GetByName("Account", System.Threading.Timeout.Infinite, "en-US", false).Returns(CreateMergedRuntimeSchema());
		_lookupDefaultDisplayValueResolver
			.Resolve("Contract", Arg.Any<Guid>(), Arg.Any<RemoteCommandOptions>())
			.Returns(new LookupDefaultResolution("Annual contract", null));

		// Act
		EntitySchemaColumnPropertiesInfo result = _manager.GetColumnProperties(
			new GetEntitySchemaColumnPropertiesOptions {
				SchemaName = "Account",
				ColumnName = "usrcolumn40"
			});

		// Assert
		result.PackageName.Should().Be(RemoteEntitySchemaColumnManager.MergedSchemaPackageName,
			because: "an omitted package must be visibly identified as the merged all-packages view");
		result.ColumnName.Should().Be("UsrColumn40",
			because: "merged discovery should match column names case-insensitively and return the canonical name");
		result.Type.Should().Be("Lookup", because: "the runtime data-value type must use the shared friendly mapping");
		result.Cloneable.Should().BeTrue(because: "runtime-exposed rich flags should be preserved");
		result.SimpleLookup.Should().BeTrue(because: "runtime lookup metadata should be projected");
		result.Cascade.Should().BeTrue(because: "runtime cascade metadata should be projected");
		result.DefaultValueConfig!.DisplayValue.Should().Be("Annual contract",
			because: "merged lookup defaults should retain the existing display-value enrichment");
		result.TrackChanges.Should().BeNull(
			because: "RuntimeEntitySchemaRequest does not expose column track-changes and unknown must not become false");
		result.LocalizableText.Should().BeNull(
			because: "RuntimeEntitySchemaRequest does not expose localizable-text and unknown must not become false");
		result.DoNotControlIntegrity.Should().BeNull(
			because: "RuntimeEntitySchemaRequest does not expose integrity control and unknown must not become false");
		_designerClient.DidNotReceiveWithAnyArgs().GetSchemaDesignItem(default, default);
	}

	[Test]
	[Description("Normalizes a merged runtime None default to null, matching package-scoped column read semantics.")]
	public void GetColumnProperties_ReturnsNullDefaultSource_WhenMergedRuntimeDefaultIsNone() {
		// Arrange
		_runtimeEntitySchemaReader.GetByName("Account", System.Threading.Timeout.Infinite, "en-US", false).Returns(new Clio.Common.EntitySchema.RuntimeEntitySchemaResult(
			AccountSchemaUId, "Account", PrimaryColumnUId: MergedNameColumnUId,
			PrimaryDisplayColumnName: null, PrimaryDisplayColumnUId: null, Columns: [
				new Clio.Common.EntitySchema.RuntimeEntitySchemaColumnResult(
					MergedNameColumnUId, "Name", "Name", null, 1, true, false, null,
					DefaultValue: new Clio.Common.EntitySchema.RuntimeEntitySchemaDefaultValueResult(
						(int)EntitySchemaColumnDefSource.None, default, null, null, 0))
			]));

		// Act
		EntitySchemaColumnPropertiesInfo result = _manager.GetColumnProperties(
			new GetEntitySchemaColumnPropertiesOptions { SchemaName = "Account", ColumnName = "Name" });

		// Assert
		result.DefaultValueSource.Should().BeNull(
			because: "None means that the column has no configured default, not a named default source");
		result.DefaultValueConfig.Should().BeNull(
			because: "merged and package-scoped reads should represent an absent default consistently");
	}

	[Test]
	[Description("Reports a clear merged-schema failure when an omitted-package read cannot find the requested column.")]
	public void GetColumnProperties_Throws_WhenMergedColumnIsMissing() {
		// Arrange
		_runtimeEntitySchemaReader.GetByName("Account", System.Threading.Timeout.Infinite, "en-US", false).Returns(CreateMergedRuntimeSchema());

		// Act
		Action act = () => _manager.GetColumnProperties(new GetEntitySchemaColumnPropertiesOptions {
			SchemaName = "Account",
			ColumnName = "MissingColumn"
		});

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(
				because: "merged discovery must fail clearly instead of returning an empty or partial projection")
			.WithMessage("*MissingColumn*merged schema 'Account'*");
	}

	[Test]
	[Description("Enriches a lookup Const default readback with the referenced record display value resolved by the resolver.")]
	public void GetColumnProperties_ShouldEnrichLookupConstDefault_WhenColumnIsLookupConst() {
		// Arrange
		Guid recordId = Guid.Parse("d1a6ea58-6a88-4cb7-bfea-7a41caa0ae50");
		EntitySchemaColumnDto colorColumn = CreateLookupColumn("UsrColor", NameColumnUId, "UsrEng91318Color");
		colorColumn.DefValue = new EntitySchemaColumnDefValueDto {
			ValueSourceType = EntitySchemaColumnDefSource.Const,
			Value = recordId.ToString("D")
		};
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), colorColumn]);
		SetupLoadedSchema();
		_lookupDefaultDisplayValueResolver
			.Resolve("UsrEng91318Color", recordId, Arg.Any<RemoteCommandOptions>())
			.Returns(new LookupDefaultResolution("Green", null));

		// Act
		EntitySchemaColumnPropertiesInfo result = _manager.GetColumnProperties(new GetEntitySchemaColumnPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			ColumnName = "UsrColor"
		});

		// Assert
		result.DefaultValueConfig!.DisplayValue.Should().Be("Green",
			because: "a lookup Const default must be enriched with the referenced record display value so an agent can verify it");
		result.DefaultValueConfig.RecordResolution.Should().BeNull(
			because: "no marker is emitted when the display value resolves successfully");
		_lookupDefaultDisplayValueResolver.Received(1).Resolve("UsrEng91318Color", recordId, Arg.Any<RemoteCommandOptions>());
	}

	[Test]
	[Description("Does not invoke the lookup-default resolver for a non-lookup Const default, leaving the readback GUID/value-only.")]
	public void GetColumnProperties_ShouldNotEnrich_WhenConstDefaultIsNotLookup() {
		// Arrange
		EntitySchemaColumnDto nameColumn = CreateTextColumn("Name", NameColumnUId);
		nameColumn.DataValueType = 27;
		nameColumn.DefValue = new EntitySchemaColumnDefValueDto {
			ValueSourceType = EntitySchemaColumnDefSource.Const,
			Value = "Vehicle"
		};
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), nameColumn]);
		SetupLoadedSchema();

		// Act
		EntitySchemaColumnPropertiesInfo result = _manager.GetColumnProperties(new GetEntitySchemaColumnPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			ColumnName = "Name"
		});

		// Assert
		result.DefaultValueConfig!.DisplayValue.Should().BeNull(
			because: "enrichment applies only to lookup columns, not to a text Const default");
		_lookupDefaultDisplayValueResolver.DidNotReceive()
			.Resolve(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<RemoteCommandOptions>());
	}

	[Test]
	[Description("Propagates the record-resolution marker to readback when a lookup Const default's display value cannot be resolved.")]
	public void GetColumnProperties_ShouldPropagateRecordResolutionMarker_WhenDisplayValueUnavailable() {
		// Arrange
		Guid recordId = Guid.Parse("d1a6ea58-6a88-4cb7-bfea-7a41caa0ae50");
		EntitySchemaColumnDto colorColumn = CreateLookupColumn("UsrColor", NameColumnUId, "UsrEng91318Color");
		colorColumn.DefValue = new EntitySchemaColumnDefValueDto {
			ValueSourceType = EntitySchemaColumnDefSource.Const,
			Value = recordId.ToString("D")
		};
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), colorColumn]);
		SetupLoadedSchema();
		_lookupDefaultDisplayValueResolver
			.Resolve("UsrEng91318Color", recordId, Arg.Any<RemoteCommandOptions>())
			.Returns(new LookupDefaultResolution(null, "no-access"));

		// Act
		EntitySchemaColumnPropertiesInfo result = _manager.GetColumnProperties(new GetEntitySchemaColumnPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			ColumnName = "UsrColor"
		});

		// Assert
		result.DefaultValueConfig!.RecordResolution.Should().Be("no-access",
			because: "an unresolved display value must surface its honest marker end to end through the readback");
		result.DefaultValueConfig.DisplayValue.Should().BeNull(
			because: "no display value is available when a marker is returned");
	}

	[Test]
	[Description("Does not enrich a lookup Const default whose stored value is not a GUID.")]
	public void GetColumnProperties_ShouldNotEnrich_WhenLookupConstValueIsNotGuid() {
		// Arrange
		EntitySchemaColumnDto colorColumn = CreateLookupColumn("UsrColor", NameColumnUId, "UsrEng91318Color");
		colorColumn.DefValue = new EntitySchemaColumnDefValueDto {
			ValueSourceType = EntitySchemaColumnDefSource.Const,
			Value = "not-a-guid"
		};
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), colorColumn]);
		SetupLoadedSchema();

		// Act
		EntitySchemaColumnPropertiesInfo result = _manager.GetColumnProperties(new GetEntitySchemaColumnPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			ColumnName = "UsrColor"
		});

		// Assert
		result.DefaultValueConfig!.DisplayValue.Should().BeNull(
			because: "a non-GUID Const value cannot identify a referenced record, so enrichment is skipped");
		_lookupDefaultDisplayValueResolver.DidNotReceive()
			.Resolve(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<RemoteCommandOptions>());
	}

	[TestCase(10, false)]
	[TestCase(10, true)]
	[TestCase(7, false)]
	[TestCase(7, true)]
	[TestCase(8, false)]
	[TestCase(8, true)]
	[TestCase(9, false)]
	[TestCase(9, true)]
	[TestCase(16, false)]
	[TestCase(16, true)]
	[TestCase(18, false)]
	[TestCase(18, true)]
	[Description("Resolves native SystemValue captions for lookup and non-lookup columns in both read modes, retaining source identity.")]
	public void GetColumnProperties_ShouldResolveNativeCaption_WhenDefaultIsSystemValue(int dataValueType, bool merged) {
		// Arrange
		const string source = "{4F367CA9-549B-4A1A-B64E-A40123F52AC0}";
		const string caption = "Поточний контакт користувача";
		GetEntitySchemaColumnPropertiesOptions options = ArrangeSystemDefault(source, dataValueType, merged);
		Guid typeUId = dataValueType switch {
			8 => Guid.Parse("603d4960-a1a2-45e9-b232-206a54421b01"),
			9 => Guid.Parse("04cc757b-8f06-482c-8a1a-0c0e171d2410"),
			16 => Guid.Parse("b039feb0-ee7c-4884-8aa6-d6d45d84316f"),
			18 => Guid.Parse("dafb71f9-ee9f-4e0b-a4d7-37aa15987155"),
			_ => EntitySchemaDesignerSupport.RuntimeDataValueTypeUIdMap[dataValueType]
		};
		_designerClient.GetSystemValues(typeUId, options).Returns([
			new SystemValueLookupValueDto { Value = Guid.NewGuid(), DisplayValue = "Other source" },
			new SystemValueLookupValueDto { Value = Guid.Parse(source), DisplayValue = caption }
		]);

		// Act
		EntitySchemaColumnPropertiesInfo result = _manager.GetColumnProperties(options);

		// Assert
		result.DefaultValueConfig!.DisplayValue.Should().Be(caption,
			because: "the native catalog caption must be used rather than a hardcoded alias or evaluated record value");
		result.DefaultValueConfig.SourceResolution.Should().BeNull(because: "the catalog resolved this source");
		result.DefaultValueConfig.RecordResolution.Should().BeNull(because: "this is a system value, not a record lookup");
		result.DefaultValueConfig.ValueSource.Should().Be(source, because: "enrichment must preserve the stored selector");
		result.DefaultValueConfig.ResolvedValueSource.Should().Be(source, because: "the canonical source field must not become a caption");
		result.DefaultValue.Should().Be(source, because: "legacy readback must retain its source identifier");
		_designerClient.Received(1).GetSystemValues(typeUId, options);
		_designerClient.DidNotReceiveWithAnyArgs().SaveSchema(default, default);
	}

	[TestCase("not-a-guid", 10, "invalid-source")]
	[TestCase("00000000-0000-0000-0000-000000000000", 10, "invalid-source")]
	[TestCase("4f367ca9-549b-4a1a-b64e-a40123f52ac0", 999, "unsupported-type")]
	[Description("Reports malformed selectors and unknown column types without issuing a catalog request.")]
	public void GetColumnProperties_ShouldExplainUnresolvableSource_WhenMetadataCannotBeQueried(
		string source, int dataValueType, string expectedMarker) {
		// Arrange
		GetEntitySchemaColumnPropertiesOptions options = ArrangeSystemDefault(source, dataValueType, false);

		// Act
		EntitySchemaColumnPropertiesInfo result = _manager.GetColumnProperties(options);

		// Assert
		result.DefaultValueConfig!.SourceResolution.Should().Be(expectedMarker, because: "readback must explain why source identity was not resolved");
		result.DefaultValueConfig.ValueSource.Should().Be(source, because: "unresolved identifiers remain inspectable");
		_designerClient.DidNotReceiveWithAnyArgs().GetSystemValues(default, default);
	}

	[TestCase(false)]
	[TestCase(true)]
	[Description("Distinguishes a source absent from the type-filtered catalog from a present source with no caption.")]
	public void GetColumnProperties_ShouldExplainMissingCaption_WhenCatalogHasNoUsableMatch(bool present) {
		// Arrange
		const string source = "4f367ca9-549b-4a1a-b64e-a40123f52ac0";
		GetEntitySchemaColumnPropertiesOptions options = ArrangeSystemDefault(source, 10, true);
		_designerClient.GetSystemValues(Arg.Any<Guid>(), options).Returns(present
			? [new SystemValueLookupValueDto { Value = Guid.Parse(source), DisplayValue = " " }]
			: Array.Empty<SystemValueLookupValueDto>());

		// Act
		EntitySchemaColumnPropertiesInfo result = _manager.GetColumnProperties(options);

		// Assert
		result.DefaultValueConfig!.SourceResolution.Should().Be(present ? "caption-unavailable" : "not-found-for-type",
			because: "a successful catalog query must distinguish absent entries from unavailable captions");
		result.DefaultValueConfig.DisplayValue.Should().BeNull(because: "there is no usable caption");
	}

	[TestCase("http")]
	[TestCase("service")]
	[TestCase("timeout")]
	[TestCase("json")]
	[Description("Catalog transport, service, timeout and serialization failures preserve readback with an honest marker.")]
	public void GetColumnProperties_ShouldPreserveSource_WhenCatalogIsUnavailable(string failure) {
		// Arrange
		const string source = "4f367ca9-549b-4a1a-b64e-a40123f52ac0";
		GetEntitySchemaColumnPropertiesOptions options = ArrangeSystemDefault(source, 10, false);
		Exception exception = failure switch {
			"http" => new HttpRequestException("Unavailable"),
			"timeout" => new System.Threading.Tasks.TaskCanceledException("Timeout"),
			"json" => new Newtonsoft.Json.JsonReaderException("Malformed response"),
			_ => new InvalidOperationException("Access denied")
		};
		_designerClient.GetSystemValues(Arg.Any<Guid>(), options)
			.Returns(_ => throw exception);

		// Act
		EntitySchemaColumnPropertiesInfo result = _manager.GetColumnProperties(options);

		// Assert
		result.DefaultValueConfig!.SourceResolution.Should().Be("catalog-unavailable",
			because: "a failed request cannot prove the stored source is invalid");
		result.DefaultValueConfig.ValueSource.Should().Be(source, because: "optional enrichment must not lose the original readback");
		result.DefaultValueConfig.DisplayValue.Should().BeNull(because: "failed catalog requests provide no caption");
	}

	private GetEntitySchemaColumnPropertiesOptions ArrangeSystemDefault(string source, int dataValueType, bool merged) {
		EntitySchemaColumnDto column = CreateTextColumn("UsrDefault", NameColumnUId);
		column.DataValueType = dataValueType;
		column.DefValue = new EntitySchemaColumnDefValueDto {
			ValueSourceType = EntitySchemaColumnDefSource.SystemValue, ValueSource = source
		};
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), column]);
		SetupLoadedSchema();
		_runtimeEntitySchemaReader.GetByName("Account", System.Threading.Timeout.Infinite, "en-US", false).Returns(CreateMergedRuntimeSchema() with {
			Columns = [new Clio.Common.EntitySchema.RuntimeEntitySchemaColumnResult(
				NameColumnUId, "UsrDefault", "Default", null, dataValueType, false, false, null,
				DefaultValue: new Clio.Common.EntitySchema.RuntimeEntitySchemaDefaultValueResult(
					(int)EntitySchemaColumnDefSource.SystemValue, JsonSerializer.SerializeToElement("evaluated"), source, null, 0))]
		});
		return new GetEntitySchemaColumnPropertiesOptions {
			Environment = "issue-1363", Package = merged ? null : "UsrPkg",
			SchemaName = merged ? "Account" : "UsrVehicle", ColumnName = "UsrDefault"
		};
	}

	[Test]
	[Description("Returns additive resolved-value-source metadata for system-value defaults in structured readback.")]
	public void GetColumnProperties_ReturnsResolvedValueSource_ForSystemValueDefault() {
		// Arrange
		EntitySchemaColumnDto startDateColumn = CreateTextColumn("UsrStartDate", NameColumnUId);
		startDateColumn.DataValueType = 7;
		startDateColumn.DefValue = new EntitySchemaColumnDefValueDto {
			ValueSourceType = EntitySchemaColumnDefSource.SystemValue,
			ValueSource = "d7c295d3-3146-4ee1-ac49-3a7bd0edc45d"
		};
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), startDateColumn]);
		SetupLoadedSchema();

		// Act
		EntitySchemaColumnPropertiesInfo result = _manager.GetColumnProperties(new GetEntitySchemaColumnPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			ColumnName = "UsrStartDate"
		});

		// Assert
		result.DefaultValueConfig.Should().NotBeNull(
			because: "system-value defaults should produce structured default-value-config metadata");
		result.DefaultValueConfig!.ResolvedValueSource.Should().Be("d7c295d3-3146-4ee1-ac49-3a7bd0edc45d",
			because: "readback should include the stable resolved identifier alongside value-source");
	}

	[Test]
	[Description("Clears a saved default value when modify requests default-value-source none without requiring other field changes.")]
	public void ModifyColumn_ClearsDefaultValue_WhenDefaultValueSourceIsNone() {
		// Arrange
		EntitySchemaColumnDto nameColumn = CreateTextColumn("Name", NameColumnUId);
		nameColumn.DefValue = new EntitySchemaColumnDefValueDto {
			ValueSourceType = EntitySchemaColumnDefSource.Const,
			Value = "Vehicle"
		};
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), nameColumn]);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "modify",
			ColumnName = "Name",
			DefaultValueSource = "None"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto savedColumn = _savedSchema.Columns.Single(column => column.Name == "Name");
		savedColumn.DefValue.Should().NotBeNull(
			because: "clearing must send an explicit None default-value DTO; a null DefValue is silently preserved (left as the stale Const) by the EntitySchemaDesigner server");
		savedColumn.DefValue!.ValueSourceType.Should().Be(EntitySchemaColumnDefSource.None,
			because: "an explicit None ValueSourceType is the marker the server honors to drop the previously persisted default");
	}

	[Test]
	[Description("Applies structured default-value-config metadata so system-value defaults can be set without legacy shorthand fields.")]
	public void ModifyColumn_AppliesStructuredDefaultValueConfig() {
		// Arrange
		EntitySchemaColumnDto startDateColumn = CreateTextColumn("UsrStartDate", NameColumnUId);
		startDateColumn.DataValueType = 7;
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), startDateColumn]);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "modify",
			ColumnName = "UsrStartDate",
			DefaultValueConfig = new EntitySchemaDefaultValueConfig {
				Source = "SystemValue",
				ValueSource = "CurrentDateTime"
			}
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto savedColumn = _savedSchema.Columns.Single(column => column.Name == "UsrStartDate");
		savedColumn.DefValue.Should().NotBeNull(
			because: "structured default value configs should create designer default value metadata");
		savedColumn.DefValue!.ValueSourceType.Should().Be(EntitySchemaColumnDefSource.SystemValue,
			because: "the structured config source should map to the designer system-value source");
		savedColumn.DefValue.ValueSource.Should().Be("d7c295d3-3146-4ee1-ac49-3a7bd0edc45d",
			because: "the structured config value-source should be normalized to the canonical GUID");
	}

	[Test]
	[Description("Normalizes Settings defaults from setting names to canonical setting codes when modifying columns.")]
	public void ModifyColumn_AppliesStructuredSettingsDefaultValueConfig_UsingCanonicalCode() {
		// Arrange
		EntitySchemaColumnDto titleColumn = CreateTextColumn("UsrTitle", NameColumnUId);
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), titleColumn]);
		SetupLoadedSchema();
		_designerClient.GetSysSettingsByValueTypeName("Text", Arg.Any<RemoteCommandOptions>())
			.Returns(new[] {
				new SysSettingsSelectQueryRowDto {
					Id = Guid.Parse("11111111-1111-1111-1111-111111111111"),
					Code = "UsrDefaultTitle",
					Name = "Default Title",
					ValueTypeName = "Text"
				}
			});
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "modify",
			ColumnName = "UsrTitle",
			DefaultValueConfig = new EntitySchemaDefaultValueConfig {
				Source = "Settings",
				ValueSource = "Default Title"
			}
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto savedColumn = _savedSchema.Columns.Single(column => column.Name == "UsrTitle");
		savedColumn.DefValue.Should().NotBeNull(
			because: "structured settings defaults should create designer default value metadata");
		savedColumn.DefValue!.ValueSourceType.Should().Be(EntitySchemaColumnDefSource.Settings,
			because: "the structured config source should map to the designer settings source");
		savedColumn.DefValue.ValueSource.Should().Be("UsrDefaultTitle",
			because: "settings defaults should be normalized to canonical setting codes");
	}

	[Test]
	[Description("Accepts frontend-style type aliases when adding columns and maps them to the closest supported designer types.")]
	public void ModifyColumn_AddsOwnColumn_FromFrontendTypeAlias() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "Status",
			Type = "ShortText",
			Title = "Status"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto addedColumn = _savedSchema.Columns.Single(column => column.Name == "Status");
		addedColumn.DataValueType.Should().Be(27,
			because: "frontend ShortText aliases should map to the closest supported designer value");
		_savedSchema.PrimaryDisplayColumn.Name.Should().Be("Status",
			because: "frontend text aliases should still count as display-capable text columns");
	}

	[TestCase("Date", 8)]
	[TestCase("Time", 9)]
	[TestCase("DateTime", 7)]
	[Description("Adds a temporal column with the platform type the caller named.")]
	public void ModifyColumn_ShouldSendTheNamedType_WhenTemporalColumnIsAdded(string typeName, int expectedDataValueType) {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();

		// Act
		_manager.ModifyColumn(new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "add", ColumnName = "UsrWhen", Type = typeName, Title = "When"
		});

		// Assert
		_savedSchema.Columns.Single(column => column.Name == "UsrWhen").DataValueType.Should().Be(expectedDataValueType,
			because: $"'{typeName}' is a type of its own on the site");
	}

	[TestCase(7, "DateTime", "Date")]
	[TestCase(7, "DateTime", "Time")]
	[TestCase(8, "Date", "Time")]
	[TestCase(9, "Time", "Date")]
	[Description("Refuses a change between date types that loses stored values, and saves nothing.")]
	public void ModifyColumn_ShouldRefuseAndNotSave_WhenDateTypeChangeLosesData(int storedType, string storedName, string typeName) {
		// Arrange
		EntitySchemaColumnDto column = CreateTextColumn("UsrWhen", NameColumnUId);
		column.DataValueType = storedType;
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), column], primaryDisplayColumn: null);
		SetupLoadedSchema();

		// Act
		Action act = () => _manager.ModifyColumn(new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "modify", ColumnName = "UsrWhen", Type = typeName,
			NewName = "UsrRenamed"
		});

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage($"Column 'UsrWhen' of schema 'UsrVehicle' is {storedName} and was requested as '{typeName}'. Nothing was saved: *Send the type the column has*",
				because: "the caller has to learn that the column keeps its type and what to send instead");
		_savedSchema.Should().BeNull(because: "a refused change must not reach the site");
	}

	[Test]
	[Description("Refuses a batch that reaches Date from DateTime through another type, because the batch is saved once and the site sees only the lossy change.")]
	public void ModifyColumns_ShouldRefuse_WhenBatchReachesDateThroughAnotherType() {
		// Arrange
		EntitySchemaColumnDto column = CreateTextColumn("UsrWhen", NameColumnUId);
		column.DataValueType = 7;
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), column], primaryDisplayColumn: null);
		SetupLoadedSchema();

		// Act
		Action act = () => _manager.ModifyColumns([ChangeType("modify", "Text"), ChangeType("modify", "Date")]);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>().WithMessage("*is DateTime and was requested as 'Date'*",
			because: "the stored type is what the values are converted from");
		_savedSchema.Should().BeNull(because: "a refused batch must not reach the site");
	}

	[Test]
	[Description("Lets one batch add a DateTime column and change it to Date, because a column the site does not have yet holds no data.")]
	public void ModifyColumns_ShouldSaveDate_WhenTheSameBatchAddsTheColumn() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();

		// Act
		_manager.ModifyColumns([ChangeType("add", "DateTime"), ChangeType("modify", "Date")]);

		// Assert
		_savedSchema.Columns.Single(column => column.Name == "UsrWhen").DataValueType.Should().Be(8,
			because: "the last type of a new column is the one to create");
	}

	[Test]
	[Description("Lets one batch remove a DateTime column and add it again as Date, because the caller asked to drop its values.")]
	public void ModifyColumns_ShouldSaveDate_WhenTheBatchRemovesAndAddsTheColumn() {
		// Arrange
		EntitySchemaColumnDto column = CreateTextColumn("UsrWhen", NameColumnUId);
		column.DataValueType = 7;
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), column], primaryDisplayColumn: null);
		SetupLoadedSchema();
		ModifyEntitySchemaColumnOptions remove = new() {
			Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "remove", ColumnName = "UsrWhen"
		};

		// Act
		_manager.ModifyColumns([remove, ChangeType("add", "Date")]);

		// Assert
		_savedSchema.Columns.Single(item => item.Name == "UsrWhen").DataValueType.Should().Be(8,
			because: "the added column is a new one, not a converted one");
	}

	private static ModifyEntitySchemaColumnOptions ChangeType(string action, string typeName) => new() {
		Package = "UsrPkg", SchemaName = "UsrVehicle", Action = action, ColumnName = "UsrWhen", Type = typeName,
		Title = "When"
	};

	[TestCase("Date", 8)]
	[TestCase("Time", 9)]
	[Description("A modify that names the type a Date or Time column already has keeps that type and applies the rest.")]
	public void ModifyColumn_ShouldKeepTheType_WhenDateOrTimeColumnIsModifiedWithItsOwnType(string typeName, int dataValueType) {
		// Arrange
		EntitySchemaColumnDto column = CreateTextColumn("UsrWhen", NameColumnUId);
		column.DataValueType = dataValueType;
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), column], primaryDisplayColumn: null);
		SetupLoadedSchema();

		// Act
		_manager.ModifyColumn(new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "modify", ColumnName = "UsrWhen", Type = typeName, Indexed = true
		});

		// Assert
		EntitySchemaColumnDto saved = _savedSchema.Columns.Single(item => item.Name == "UsrWhen");
		saved.DataValueType.Should().Be(dataValueType, because: "the request names the type the column has");
		saved.Indexed.Should().BeTrue(because: "the other requested change still applies");
	}

	[TestCase("DateTime", true)]
	[TestCase("Time", true)]
	[TestCase("Date", false)]
	[Description("Accepts the seconds flag for the types that hold a time and refuses it for Date.")]
	public void ModifyColumn_ShouldAcceptUseSeconds_OnlyWhenTypeHoldsTime(string typeName, bool accepted) {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();

		// Act
		Action act = () => _manager.ModifyColumn(new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "add", ColumnName = "UsrWhen", Type = typeName,
			Title = "When", UseSeconds = true
		});

		// Assert
		if (accepted) {
			act.Should().NotThrow(because: $"a {typeName} column can show seconds");
			_savedSchema.Columns.Single(column => column.Name == "UsrWhen").UseSeconds.Should().BeTrue(
				because: "the accepted flag has to reach the site");
		} else {
			act.Should().Throw<EntitySchemaDesignerException>().WithMessage("*--use-seconds*DateTime or Time.",
				because: "a date has no seconds, and the message names the types that do");
		}
	}

	[TestCase("Binary", 13)]
	[TestCase("Blob", 13)]
	[TestCase("Image", 14)]
	[TestCase("File", 25)]
	[Description("Adds Binary, Image, File, and Blob-alias columns and persists their runtime data value type ids without assigning a text display column.")]
	public void ModifyColumn_AddsOwnBinaryLikeColumn(string typeName, int expectedDataValueType) {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "Payload",
			Type = typeName,
			Title = "Payload"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto addedColumn = _savedSchema.Columns.Single(column => column.Name == "Payload");
		addedColumn.DataValueType.Should().Be(expectedDataValueType,
			because: "supported binary-like column types should map to their expected runtime data value ids");
		_savedSchema.PrimaryDisplayColumn.Should().BeNull(
			because: "binary-like columns should not be promoted to primary display columns");
	}

	[TestCase("Binary", 13)]
	[TestCase("Blob", 13)]
	[TestCase("Image", 14)]
	[TestCase("File", 25)]
	[Description("Allows modify flows to switch an own column to Binary, Image, File, or Blob alias without treating it as lookup metadata.")]
	public void ModifyColumn_UpdatesOwnColumn_ToBinaryLikeType(string typeName, int expectedDataValueType) {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), CreateTextColumn("Payload", NameColumnUId)],
			primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "modify",
			ColumnName = "Payload",
			Type = typeName
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto savedColumn = _savedSchema.Columns.Single(column => column.Name == "Payload");
		savedColumn.DataValueType.Should().Be(expectedDataValueType,
			because: "modify flows should preserve supported binary-like runtime type ids");
		savedColumn.ReferenceSchema.Should().BeNull(
			because: "binary-like columns should not carry lookup reference metadata after modify");
	}

	[Test]
	[Description("Adds an ImageLookup ('Image link') column that auto-references the SysImage schema and is indexed, so crt.ImageInput can read and write it.")]
	public void ModifyColumn_AddsImageLookupColumn_ReferencesSysImageAndIndexes() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "UsrPhoto",
			Type = "ImageLookup",
			Title = "Photo"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto addedColumn = _savedSchema.Columns.Single(column => column.Name == "UsrPhoto");
		addedColumn.DataValueType.Should().Be(16,
			because: "ImageLookup and its ImageLink alias must map to the platform 'Image link' data value type 16");
		addedColumn.ReferenceSchema.Should().NotBeNull(
			because: "ImageLookup columns are reference columns and must carry a reference schema");
		addedColumn.ReferenceSchema.Name.Should().Be("SysImage",
			because: "ImageLookup columns reference the platform SysImage image-storage schema");
		addedColumn.ReferenceSchema.UId.Should().Be(Guid.Parse("93986bfe-2dbd-46bc-9bf9-d03dfefbf3b8"),
			because: "the server persists ReferenceSchema.UId, so clio must supply the SysImage schema UId");
		addedColumn.Indexed.Should().BeTrue(
			because: "ImageLookup columns are indexed, mirroring the platform entity designer");
		_savedSchema.PrimaryDisplayColumn.Should().BeNull(
			because: "an image-link column must not be promoted to the primary display column");
	}

	[Test]
	[Description("Forces Indexed=true for an ImageLookup column even when the caller explicitly passes Indexed=false, because the platform requires image-link columns to be indexed.")]
	public void ModifyColumn_AddsImageLookupColumn_ForcesIndexed_EvenWhenCallerPassesIndexedFalse() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "UsrPhoto",
			Type = "ImageLookup",
			Title = "Photo",
			Indexed = false
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto addedColumn = _savedSchema.Columns.Single(column => column.Name == "UsrPhoto");
		addedColumn.Indexed.Should().BeTrue(
			because: "the ImageLookup indexed invariant must override an explicit Indexed=false from the caller");
	}

	[Test]
	[Description("Rejects a caller-supplied reference schema for ImageLookup because the reference is always the implicit SysImage schema.")]
	public void ModifyColumn_Throws_WhenImageLookupSuppliesReferenceSchema() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)]);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "UsrPhoto",
			Type = "ImageLookup",
			ReferenceSchemaName = "Contact"
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*reference the SysImage schema automatically*",
				because: "ImageLookup columns must not accept a caller-supplied reference schema");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	[Test]
	[Description("Switches an existing column to ImageLookup and attaches the implicit SysImage reference so the column works with crt.ImageInput.")]
	public void ModifyColumn_UpdatesOwnColumn_ToImageLookup_ReferencesSysImage() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), CreateTextColumn("Payload", NameColumnUId)],
			primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "modify",
			ColumnName = "Payload",
			Type = "ImageLookup"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto savedColumn = _savedSchema.Columns.Single(column => column.Name == "Payload");
		savedColumn.DataValueType.Should().Be(16,
			because: "modify flows should switch the column to the ImageLookup runtime type");
		savedColumn.ReferenceSchema.Name.Should().Be("SysImage",
			because: "switching to ImageLookup must attach the implicit SysImage reference");
		savedColumn.Indexed.Should().BeTrue(
			because: "ImageLookup columns are indexed after the type switch");
	}

	[TestCase("Binary")]
	[TestCase("Image")]
	[TestCase("File")]
	[Description("Rejects constant defaults for Binary, Image, and File column mutations because the mutation contract does not support binary default payloads.")]
	public void ModifyColumn_Throws_WhenBinaryLikeTypeUsesConstDefault(string typeName) {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)]);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "Payload",
			Type = typeName,
			DefaultValueSource = "Const",
			DefaultValue = "AAECAw=="
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*does not support --default-value or --default-value-source Const*",
				because: "binary-like mutation flows should reject unsupported constant default payloads");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	[Test]
	[Description("Rejects adding a lookup column whose Const default points at a record missing from the referenced schema, before the schema is saved (DRAFT-AC-06).")]
	public void ModifyColumn_Throws_WhenAddLookupConstDefaultRecordMissing() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)]);
		SetupLoadedSchema();
		Guid missingRecordId = Guid.Parse("00000000-0000-0000-0000-0000000000aa");
		_designerClient
			.CheckRecordExists("Contact", missingRecordId, Arg.Any<RemoteCommandOptions>())
			.Returns(LookupRecordExistence.NotFound);
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "UsrOwner",
			Type = "Lookup",
			Title = "Owner",
			ReferenceSchemaName = "Contact",
			DefaultValueSource = "Const",
			DefaultValue = missingRecordId.ToString("D")
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*was not found in referenced schema*",
				because: "an added lookup column must validate its Const default against the referenced schema before saving, which requires the reference schema to be resolved before ApplyDefaultValue runs (DRAFT-AC-06)");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	[Test]
	[Description("Allows masked flag for Password alias and maps the column to SecureText runtime type.")]
	public void ModifyColumn_AddsPasswordColumn_WithMaskedFlag() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "UsrPassword",
			Type = "Password",
			Title = "Password",
			Masked = true
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto addedColumn = _savedSchema.Columns.Single(column => column.Name == "UsrPassword");
		addedColumn.DataValueType.Should().Be(24,
			because: "Password alias should resolve to SecureText runtime type");
		addedColumn.Masked.Should().BeTrue(
			because: "masked flag should be accepted for SecureText password columns");
		addedColumn.ValueMasked.Should().BeTrue(
			because: "masked flag should also set schema-level value masking");
	}

	[Test]
	[Description("Keeps masked and value-masked false when adding SecureText without explicit masked flag.")]
	public void ModifyColumn_AddsSecureTextColumn_MaskedFalseByDefault() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "UsrPassword",
			Type = "SecureText",
			Title = "Password"
		};

		// Act
		_manager.ModifyColumn(options);

		// Assert
		EntitySchemaColumnDto addedColumn = _savedSchema.Columns.Single(column => column.Name == "UsrPassword");
		addedColumn.DataValueType.Should().Be(24,
			because: "SecureText should map to runtime data value type 24");
		addedColumn.Masked.Should().BeFalse(
			because: "SecureText add should not force masked=true when no explicit flag is provided");
		addedColumn.ValueMasked.Should().BeFalse(
			because: "SecureText add should keep value masking disabled unless explicitly requested");
	}

	[Test]
	[Description("Rejects masked flag for non-text and non-secure text effective types.")]
	public void ModifyColumn_Throws_WhenMaskedUsedOnUnsupportedType() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)]);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "add",
			ColumnName = "UsrCode",
			Type = "Integer",
			Masked = true
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*Masked option can be used only when the effective column type is Text or SecureText*",
				because: "masked should stay restricted to compatible field types");
	}

	[TestCase(13, "Binary")]
	[TestCase(14, "Image")]
	[TestCase(16, "ImageLookup")]
	[TestCase(25, "File")]
	[Description("Returns normalized friendly type names for binary-like and image lookup columns through structured readback.")]
	public void GetColumnProperties_ReturnsFriendlyTypeNames_ForBinaryLikeColumns(int dataValueType, string expectedTypeName) {
		// Arrange
		EntitySchemaColumnDto payloadColumn = CreateTextColumn("Payload", NameColumnUId);
		payloadColumn.DataValueType = dataValueType;
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), payloadColumn], primaryDisplayColumn: null);
		SetupLoadedSchema();

		// Act
		EntitySchemaColumnPropertiesInfo result = _manager.GetColumnProperties(new GetEntitySchemaColumnPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			ColumnName = "Payload"
		});

		// Assert
		result.Type.Should().Be(expectedTypeName,
			because: "structured readback should expose normalized friendly type names instead of raw numeric ids");
	}

	[Test]
	[Description("Prints own column properties in a human-readable form.")]
	public void PrintColumnProperties_PrintsOwnColumnProperties() {
		// Arrange
		EntitySchemaColumnDto nameColumn = CreateTextColumn("Name", NameColumnUId);
		nameColumn.Indexed = true;
		nameColumn.MultiLineText = true;
		nameColumn.LocalizableText = true;
		nameColumn.AccentInsensitive = true;
		nameColumn.DefValue = new EntitySchemaColumnDefValueDto {
			ValueSourceType = EntitySchemaColumnDefSource.Const,
			Value = "Vehicle"
		};
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), nameColumn]);
		SetupLoadedSchema();

		// Act
		_manager.PrintColumnProperties(new GetEntitySchemaColumnPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			ColumnName = "Name"
		});

		// Assert
		_logger.Received().WriteInfo("Entity schema column properties");
		_logger.Received().WriteInfo("Source: own");
		_logger.Received().WriteInfo("Type: Text");
		_logger.Received().WriteInfo("Default value source: Const");
		_logger.Received().WriteInfo("Indexed: true");
		_logger.Received().WriteInfo("Default value: Vehicle");
	}

	[Test]
	[Description("Prints inherited column properties when the column does not exist among own columns.")]
	public void PrintColumnProperties_PrintsInheritedColumnProperties() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)],
			inheritedColumns: [CreateLookupColumn("Owner", NameColumnUId, "Contact")]);
		SetupLoadedSchema();

		// Act
		_manager.PrintColumnProperties(new GetEntitySchemaColumnPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			ColumnName = "Owner"
		});

		// Assert
		_logger.Received().WriteInfo("Source: inherited");
		_logger.Received().WriteInfo("Reference schema: Contact");
		_logger.Received().WriteInfo("Type: Lookup");
	}

	[Test]
	[Description("Prints a schema summary with counts, parent schema, and main flags.")]
	public void PrintSchemaProperties_PrintsSchemaSummary() {
		// Arrange
		EntitySchemaColumnDto idColumn = CreateGuidColumn("Id", IdColumnUId);
		EntitySchemaColumnDto nameColumn = CreateTextColumn("Name", NameColumnUId);
		_loadedSchema = CreateSchema(columns: [idColumn, nameColumn],
			inheritedColumns: [CreateLookupColumn("Owner", CodeColumnUId, "Contact")],
			primaryColumn: idColumn,
			primaryDisplayColumn: nameColumn);
		_loadedSchema.ParentSchema = new EntityDesignSchemaDto {
			Name = "BaseEntity"
		};
		_loadedSchema.ExtendParent = true;
		_loadedSchema.IsTrackChangesInDB = true;
		_loadedSchema.IsVirtual = true;
		_loadedSchema.Indexes = [new object(), new object()];
		SetupLoadedSchema();

		// Act
		_manager.PrintSchemaProperties(new GetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle"
		});

		// Assert
		_logger.Received().WriteInfo("Entity schema properties");
		_logger.Received().WriteInfo("Parent schema: BaseEntity");
		_logger.Received().WriteInfo("Extend parent: true");
		_logger.Received().WriteInfo("Own columns: 2");
		_logger.Received().WriteInfo("Inherited columns: 1");
		_logger.Received().WriteInfo("Indexes: 2");
		_logger.Received().WriteInfo("Track changes in DB: true");
		_logger.Received().WriteInfo("Virtual: true");
	}

	[Test]
	[Description("ENG-90714 review: the merged read passes the runtime color column through to primary-color-column-name, and the CLI prints it.")]
	public void PrintSchemaProperties_ShouldReportMergedPrimaryColorColumn_WhenPackageIsOmitted() {
		// Arrange
		_runtimeEntitySchemaReader.GetByName("Account")
			.Returns(CreateMergedRuntimeSchema() with { PrimaryColorColumnName = "UsrColor" });

		// Act
		EntitySchemaPropertiesInfo result = _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			SchemaName = "Account"
		});
		_manager.PrintSchemaProperties(new GetEntitySchemaPropertiesOptions {
			SchemaName = "Account"
		});

		// Assert
		result.PrimaryColorColumnName.Should().Be("UsrColor",
			because: "the merged read must not drop the color column the runtime schema reports");
		List<string> loggedMessages = _logger.ReceivedCalls()
			.Where(call => call.GetMethodInfo().Name == nameof(ILogger.WriteInfo))
			.Select(call => (string)call.GetArguments()[0]!)
			.ToList();
		loggedMessages.Should().Contain("Primary color column: UsrColor",
			because: "the CLI summary must show the color column next to the primary-display column");
	}

	[Test]
	[Description("Renders the synthetic merged package label and the unresolved parent placeholder when the package is omitted.")]
	public void PrintSchemaProperties_RendersMergedLabel_WhenPackageIsOmitted() {
		// Arrange
		_runtimeEntitySchemaReader.GetByName("Account").Returns(CreateMergedRuntimeSchema());

		// Act
		_manager.PrintSchemaProperties(new GetEntitySchemaPropertiesOptions {
			SchemaName = "Account"
		});

		// Assert
		List<string> loggedMessages = _logger.ReceivedCalls()
			.Where(call => call.GetMethodInfo().Name == nameof(ILogger.WriteInfo))
			.Select(call => (string)call.GetArguments()[0]!)
			.ToList();
		loggedMessages.Should().Contain($"Package: {RemoteEntitySchemaColumnManager.MergedSchemaPackageName}",
			because: "the merged read must signal that it is not scoped to a single package via the synthetic package label");
		loggedMessages.Should().Contain("Parent schema: <none>",
			because: "the parent schema name is not exposed by the by-name runtime endpoint, so the merged read renders the unresolved placeholder");
	}

	[Test]
	[Description("Asks the designer exactly once and never retries after the candidate lookup, because the lookup no longer changes anything that could make a second attempt succeed (issue #722).")]
	public void ModifyColumn_ShouldNotRetryTheDesignerLoad_WhenSchemaIsUnavailable() {
		// Arrange
		SetupUnavailableSchema();
		_dependencyResolver.Resolve("UsrVehicle", Arg.Any<Guid>(), "UsrPkg")
			.Returns(new EntitySchemaDependencyResolution(["UsrOwner"], 1, true, true));
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle",
			Action = "add", ColumnName = "Name", Type = "Text", Title = "Vehicle name"
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(
			because: "the schema stayed unavailable, so the enriched diagnosis must surface");
		_designerClient.ReceivedWithAnyArgs(1).TryGetSchemaDesignItem(default, default);
		_designerClient.ReceivedWithAnyArgs(1).GetSchemaDesignItem(default, default);
	}

	[Test]
	[Description("Falls through to GetSchemaDesignItem (the enriched error path) when the candidate lookup finds nothing and the schema stays unavailable (ENG-91314).")]
	public void ModifyColumn_ShouldThrowEnrichedError_WhenNoCandidateIsFound() {
		// Arrange
		SetupUnavailableSchema();
		_dependencyResolver.Resolve("UsrVehicle", Arg.Any<Guid>(), "UsrPkg")
			.Returns(EntitySchemaDependencyResolution.None);
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle",
			Action = "add", ColumnName = "Name", Type = "Text", Title = "Vehicle name"
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(
				because: "when no candidate is found, the enriched error from GetSchemaDesignItem must propagate")
			.WithMessage("*not available in package*",
				because: "the re-issue must reach GetSchemaDesignItem so the enriched diagnostic surfaces, not the generic 'returned no schema' fallback");
		_designerClient.ReceivedWithAnyArgs(1).GetSchemaDesignItem(default, default);
	}

	[Test]
	[Description("Falls through to the enriched GetSchemaDesignItem re-issue when the server replies Success=true but carries a null schema, so the missing-dependency diagnostic is not lost to the generic fallback (ENG-91314).")]
	public void GetSchemaProperties_ShouldThrowEnrichedError_WhenResponseIsSuccessfulButSchemaIsNull() {
		// Arrange — TryGetSchemaDesignItem returns a successful envelope whose Schema is null (a non-HTML "unavailable"
		// signal); the gate must key off schema availability, not response nullity, and re-issue the enriched call.
		_designerClient.TryGetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(),
				Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(_ => new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto> {
				Success = true, Schema = null
			});
		_designerClient.GetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(),
				Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns<Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto>>(_ =>
				throw new EntitySchemaDesignerException("Schema 'UsrVehicle' is not available in package 'UsrPkg'."));

		// Act
		Action act = () => _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle"
		});

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(
				because: "a Success=true response with a null schema is still 'schema unavailable' and must surface the enriched diagnostic")
			.WithMessage("*not available in package*",
				because: "gating the re-issue on schema availability (not response==null) keeps the missing-dependency guidance that is the whole point of the feature");
		_designerClient.ReceivedWithAnyArgs(1).GetSchemaDesignItem(default, default);
	}

	[Test]
	[Description("Read-only GetColumnProperties does not trigger dependency auto-resolution because read paths must never mutate package state (ENG-91314).")]
	public void GetColumnProperties_ShouldNotTriggerDependencyResolution_WhenSchemaIsAvailable() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), CreateTextColumn("Name", NameColumnUId)]);
		SetupLoadedSchema();

		// Act
		_manager.GetColumnProperties(new GetEntitySchemaColumnPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			ColumnName = "Name"
		});

		// Assert
		_dependencyResolver.DidNotReceive().Resolve(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>());
	}

	[Test]
	[Description("Read-only GetSchemaProperties does not trigger dependency auto-resolution because read paths must never mutate package state (ENG-91314).")]
	public void GetSchemaProperties_ShouldNotTriggerDependencyResolution_WhenSchemaIsAvailable() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateTextColumn("Name", NameColumnUId)]);
		SetupLoadedSchema();

		// Act
		_manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle"
		});

		// Assert
		_dependencyResolver.DidNotReceive().Resolve(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>());
	}

	[Test]
	[Description("Sets the primary-display column to an own column resolved by name and matched by its uId.")]
	public void SetSchemaProperties_ShouldSetPrimaryDisplayColumn_WhenColumnIsOwn() {
		// Arrange
		EntitySchemaColumnDto captionColumn = CreateTextColumn("Caption", NameColumnUId);
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), captionColumn],
			primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			PrimaryDisplayColumn = "Caption"
		};

		// Act
		_manager.SetSchemaProperties(options);

		// Assert
		_savedSchema.Should().NotBeNull(because: "setting a schema property should save the schema");
		_savedSchema.PrimaryDisplayColumn.Should().NotBeNull(
			because: "the resolved own column should be assigned as the primary display column");
		_savedSchema.PrimaryDisplayColumn!.Name.Should().Be("Caption",
			because: "the primary-display column should be the column named in the request");
		_savedSchema.PrimaryDisplayColumn.UId.Should().Be(NameColumnUId,
			because: "the modern designer contract matches the primary-display column by its uId");
		PublishedChanges().Should().Equal(
			[("UsrVehicle", "schema properties were saved", ODataContractImpact.Unchanged)],
			because: "the primary-display column is a designer-level property absent from the OData contract, so no rebuild is needed");
	}

	[Test]
	[Description("Resolves the primary-display target against inherited columns when it is not an own column.")]
	public void SetSchemaProperties_ShouldSetPrimaryDisplayColumn_WhenColumnIsInherited() {
		// Arrange
		EntitySchemaColumnDto subjectColumn = CreateTextColumn("Subject", NameColumnUId);
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)],
			inheritedColumns: [subjectColumn], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			PrimaryDisplayColumn = "Subject"
		};

		// Act
		_manager.SetSchemaProperties(options);

		// Assert
		_savedSchema.PrimaryDisplayColumn!.Name.Should().Be("Subject",
			because: "an inherited column is a valid primary-display target and is resolved after own columns");
		_savedSchema.PrimaryDisplayColumn.UId.Should().Be(NameColumnUId,
			because: "the inherited column must be matched by its uId so the server links the right column");
	}

	[Test]
	[Description("Throws and does not save when the named primary-display column does not exist on the schema.")]
	public void SetSchemaProperties_ShouldThrow_WhenColumnNotFound() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			PrimaryDisplayColumn = "Ghost"
		};

		// Act
		Action act = () => _manager.SetSchemaProperties(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*was not found in schema*",
				because: "naming a column absent from the schema must be rejected");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	[Test]
	[Description("Throws before any load or save when no settable schema property is supplied.")]
	public void SetSchemaProperties_ShouldThrow_WhenNoPropertyIsSupplied() {
		// Arrange
		var options = new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			PrimaryDisplayColumn = null
		};

		// Act
		Action act = () => _manager.SetSchemaProperties(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*At least one schema property to set is required*",
				because: "the setter must reject a no-op request that would set nothing, with the shared message");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	[Test]
	[Description("ENG-91044 on the SCALAR path: --title is stored under the effective culture just like a map entry, so Cyrillic text against an en-US profile must be rejected before the published, destructive write — not only when it arrives as --title-localizations (PR #1356 gate-3 review).")]
	public void SetSchemaProperties_ShouldThrow_WhenTheScalarTitleScriptDoesNotMatchTheEffectiveCulture() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)]);
		SetupLoadedSchema();
		var options = new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Title = "Мова згадки"
		};

		// Act
		Action act = () => _manager.SetSchemaProperties(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*title*",
				because: "the equivalent --title-localizations {\"en-US\":\"Мова згадки\"} is already rejected, and the two spellings must not disagree");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	[Test]
	[Description("Turns a silent server no-op into a clear error when the primary-display column is not persisted on readback.")]
	public void SetSchemaProperties_ShouldThrow_WhenReadbackDoesNotReflectPrimaryDisplayColumn() {
		// Arrange
		EntitySchemaColumnDto captionColumn = CreateTextColumn("Caption", NameColumnUId);
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), captionColumn],
			primaryDisplayColumn: null);
		// Simulate a target version that ignores the primary-display set: the saved+reloaded schema comes
		// back with no primary-display column, which the readback verification must catch.
		_designerClient.SaveSchema(Arg.Any<EntityDesignSchemaDto>(), Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(callInfo => {
				_savedSchema = callInfo.ArgAt<EntityDesignSchemaDto>(0);
				_savedSchema.PrimaryDisplayColumn = null;
				return new Clio.Command.EntitySchemaDesigner.SaveDesignItemDesignerResponse {
					Success = true,
					SchemaUId = _savedSchema.UId
				};
			});
		SetupLoadedSchema();
		var options = new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			PrimaryDisplayColumn = "Caption"
		};

		// Act
		Action act = () => _manager.SetSchemaProperties(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*was not persisted*",
				because: "a silent no-op on an unsupported target must surface as a clear failure, not a false success");
	}

	[Test]
	[Description("ENG-90714: sets the color column to an own Color-typed column resolved by name; it is a designer property, so no OData rebuild is requested.")]
	public void SetSchemaProperties_ShouldSetPrimaryColorColumn_WhenColumnIsOwnColor() {
		// Arrange
		EntitySchemaColumnDto colorColumn = CreateColorColumn("UsrColor", CodeColumnUId);
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId),
			CreateTextColumn("Name", NameColumnUId), colorColumn]);
		SetupLoadedSchema();
		var options = new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			PrimaryColorColumn = "usrcolor"
		};

		// Act
		_manager.SetSchemaProperties(options);

		// Assert
		_savedSchema.PrimaryColorColumn.Should().NotBeNull(
			because: "the resolved Color column should be assigned as the schema color column");
		_savedSchema.PrimaryColorColumn!.UId.Should().Be(CodeColumnUId,
			because: "the designer links the color column by the column object it is given, so it must be the schema's own column");
		_savedSchema.PrimaryDisplayColumn!.Name.Should().Be("Name",
			because: "setting the color column must not disturb the primary-display column");
		PublishedChanges().Should().Equal(
			[("UsrVehicle", "schema properties were saved", ODataContractImpact.Unchanged)],
			because: "the color column is a designer-level property absent from the OData contract");
	}

	[Test]
	[Description("ENG-90714: an inherited Color-typed column is a valid color column.")]
	public void SetSchemaProperties_ShouldSetPrimaryColorColumn_WhenColumnIsInherited() {
		// Arrange
		EntitySchemaColumnDto colorColumn = CreateColorColumn("StatusColor", CodeColumnUId);
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)],
			inheritedColumns: [colorColumn], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			PrimaryColorColumn = "StatusColor"
		};

		// Act
		_manager.SetSchemaProperties(options);

		// Assert
		_savedSchema.PrimaryColorColumn!.Name.Should().Be("StatusColor",
			because: "a replacing object colors its records from a Color column it inherits as well as from its own");
	}

	[Test]
	[Description("ENG-90714: a text column, even one NAMED Color (as on CaseStatus and ActivityCategory), colors nothing on the platform, so it is refused before any save.")]
	public void SetSchemaProperties_ShouldThrow_WhenColorColumnIsNotColorTyped() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId),
			CreateTextColumn("Color", CodeColumnUId)]);
		SetupLoadedSchema();
		var options = new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			PrimaryColorColumn = "Color"
		};

		// Act
		Action act = () => _manager.SetSchemaProperties(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*'Color'*is of type 'Text*not 'Color'*",
				because: "the refusal must name the column and state that its type is not Color");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	[Test]
	[Description("ENG-90714: naming a color column absent from the schema is refused before any save.")]
	public void SetSchemaProperties_ShouldThrow_WhenColorColumnNotFound() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			PrimaryColorColumn = "UsrColor"
		};

		// Act
		Action act = () => _manager.SetSchemaProperties(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*was not found in schema*",
				because: "a missing color column must be rejected with the same message as a missing display column");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(),
			Arg.Any<Clio.Command.RemoteCommandOptions>());
	}

	[Test]
	[Description("ENG-90714: a target that does not persist the color column reference is reported as an error, not a silent success.")]
	public void SetSchemaProperties_ShouldThrow_WhenReadbackDoesNotReflectPrimaryColorColumn() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId),
			CreateColorColumn("UsrColor", CodeColumnUId)]);
		_designerClient.SaveSchema(Arg.Any<EntityDesignSchemaDto>(), Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(callInfo => {
				_savedSchema = callInfo.ArgAt<EntityDesignSchemaDto>(0);
				_savedSchema.PrimaryColorColumn = null;
				return new Clio.Command.EntitySchemaDesigner.SaveDesignItemDesignerResponse {
					Success = true,
					SchemaUId = _savedSchema.UId
				};
			});
		SetupLoadedSchema();
		var options = new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			PrimaryColorColumn = "UsrColor"
		};

		// Act
		Action act = () => _manager.SetSchemaProperties(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("Color column 'UsrColor' was not persisted*",
				because: "only the readback proves the designer stored the color column reference");
	}

	[Test]
	[Description("ENG-90714: the package-scoped read reports the schema's color column as primary-color-column-name.")]
	public void GetSchemaProperties_ShouldReportPrimaryColorColumn_WhenPackageIsSupplied() {
		// Arrange
		EntitySchemaColumnDto colorColumn = CreateColorColumn("UsrColor", CodeColumnUId);
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), colorColumn]);
		_loadedSchema.PrimaryColorColumn = colorColumn;
		SetupLoadedSchema();

		// Act
		EntitySchemaPropertiesInfo result = _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle"
		});

		// Assert
		result.PrimaryColorColumnName.Should().Be("UsrColor",
			because: "the agent decides whether a lookup can be colored from the reported color column");
	}

	[Test]
	[Description("A caption-only save leaves the existing primary-display column alone. HasAnyPropertyToSet made SetSchemaProperties reachable with no --primary-display-column at all, and the request DTO carries the whole schema: if the caption path ever stopped preserving the loaded PrimaryDisplayColumn, a rename would silently clear the column the list view is built on, on a published write.")]
	public void SetSchemaProperties_ShouldKeepThePrimaryDisplayColumn_WhenOnlyTheCaptionChanges() {
		// Arrange
		EntitySchemaColumnDto nameColumn = CreateTextColumn("Name", NameColumnUId);
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), nameColumn]);
		_loadedSchema.PrimaryDisplayColumn = nameColumn;
		SetupLoadedSchema();
		var options = new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Title = "Car"
		};

		// Act
		_manager.SetSchemaProperties(options);

		// Assert
		_savedSchema.Should().NotBeNull(because: "a caption rename is a save");
		_savedSchema.PrimaryDisplayColumn.Should().NotBeNull(
			because: "a request that names no primary-display column must not clear the one the schema already has");
		_savedSchema.PrimaryDisplayColumn.Name.Should().Be("Name",
			because: "the column the schema was loaded with is the column it must be saved with when the caller changed only the caption");
	}

	[Test]
	[Description("AC-3, the shipped promise: cultures not named in the request keep the caption they already have. ApplySchemaCaption merges through SetLocalizableValue rather than replacing the collection, and a one-token change to ReplaceLocalizableValues would turn a rename into a silent wipe of every other language on a published, destructive write (PR #1356 gate-3 review).")]
	public void SetSchemaProperties_ShouldKeepCaptionsOfCulturesNotNamed_WhenRenamingOne() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)]);
		_loadedSchema.Caption = [
			new Clio.Command.EntitySchemaDesigner.LocalizableStringDto { CultureName = "en-US", Value = "Vehicle" },
			new Clio.Command.EntitySchemaDesigner.LocalizableStringDto { CultureName = "uk-UA", Value = "Транспорт" }
		];
		SetupLoadedSchema();
		var options = new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Title = "Car"
		};

		// Act
		_manager.SetSchemaProperties(options);

		// Assert
		_savedSchema.Should().NotBeNull(because: "a caption rename is a save");
		_savedSchema.Caption.Should().Contain(value =>
				value.CultureName == "en-US" && value.Value == "Car",
			because: "the named culture takes the new caption");
		_savedSchema.Caption.Should().Contain(value =>
				value.CultureName == "uk-UA" && value.Value == "Транспорт",
			because: "a culture the caller did not name must keep its existing caption - that is the promise shipped in the help text, the docs and the tool [Description]");
	}

	[Test]
	[Description("The readback check compares the EXACT culture, not GetLocalizableValue. That helper falls back to en-US and then to the first entry, so a server that persisted only en-US would answer a uk-UA lookup with the en-US value and the check would pass on the very per-culture no-op it exists to catch (PR #1356 gate-3 review). Until now only a comment guarded this.")]
	public void SetSchemaProperties_ShouldThrow_WhenOnlyAnotherCultureWasPersisted() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)]);
		SetupLoadedSchema();
		// A target version that ignores the uk-UA caption and persists only en-US: the reloaded schema
		// carries an en-US entry that GetLocalizableValue would happily return for a uk-UA lookup.
		_designerClient.SaveSchema(Arg.Any<EntityDesignSchemaDto>(), Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(callInfo => {
				_savedSchema = callInfo.ArgAt<EntityDesignSchemaDto>(0);
				_savedSchema.Caption = [new Clio.Command.EntitySchemaDesigner.LocalizableStringDto {
					CultureName = "en-US",
					Value = "Автомобіль"
				}];
				return new Clio.Command.EntitySchemaDesigner.SaveDesignItemDesignerResponse {
					Success = true,
					SchemaUId = _savedSchema.UId
				};
			});
		var options = new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			ParsedTitleLocalizations = new Dictionary<string, string> { ["uk-UA"] = "Автомобіль" }
		};

		// Act
		Action act = () => _manager.SetSchemaProperties(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>()
			.WithMessage("*uk-UA*",
				because: "a per-culture no-op must fail loudly instead of being reported as a successful rename - and it is the exact-culture lookup, not a fallback, that catches it");
	}


	[Test]
	[Description("The scalar --title is anchored to the culture the resolver returns, and --caption-culture is what the resolver is asked about. Both were untested: dropping options.CaptionCulture from the call, or invoking the resolver with the wrong argument, would land the caption under the profile culture and every existing assertion would still pass, because VerifySchemaCaption verifies against the SAME resolved key (PR #1356 review).")]
	public void SetSchemaProperties_ShouldAnchorTheScalarTitleToTheCaptionCulture_WhenOneIsRequested() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)]);
		SetupLoadedSchema();
		_captionCultureResolver
			.ResolveEffectiveCulture(Arg.Any<EnvironmentOptions>(), Arg.Any<string?>())
			.Returns("uk-UA");
		var options = new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Title = "Автомобіль",
			CaptionCulture = "uk-UA"
		};

		// Act
		_manager.SetSchemaProperties(options);

		// Assert
		_savedSchema.Should().NotBeNull(because: "a caption rename is a save");
		_savedSchema.Caption.Should().Contain(value =>
				value.CultureName == "uk-UA" && value.Value == "Автомобіль",
			because: "the scalar title must land under the culture the resolver produced, not under the en-US default");
		_savedSchema.Caption.Should().Contain(value =>
				value.CultureName == "en-US" && value.Value == "Vehicle",
			because: "the en-US caption the schema already carried must be untouched - landing the scalar there instead would rename a language the caller never named");
		_captionCultureResolver.Received().ResolveEffectiveCulture(
			Arg.Any<EnvironmentOptions>(), "uk-UA");
	}

	[Test]
	[Description("The culture is resolved LAZILY: only a scalar --title needs an anchor, and a profile-culture lookup is a remote call the pre-existing primary-display-column-only invocation never made. That promise lived in a comment only (PR #1356 review).")]
	public void SetSchemaProperties_ShouldNotResolveTheCaptionCulture_WhenOnlyThePrimaryDisplayColumnIsSet() {
		// Arrange
		EntitySchemaColumnDto captionColumn = CreateTextColumn("Caption", NameColumnUId);
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), captionColumn],
			primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			PrimaryDisplayColumn = "Caption"
		};

		// Act
		_manager.SetSchemaProperties(options);

		// Assert
		_savedSchema.Should().NotBeNull(because: "the primary-display change is still saved");
		_captionCultureResolver.DidNotReceive().ResolveEffectiveCulture(
			Arg.Any<EnvironmentOptions>(), Arg.Any<string?>());
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("Persists an explicit DB-view update without changing virtual metadata.")]
	public void SetSchemaProperties_ShouldPersistDbView_WhenSupplied(bool requested) {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)],
			inheritedColumns: [], primaryDisplayColumn: null);
		_loadedSchema.IsDBView = !requested;
		SetupLoadedSchema();
		SetEntitySchemaPropertiesOptions options = new() {
			Package = "UsrPkg", SchemaName = "UsrVehicle", IsDBView = requested
		};
		// Act
		_manager.SetSchemaProperties(options);
		// Assert
		_savedSchema.IsDBView.Should().Be(requested, because: "the designer save must carry either explicit boolean value");
		_savedSchema.IsVirtual.Should().BeFalse(because: "the independent virtual flag must remain unchanged");
	}

	[Test]
	[Description("Reports a failure when the server silently drops the requested DB-view flag.")]
	public void SetSchemaProperties_ShouldFail_WhenDbViewDoesNotPersist() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)],
			inheritedColumns: [], primaryDisplayColumn: null);
		SetupLoadedSchema();
		_designerClient.SaveSchema(Arg.Any<EntityDesignSchemaDto>(), Arg.Any<RemoteCommandOptions>())
			.Returns(call => {
				_savedSchema = call.ArgAt<EntityDesignSchemaDto>(0);
				_savedSchema.IsDBView = false;
				return new Clio.Command.EntitySchemaDesigner.SaveDesignItemDesignerResponse { Success = true, SchemaUId = _savedSchema.UId };
			});
		// Act
		Action act = () => _manager.SetSchemaProperties(new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", IsDBView = true
		});
		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(because: "a silently ignored flag is not a successful update")
			.WithMessage("*Database-view flag was not persisted*", because: "the failure must identify the property that failed readback");
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("Saves either explicit live data update value and returns it in the package-scoped read.")]
	public void SetSchemaProperties_ShouldPersistUseLiveEditing_WhenSupplied(bool requested) {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)],
			inheritedColumns: [], primaryDisplayColumn: null);
		_loadedSchema.UseLiveEditing = !requested;
		SetupLoadedSchema();

		// Act
		_manager.SetSchemaProperties(new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", UseLiveEditing = requested
		});

		// Assert
		_savedSchema.UseLiveEditing.Should().Be(requested,
			because: "the designer save must carry the explicit boolean value");
		_logger.ReceivedCalls().Where(call => call.GetMethodInfo().Name == nameof(ILogger.WriteInfo))
			.Select(call => call.GetArguments().FirstOrDefault()).Should()
			.Contain($"Enable live data update set to '{requested}' for schema 'UsrVehicle'.",
				because: "the command must report the verified flag update");
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("Preserves the current live data update flag when another schema property is supplied on its own.")]
	public void SetSchemaProperties_ShouldPreserveUseLiveEditing_WhenOmitted(bool current) {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)],
			inheritedColumns: [], primaryDisplayColumn: null);
		_loadedSchema.UseLiveEditing = current;
		SetupLoadedSchema();

		// Act
		_manager.SetSchemaProperties(new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", IsDBView = true
		});

		// Assert
		_savedSchema.UseLiveEditing.Should().Be(current,
			because: "changing a different property must preserve either value of the designer flag");
	}

	private Guid DesignSchemaUId => _loadedSchema.UId;

	private void ArrangeLiveEditingSwitchOffSchema() {
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)],
			inheritedColumns: [], primaryDisplayColumn: null);
		_loadedSchema.UseLiveEditing = true;
		SetupLoadedSchema();
	}

	private IEnumerable<string> WrittenWarnings() =>
		_logger.ReceivedCalls().Where(call => call.GetMethodInfo().Name == nameof(ILogger.WriteWarning))
			.Select(call => call.GetArguments().FirstOrDefault() as string);

	private void ArrangeEffectiveLiveEditing(bool useLiveEditing, bool isFullHierarchy) =>
		_designerClient.TryGetFullHierarchyLiveEditing(DesignSchemaUId, Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntitySchemaLiveEditingDto> {
				Success = true,
				Schema = new EntitySchemaLiveEditingDto {
					UseLiveEditing = useLiveEditing, IsFullHierarchyDesignSchema = isFullHierarchy
				}
			});

	[Test]
	[Description("Warns that a saved false did not reach the runtime when the effective value read back after the write is still true, which is what a layer outside the dependency chain of the package holding true produces.")]
	public void SetSchemaProperties_ShouldWarn_WhenSwitchingLiveEditingOffLeavesTheEffectiveValueOn() {
		// Arrange
		ArrangeLiveEditingSwitchOffSchema();
		ArrangeEffectiveLiveEditing(useLiveEditing: true, isFullHierarchy: true);

		// Act
		_manager.SetSchemaProperties(new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", UseLiveEditing = false
		});

		// Assert
		WrittenWarnings().Should().ContainSingle(warning => warning.Contains("UsrVehicle")
				&& warning.Contains("the value the runtime uses is still true"),
			because: "a write that persisted but changed nothing the runtime sees must say so instead of reporting a plain success");
	}

	[Test]
	[Description("Uses the reloaded schema's UId to check effective live editing after saving false.")]
	public void SetSchemaProperties_ShouldWarnUsingReloadedSchemaUId_WhenTheUIdChangesAfterSave() {
		// Arrange
		ArrangeLiveEditingSwitchOffSchema();
		EntityDesignSchemaDto reloadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)]);
		reloadedSchema.UId = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");
		_designerClient.TryGetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(), Arg.Any<RemoteCommandOptions>())
			.Returns(_ => new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto> {
				Success = true,
				Schema = _savedSchema is null ? _loadedSchema : reloadedSchema
			});
		_designerClient.TryGetFullHierarchyLiveEditing(reloadedSchema.UId, Arg.Any<RemoteCommandOptions>())
			.Returns(new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntitySchemaLiveEditingDto> {
				Success = true,
				Schema = new EntitySchemaLiveEditingDto { UseLiveEditing = true, IsFullHierarchyDesignSchema = true }
			});

		// Act
		_manager.SetSchemaProperties(new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", UseLiveEditing = false
		});

		// Assert
		WrittenWarnings().Should().ContainSingle(warning => warning.Contains("the value the runtime uses is still true"),
			because: "only the reloaded schema's UId returns a full-hierarchy result showing live editing is still on");
	}

	[Test]
	[Description("Stays silent when the effective value read back after switching the flag off is false, so the write did reach the runtime.")]
	public void SetSchemaProperties_ShouldNotWarn_WhenSwitchingLiveEditingOffTakesEffect() {
		// Arrange
		ArrangeLiveEditingSwitchOffSchema();
		ArrangeEffectiveLiveEditing(useLiveEditing: false, isFullHierarchy: true);

		// Act
		_manager.SetSchemaProperties(new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", UseLiveEditing = false
		});

		// Assert
		WrittenWarnings().Should().BeEmpty(
			because: "a write the runtime followed is an ordinary success");
	}

	[TestCase(true, false, TestName = "SetSchemaProperties_ShouldNotWarn_WhenEffectiveLiveEditingIsUnknown(SiteDidNotComposeTheFullHierarchy)")]
	[TestCase(false, false, TestName = "SetSchemaProperties_ShouldNotWarn_WhenEffectiveLiveEditingIsUnknown(LayerOnlyFalse)")]
	[Description("Claims nothing about the effect of the write when the site did not confirm it composed the full hierarchy, because the value read back then proves neither outcome.")]
	public void SetSchemaProperties_ShouldNotWarn_WhenEffectiveLiveEditingIsUnknown(bool useLiveEditing,
		bool isFullHierarchy) {
		// Arrange
		ArrangeLiveEditingSwitchOffSchema();
		ArrangeEffectiveLiveEditing(useLiveEditing, isFullHierarchy);

		// Act
		_manager.SetSchemaProperties(new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", UseLiveEditing = false
		});

		// Assert
		WrittenWarnings().Should().BeEmpty(
			because: "an unknown effective value is no evidence that the write had no effect");
	}

	[Test]
	[Description("Keeps the write successful and warns about nothing when the effective read after switching the flag off fails.")]
	public void SetSchemaProperties_ShouldNotFail_WhenTheEffectiveReadAfterSwitchingLiveEditingOffFails() {
		// Arrange
		ArrangeLiveEditingSwitchOffSchema();
		_designerClient.TryGetFullHierarchyLiveEditing(DesignSchemaUId, Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(_ => throw new HttpRequestException("Connection refused."));

		// Act
		Action act = () => _manager.SetSchemaProperties(new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", UseLiveEditing = false
		});

		// Assert
		act.Should().NotThrow(
			because: "the extra read is best effort and a write that persisted must not be reported as failed");
		WrittenWarnings().Should().BeEmpty(
			because: "a read that did not answer says nothing about the effect of the write");
	}

	[Test]
	[Description("Keeps the write successful when the effective read after switching the flag off finds an expired session, because the save and the publish already happened.")]
	public void SetSchemaProperties_ShouldNotFail_WhenTheEffectiveReadAfterSwitchingLiveEditingOffFindsAnExpiredSession() {
		// Arrange
		ArrangeLiveEditingSwitchOffSchema();
		_designerClient.TryGetFullHierarchyLiveEditing(DesignSchemaUId, Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(_ => throw new SessionExpiredServiceResponseException("Session expired."));

		// Act
		Action act = () => _manager.SetSchemaProperties(new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", UseLiveEditing = false
		});

		// Assert
		act.Should().NotThrow(
			because: "the write has already persisted and published, so a failure of the extra read must not turn it into a reported failure");
		WrittenWarnings().Should().BeEmpty(
			because: "a read that did not answer says nothing about the effect of the write");
	}

	[TestCase(true, TestName = "SetSchemaProperties_ShouldNotReadTheEffectiveValue_WhenTheFlagIsNotSwitchedOff(SwitchedOn)")]
	[TestCase(null, TestName = "SetSchemaProperties_ShouldNotReadTheEffectiveValue_WhenTheFlagIsNotSwitchedOff(Omitted)")]
	[Description("Spends no designer request on the effective value when the write does not switch Enable live data update off, because only that direction can silently miss the runtime.")]
	public void SetSchemaProperties_ShouldNotReadTheEffectiveValue_WhenTheFlagIsNotSwitchedOff(bool? useLiveEditing) {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)],
			inheritedColumns: [], primaryDisplayColumn: null);
		SetupLoadedSchema();

		// Act
		_manager.SetSchemaProperties(new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", UseLiveEditing = useLiveEditing, IsDBView = true
		});

		// Assert
		_designerClient.DidNotReceiveWithAnyArgs().TryGetFullHierarchyLiveEditing(default, default);
	}

	[Test]
	[Description("Rejects a successful designer response when reloading the schema returns a different live data update value.")]
	public void SetSchemaProperties_ShouldThrow_WhenUseLiveEditingDoesNotPersist() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)],
			inheritedColumns: [], primaryDisplayColumn: null);
		SetupLoadedSchema();
		_designerClient.TryGetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(), Arg.Any<RemoteCommandOptions>())
			.Returns(_ => new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto> {
				Success = true,
				Schema = _savedSchema is null
					? _loadedSchema
					: CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)],
						inheritedColumns: [], primaryDisplayColumn: null)
			});

		// Act
		Action act = () => _manager.SetSchemaProperties(new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle", UseLiveEditing = true
		});

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(
				because: "a successful save response is insufficient if the designer reload disagrees")
			.WithMessage("*Enable live data update was not persisted*",
				because: "the error must name the property that failed verification");
	}

	[Test]
	[Description("TC-U-30: set-entity-schema-properties with a title culture that is not a SysCulture row fails before the designer save, naming the Languages section and the available cultures (ENG-90576 story 3).")]
	public void Execute_ShouldFailBeforeSave_WhenTitleLocalizationCultureIsAbsent() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)]);
		SetupLoadedSchema();
		var options = new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			ParsedTitleLocalizations = new Dictionary<string, string> { ["fi-FI"] = "Ajoneuvo" }
		};

		// Act
		Action act = () => _manager.SetSchemaProperties(options);

		// Assert
		act.Should().Throw<InvalidOperationException>()
			.WithMessage("Culture 'fi-FI' is not available in this environment. Add it in the Languages section "
				+ "(System Designer → Languages) first. Available: en-US, uk-UA, de-DE, es-ES.",
				because: "the designer would drop the fi-FI caption and still answer success, so the command must refuse it with the localize-page wording");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(), Arg.Any<RemoteCommandOptions>());
		_savedSchema.Should().BeNull(because: "no designer save may happen for a refused culture");
	}

	[Test]
	[Description("TC-U-31: set-entity-schema-properties with an inactive SysCulture culture saves the caption and logs the inactive-culture warning (ENG-90576 story 3).")]
	public void Execute_ShouldSaveAndWarn_WhenTitleLocalizationCultureIsInactive() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)]);
		SetupLoadedSchema();
		var options = new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			ParsedTitleLocalizations = new Dictionary<string, string> { ["es-ES"] = "Vehículo" }
		};

		// Act
		_manager.SetSchemaProperties(options);

		// Assert
		_savedSchema.Should().NotBeNull(because: "an inactive culture is a SysCulture row, so the translation is stored");
		_savedSchema.Caption.Should().Contain(value => value.CultureName == "es-ES" && value.Value == "Vehículo",
			because: "the requested es-ES caption must reach the designer save");
		_logger.Received(1).WriteWarning(CultureMessages.FormatCultureInactive("es-ES"));
	}

	[Test]
	[Description("A scalar --title anchored to a --caption-culture the environment does not have fails before the save: the resolved effective culture is checked like a map key (ENG-90576 story 3, AC-1).")]
	public void SetSchemaProperties_ShouldFailBeforeSave_WhenScalarTitleCultureIsAbsent() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)]);
		SetupLoadedSchema();
		_captionCultureResolver
			.ResolveEffectiveCulture(Arg.Any<EnvironmentOptions>(), Arg.Any<string?>())
			.Returns("fi-FI");
		var options = new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Title = "Ajoneuvo",
			CaptionCulture = "fi-FI"
		};

		// Act
		Action act = () => _manager.SetSchemaProperties(options);

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("Culture 'fi-FI' is not available*",
			because: "the scalar title is stored under the effective culture, which the environment does not have");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(), Arg.Any<RemoteCommandOptions>());
	}

	[Test]
	[Description("A schema-property write that changes no caption does not read SysCulture, so the primary-display-column-only call keeps making no extra remote request (ENG-90576 story 3).")]
	public void SetSchemaProperties_ShouldNotReadCultures_WhenNoCaptionIsWritten() {
		// Arrange
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), CreateTextColumn("Caption", NameColumnUId)],
			primaryDisplayColumn: null);
		SetupLoadedSchema();
		var options = new SetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			PrimaryDisplayColumn = "Caption"
		};

		// Act
		_manager.SetSchemaProperties(options);

		// Assert
		_savedSchema.Should().NotBeNull(because: "the primary-display column change is still saved");
		_cultureCatalog.DidNotReceive().GetCultures();
	}

	[Test]
	[Description("TC-U-32: a column modify whose title map carries a culture absent from SysCulture fails before the designer save, even with en-US present (ENG-90576 story 3).")]
	public void ModifyColumn_ShouldFailBeforeSave_WhenColumnTitleCultureIsAbsent() {
		// Arrange
		EntitySchemaColumnDto statusColumn = CreateTextColumn("UsrVehicleStatus", NameColumnUId);
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), statusColumn]);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "modify",
			ColumnName = "UsrVehicleStatus",
			TitleLocalizations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
				["en-US"] = "Vehicle Status",
				["fi-FI"] = "Ajoneuvon tila"
			}
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<InvalidOperationException>()
			.WithMessage("Culture 'fi-FI' is not available in this environment.*Available: en-US, uk-UA, de-DE, es-ES.",
				because: "the designer would drop the fi-FI column caption and still answer success");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(), Arg.Any<RemoteCommandOptions>());
	}

	[Test]
	[Description("A column description map is checked like the title map: an absent culture fails before the save (ENG-90576 story 3, AC-1).")]
	public void ModifyColumn_ShouldFailBeforeSave_WhenColumnDescriptionCultureIsAbsent() {
		// Arrange
		EntitySchemaColumnDto statusColumn = CreateTextColumn("UsrVehicleStatus", NameColumnUId);
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), statusColumn]);
		SetupLoadedSchema();
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "modify",
			ColumnName = "UsrVehicleStatus",
			DescriptionLocalizations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
				["en-US"] = "Status of the vehicle",
				["xx-XX"] = "x"
			}
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("Culture 'xx-XX' is not available*",
			because: "a description in a culture the environment does not have would be dropped silently");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(), Arg.Any<RemoteCommandOptions>());
	}

	[Test]
	[Description("TC-U-35: a failed SysCulture read fails the column write before the save instead of skipping the check (ENG-90576 story 3, AC-6).")]
	public void Execute_ShouldFail_WhenCultureCatalogReadFails() {
		// Arrange
		EntitySchemaColumnDto statusColumn = CreateTextColumn("UsrVehicleStatus", NameColumnUId);
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), statusColumn]);
		SetupLoadedSchema();
		_cultureCatalog.GetCultures().Returns(_ => throw new InvalidOperationException("SysCulture read failed: 403"));
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle",
			Action = "modify",
			ColumnName = "UsrVehicleStatus",
			TitleLocalizations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
				["en-US"] = "Vehicle Status"
			}
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("SysCulture read failed: 403",
			because: "an unverifiable culture must not be written as if it had been checked");
		_designerClient.DidNotReceive().SaveSchema(Arg.Any<EntityDesignSchemaDto>(), Arg.Any<RemoteCommandOptions>());
	}

	[Test]
	[Description("A column batch reads SysCulture once for all operations, and a remove-only or scalar-property-only operation adds no culture to check (ENG-90576 story 3, AC-1).")]
	public void ModifyColumns_ShouldReadCulturesOnce_WhenSeveralOperationsWriteCaptions() {
		// Arrange
		EntitySchemaColumnDto statusColumn = CreateTextColumn("UsrVehicleStatus", NameColumnUId);
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId), statusColumn]);
		SetupLoadedSchema();
		ModifyEntitySchemaColumnOptions[] operations = [
			new() {
				Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "modify", ColumnName = "UsrVehicleStatus",
				TitleLocalizations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
					["en-US"] = "Vehicle Status", ["de-DE"] = "Fahrzeugstatus"
				}
			},
			new() {
				Package = "UsrPkg", SchemaName = "UsrVehicle", Action = "add", ColumnName = "UsrPlate", Type = "Text",
				Title = "Plate"
			}
		];

		// Act
		_manager.ModifyColumns(operations);

		// Assert
		_savedSchema.Should().NotBeNull(because: "every culture of the batch is an active SysCulture row");
		_cultureCatalog.Received(1).GetCultures();
	}

	private void SetupLoadedSchema() {
		Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto> MakeResponse() =>
			new() { Success = true, Schema = _savedSchema ?? _loadedSchema };
		// The merged runtime view MIRRORS the loaded design layer, which is what a real environment returns: the
		// compiled schema contains at least this package's own columns. Leaving the reader unstubbed instead made
		// every add exit the cross-package guard through its unknown-runtime branch, so the guard was inert in this
		// whole fixture — including in the regression test for remove-then-re-add, which is exactly the workflow
		// the guard can break. Evaluated lazily so it reflects the PRE-batch state each test arranges.
		_runtimeEntitySchemaReader.GetByName(Arg.Any<string>())
			.Returns(_ => CreateRuntimeSchemaMirroring(_loadedSchema));
		_designerClient.TryGetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(),
				Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(_ => MakeResponse());
		_designerClient.GetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(),
				Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(_ => MakeResponse());
	}

	[TestCase("add", "UsrOrder")]
	[TestCase("modify", "UsrOwner")]
	[Description("Adding or changing a lookup column names the package that holds the missing reference schema.")]
	public void ModifyColumn_ShouldNameMissingDependency_WhenReferenceSchemaIsInAnotherPackage(string action,
		string columnName) {
		// Arrange
		SetupSchemaWithLookupColumn();
		_dependencyResolver.Resolve("Order", PackageUId, "UsrPkg")
			.Returns(new EntitySchemaDependencyResolution(["CrtOrder"], 0, true, true));

		// Act
		Action act = () => _manager.ModifyColumn(CreateLookupOptions(action, columnName));

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(because: "the reference schema is not available to the package")
			.WithMessage($"Reference schema 'Order' was not found for lookup column '{columnName}'.*package 'CrtOrder'*"
				+ "add-package-dependency --package-name UsrPkg --dependencies CrtOrder",
				because: "the error must name the missing dependency and the command that adds it");
		_savedSchema.Should().BeNull(because: "the refusal must precede SaveSchema");
	}

	[TestCase("add", "UsrOrder")]
	[TestCase("modify", "UsrOwner")]
	[Description("Adding or changing a lookup column keeps the bare message when no package holds the reference schema.")]
	public void ModifyColumn_ShouldKeepBareMessage_WhenReferenceSchemaDoesNotExist(string action, string columnName) {
		// Arrange
		SetupSchemaWithLookupColumn();

		// Act
		Action act = () => _manager.ModifyColumn(CreateLookupOptions(action, columnName));

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(because: "the reference schema does not exist")
			.WithMessage($"Reference schema 'Order' was not found for lookup column '{columnName}'.",
				because: "no dependency can supply a schema that no package holds");
	}

	[TestCase("add", "UsrOrder")]
	[TestCase("modify", "UsrOwner")]
	[Description("Adding or changing a lookup column ignores the spaces around the reference schema name.")]
	public void ModifyColumn_ShouldTrimReferenceSchemaName_WhenItHasSurroundingSpaces(string action, string columnName) {
		// Arrange
		SetupSchemaWithLookupColumn();
		ModifyEntitySchemaColumnOptions options = CreateLookupOptions(action, columnName);
		options.ReferenceSchemaName = " Order ";

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(because: "the reference schema does not exist")
			.WithMessage($"Reference schema 'Order' was not found for lookup column '{columnName}'.",
				because: "the error must show the name that clio searched for");
		_dependencyResolver.Received(1).Resolve("Order", PackageUId, "UsrPkg");
	}

	private void SetupSchemaWithLookupColumn() {
		_loadedSchema = CreateSchema(columns: [
			CreateGuidColumn("Id", IdColumnUId),
			new EntitySchemaColumnDto {
				UId = Guid.NewGuid(), Name = "UsrOwner", DataValueType = 10,
				ReferenceSchema = new EntityDesignSchemaDto { UId = Guid.NewGuid(), Name = "Contact" }
			}
		], primaryDisplayColumn: null);
		SetupLoadedSchema();
	}

	private static ModifyEntitySchemaColumnOptions CreateLookupOptions(string action, string columnName) => new() {
		Package = "UsrPkg", SchemaName = "UsrVehicle", Action = action, ColumnName = columnName,
		Type = "Lookup", Title = "Order", ReferenceSchemaName = "Order"
	};

	[Test]
	[Description("Names the ranked candidate packages and the exact add-package-dependency call in the authoritative error when the designer answers with markup, so the fix reaches an MCP agent through the error itself and not only through a log warning (issue #722).")]
	public void ModifyColumn_ShouldNameRankedCandidatePackagesInTheError_WhenSchemaIsUnavailable() {
		// Arrange
		SetupMarkupSchemaResponse();
		_dependencyResolver.Resolve("UsrVehicle", Arg.Any<Guid>(), "UsrPkg").Returns(
			new EntitySchemaDependencyResolution(["CrtLeadOppMgmtApp", "SalesEnterprise", "CrtOpportunity"], 2, true, true));
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle",
			Action = "add", ColumnName = "Name", Type = "Text", Title = "Vehicle name"
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		string message = act.Should().Throw<NonJsonServiceResponseException>(
				because: "the enriched diagnosis must keep the authoritative marker or the MCP boundary unwraps it back to the transport error")
			.Which.Message;
		message.Should().Contain("CrtLeadOppMgmtApp, SalesEnterprise, CrtOpportunity",
			because: "the caller must be told which packages it could actually depend on, in the ranked order");
		message.Should().Contain("add-package-dependency --package-name UsrPkg",
			because: "the message must carry the one-call fix with the target package already filled in");
		message.Should().Contain("does not choose for you",
			because: "more than one candidate can be valid, so the message must not read as an instruction to take the first");
		message.Should().NotContain("stale database table",
			because: "no check produces evidence for a stale table and the message must not assert one (issue #722)");
		message.Should().NotContain("previously deleted package",
			because: "a deleted package is a cause clio never observed here");
	}

	[Test]
	[Description("States that it has no evidence, instead of naming a cause, when no addable package contributes the schema (issue #722).")]
	public void ModifyColumn_ShouldClaimNoCause_WhenNoCandidatePackageWasFound() {
		// Arrange
		SetupMarkupSchemaResponse();
		_dependencyResolver.Resolve("UsrVehicle", Arg.Any<Guid>(), "UsrPkg")
			.Returns(EntitySchemaDependencyResolution.None);
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle",
			Action = "add", ColumnName = "Name", Type = "Text", Title = "Vehicle name"
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		string message = act.Should().Throw<NonJsonServiceResponseException>(
				because: "the failure must still surface as the classified authoritative type")
			.Which.Message;
		message.Should().Contain("NO evidence about the cause",
			because: "with nothing found, saying so is the honest answer and the only one that does not misdirect the caller");
		message.Should().NotContain("usual cause",
			because: "the missing-dependency diagnosis must be asserted only when candidates were actually computed");
	}

	[Test]
	[Description("Asks the resolver for candidates on a read path, so a read can name the fix; the lookup itself never changes the package on any path (issue #722). Passes the package identity the request was already scoped to, so the resolver does not re-resolve it by name (issue #1461).")]
	public void GetSchemaProperties_ShouldRequestCandidates_WhenSchemaIsUnavailable() {
		// Arrange
		SetupMarkupSchemaResponse();
		_dependencyResolver.Resolve("UsrVehicle", Arg.Any<Guid>(), "UsrPkg").Returns(
			new EntitySchemaDependencyResolution(["CrtLeadOppMgmtApp"], 1, true, true));

		// Act
		Action act = () => _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle"
		});

		// Assert
		act.Should().Throw<NonJsonServiceResponseException>()
			.Which.Message.Should().Contain("CrtLeadOppMgmtApp",
				because: "the read path carried no candidate information at all before, which is what made it unactionable");
		_dependencyResolver.Received(1).Resolve("UsrVehicle", PackageUId, "UsrPkg");
	}

	[Test]
	[Description("Never reaches the dependency resolver at all on a WRITE path when the session expired, so an authentication failure can neither be reported as a package problem nor rewrite a package's dependency list (issue #722).")]
	public void ModifyColumn_ShouldNotReachTheDependencyResolver_WhenTheSessionExpired() {
		// Arrange — the shape production actually produces: the designer client classifies the sign-in body and
		// throws from TryGetSchemaDesignItem itself, before LoadSchema can decide the schema is "unavailable".
		_designerClient.TryGetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(),
				Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns<Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto>>(_ =>
				throw new SessionExpiredServiceResponseException(
					"GetSchemaDesignItem was answered with the Creatio sign-in response instead of JSON. " +
					"Verify the environment credentials."));
		_dependencyResolver.Resolve("UsrVehicle", Arg.Any<Guid>(), "UsrPkg").Returns(
			new EntitySchemaDependencyResolution(["CrtLeadOppMgmtApp"], 1, true, true));
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle",
			Action = "add", ColumnName = "Name", Type = "Text", Title = "Vehicle name"
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		string message = act.Should().Throw<SessionExpiredServiceResponseException>(
				because: "an authentication failure must reach the caller as itself, not wrapped in a package diagnosis")
			.Which.Message;
		message.Should().NotContain("CrtLeadOppMgmtApp",
			because: "a sign-in response says nothing about packages, so naming one would be a claim without evidence");
		// The resolver is the only thing that can add a dependency, so proving it was never called is what
		// proves an expired session cannot rewrite a package's dependency list.
		_dependencyResolver.DidNotReceive().Resolve(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>());
	}

	[Test]
	[Description("Keeps the enriched, candidate-naming diagnosis when the designer answers with a well-formed envelope whose schema is null, instead of falling back to the bare 'returned no schema' text (issue #722).")]
	public void GetSchemaProperties_ShouldNameCandidates_WhenResponseIsWellFormedButSchemaIsNull() {
		// Arrange — both the probe and the re-issue answer Success=true with a null schema, so the failure
		// never passes through the non-JSON catch and has to be enriched on its own branch.
		_designerClient.TryGetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(),
				Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(_ => new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto> {
				Success = true, Schema = null
			});
		_designerClient.GetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(),
				Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(_ => new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto> {
				Success = true, Schema = null
			});
		_dependencyResolver.Resolve("UsrVehicle", Arg.Any<Guid>(), "UsrPkg").Returns(
			new EntitySchemaDependencyResolution(["CrtLeadOppMgmtApp"], 1, true, true));

		// Act
		Action act = () => _manager.GetSchemaProperties(new GetEntitySchemaPropertiesOptions {
			Package = "UsrPkg",
			SchemaName = "UsrVehicle"
		});

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(
				because: "a null schema in a well-formed envelope is still a failed load and must surface as one")
			.Which.Message.Should().Contain("CrtLeadOppMgmtApp",
				because: "the candidate lookup has already run on this branch, so discarding it would waste it and leave the caller with nothing to act on");
	}

	[Test]
	[Description("Reports a successful save instead of a missing dependency when the post-save verification reload cannot read the schema back, because the write and the publish have already succeeded on that path (issue #722).")]
	public void ModifyColumn_ShouldReportASuccessfulSave_WhenOnlyThePostSaveReloadFails() {
		// Arrange - the initial load succeeds so the mutation is applied and saved; only the verification
		// reload that follows SaveSchema/SaveSchemaDbStructure/publish answers "unavailable".
		_loadedSchema = CreateSchema(columns: [CreateGuidColumn("Id", IdColumnUId)], primaryDisplayColumn: null);
		SetupLoadedSchema();
		int tryGetCallCount = 0;
		_designerClient.TryGetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(),
				Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(_ => {
				tryGetCallCount++;
				return tryGetCallCount == 1
					? new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto> {
						Success = true, Schema = _loadedSchema
					}
					: new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto> {
						Success = true, Schema = null
					};
			});
		_designerClient.GetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(),
				Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(_ => new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto> {
				Success = true, Schema = null
			});
		_dependencyResolver.Resolve("UsrVehicle", Arg.Any<Guid>(), "UsrPkg")
			.Returns(new EntitySchemaDependencyResolution(["CrtLeadOppMgmtApp"], 1, true, true));
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle",
			Action = "add", ColumnName = "Name", Type = "Text", Title = "Vehicle name"
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		string message = act.Should().Throw<EntitySchemaDesignerException>(
				because: "the caller still needs to know the read-back did not confirm, even though the write persisted")
			.Which.Message;
		message.Should().Contain("saved and published successfully",
			because: "reporting a succeeded write as a total failure makes an agent repeat a mutation it already applied");
		message.Should().NotContain("add-package-dependency",
			because: "the save into this very package has just succeeded, so a missing dependency cannot be the cause");
		message.Should().NotContain("CrtLeadOppMgmtApp",
			because: "naming candidates here would offer a fix for a problem the caller does not have");
		// The lookup must not run at all on this path: it costs remote reads to build a diagnosis that is
		// known to be wrong before it is computed.
		_dependencyResolver.DidNotReceive().Resolve(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>());
	}

	[Test]
	[Description("Reports that the candidate lookup itself failed, instead of reporting an empty result as the finding 'no package contributes this schema' (issue #722).")]
	public void ModifyColumn_ShouldReportTheFailedLookup_WhenTheCandidateSearchCouldNotComplete() {
		// Arrange
		SetupMarkupSchemaResponse();
		_dependencyResolver.Resolve("UsrVehicle", Arg.Any<Guid>(), "UsrPkg")
			.Returns(EntitySchemaDependencyResolution.LookupFailed("SelectQuery unreachable"));
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle",
			Action = "add", ColumnName = "Name", Type = "Text", Title = "Vehicle name"
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		string message = act.Should().Throw<NonJsonServiceResponseException>(
				because: "the failure must still surface as the classified authoritative type")
			.Which.Message;
		message.Should().Contain("could not complete the lookup",
			because: "a search that never ran must not be reported as a search that found nothing");
		message.Should().Contain("SelectQuery unreachable",
			because: "the underlying reason has to reach the caller, since the log warning never reaches an MCP client");
		message.Should().NotContain("found no other package",
			because: "that sentence is a finding of fact clio never established here");
	}

	[Test]
	[Description("Carries the 'this list is not filtered' caveat into the authoritative error when the target package's declared dependencies could not be read, because an MCP client only ever sees that text (issue #722).")]
	public void ModifyColumn_ShouldCarryTheUnfilteredCaveatIntoTheError_WhenTheDependencyReadFailed() {
		// Arrange
		SetupMarkupSchemaResponse();
		_dependencyResolver.Resolve("UsrVehicle", Arg.Any<Guid>(), "UsrPkg").Returns(
			new EntitySchemaDependencyResolution(["CrtLeadOppMgmtApp", "SalesEnterprise"], 1, true, false));
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle",
			Action = "add", ColumnName = "Name", Type = "Text", Title = "Vehicle name"
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		string message = act.Should().Throw<NonJsonServiceResponseException>(
				because: "the failure must still surface as the classified authoritative type")
			.Which.Message;
		message.Should().Contain("NOT filtered",
			because: "the filter was a no-op, so the caller must be told the list may include declared dependencies");
		message.Should().NotContain("are not already dependencies of 'UsrPkg'",
			because: "asserting the list is filtered when the read failed states the opposite of what happened");
	}

	[Test]
	[Description("Drops the 'more than one of these can be a valid dependency' sentence when exactly one candidate is reported, because it contradicts the single-item list the caller is reading (issue #722).")]
	public void ModifyColumn_ShouldNotClaimAmbiguity_WhenExactlyOneCandidateIsReported() {
		// Arrange
		SetupMarkupSchemaResponse();
		_dependencyResolver.Resolve("UsrVehicle", Arg.Any<Guid>(), "UsrPkg").Returns(
			new EntitySchemaDependencyResolution(["CrtLeadOppMgmtApp"], 1, true, true));
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle",
			Action = "add", ColumnName = "Name", Type = "Text", Title = "Vehicle name"
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		string message = act.Should().Throw<NonJsonServiceResponseException>(
				because: "the failure must still surface as the classified authoritative type")
			.Which.Message;
		message.Should().NotContain("more than one of these can be a valid dependency",
			because: "with one item in the list that sentence describes something the caller cannot see");
		message.Should().Contain("clio does not add it for you",
			because: "the caller must still be told clio will not perform the change itself");
	}

	[Test]
	[Description("Reports the first eight ranked candidates and an accurate overflow count when more contribute the schema, which is the expected shape for the standard schemas issue #722 is about (Lead has 21).")]
	public void ModifyColumn_ShouldCapAndCountTheCandidateList_WhenMoreThanEightContributeTheSchema() {
		// Arrange
		string[] candidates = [
			"AppOne", "AppTwo", "AppThree", "PkgAlpha", "PkgBravo", "PkgCharlie", "PkgDelta", "PkgEcho",
			"PkgFoxtrot", "PkgGolf", "PkgHotel"
		];
		SetupMarkupSchemaResponse();
		_dependencyResolver.Resolve("UsrVehicle", Arg.Any<Guid>(), "UsrPkg")
			.Returns(new EntitySchemaDependencyResolution(candidates, 3, true, true));
		var options = new ModifyEntitySchemaColumnOptions {
			Package = "UsrPkg", SchemaName = "UsrVehicle",
			Action = "add", ColumnName = "Name", Type = "Text", Title = "Vehicle name"
		};

		// Act
		Action act = () => _manager.ModifyColumn(options);

		// Assert
		string message = act.Should().Throw<NonJsonServiceResponseException>(
				because: "the failure must still surface as the classified authoritative type")
			.Which.Message;
		message.Should().Contain(
			"AppOne, AppTwo, AppThree, PkgAlpha, PkgBravo, PkgCharlie, PkgDelta, PkgEcho",
			because: "exactly the first eight candidates must be named, in ranked order");
		message.Should().NotContain("PkgFoxtrot",
			because: "the ninth candidate is past the reporting cap and must be replaced by the overflow count");
		message.Should().Contain("(+3 more, see find-entity-schema --schema-name UsrVehicle)",
			because: "the caller needs an accurate count and a way to see the rest");
		message.Should().Contain("installed applications first",
			because: "the ranking prefix must survive the truncation");
		message.Should().Contain("add-package-dependency --package-name UsrPkg",
			because: "the one-call fix must survive the truncation too");
	}

	/// <summary>
	/// Makes the designer report the schema as unavailable and then fail the enriched re-issue the way the
	/// real client does for a markup body - as the classified non-JSON type.
	/// </summary>
	private void SetupMarkupSchemaResponse() {
		_designerClient.TryGetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(),
				Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(_ => new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto> {
				Success = false, Schema = null
			});
		_designerClient.GetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(),
				Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns<Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto>>(_ =>
				throw new NonJsonServiceResponseException(
					"GetSchemaDesignItem answered with an HTML/XML page instead of JSON "
					+ "(URL: http://local/ServiceModel/EntitySchemaDesignerService.svc/GetSchemaDesignItem)."));
	}

	// Simulates a schema that is not accessible in the target package: TryGetSchemaDesignItem returns a
	// response with a null Schema (the same signal LoadSchema treats as "unavailable"), and the direct
	// GetSchemaDesignItem re-issue throws the enriched diagnostic — mirroring the production HTML-page path.
	private void SetupUnavailableSchema() {
		_designerClient.TryGetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(),
				Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns(_ => new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto> {
				Success = false, Schema = null
			});
		_designerClient.GetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(),
				Arg.Any<Clio.Command.RemoteCommandOptions>())
			.Returns<Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto>>(_ =>
				throw new EntitySchemaDesignerException("Schema 'UsrVehicle' is not available in package 'UsrPkg'."));
	}

	private static EntityDesignSchemaDto CreateSchema(IEnumerable<EntitySchemaColumnDto> columns,
		IEnumerable<EntitySchemaColumnDto> inheritedColumns = null, EntitySchemaColumnDto primaryColumn = null,
		EntitySchemaColumnDto primaryDisplayColumn = null) {
		List<EntitySchemaColumnDto> ownColumns = columns.ToList();
		EntitySchemaColumnDto resolvedPrimaryColumn = primaryColumn ?? ownColumns.FirstOrDefault(column => column.Name == "Id");
		EntitySchemaColumnDto resolvedPrimaryDisplayColumn = primaryDisplayColumn ?? ownColumns.FirstOrDefault(column => column.Name == "Name");
		return new EntityDesignSchemaDto {
			UId = Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee"),
			Name = "UsrVehicle",
			Package = new Clio.Command.EntitySchemaDesigner.WorkspacePackageDto {
				UId = PackageUId,
				Name = "UsrPkg"
			},
			Caption = [new Clio.Command.EntitySchemaDesigner.LocalizableStringDto {
				CultureName = "en-US",
				Value = "Vehicle"
			}],
			Columns = ownColumns,
			InheritedColumns = inheritedColumns?.ToList() ?? [],
			Indexes = [],
			PrimaryColumn = resolvedPrimaryColumn,
			PrimaryDisplayColumn = resolvedPrimaryDisplayColumn
		};
	}

	private static EntitySchemaColumnDto CreateGuidColumn(string name, Guid uId) {
		return new EntitySchemaColumnDto {
			UId = uId,
			Name = name,
			DataValueType = 0,
			Caption = [new Clio.Command.EntitySchemaDesigner.LocalizableStringDto {
				CultureName = "en-US",
				Value = name
			}]
		};
	}

	private static EntitySchemaColumnDto CreateColorColumn(string name, Guid uId) {
		EntitySchemaColumnDto column = CreateTextColumn(name, uId);
		column.DataValueType = 18;
		return column;
	}

	private static EntitySchemaColumnDto CreateTextColumn(string name, Guid uId) {
		return new EntitySchemaColumnDto {
			UId = uId,
			Name = name,
			DataValueType = 1,
			Caption = [new Clio.Command.EntitySchemaDesigner.LocalizableStringDto {
				CultureName = "en-US",
				Value = name
			}]
		};
	}

	private static EntitySchemaColumnDto CreateLookupColumn(string name, Guid uId, string referenceSchemaName) {
		return new EntitySchemaColumnDto {
			UId = uId,
			Name = name,
			DataValueType = 10,
			Caption = [new Clio.Command.EntitySchemaDesigner.LocalizableStringDto {
				CultureName = "en-US",
				Value = name
			}],
			ReferenceSchema = new EntityDesignSchemaDto {
				UId = Guid.NewGuid(),
				Name = referenceSchemaName,
				Caption = [new Clio.Command.EntitySchemaDesigner.LocalizableStringDto {
					CultureName = "en-US",
					Value = referenceSchemaName
				}]
			}
		};
	}

	private sealed class CultureScope : IDisposable {
		private readonly CultureInfo _originalCurrentCulture;
		private readonly CultureInfo _originalCurrentUiCulture;

		public CultureScope(string cultureName) {
			_originalCurrentCulture = CultureInfo.CurrentCulture;
			_originalCurrentUiCulture = CultureInfo.CurrentUICulture;
			CultureInfo culture = CultureInfo.GetCultureInfo(cultureName);
			CultureInfo.CurrentCulture = culture;
			CultureInfo.CurrentUICulture = culture;
		}

		public void Dispose() {
			CultureInfo.CurrentCulture = _originalCurrentCulture;
			CultureInfo.CurrentUICulture = _originalCurrentUiCulture;
		}
	}
}
