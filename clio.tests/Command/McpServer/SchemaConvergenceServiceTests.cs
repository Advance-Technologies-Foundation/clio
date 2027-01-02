using System;
using System.Collections.Generic;
using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Property("Module", "McpServer")]
public sealed class SchemaConvergenceServiceTests {

	private const string TargetPackage = "UsrPkg";
	private const string SchemaName = "UsrTodoStatus";

	[TestCase(true, false, SchemaConvergenceOutcome.Collision)]
	[TestCase(false, true, SchemaConvergenceOutcome.Collision)]
	[TestCase(true, true, SchemaConvergenceOutcome.AlreadySatisfied)]
	[TestCase(false, false, SchemaConvergenceOutcome.AlreadySatisfied)]
	[Category("Unit")]
	[Description("Checks the requested DB-view kind before allowing sync to reconcile an existing schema.")]
	public void Classify_ShouldCheckDbViewKind_WhenExplicitlyRequested(bool requested, bool existing,
		SchemaConvergenceOutcome expected) {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", "BaseLookup")]);
		FakeProperties(resolver, Properties() with { DbView = existing });
		IServiceCollection services = new ServiceCollection();
		services.AddSingleton(resolver);
		services.AddTransient<ISchemaConvergenceService, SchemaConvergenceService>();
		using ServiceProvider provider = services.BuildServiceProvider();
		ISchemaConvergenceService service = provider.GetRequiredService<ISchemaConvergenceService>();
		// Act
		SchemaConvergencePlan plan = service.Classify(LookupTarget() with { IsDBView = requested });
		// Assert
		plan.Outcome.Should().Be(expected, because: "sync must not silently ignore or change an existing storage kind");
	}

