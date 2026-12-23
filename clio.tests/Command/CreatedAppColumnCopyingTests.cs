using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class CreatedAppColumnCopyingTests
{
	private const string PackageName = "UsrEquipmentLoans";
	private const string SchemaName = "UsrEquipmentLoan";
	private IRemoteEntitySchemaColumnManager _columnManager;
	private CreatedAppColumnCopying _sut;

	[SetUp]
	public void Setup() {
		_columnManager = Substitute.For<IRemoteEntitySchemaColumnManager>();
		_sut = new CreatedAppColumnCopying(_columnManager);
	}

	[TearDown]
	public void TearDown() {
		_columnManager.ClearReceivedCalls();
	}

	[Test]
	[Description("APD-20255: the Name column that the CreateApp template stores with copying off is switched on, so a copied record keeps its name.")]
	public void SwitchOnCopying_Should_SwitchOn_TemplateNameColumn() {
		// Arrange
		ArrangeSchema(Own("Id"), Own("UsrName"), Inherited("CreatedOn"));
		ArrangeColumn("UsrName", cloneable: false);

		// Act
		ApplicationInfoResult result = _sut.SwitchOnCopying(CreatedApp(), null, Environment());

		// Assert
		_columnManager.Received(1).ModifyColumns(Arg.Is<IEnumerable<ModifyEntitySchemaColumnOptions>>(operations =>
			operations.Count() == 1
			&& operations.All(operation => operation.ColumnName == "UsrName"
				&& operation.Action == "modify"
				&& operation.Cloneable == true
				&& operation.Package == PackageName
				&& operation.SchemaName == SchemaName
				&& operation.Environment == "dev")));
		result.Warnings.Should().BeNullOrEmpty(because: "the change succeeded");
	}

	[Test]
	[Description("APD-20255: the key, an inherited column, an auto-numbered column and a column already copied are left as they are.")]
	public void SwitchOnCopying_Should_LeaveKeySequenceInheritedAndCopiedColumnsAlone() {
		// Arrange
		ArrangeSchema(Own("Id"), Own("UsrCode"), Own("UsrNotes"), Inherited("CreatedOn"));
		ArrangeColumn("UsrCode", cloneable: false, defaultValueSource: "Sequence");
		ArrangeColumn("UsrNotes", cloneable: true);

		// Act
		_sut.SwitchOnCopying(CreatedApp(), null, Environment());

		// Assert
		_columnManager.DidNotReceive().ModifyColumns(Arg.Any<IEnumerable<ModifyEntitySchemaColumnOptions>>());
		_columnManager.DidNotReceive().GetColumnProperties(
			Arg.Is<GetEntitySchemaColumnPropertiesOptions>(options => options.ColumnName == "Id"
				|| options.ColumnName == "CreatedOn"));
	}

	[Test]
	[Description("APD-20255: an application built on an existing object does not change that object's columns.")]
	public void SwitchOnCopying_Should_NotTouchExistingObject() {
		// Arrange
		ArrangeSchema(Own("Id"), Own("UsrName"));
		ArrangeColumn("UsrName", cloneable: false);

		// Act
		_sut.SwitchOnCopying(CreatedApp(), new ApplicationOptionalTemplateData(SchemaName, UseExistingEntitySchema: true),
			Environment());

		// Assert
		_columnManager.ReceivedCalls().Should().BeEmpty(because: "the columns of an existing object are not the ones create-app made");
	}

	[Test]
	[Description("APD-20255: when the change fails, the created application is still returned, with a warning that names the object and the way to fix it.")]
	public void SwitchOnCopying_Should_ReturnWarning_WhenChangeFails() {
		// Arrange
		ArrangeSchema(Own("Id"), Own("UsrName"));
		ArrangeColumn("UsrName", cloneable: false);
		_columnManager.When(manager => manager.ModifyColumns(Arg.Any<IEnumerable<ModifyEntitySchemaColumnOptions>>()))
			.Do(_ => throw new EntitySchemaDesignerException("Save failed."));
		ApplicationInfoResult created = CreatedApp() with { Warnings = ["earlier warning"] };

		// Act
		ApplicationInfoResult result = _sut.SwitchOnCopying(created, null, Environment());

		// Assert
		result.ApplicationCode.Should().Be(created.ApplicationCode, because: "the application stays created");
		result.Warnings.Should().HaveCount(2, because: "the earlier warning is kept and one is added");
		result.Warnings![1].Should().Contain(SchemaName, because: "the warning names the object")
			.And.Contain("Save failed.", because: "the warning gives the cause")
			.And.Contain("--cloneable true", because: "the warning says how to switch copying on by hand");
	}

	[Test]
	[Description("APD-20255: a secret in the cause of a failure is redacted before it goes into the warning that the MCP answer returns.")]
	public void SwitchOnCopying_Should_RedactSecret_InWarning() {
		// Arrange
		ArrangeSchema(Own("Id"), Own("UsrName"));
		ArrangeColumn("UsrName", cloneable: false);
		_columnManager.When(manager => manager.ModifyColumns(Arg.Any<IEnumerable<ModifyEntitySchemaColumnOptions>>()))
			.Do(_ => throw new InvalidOperationException("Auth rejected: password=hunter2"));

		// Act
		ApplicationInfoResult result = _sut.SwitchOnCopying(CreatedApp(), null, Environment());

		// Assert
		result.Warnings.Should().ContainSingle(because: "one object failed")
			.Which.Should().NotContain("hunter2", because: "error text is redacted before it reaches a caller")
			.And.Contain($"--package {PackageName} --schema-name {SchemaName}",
				because: "the manual fix names the package and the object");
	}

	[Test]
	[Description("APD-20255: a virtual object has no stored columns, so it is skipped.")]
	public void SwitchOnCopying_Should_SkipVirtualObject() {
		// Arrange
		ApplicationInfoResult created = new("pkg-uid", PackageName,
			[new ApplicationEntityInfoResult("uid", SchemaName, "Loan", [], IsVirtual: true)]);

		// Act
		_sut.SwitchOnCopying(created, null, Environment());

		// Assert
		_columnManager.ReceivedCalls().Should().BeEmpty(because: "a virtual object has nothing to change");
	}

	private static ApplicationInfoResult CreatedApp() =>
		new("pkg-uid", PackageName, [new ApplicationEntityInfoResult("uid", SchemaName, "Loan", [])],
			ApplicationCode: "UsrEquipmentLoans");

	private static EnvironmentOptions Environment() => new() { Environment = "dev" };

	private static EntitySchemaPropertyColumnInfo Own(string name) =>
		new(name, Guid.NewGuid(), "own", name, null, "ShortText", false, false, null);

	private static EntitySchemaPropertyColumnInfo Inherited(string name) =>
		new(name, Guid.NewGuid(), "inherited", name, null, "DateTime", false, false, null);

	private void ArrangeSchema(params EntitySchemaPropertyColumnInfo[] columns) {
		_columnManager.GetSchemaProperties(Arg.Is<GetEntitySchemaPropertiesOptions>(options =>
				options.SchemaName == SchemaName && options.Package == PackageName))
			.Returns(new EntitySchemaPropertiesInfo(SchemaName, "Loan", null, PackageName, "BaseEntity", false, "Id",
				"UsrName", columns.Count(column => column.Source == "own"),
				columns.Count(column => column.Source == "inherited"), null, false, false, null, false, null, false,
				false, false, false, null, null, columns));
	}

	private void ArrangeColumn(string name, bool cloneable, string? defaultValueSource = null) {
		_columnManager.GetColumnProperties(Arg.Is<GetEntitySchemaColumnPropertiesOptions>(options =>
				options.ColumnName == name && options.SchemaName == SchemaName && options.Package == PackageName))
			.Returns(new EntitySchemaColumnPropertiesInfo(SchemaName, PackageName, name, "own", name, null, "ShortText",
				false, false, cloneable, false, defaultValueSource, null, null, false, false, null, false, null, false,
				false, false, false));
	}
}