	[TestCase("Trade request", "Used Car Trade Bids", SchemaConvergenceOutcome.Collision)]
	[TestCase(" Used Car Trade Bids ", "Used Car Trade Bids", SchemaConvergenceOutcome.AlreadySatisfied)]
	[TestCase("Used Car Trade Bids", "Used Car Trade Bids", SchemaConvergenceOutcome.AlreadySatisfied)]
	[Category("Unit")]
	[Description("APD-21115: a create of an existing schema with no columns and another en-US title is refused before any change instead of reporting already-satisfied and dropping the title; the same title stays a successful replay.")]
	public void Classify_ShouldRefuseTitleChange_WhenCreatingAnExistingSchema(string requested, string stored,
		SchemaConvergenceOutcome expected) {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", "BaseEntity")]);
		FakeProperties(resolver, Properties() with {
			TitleLocalizations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["en-US"] = stored }
		});
		ISchemaConvergenceService service = new SchemaConvergenceService(resolver);
		// Act
		SchemaConvergencePlan plan = service.Classify(EntityTarget() with {
			RequestedTitleLocalizations = new Dictionary<string, string> { ["en-US"] = requested }
		});
		// Assert
		plan.Outcome.Should().Be(expected, because: "a create never renames an existing schema, so a new title must not pass silently");
		if (expected == SchemaConvergenceOutcome.Collision) {
			plan.Error.Should().Contain("set-entity-schema-properties", because: "the refusal names the tool that renames")
				.And.Contain("changed nothing", because: "the caller must know the operation wrote nothing");
		}
	}

	[Test]
	[Category("Unit")]
	[Description("APD-21115: only en-US is compared, so a non-English title the site may have copied from the parent schema, or a culture the schema stores no title for, is not taken for a rename.")]
	public void Classify_ShouldNotRefuse_WhenOnlyANonEnglishTitleDiffers() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", "BaseEntity")]);
		FakeProperties(resolver, Properties() with {
			TitleLocalizations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
				["en-US"] = "Bids", ["uk-UA"] = "Базовий об'єкт"
			}
		});
		ISchemaConvergenceService service = new SchemaConvergenceService(resolver);
		// Act
		SchemaConvergencePlan plan = service.Classify(EntityTarget() with {
			RequestedTitleLocalizations = new Dictionary<string, string> { ["en-US"] = "Bids", ["uk-UA"] = "Ставки", ["de-DE"] = "Gebote" }
		});
		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.AlreadySatisfied,
			because: "a non-English title can be the parent's copy, so it proves nothing about a rename");
	}

	[Test]
	[Category("Unit")]
	[Description("APD-21115: when the read made only for the title check fails, the create still converges as before instead of failing.")]
	public void Classify_ShouldSkipTitleCheck_WhenThePackageReadFails() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", "BaseEntity")]);
		GetEntitySchemaPropertiesCommand properties = FakeProperties(resolver, Properties());
		properties.GetSchemaProperties(Arg.Is<GetEntitySchemaPropertiesOptions>(options => options.Package == TargetPackage))
			.Returns(_ => throw new InvalidOperationException("read failed"));
		ISchemaConvergenceService service = new SchemaConvergenceService(resolver);
		// Act
		SchemaConvergencePlan plan = service.Classify(EntityTarget() with {
			RequestedTitleLocalizations = new Dictionary<string, string> { ["en-US"] = "Trade request" }
		});
		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.AlreadySatisfied,
			because: "the title check must not turn a replay that used to succeed into a failure");
		plan.Warning.Should().Contain("read failed").And.Contain("set-entity-schema-properties",
			because: "the caller must learn that the title was not compared and how to rename the schema");
	}

	[Test]
	[Category("Unit")]
	[Description("APD-21115: a transient network fault on the title read propagates, so sync-schemas retries the classify instead of dropping the title check.")]
	public void Classify_ShouldRethrow_WhenTheTitleReadFailsTransiently() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", "BaseEntity")]);
		GetEntitySchemaPropertiesCommand properties = FakeProperties(resolver, Properties());
		properties.GetSchemaProperties(Arg.Is<GetEntitySchemaPropertiesOptions>(options => options.Package == TargetPackage))
			.Returns(_ => throw new TimeoutException("timed out"));
		ISchemaConvergenceService service = new SchemaConvergenceService(resolver);
		// Act
		Action act = () => service.Classify(EntityTarget() with {
			RequestedTitleLocalizations = new Dictionary<string, string> { ["en-US"] = "Trade request" }
		});
		// Assert
		act.Should().Throw<TimeoutException>(
			because: "the retry of the whole classify can still read the title and catch the rename");
	}

	[Test]
	[Category("Unit")]
	[Description("APD-21115: a failed read is not reduced to a title warning when the request also names is-db-view, because the storage kind must not go unchecked.")]
	public void Classify_ShouldRethrow_WhenTheReadFailsAndDbViewIsRequestedWithATitle() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", "BaseEntity")]);
		GetEntitySchemaPropertiesCommand properties = FakeProperties(resolver, Properties());
		properties.GetSchemaProperties(Arg.Is<GetEntitySchemaPropertiesOptions>(options => options.Package == TargetPackage))
			.Returns(_ => throw new InvalidOperationException("read failed"));
		ISchemaConvergenceService service = new SchemaConvergenceService(resolver);
		// Act
		Action act = () => service.Classify(EntityTarget() with {
			IsDBView = true,
			RequestedTitleLocalizations = new Dictionary<string, string> { ["en-US"] = "Trade request" }
		});
		// Assert
		act.Should().Throw<InvalidOperationException>(
			because: "a plan with only a title warning would hide that the storage kind was never compared")
			.WithMessage("read failed", because: "the caller needs the cause of the failed read");
	}

	[Test]
	[Category("Unit")]
	[Description("APD-21115: a replacement (extend-parent) may carry a title the site copied from its parent, so its title is not compared.")]
	public void Classify_ShouldNotCompareTitle_ForReplacement() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", SchemaName)]);
		GetEntitySchemaPropertiesCommand properties = FakeProperties(resolver, Properties() with {
			TitleLocalizations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["en-US"] = "Parent title" }
		});
		ISchemaConvergenceService service = new SchemaConvergenceService(resolver);
		// Act
		SchemaConvergencePlan plan = service.Classify(ReplacementEntityTarget() with {
			RequestedTitleLocalizations = new Dictionary<string, string> { ["en-US"] = "My title" }
		});
		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.AlreadySatisfied,
			because: "a replacement's stored title may be the parent's, so comparing it would refuse correct calls");
	}

	[TestCase(null)]
	[TestCase("BaseEntity")]
	[Category("Unit")]
	[Description("Refuses to reconcile a replacement request onto an ordinary schema already in the target package.")]
	public void Classify_ShouldReturnCollision_WhenReplacementTargetIsAnOrdinarySchema(string? parentName) {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", parentName)]);
		GetEntitySchemaPropertiesCommand properties = FakeProperties(resolver, Properties());
		IServiceCollection services = new ServiceCollection();
		services.AddSingleton(resolver);
		services.AddTransient<ISchemaConvergenceService, SchemaConvergenceService>();
		using ServiceProvider provider = services.BuildServiceProvider();
		ISchemaConvergenceService service = provider.GetRequiredService<ISchemaConvergenceService>();
		// Act
		SchemaConvergencePlan plan = service.Classify(ReplacementEntityTarget(RequestedColumn("UsrExtra", "Text")));
		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.Collision, because: "an ordinary target row cannot stand in for a replacement");
		plan.ColumnsToAdd.Should().BeEmpty(because: "the original schema must not receive replacement columns");
		properties.ReceivedCalls().Should().BeEmpty(because: "collision detection must precede reconciliation reads");
	}

	[Test]
	[Category("Unit")]
	[Description("Classifies an absent schema as Create with an empty column delta and no error.")]
	public void Classify_ShouldReturnCreateOutcome_WhenSchemaIsAbsent() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FindEntitySchemaCommand find = FakeFind(resolver, []);
		GetEntitySchemaPropertiesCommand properties = FakeProperties(resolver, Properties());
		SchemaConvergenceService service = new(resolver);
		SchemaConvergenceTarget target = LookupTarget(RequestedColumn("UsrExtra", "Text"));

		// Act
		SchemaConvergencePlan plan = service.Classify(target);

		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.Create,
			because: "an absent schema must be created");
		plan.ColumnsToAdd.Should().BeEmpty(
			because: "the create command applies the requested columns inline, so no add delta is planned");
		plan.ColumnsToModify.Should().BeEmpty(
			because: "an absent schema has no columns to modify");
		plan.Error.Should().BeNull(
			because: "a create outcome is not an error");
		properties.DidNotReceive().GetSchemaProperties(Arg.Any<GetEntitySchemaPropertiesOptions>());
	}

	[Test]
	[Category("Unit")]
	[Description("Classifies a same-package schema missing a requested column as Reconcile carrying only the missing column in ColumnsToAdd.")]
	public void Classify_ShouldReturnReconcileWithColumnsToAdd_WhenSchemaExistsInTargetPackageWithSubset() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", "BaseLookup")]);
		FakeProperties(resolver, Properties(Column("UsrExisting", "Text")));
		SchemaConvergenceService service = new(resolver);
		SchemaConvergenceTarget target = LookupTarget(RequestedColumn("UsrExtra", "Text"));

		// Act
		SchemaConvergencePlan plan = service.Classify(target);

		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.Reconcile,
			because: "an existing same-package schema missing a requested column must be reconciled");
		plan.ColumnsToAdd.Should().ContainSingle(column => column.ResolveName() == "UsrExtra",
			because: "only the single missing column belongs to the add delta");
		plan.ColumnsToModify.Should().BeEmpty(
			because: "no requested column differs in shape");
	}

	[Test]
	[Category("Unit")]
	[Description("Classifies a same-package schema that already has every requested column as AlreadySatisfied with no delta.")]
	public void Classify_ShouldReturnAlreadySatisfied_WhenSchemaExistsInTargetPackageWithAllColumns() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", "BaseLookup")]);
		FakeProperties(resolver, Properties(Column("UsrExtra", "Text")));
		SchemaConvergenceService service = new(resolver);
		SchemaConvergenceTarget target = LookupTarget(RequestedColumn("UsrExtra", "Text"));

		// Act
		SchemaConvergencePlan plan = service.Classify(target);

		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.AlreadySatisfied,
			because: "a schema that already contains every requested column requires no mutation");
		plan.ColumnsToAdd.Should().BeEmpty(
			because: "nothing is missing");
		plan.ColumnsToModify.Should().BeEmpty(
			because: "nothing differs");
	}

	[Test]
	[Category("Unit")]
	[Description("Classifies a same-named schema in a DIFFERENT package as a Collision carrying the owning package and a user-friendly error.")]
	public void Classify_ShouldReturnCollision_WhenSchemaExistsInDifferentPackage() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, "OtherPackage", "Customer", "BaseLookup")]);
		FakeProperties(resolver, Properties());
		SchemaConvergenceService service = new(resolver);
		SchemaConvergenceTarget target = LookupTarget(RequestedColumn("UsrExtra", "Text"));

		// Act
		SchemaConvergencePlan plan = service.Classify(target);

		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.Collision,
			because: "a same-named schema in a different package is a durable cross-package collision");
		plan.CollisionPackageName.Should().Be("OtherPackage",
			because: "the owning package must be machine-readable");
		plan.Error.Should().StartWith("Error:",
			because: "the collision message must be a user-friendly Error: {message} string");
	}

	[Test]
	[Category("Unit")]
	[Description("Classifies a same-package schema whose parent is incompatible with the requested lookup as a Collision, not a reconcile.")]
	public void Classify_ShouldReturnCollision_WhenSameNameSchemaInTargetPackageHasIncompatibleParent() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", "BaseEntity")]);
		FakeProperties(resolver, Properties());
		SchemaConvergenceService service = new(resolver);
		SchemaConvergenceTarget target = LookupTarget(RequestedColumn("UsrExtra", "Text"));

		// Act
		SchemaConvergencePlan plan = service.Classify(target);

		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.Collision,
			because: "a same-name, wrong-kind schema in the target package must fail explicitly, not be reconciled into a lookup");
		plan.Error.Should().Contain("BaseEntity",
			because: "the error must name the incompatible existing parent so the caller understands the kind mismatch");
		plan.ColumnsToAdd.Should().BeEmpty(
			because: "no lookup columns may be planned against a wrong-kind schema");
	}

	[TestCase(true)]
	[TestCase(false)]
	[Category("Unit")]
	[Description("A create that names an existing column with another type is a collision that changes nothing: every such column is named with both types, and the missing column is not added either.")]
	public void Classify_ShouldReturnCollisionWithoutDelta_WhenExistingColumnsHaveAnotherType(bool isLookup) {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", isLookup ? "BaseLookup" : "BaseEntity")]);
		FakeProperties(resolver, Properties(Column("UsrCode", "Integer"), Column("UsrNote", "MaxSizeText"), Column("UsrSame", "Boolean")));
		SchemaConvergenceService service = new(resolver);
		SchemaConvergenceTarget target = LookupTarget(RequestedColumn("UsrCode", "Text"), RequestedColumn("UsrNote", "text50"),
			RequestedColumn("UsrSame", "boolean"), RequestedColumn("UsrNew", "Text")) with {
			IsLookup = isLookup, RequestedParentSchemaName = isLookup ? "BaseLookup" : "BaseEntity"
		};

		// Act
		SchemaConvergencePlan plan = service.Classify(target);

		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.Collision,
			because: "a create must not change the type of an existing column");
		plan.ColumnsToModify.Should().BeEmpty(because: "a type change needs an explicit modify");
		plan.ColumnsToAdd.Should().BeEmpty(because: "a refused create changes nothing, the missing column included");
		plan.CollisionPackageName.Should().BeNull(because: "the package of the schema is the requested one; only columns collide");
		plan.Error.Should().Contain("'UsrCode' exists as 'Integer' but was requested as 'Text'",
			because: "the caller needs the type now and the one asked for");
		plan.Error.Should().Contain("'UsrNote' exists as 'MaxSizeText' but was requested as 'text50'",
			because: "every colliding column is named, not only the first");
		plan.Error.Should().NotContain("UsrSame", because: "a column of the same type does not collide");
		plan.Error.Should().Contain("'modify'", because: "the caller has to learn how to change a type on purpose");
	}

	[TestCase("text50", "ShortText")]
	[TestCase("phoneNumber", "PhoneNumber")]
	[TestCase("phoneNumber", "42")]
	[TestCase("Money", "Currency2")]
	[TestCase("date", "Date")]
	[TestCase("TIME", "Time")]
	[TestCase("Float", "5")]
	[Category("Unit")]
	[Description("A create that names the type of an existing column in other words is satisfied, so a repeated create never collides with its own columns.")]
	public void Classify_ShouldReturnAlreadySatisfied_WhenTypeIsTheSameInOtherWords(string requested, string readBack) {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", "BaseLookup")]);
		FakeProperties(resolver, Properties(Column("UsrExtra", readBack)));
		SchemaConvergenceService service = new(resolver);

		// Act
		SchemaConvergencePlan plan = service.Classify(LookupTarget(RequestedColumn("UsrExtra", requested)));

		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.AlreadySatisfied,
			because: $"'{requested}' and '{readBack}' name the same type");
	}

	[TestCase(" UsrDocument ", "File", "File", SchemaConvergenceOutcome.AlreadySatisfied)]
	[TestCase("UsrDocument", "File", "File", SchemaConvergenceOutcome.AlreadySatisfied)]
	[TestCase("UsrDocument", "File", "Binary", SchemaConvergenceOutcome.Collision)]
	[TestCase("UsrDocument", "Binary", "Binary", SchemaConvergenceOutcome.AlreadySatisfied)]
	[TestCase("UsrDocument", "Binary", "File", SchemaConvergenceOutcome.Collision)]
	[TestCase("UsrDocument", "Text", "File", SchemaConvergenceOutcome.Collision)]
	[Category("Unit")]
	[Description("The merged read reports File and Binary alike as Binary, so the type of such a column comes from the package's own schema.")]
	public void Classify_ShouldCompareTheStoredType_WhenColumnIsFileOrBinary(string name, string requested, string stored,
		SchemaConvergenceOutcome expected) {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", "BaseLookup")]);
		FakeMergedAndPackageProperties(resolver, Properties(Column("UsrDocument", "Binary")),
			Properties(Column("UsrDocument", stored)));
		SchemaConvergenceService service = new(resolver);

		// Act
		SchemaConvergencePlan plan = service.Classify(LookupTarget(RequestedColumn(name, requested)));

		// Assert
		plan.Outcome.Should().Be(expected, because: $"the column is stored as {stored} and was requested as {requested}");
		if (expected == SchemaConvergenceOutcome.Collision) {
			plan.Error.Should().Contain($"'UsrDocument' exists as '{stored}' but was requested as '{requested}'",
				because: "the message must name the stored type, not the one the merged read shows");
		}
	}

	[TestCase("Text", SchemaConvergenceOutcome.AlreadySatisfied)]
	[TestCase("Integer", SchemaConvergenceOutcome.Collision)]
	[Category("Unit")]
	[Description("A column name with a stray space names the existing column: a create saves the trimmed name, so a repeated one must find it instead of adding a second column.")]
	public void Classify_ShouldFindTheColumn_WhenRequestedNameHasStraySpace(string requested, SchemaConvergenceOutcome expected) {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", "BaseLookup")]);
		FakeProperties(resolver, Properties(Column("UsrExtra", "Text")));
		SchemaConvergenceService service = new(resolver);

		// Act
		SchemaConvergencePlan plan = service.Classify(LookupTarget(RequestedColumn("UsrExtra ", requested)));

		// Assert
		plan.Outcome.Should().Be(expected, because: "the space is not part of the column's name");
		plan.ColumnsToAdd.Should().BeEmpty(because: "the column exists");
	}

	[Test]
	[Category("Unit")]
	[Description("The package's own schema is read under the package's real name, so a stray space in the request doesn't fail a repeated create.")]
	public void Classify_ShouldReadTheRealPackage_WhenRequestedPackageHasStraySpace() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", "BaseLookup")]);
		FakeMergedAndPackageProperties(resolver, Properties(Column("UsrDocument", "Binary")),
			Properties(Column("UsrDocument", "File")));
		SchemaConvergenceService service = new(resolver);

		// Act
		SchemaConvergencePlan plan = service.Classify(
			LookupTarget(RequestedColumn("UsrDocument", "Binary")) with { PackageName = TargetPackage + " " });

		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.Collision,
			because: "only the read of the real package shows that the column is a File");
	}

	[Test]
	[Category("Unit")]
	[Description("A File column the package's own schema does not show is left alone: clio can't tell its type, so it claims no collision and changes nothing.")]
	public void Classify_ShouldReturnAlreadySatisfied_WhenStoredTypeOfFileColumnIsUnknown() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", "BaseLookup")]);
		FakeMergedAndPackageProperties(resolver, Properties(Column("UsrDocument", "Binary")), Properties());
		SchemaConvergenceService service = new(resolver);

		// Act
		SchemaConvergencePlan plan = service.Classify(LookupTarget(RequestedColumn("UsrDocument", "File")));

		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.AlreadySatisfied,
			because: "the merged read can't tell File from Binary, so it is no proof of another type");
		plan.ColumnsToModify.Should().BeEmpty(because: "an unknown type must not be overwritten");
	}

	[TestCase("DateTime", "Date", false)]
	[TestCase("DateTime", "Time", false)]
	[TestCase("Date", "Time", false)]
	[TestCase("DateTime", "Date", true)]
	[Category("Unit")]
	[Description("A create that names Date or Time for a column of another date type collides and is not told to send a modify for it, because a modify refuses that change; another collision in the same request keeps its own advice.")]
	public void Classify_ShouldExplainTheKeptType_WhenDateOrTimeIsRequested(string existing, string requested, bool withOtherCollision) {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", "BaseLookup")]);
		FakeProperties(resolver, Properties(Column("UsrDay", existing), Column("UsrCode", "Integer")));
		SchemaConvergenceService service = new(resolver);

		// Act
		SchemaConvergencePlan plan = service.Classify(LookupTarget(RequestedColumn("UsrDay", requested),
			RequestedColumn("UsrCode", withOtherCollision ? "Text" : "Integer")));

		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.Collision,
			because: "the column is not what the caller asked for, and a silent success would hide it");
		plan.ColumnsToModify.Should().BeEmpty(because: "the stored values must not be cut");
		plan.Error.Should().Contain($"'UsrDay' exists as '{existing}' but was requested as '{requested}'",
			because: "the caller needs both types");
		plan.Error.Should().Contain("For 'UsrDay': clio does not change DateTime to Date or Time",
			because: "the caller has to learn why and what to send instead");
		plan.Error.Contains("explicit 'modify'").Should().Be(withOtherCollision,
			because: "only the other column can be changed by a modify");
	}

	[Test]
	[Category("Unit")]
	[Description("A type clio doesn't write reads back as its number; the collision names it, because the number says nothing to a caller.")]
	public void Classify_ShouldNameThePlatformType_WhenTypeReadsBackAsNumber() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", "BaseLookup")]);
		FakeProperties(resolver, Properties(Column("UsrKind", "11")));
		SchemaConvergenceService service = new(resolver);

		// Act
		SchemaConvergencePlan plan = service.Classify(LookupTarget(RequestedColumn("UsrKind", "Text")));

		// Assert
		plan.Error.Should().Contain("'UsrKind' exists as 'Enum' but was requested as 'Text'", because: "11 is the platform's Enum");
	}

	[Test]
	[Category("Unit")]
	[Description("The package's own schema is read only when a File or Binary column is compared.")]
	public void Classify_ShouldReadColumnsOnce_WhenNoFileOrBinaryColumnIsCompared() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", "BaseLookup")]);
		GetEntitySchemaPropertiesCommand properties = FakeProperties(resolver,
			Properties(Column("UsrExtra", "Text"), Column("UsrDocument", "Binary")));
		SchemaConvergenceService service = new(resolver);

		// Act
		service.Classify(LookupTarget(RequestedColumn("UsrExtra", "Text"), RequestedColumn("UsrNewFile", "File")));

		// Assert
		properties.Received(1).GetSchemaProperties(Arg.Any<GetEntitySchemaPropertiesOptions>());
	}

	[Test]
	[Category("Unit")]
	[Description("A type collision refuses the whole create, the redirect of an inherited lookup in the same request included.")]
	public void Classify_ShouldNotRedirectOverride_WhenAnotherColumnHasAnotherType() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", "BaseLookup")]);
		FakeProperties(resolver, Properties(InheritedLookup("Type", "OldType"), Column("UsrCode", "Integer")));
		SchemaConvergenceService service = new(resolver);

		// Act
		SchemaConvergencePlan plan = service.Classify(LookupTarget(OverrideColumn("Type", "NewType"), RequestedColumn("UsrCode", "Text")));

		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.Collision, because: "UsrCode has another type");
		plan.ColumnsToModify.Should().BeEmpty(because: "a refused create changes nothing");
	}

	[Test]
	[Category("Unit")]
	[Description("Reads existence exactly once and never reads column detail on the create-only path.")]
	public void Classify_ShouldReadSchemaExactlyOnce_WhenSchemaIsAbsent() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FindEntitySchemaCommand find = FakeFind(resolver, []);
		GetEntitySchemaPropertiesCommand properties = FakeProperties(resolver, Properties());
		SchemaConvergenceService service = new(resolver);

		// Act
		service.Classify(LookupTarget(RequestedColumn("UsrExtra", "Text")));

		// Assert
		find.Received(1).FindSchemas(Arg.Any<FindEntitySchemaOptions>());
		properties.DidNotReceive().GetSchemaProperties(Arg.Any<GetEntitySchemaPropertiesOptions>());
	}

	[Test]
	[Category("Unit")]
	[Description("Reads existence and column detail exactly once each on the reconcile path (2 server-side reads, per the round-trip budget).")]
	public void Classify_ShouldReadSchemaTwice_WhenSchemaExistsInTargetPackage() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FindEntitySchemaCommand find = FakeFind(resolver,
			[new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", "BaseLookup")]);
		GetEntitySchemaPropertiesCommand properties = FakeProperties(resolver, Properties(Column("UsrExisting", "Text")));
		SchemaConvergenceService service = new(resolver);

		// Act
		service.Classify(LookupTarget(RequestedColumn("UsrExtra", "Text")));

		// Assert
		find.Received(1).FindSchemas(Arg.Any<FindEntitySchemaOptions>());
		properties.Received(1).GetSchemaProperties(Arg.Any<GetEntitySchemaPropertiesOptions>());
	}

	[Test]
	[Category("Unit")]
	[Description("Classifies a create-entity replacement (extend-parent=true) as Create when only a different-package base row exists, instead of a cross-package collision.")]
	public void Classify_ShouldReturnCreate_WhenExtendParentReplacementDoesNotExistInTargetPackage() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		// Only the base schema exists, in a lower package; the replacement does not exist in the target package yet.
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, "Base", "Customer", "BaseEntity")]);
		GetEntitySchemaPropertiesCommand properties = FakeProperties(resolver, Properties());
		SchemaConvergenceService service = new(resolver);

		// Act
		SchemaConvergencePlan plan = service.Classify(ReplacementEntityTarget(RequestedColumn("UsrExtra", "Text")));

		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.Create,
			because: "a replacement schema is a same-name schema to be created in the target package shadowing the base — not a collision");
		plan.Error.Should().BeNull(
			because: "creating a replacement is not an error");
		properties.DidNotReceive().GetSchemaProperties(Arg.Any<GetEntitySchemaPropertiesOptions>());
	}

	[Test]
	[Category("Unit")]
	[Description("Classifies a same-name replacement as Reconcile on replay when it already exists in the target package.")]
	public void Classify_ShouldReconcile_WhenExtendParentReplacementExistsInTargetPackage() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		// Both the base row (lower package) and the already-created replacement (target package) exist.
		FakeFind(resolver, [
			new EntitySchemaSearchResult(SchemaName, "Base", "Customer", "BaseEntity"),
			new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", SchemaName)
		]);
		FakeProperties(resolver, Properties(Column("UsrExisting", "Text")));
		SchemaConvergenceService service = new(resolver);

		// Act
		SchemaConvergencePlan plan = service.Classify(ReplacementEntityTarget(RequestedColumn("UsrExtra", "Text")));

		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.Reconcile,
			because: "once the replacement exists in the target package a replay must reconcile the missing column, not collide");
		plan.ColumnsToAdd.Should().ContainSingle(column => column.ResolveName() == "UsrExtra",
			because: "only the missing column belongs to the replacement's add delta");
	}

	[Test]
	[Category("Unit")]
	[Description("Prefers the target-package row over a different-package row of the same name so a reconcilable schema is not misclassified as a cross-package collision.")]
	public void Classify_ShouldPreferTargetPackageRow_WhenFindSchemasReturnsMultipleRows() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		// Same name exists in another package AND in the target package; the target-package row must win.
		FakeFind(resolver, [
			new EntitySchemaSearchResult(SchemaName, "OtherPackage", "Customer", "BaseLookup"),
			new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", "BaseLookup")
		]);
		FakeProperties(resolver, Properties(Column("UsrExisting", "Text")));
		SchemaConvergenceService service = new(resolver);

		// Act
		SchemaConvergencePlan plan = service.Classify(LookupTarget(RequestedColumn("UsrExtra", "Text")));

		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.Reconcile,
			because: "the caller's schema already exists in the target package, so it must be reconciled, not treated as a cross-package collision");
		plan.ColumnsToAdd.Should().ContainSingle(column => column.ResolveName() == "UsrExtra",
			because: "the missing column must be added to the target-package schema");
	}

	[Test]
	[Category("Unit")]
	[Description("Reads the current columns of a schema exactly once and returns them keyed by name for the update-entity per-column reconcile.")]
	public void ReadColumns_ShouldReturnColumnsKeyedByName_WhenSchemaHasColumns() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		GetEntitySchemaPropertiesCommand properties = FakeProperties(resolver,
			Properties(Column("UsrExisting", "Text"), Column("UsrScore", "Integer")));
		SchemaConvergenceService service = new(resolver);

		// Act
		IReadOnlyDictionary<string, EntitySchemaPropertyColumnInfo> columns = service.ReadColumns("dev", SchemaName);

		// Assert
		columns.Should().HaveCount(2,
			because: "every column from the schema read must be surfaced");
		columns.Should().ContainKey("usrscore",
			because: "the column map must be case-insensitive so the reconcile matches regardless of casing");
		columns["UsrScore"].Type.Should().Be("Integer",
			because: "the column type must be preserved so the reconcile can detect a differing type");
		properties.Received(1).GetSchemaProperties(Arg.Any<GetEntitySchemaPropertiesOptions>());
	}

	[Test]
	[Category("Unit")]
	[Description("Returns an empty map when the schema read reports no columns so the reconcile issues every requested add.")]
	public void ReadColumns_ShouldReturnEmptyMap_WhenSchemaHasNoColumns() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeProperties(resolver, Properties());
		SchemaConvergenceService service = new(resolver);

		// Act
		IReadOnlyDictionary<string, EntitySchemaPropertyColumnInfo> columns = service.ReadColumns("dev", SchemaName);

		// Assert
		columns.Should().BeEmpty(
			because: "a schema with no columns must yield an empty reconcile baseline");
	}

	[Test]
	[Category("Unit")]
	[Description("Skips a null-named column when reading the current column set so a malformed read model does not throw on the dictionary key, and still surfaces the well-formed columns.")]
	public void ReadColumns_ShouldSkipNullNamedColumn_WhenReadModelContainsNullName() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeProperties(resolver, Properties(Column(null!, "Text"), Column("UsrScore", "Integer")));
		SchemaConvergenceService service = new(resolver);

		// Act
		IReadOnlyDictionary<string, EntitySchemaPropertyColumnInfo> columns = service.ReadColumns("dev", SchemaName);

		// Assert
		columns.Should().HaveCount(1,
			because: "the null-named column must be skipped instead of throwing on the dictionary key");
		columns.Should().ContainKey("UsrScore",
			because: "the well-formed columns must still be surfaced after the null-named one is skipped");
	}

	[Test]
	[Category("Unit")]
	[Description("Reconciles a caller target package with trailing whitespace against the same server package instead of raising a spurious cross-package collision when a different-package row is also present.")]
	public void Classify_ShouldReconcile_WhenTargetPackageHasTrailingWhitespaceAndDifferentPackageRowExists() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		// A same-name row exists both in another package AND in the (real) target package; a caller package
		// with trailing whitespace must still resolve to the target-package row, not fall through to the other.
		FakeFind(resolver, [
			new EntitySchemaSearchResult(SchemaName, "OtherPackage", "Customer", "BaseLookup"),
			new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", "BaseLookup")
		]);
		FakeProperties(resolver, Properties(Column("UsrExisting", "Text")));
		SchemaConvergenceService service = new(resolver);
		SchemaConvergenceTarget target = new(
			"dev", TargetPackage + " ", SchemaName, "BaseLookup", IsLookup: true, ExtendParent: false,
			[RequestedColumn("UsrExtra", "Text")]);

		// Act
		SchemaConvergencePlan plan = service.Classify(target);

		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.Reconcile,
			because: "a trailing space on the requested package must be trimmed for comparison so the target-package row still wins over the different-package row");
		plan.CollisionPackageName.Should().BeNull(
			because: "trimming the caller package prevents a spurious cross-package collision");
		plan.ColumnsToAdd.Should().ContainSingle(column => column.ResolveName() == "UsrExtra",
			because: "only the missing column belongs to the reconcile add delta");
	}

	[Test]
	[Category("Unit")]
	[Description("Classifies an override item whose reference matches the stored reference of the inherited lookup as AlreadySatisfied.")]
	public void Classify_ShouldReturnAlreadySatisfied_WhenOverrideReferenceMatchesInheritedReference() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Custom", "BaseItemInFolder")]);
		FakeProperties(resolver, Properties(InheritedLookup("Folder", "ContactFolder")));
		SchemaConvergenceService service = new(resolver);

		// Act
		SchemaConvergencePlan plan = service.Classify(FolderItemTarget(OverrideColumn("Folder", "contactfolder")));

		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.AlreadySatisfied,
			because: "the inherited lookup already references the requested schema (compared case-insensitively)");
		plan.ColumnsToModify.Should().BeEmpty(
			because: "a matching reference needs no redirect");
		plan.ColumnsToAdd.Should().BeEmpty(
			because: "an override never adds a column");
	}

	[Test]
	[Category("Unit")]
	[Description("Classifies an override item whose reference differs from the stored reference of the inherited lookup as Reconcile with a modify that carries only the column name and reference-schema-name.")]
	public void Classify_ShouldReconcileWithReferenceModify_WhenOverrideReferenceDiffersFromInheritedReference() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Custom", "BaseItemInFolder")]);
		FakeProperties(resolver, Properties(InheritedLookup("Folder", "ContactFolder")));
		SchemaConvergenceService service = new(resolver);

		// Act
		SchemaConvergencePlan plan = service.Classify(FolderItemTarget(OverrideColumn("Folder", " UsrContactSubFolder ")));

		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.Reconcile,
			because: "the stored inherited reference differs from the requested one");
		plan.ColumnsToAdd.Should().BeEmpty(
			because: "an override never adds a column");
		UpdateEntitySchemaOperationArgs modify = plan.ColumnsToModify.Should().ContainSingle(
			because: "the redirect is applied through one modify of the inherited column").Subject;
		modify.Action.Should().Be("modify", because: "the redirect goes through the column-manager modify path");
		modify.ColumnName.Should().Be("Folder", because: "the modify targets the inherited column");
		modify.ReferenceSchemaName.Should().Be("UsrContactSubFolder",
			because: "the modify carries the trimmed requested reference");
		modify.Type.Should().BeNull(because: "the type of an inherited column is read-only");
		modify.IsRequired.Should().BeNull(because: "the required flag of an inherited column is read-only");
	}

	[Test]
	[Category("Unit")]
	[Description("Refuses an override item whose column the existing schema does not have, instead of adding a column without a type.")]
	public void Classify_ShouldReturnCollision_WhenOverrideColumnIsAbsent() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Custom", "BaseItemInFolder")]);
		FakeProperties(resolver, Properties(InheritedLookup("Folder", "ContactFolder")));
		SchemaConvergenceService service = new(resolver);

		// Act
		SchemaConvergencePlan plan = service.Classify(FolderItemTarget(OverrideColumn("UsrFolder", "ContactFolder")));

		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.Collision,
			because: "an override applies only to a column the parent declares");
		plan.Error.Should().Be($"Error: Parent schema 'BaseItemInFolder' of schema '{SchemaName}' has no column "
			+ "'UsrFolder' to override.", because: "the refusal matches the create-entity-schema message");
		plan.ColumnsToAdd.Should().BeEmpty(because: "an override never adds a column");
		plan.ColumnsToModify.Should().BeEmpty(because: "a refused plan carries no mutation");
	}

	[Test]
	[Category("Unit")]
	[Description("Refuses an override item whose column is an own column of the existing schema, instead of reporting it already satisfied.")]
	public void Classify_ShouldReturnCollision_WhenOverrideColumnIsOwnColumn() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Custom", "BaseItemInFolder")]);
		FakeProperties(resolver, Properties(Column("Folder", "Lookup") with { ReferenceSchemaName = "ContactFolder" }));
		SchemaConvergenceService service = new(resolver);

		// Act
		SchemaConvergencePlan plan = service.Classify(FolderItemTarget(OverrideColumn("Folder", "ContactFolder")));

		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.Collision,
			because: "an override cannot converge on an own column");
		plan.Error.Should().Be($"Error: Column 'Folder' is an own column of schema '{SchemaName}', not an inherited "
			+ "one; an override applies only to a column inherited from the parent schema.",
			because: "the refusal matches the create-entity-schema message");
		plan.ColumnsToModify.Should().BeEmpty(because: "a refused plan carries no mutation");
	}

	[Test]
	[Category("Unit")]
	[Description("Keeps comparing an ordinary lookup column by type only: a differing reference on a non-override column is AlreadySatisfied.")]
	public void Classify_ShouldIgnoreReference_WhenLookupColumnIsNotAnOverride() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Customer", "BaseLookup")]);
		FakeProperties(resolver, Properties(Column("UsrOwner", "Lookup") with { ReferenceSchemaName = "Contact" }));
		SchemaConvergenceService service = new(resolver);
		CreateEntitySchemaColumnArgs requested = new("UsrOwner", "Lookup", null, "Account");

		// Act
		SchemaConvergencePlan plan = service.Classify(LookupTarget(requested));

		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.AlreadySatisfied,
			because: "only an override item converges on the reference schema");
		plan.ColumnsToModify.Should().BeEmpty(
			because: "an ordinary lookup column is compared by type only");
	}

	[Test]
	[Category("Unit")]
	[Description("Refuses an override item without reference-schema-name on an existing schema with the create-entity-schema message, instead of planning a modify with no reference.")]
	public void Classify_ShouldReturnCollision_WhenOverrideColumnHasNoReference() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Custom", "BaseItemInFolder")]);
		FakeProperties(resolver, Properties(InheritedLookup("Folder", "ContactFolder")));
		SchemaConvergenceService service = new(resolver);

		// Act
		SchemaConvergencePlan plan = service.Classify(FolderItemTarget(OverrideColumn("Folder", null)));

		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.Collision,
			because: "an override without a target cannot converge");
		plan.Error.Should().Be("Error: Override column 'Folder' must specify reference-schema-name.",
			because: "the refusal matches the create-entity-schema message");
		plan.ColumnsToModify.Should().BeEmpty(because: "a refused plan carries no mutation");
	}

	[Test]
	[Category("Unit")]
	[Description("Reports an override item that differs from the stored column only by its title as AlreadySatisfied, because an override converges on the reference only.")]
	public void Classify_ShouldReturnAlreadySatisfied_WhenOverrideDiffersByTitleOnly() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		FakeFind(resolver, [new EntitySchemaSearchResult(SchemaName, TargetPackage, "Custom", "BaseItemInFolder")]);
		FakeProperties(resolver, Properties(InheritedLookup("Folder", "ContactFolder")));
		SchemaConvergenceService service = new(resolver);
		CreateEntitySchemaColumnArgs requested = OverrideColumn("Folder", "ContactFolder") with {
			TitleLocalizations = new Dictionary<string, string> { ["en-US"] = "Contact folder" }
		};

		// Act
		SchemaConvergencePlan plan = service.Classify(FolderItemTarget(requested));

		// Assert
		plan.Outcome.Should().Be(SchemaConvergenceOutcome.AlreadySatisfied,
			because: "a title sent with an override is applied on create and not compared on an existing schema");
		plan.ColumnsToModify.Should().BeEmpty(because: "the stored reference already matches");
	}

	private static SchemaConvergenceTarget FolderItemTarget(params CreateEntitySchemaColumnArgs[] requestedColumns) {
		return new SchemaConvergenceTarget(
			"dev", TargetPackage, SchemaName, "BaseItemInFolder", IsLookup: false, ExtendParent: false, requestedColumns);
	}

	private static CreateEntitySchemaColumnArgs OverrideColumn(string name, string? referenceSchemaName) {
		return new CreateEntitySchemaColumnArgs(name, null, null, referenceSchemaName) { Override = true };
	}

	private static EntitySchemaPropertyColumnInfo InheritedLookup(string name, string referenceSchemaName) {
		return Column(name, "Lookup") with { Source = "inherited", ReferenceSchemaName = referenceSchemaName };
	}

	private static SchemaConvergenceTarget LookupTarget(params CreateEntitySchemaColumnArgs[] requestedColumns) {
		return new SchemaConvergenceTarget(
			"dev", TargetPackage, SchemaName, "BaseLookup", IsLookup: true, ExtendParent: false, requestedColumns);
	}

	private static SchemaConvergenceTarget EntityTarget(params CreateEntitySchemaColumnArgs[] requestedColumns) {
		return new SchemaConvergenceTarget(
			"dev", TargetPackage, SchemaName, "BaseEntity", IsLookup: false, ExtendParent: false, requestedColumns);
	}

	private static SchemaConvergenceTarget ReplacementEntityTarget(params CreateEntitySchemaColumnArgs[] requestedColumns) {
		// A create-entity replacement schema (extend-parent=true) that shadows a same-name base schema.
		return new SchemaConvergenceTarget(
			"dev", TargetPackage, SchemaName, SchemaName, IsLookup: false, ExtendParent: true, requestedColumns);
	}

	private static CreateEntitySchemaColumnArgs RequestedColumn(string name, string type) {
		return new CreateEntitySchemaColumnArgs(name, type);
	}

	private static FindEntitySchemaCommand FakeFind(
		IToolCommandResolver resolver, IReadOnlyList<EntitySchemaSearchResult> results) {
		FindEntitySchemaCommand find = Substitute.For<FindEntitySchemaCommand>(
			Substitute.For<IApplicationClient>(), Substitute.For<IServiceUrlBuilder>(), Substitute.For<ILogger>());
		find.FindSchemas(Arg.Any<FindEntitySchemaOptions>()).Returns(results);
		resolver.Resolve<FindEntitySchemaCommand>(Arg.Any<EnvironmentOptions>()).Returns(find);
		return find;
	}

	private static GetEntitySchemaPropertiesCommand FakeProperties(
		IToolCommandResolver resolver, EntitySchemaPropertiesInfo properties) {
		GetEntitySchemaPropertiesCommand command = Substitute.For<GetEntitySchemaPropertiesCommand>(
			Substitute.For<IRemoteEntitySchemaColumnManager>(), Substitute.For<ILogger>());
		command.GetSchemaProperties(Arg.Any<GetEntitySchemaPropertiesOptions>()).Returns(properties);
		resolver.Resolve<GetEntitySchemaPropertiesCommand>(Arg.Any<EnvironmentOptions>()).Returns(command);
		return command;
	}

	// The merged read names no package; the read of the package's own schema does.
	private static void FakeMergedAndPackageProperties(IToolCommandResolver resolver,
		EntitySchemaPropertiesInfo merged, EntitySchemaPropertiesInfo package) {
		GetEntitySchemaPropertiesCommand command = FakeProperties(resolver, merged);
		command.GetSchemaProperties(Arg.Is<GetEntitySchemaPropertiesOptions>(options => options.Package == TargetPackage))
			.Returns(package);
	}

	private static EntitySchemaPropertiesInfo Properties(params EntitySchemaPropertyColumnInfo[] columns) {
		return new EntitySchemaPropertiesInfo(
			Name: SchemaName,
			Title: SchemaName,
			Description: null,
			PackageName: TargetPackage,
			ParentSchemaName: "BaseLookup",
			ExtendParent: false,
			PrimaryColumnName: "Id",
			PrimaryDisplayColumnName: "Name",
			OwnColumnCount: columns.Length,
			InheritedColumnCount: 0,
			IndexesCount: 0,
			TrackChangesInDb: false,
			DbView: false,
			SspAvailable: false,
			Virtual: false,
			UseRecordDeactivation: false,
			ShowInAdvancedMode: false,
			AdministratedByOperations: false,
			AdministratedByColumns: false,
			AdministratedByRecords: false,
			UseDenyRecordRights: false,
			UseLiveEditing: false,
			Columns: columns);
	}

	private static EntitySchemaPropertyColumnInfo Column(string name, string type) {
		return new EntitySchemaPropertyColumnInfo(
			Name: name,
			UId: Guid.NewGuid(),
			Source: "own",
			Title: name,
			Description: null,
			Type: type,
			Required: false,
			Indexed: false,
			ReferenceSchemaName: null);
	}
}
