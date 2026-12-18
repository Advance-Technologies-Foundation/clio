using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Clio.Command;
using Clio.Command.ProcessModel;
using Clio.Common;
using CommandLine;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

[Property("Module", "Command")]
public sealed class BindPrintableCommandTests : BaseCommandTests<BindPrintableOptions> {
	private const string ReportSchema = "SysModuleReport";
	private const string TableSchema = "SysModuleReportTable";
	private const string ReportContact = "SysModuleReport_Contact";
	private const string TableContact = "SysModuleReportTable_Contact";
	private const string Maintainer = "Customer";
	private const string NothingChanged = "Nothing was changed.";
	private const string DoNotExport = "Do not export the package before a successful re-run.";
	private const string ReportModifiedRaw = "/Date(1765274400000)/";
	private const string TableModifiedRaw = "/Date(1765274460000)/";

	private static readonly Guid MsWordTypeId = Guid.Parse(ListPrintablesCommand.MsWordPrintableTypeId);
	private static readonly Guid OtherTypeId = Guid.Parse("4c7e8d3a-0000-4000-8000-0000000000aa");

	private static readonly string[] ExpectedReportColumns = [
		"Id", "Caption", "Type", "SysEntitySchema", "SysModule", "ShowInCard", "ShowInSection", "ConvertInPDF",
		"TypeColumnValue", "MacrosList", "MacrosSettings", "File", "FileName"
	];

	private static readonly string[] ExpectedReportForce = [
		"Type", "SysEntitySchema", "SysModule", "ShowInCard", "ShowInSection", "ConvertInPDF", "TypeColumnValue",
		"MacrosList", "MacrosSettings", "File", "FileName"
	];

	private static readonly string[] ExpectedTableColumns = [
		"Id", "SysModuleReport", "Name", "Caption", "ObjectId", "ReferenceColumn", "ReferenceColumnCaption",
		"ObjectColumnPath", "ObjectColumnCaption", "IsEmptyTableHide", "MacrosList", "MacrosSettings", "Filter",
		"FilterSettings"
	];

	private IPrintableBindingReader _reader;
	private IPrintableColumnCheck _columnCheck;
	private IPackageDataBindingWriter _writer;
	private IBindingBinaryColumnTypeResolver _binaryResolver;
	private IPackageEditabilityCheck _editability;
	private ILogger _logger;
	private List<LogMessage> _logMessages;
	private FakeEnvironment _env;
	private IPrintableBinder _binder;
	private BindPrintableCommand _command;

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		_reader = Substitute.For<IPrintableBindingReader>();
		_columnCheck = Substitute.For<IPrintableColumnCheck>();
		_writer = Substitute.For<IPackageDataBindingWriter>();
		_binaryResolver = Substitute.For<IBindingBinaryColumnTypeResolver>();
		_editability = Substitute.For<IPackageEditabilityCheck>();
		_logger = Substitute.For<ILogger>();
		containerBuilder.AddSingleton(_reader);
		containerBuilder.AddSingleton(_columnCheck);
		containerBuilder.AddSingleton(_writer);
		containerBuilder.AddSingleton(_binaryResolver);
		containerBuilder.AddSingleton(_editability);
		containerBuilder.AddSingleton(_logger);
	}

	[SetUp]
	public override void Setup() {
		base.Setup();
		_logMessages = [];
		_logger.LogMessages.Returns(_logMessages);
		_env = new FakeEnvironment();
		_env.Wire(_reader, _writer);
		_editability.ReadSystemMaintainer().Returns(Maintainer);
		_editability.Evaluate(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<string>())
			.Returns(call => PackageEditabilityCheck.IsEditable(call.ArgAt<string>(1), call.ArgAt<int>(2), call.ArgAt<string>(3))
				? new PackageEditability(true, string.Empty)
				: new PackageEditability(false, $"package '{call.ArgAt<string>(0)}' is foreign"));
		_columnCheck.Check(Arg.Any<PrintableCheckScope>(), Arg.Any<PrintableRow>(),
				Arg.Any<IReadOnlyList<PrintableTablePartRow>>(), Arg.Any<PrintableColumnReferenceSet>(),
				Arg.Any<PrintableColumnCheckSession>())
			.Returns(new PrintableColumnCheckResult([], []));
		_columnCheck.CheckBoundColumns(Arg.Any<PrintableCheckScope>(), Arg.Any<string>(),
				Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<PrintableColumnCheckSession>())
			.Returns(new PrintableColumnCheckResult([], []));
		_binaryResolver.Resolve(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid>())
			.Returns(call => call.ArgAt<string>(1) == "File"
				? (DataValueTypeMap.FileDataValueTypeUIdValue, true)
				: (DataValueTypeMap.BinaryDataValueTypeUIdValue, true));
		_binder = Container.GetRequiredService<IPrintableBinder>();
		_command = Container.GetRequiredService<BindPrintableCommand>();
	}

	[TearDown]
	public override void TearDown() {
		_reader.ClearReceivedCalls();
		_columnCheck.ClearReceivedCalls();
		_writer.ClearReceivedCalls();
		_binaryResolver.ClearReceivedCalls();
		_editability.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
		base.TearDown();
	}

	#region Helpers

	private PrintableBindingReceipt BindIds(params Guid[] ids) =>
		_binder.Bind(new BindPrintableRequest(FakeEnvironment.TargetName, ids.Select(id => id.ToString()).ToList(), null));

	private PrintableBindingReceipt BindEntity(string entity) =>
		_binder.Bind(new BindPrintableRequest(FakeEnvironment.TargetName, [], entity));

	private string RefusalOf(Action act) {
		PrintableBindingException exception = act.Should().Throw<PrintableBindingException>(
			because: "the call is refused or fails with a message that names the cause").Which;
		return exception.Message;
	}

	private static bool SameColumns(IEnumerable<string> actual, IEnumerable<string> expected) =>
		actual.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(expected);

	private void AssertNoSave() =>
		_writer.DidNotReceiveWithAnyArgs().SaveBindingWithInstallType(default, default, default, default, default,
			default, default);

	private static object Parse(params string[] args) {
		using Parser parser = new(settings => settings.HelpWriter = null);
		ParserResult<object> result = parser.ParseArguments(args, Program.GetCommandOptionTypes().ToArray());
		result.Tag.Should().Be(ParserResultType.Parsed, because: $"'{string.Join(" ", args)}' must parse");
		return ((Parsed<object>)result).Value;
	}

	#endregion

	#region TC-U-19 Bindings

	[Test]
	[Description("bind-printable saves the report binding, then the table binding, both with install type 0 and key Id only.")]
	public void Bind_Should_Save_The_Report_Binding_Then_The_Table_Binding() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_env.AddTablePart(printable, "Activities");

		// Act
		BindIds(printable.Id);

		// Assert
		Received.InOrder(() => {
			_writer.SaveBindingWithInstallType(Arg.Any<PackageRef>(), ReportContact,
				Arg.Is<DataBindingContent>(content => content.EntitySchemaName == ReportSchema), null,
				Arg.Any<DataBindingColumnPolicy>(), 0, Arg.Any<ICollection<string>>());
			_writer.SaveBindingWithInstallType(Arg.Any<PackageRef>(), TableContact,
				Arg.Is<DataBindingContent>(content => content.EntitySchemaName == TableSchema), null,
				Arg.Any<DataBindingColumnPolicy>(), 0, Arg.Any<ICollection<string>>());
		});
		_env.Saves.Should().HaveCount(2, because: "one pair is saved for one entity");
		_env.Saves.Should().OnlyContain(save => save.InstallType == 0, because: "both bindings use install type 0");
		_env.Saves.Should().OnlyContain(save => save.Package.UId == FakeEnvironment.TargetUId,
			because: "both bindings go into the target package");
		_env.Saves.Should().OnlyContain(save => save.Policy.KeyColumns.SequenceEqual(new[] { "Id" }),
			because: "both bindings key on Id only");
	}

	[Test]
	[Description("The report binding delivers the D5 columns, FileName and MacrosList included, and force-updates all but Id and Caption; CreatedBy and ModifiedBy are never projected even though the runtime schema has them.")]
	public void Bind_Should_Project_The_D5_Report_Columns_And_Marks() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");

		// Act
		BindIds(printable.Id);

		// Assert
		SaveCall report = _env.Saves.Single(save => save.Name == ReportContact);
		report.Schema.ColumnNames.Should().BeEquivalentTo(ExpectedReportColumns, because: "the report binding delivers the D5 columns");
		report.Schema.SchemaColumns.Select(column => column.Name).Should().BeEquivalentTo(ExpectedReportColumns,
			because: "the projected schema carries exactly the D5 columns");
		report.Schema.ColumnNames.Should().NotContain(["CreatedBy", "ModifiedBy", "CreatedOn"],
			because: "a contact lookup fails the platform's reference check on install");
		report.Policy.ForceUpdateColumns.Should().BeEquivalentTo(ExpectedReportForce,
			because: "everything but Id and Caption is force-updated, FileName and MacrosList included");
		report.Schema.SchemaColumns.Single(column => column.Name == "File").TemplateDataTypeValueUId
			.Should().Be(DataValueTypeMap.FileDataValueTypeUIdValue, because: "the designer declares File as a File column");
		report.Ids.Should().Equal([printable.Id.ToString()], because: "the selected printable is bound");
	}

	[Test]
	[Description("The table binding delivers the D5 table columns and force-updates all but Id, never CreatedBy or ModifiedBy.")]
	public void Bind_Should_Project_The_D5_Table_Columns_And_Marks() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		PrintableTablePartRow tablePart = _env.AddTablePart(printable, "Activities");

		// Act
		BindIds(printable.Id);

		// Assert
		SaveCall table = _env.Saves.Single(save => save.Name == TableContact);
		table.Schema.ColumnNames.Should().BeEquivalentTo(ExpectedTableColumns, because: "the table binding delivers the D5 columns");
		table.Policy.ForceUpdateColumns.Should().BeEquivalentTo(ExpectedTableColumns.Where(name => name != "Id"),
			because: "every table column but Id is force-updated");
		table.Ids.Should().Equal([tablePart.Id.ToString()], because: "the printable's table part is bound");
	}

	[Test]
	[Description("A printable without a table part and without a table binding saves only the report binding.")]
	public void Bind_Should_Skip_The_Table_Binding_Without_Table_Parts() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");

		// Act
		PrintableBindingReceipt receipt = BindIds(printable.Id);

		// Assert
		_env.Saves.Select(save => save.Name).Should().Equal([ReportContact], because: "there is nothing to bind into a table binding");
		receipt.Bindings.Single().TableBinding.Should().BeNull(because: "no table binding was saved");
	}

	[Test]
	[Description("A printable with no SysEntitySchema is bound under its module's entity, as the product's Contract printable is.")]
	public void Bind_Should_Name_The_Bindings_After_The_Module_Entity() {
		// Arrange
		Guid moduleId = Guid.NewGuid();
		PrintableRow contract = _env.AddPrintable("Contract", entity: "", moduleId: moduleId, moduleEntity: "Contract");
		_env.BoundModules.Add(moduleId);

		// Act
		PrintableBindingReceipt receipt = BindIds(contract.Id);

		// Assert
		_env.Saves.Select(save => save.Name).Should().Equal(["SysModuleReport_Contract"],
			because: "<Entity> is the module entity when SysEntitySchema is empty");
		receipt.Bindings.Single().Entity.Should().Be("Contract", because: "the receipt names the entity");
	}

	[Test]
	[Description("A printable with neither an entity nor a module entity is refused and named before any save.")]
	public void Bind_Should_Refuse_A_Printable_Without_An_Entity() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Orphan", entity: null);

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		message.Should().Contain("neither an entity nor a module entity", because: "the refusal names the cause")
			.And.Contain(printable.Id.ToString(), because: "the refusal names the printable")
			.And.EndWith(NothingChanged, because: "no save ran");
		AssertNoSave();
	}

	[Test]
	[Description("A binding of the same name in the target that delivers another schema is refused and named.")]
	public void Bind_Should_Refuse_A_Same_Name_Binding_Of_Another_Schema() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_env.AddBinding(_env.Target, "Contact", ReportContact, []);

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		message.Should().Contain($"binding '{ReportContact}' of schema 'Contact'", because: "the refusal names the binding and its schema");
		AssertNoSave();
	}

	#endregion

	#region TC-U-20 Selection

	[Test]
	[Description("Entity mode binds the MS Word printables whose SysEntitySchema or module entity is the entity, case-insensitively, and no other entity's.")]
	public void Bind_Should_Select_By_Entity_Or_Module_Entity() {
		// Arrange
		PrintableRow own = _env.AddPrintable("Contact card");
		Guid moduleId = Guid.NewGuid();
		PrintableRow viaModule = _env.AddPrintable("Contact via section", entity: "", moduleId: moduleId, moduleEntity: "Contact");
		_env.BoundModules.Add(moduleId);
		_env.AddPrintable("Account card", entity: "Account");
		_env.AddPrintable("Contact excel", typeId: OtherTypeId);

		// Act
		PrintableBindingReceipt receipt = BindEntity("contact");

		// Assert
		_env.Saves.Should().ContainSingle(because: "one entity gives one report binding")
			.Which.Ids.Should().BeEquivalentTo([own.Id.ToString(), viaModule.Id.ToString()],
				because: "both the SysEntitySchema match and the module entity match are bound, and only MS Word ones");
		receipt.Bindings.Single().Printables.Select(row => row.Id).Should().BeEquivalentTo([own.Id, viaModule.Id],
			because: "the receipt lists the bound printables");
		_reader.DidNotReceiveWithAnyArgs().ReadPrintables(default);
	}

	[Test]
	[Description("Entity mode skips a printable bound only in non-editable packages and names it in a warning.")]
	public void Bind_Should_Skip_A_Printable_Bound_Only_In_Non_Editable_Packages_In_Entity_Mode() {
		// Arrange
		PrintableRow product = _env.AddPrintable("Product card");
		PrintableRow mine = _env.AddPrintable("My card");
		_env.AddBinding(_env.Product, ReportSchema, ReportContact, [product.Id]);

		// Act
		PrintableBindingReceipt receipt = BindEntity("Contact");

		// Assert
		_env.Saves.Single().Ids.Should().Equal([mine.Id.ToString()], because: "the product printable is skipped");
		receipt.Warnings.Should().Contain(warning => warning.StartsWith("Skipped printable(s) bound only in non-editable packages")
			&& warning.Contains(product.Id.ToString()), because: "the skipped printable is named");
	}

	[Test]
	[Description("Entity mode refuses when every match was skipped, naming the skipped ids, and when nothing matches.")]
	public void Bind_Should_Refuse_When_Entity_Mode_Selects_Nothing() {
		// Arrange
		PrintableRow product = _env.AddPrintable("Product card");
		_env.AddBinding(_env.Product, ReportSchema, ReportContact, [product.Id]);

		// Act
		string allSkipped = RefusalOf(() => BindEntity("Contact"));
		string noMatch = RefusalOf(() => BindEntity("Order"));

		// Assert
		allSkipped.Should().Contain("bound only in non-editable packages", because: "the refusal names why everything was skipped")
			.And.Contain(product.Id.ToString(), because: "the refusal names the skipped ids");
		noMatch.Should().Contain("No MS Word printable of entity 'Order'", because: "the refusal names the empty match");
		AssertNoSave();
	}

	[TestCase(true, "not both")]
	[TestCase(false, "Pass printable ids or an entity name.")]
	[Description("Printable ids and an entity name are exclusive, and one of them is required.")]
	public void Bind_Should_Require_Exactly_One_Selection(bool both, string expected) {
		// Arrange
		BindPrintableRequest request = both
			? new BindPrintableRequest(FakeEnvironment.TargetName, [Guid.NewGuid().ToString()], "Contact")
			: new BindPrintableRequest(FakeEnvironment.TargetName, [" "], null);

		// Act
		string message = RefusalOf(() => _binder.Bind(request));

		// Assert
		message.Should().Contain(expected, because: "the refusal names the selection rule");
		_reader.DidNotReceiveWithAnyArgs().ReadPackage(default);
	}

	[Test]
	[Description("A printable id that is not a GUID is refused before any read.")]
	public void Bind_Should_Refuse_A_Non_Guid_Id() {
		// Arrange
		BindPrintableRequest request = new(FakeEnvironment.TargetName, ["not-a-guid"], null);

		// Act
		string message = RefusalOf(() => _binder.Bind(request));

		// Assert
		message.Should().Contain("'not-a-guid'", because: "the refusal names the bad id");
		_reader.DidNotReceiveWithAnyArgs().ReadPackage(default);
	}

	[Test]
	[Description("--printable-id takes a comma-separated list in the CLI.")]
	public void PrintableId_Should_Parse_A_Comma_Separated_List() {
		// Arrange
		Guid first = Guid.NewGuid();
		Guid second = Guid.NewGuid();

		// Act
		object options = Parse("bind-printable", "-e", "dev", "--package", "UsrTarget", "--printable-id", $"{first},{second}");

		// Assert
		BindPrintableOptions parsed = options.Should().BeOfType<BindPrintableOptions>(because: "the verb is registered").Which;
		parsed.PrintableIds.Should().Equal([first.ToString(), second.ToString()], because: "the list splits on commas");
		parsed.PackageName.Should().Be("UsrTarget", because: "--package names the target");
		parsed.EntityName.Should().BeNull(because: "--entity-name was not given");
	}

	[Test]
	[Description("A missing id and a printable of another type refuse the whole call, and the message names each one.")]
	public void Bind_Should_Refuse_Missing_And_Other_Type_Printables_Together() {
		// Arrange
		PrintableRow good = _env.AddPrintable("Contact card");
		PrintableRow excel = _env.AddPrintable("Contact excel", typeId: OtherTypeId);
		Guid missing = Guid.NewGuid();

		// Act
		string message = RefusalOf(() => BindIds(good.Id, excel.Id, missing));

		// Assert
		message.Should().Contain($"not found: '{missing}'", because: "the missing id is named")
			.And.Contain($"not MS Word printables: 'Contact excel' ({excel.Id})", because: "the other-type printable is named")
			.And.NotContain(good.Id.ToString(), because: "only the refused printables are named");
		AssertNoSave();
	}

	[Test]
	[Description("A printable with an empty template refuses the whole call and is named, with the upload command as the remedy.")]
	public void Bind_Should_Refuse_An_Empty_Template() {
		// Arrange
		PrintableRow good = _env.AddPrintable("Contact card");
		PrintableRow empty = _env.AddPrintable("Empty card");
		_env.Templates[empty.Id] = [];

		// Act
		string message = RefusalOf(() => BindIds(good.Id, empty.Id));

		// Assert
		message.Should().Contain($"'Empty card' ({empty.Id}) have no template", because: "the empty printable is named")
			.And.Contain("upload-printable-template", because: "the refusal names the remedy");
		AssertNoSave();
	}

	[Test]
	[Description("Printable ids of two entities give two binding pairs.")]
	public void Bind_Should_Save_One_Pair_Per_Entity() {
		// Arrange
		PrintableRow contact = _env.AddPrintable("Contact card");
		_env.AddTablePart(contact, "Activities");
		PrintableRow account = _env.AddPrintable("Account card", entity: "Account");
		_env.AddTablePart(account, "Contacts");

		// Act
		PrintableBindingReceipt receipt = BindIds(contact.Id, account.Id);

		// Assert
		_env.Saves.Select(save => save.Name).Should().Equal(
			[ReportContact, TableContact, "SysModuleReport_Account", "SysModuleReportTable_Account"],
			because: "each entity gets its own report and table binding, report first");
		receipt.Bindings.Select(binding => binding.Entity).Should().Equal(["Contact", "Account"], because: "one pair per entity");
	}

	#endregion

	#region TC-U-21 Membership

	[Test]
	[Description("A re-run sends the stored ids plus the new ones through the existing bindings, and a new table part is bound.")]
	public void Bind_Should_Add_New_Ids_To_The_Stored_Ones() {
		// Arrange
		PrintableRow earlier = _env.AddPrintable("Earlier card");
		PrintableTablePartRow earlierPart = _env.AddTablePart(earlier, "Earlier part");
		PrintableRow added = _env.AddPrintable("Added card");
		PrintableTablePartRow addedPart = _env.AddTablePart(added, "Added part");
		Guid reportUId = _env.AddBinding(_env.Target, ReportSchema, ReportContact, [earlier.Id], FakeEnvironment.FullShape(ReportSchema));
		Guid tableUId = _env.AddBinding(_env.Target, TableSchema, TableContact, [earlierPart.Id], FakeEnvironment.FullShape(TableSchema));

		// Act
		PrintableBindingReceipt receipt = BindIds(added.Id);

		// Assert
		SaveCall report = _env.Saves.Single(save => save.Name == ReportContact);
		report.ExistingUId.Should().Be(reportUId, because: "the existing binding is updated in place");
		report.Ids.Should().Equal([earlier.Id.ToString(), added.Id.ToString()], because: "a re-run never drops a stored id");
		SaveCall table = _env.Saves.Single(save => save.Name == TableContact);
		table.ExistingUId.Should().Be(tableUId, because: "the existing table binding is updated in place");
		table.Ids.Should().Equal([earlierPart.Id.ToString(), addedPart.Id.ToString()], because: "the new table part is added");
		receipt.Bindings.Single().BoundPrintableCount.Should().Be(2, because: "the binding holds the earlier printable too");
	}

	[Test]
	[Description("A printable already in another-named binding of the target is saved through that binding, and its table parts through the table binding that holds them.")]
	public void Bind_Should_Reuse_The_Target_Binding_That_Holds_The_Printable() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		PrintableTablePartRow part = _env.AddTablePart(printable, "Activities");
		Guid reportUId = _env.AddBinding(_env.Target, ReportSchema, "UsrMyReports", [printable.Id], FakeEnvironment.FullShape(ReportSchema));
		Guid tableUId = _env.AddBinding(_env.Target, TableSchema, "UsrMyTables", [part.Id], FakeEnvironment.FullShape(TableSchema));

		// Act
		PrintableBindingReceipt receipt = BindIds(printable.Id);

		// Assert
		_env.Saves.Select(save => (save.Name, save.ExistingUId)).Should().Equal(
			[("UsrMyReports", (Guid?)reportUId), ("UsrMyTables", (Guid?)tableUId)],
			because: "reuse is decided per schema, the table parts included");
		receipt.Bindings.Single().ReportBinding.Should().Be("UsrMyReports", because: "the receipt names the reused binding");
		receipt.Bindings.Single().TableBinding.Should().Be("UsrMyTables", because: "the receipt names the reused table binding");
	}

	[Test]
	[Description("Selected printables split across two existing bindings of one schema in the target are refused, naming both.")]
	public void Bind_Should_Refuse_Printables_Split_Across_Two_Bindings() {
		// Arrange
		PrintableRow first = _env.AddPrintable("First card");
		PrintableRow second = _env.AddPrintable("Second card");
		_env.AddBinding(_env.Target, ReportSchema, "UsrReportsA", [first.Id], FakeEnvironment.FullShape(ReportSchema));
		_env.AddBinding(_env.Target, ReportSchema, "UsrReportsB", [second.Id], FakeEnvironment.FullShape(ReportSchema));

		// Act
		string message = RefusalOf(() => BindIds(first.Id, second.Id));

		// Assert
		message.Should().Contain("'UsrReportsA'", because: "the first binding is named")
			.And.Contain("'UsrReportsB'", because: "the second binding is named")
			.And.Contain("split across bindings", because: "the refusal names the cause");
		AssertNoSave();
	}

	[Test]
	[Description("A reused binding is reset to install type 0, key Id and the D5 marks, keeps the stored marks of other columns, drops CreatedBy, and each change is a warning.")]
	public void Bind_Should_Reset_A_Reused_Binding_And_Warn() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		StoredBindingShape stored = new(3, [
			FakeEnvironment.Stored(ReportSchema, "Id"),
			FakeEnvironment.Stored(ReportSchema, "Caption", isKey: true),
			FakeEnvironment.Stored(ReportSchema, "Description", isForceUpdate: true),
			FakeEnvironment.Stored(ReportSchema, "MacrosList"),
			FakeEnvironment.Stored(ReportSchema, "CreatedBy", isForceUpdate: true)
		]);
		_env.AddBinding(_env.Target, ReportSchema, ReportContact, [printable.Id], stored);

		// Act
		PrintableBindingReceipt receipt = BindIds(printable.Id);

		// Assert
		SaveCall report = _env.Saves.Single();
		report.InstallType.Should().Be(0, because: "a reused binding is reset to install type 0");
		report.Policy.KeyColumns.Should().Equal(["Id"], because: "a reused binding keys on Id");
		report.Policy.ForceUpdateColumns.Should().BeEquivalentTo(ExpectedReportForce.Append("Description"),
			because: "the D5 marks are applied and the stored mark of another column is kept");
		report.Schema.ColumnNames.Should().Contain("Description", because: "a stored column outside D5 stays bound")
			.And.NotContain("CreatedBy", because: "CreatedBy is never bound");
		receipt.Warnings.Should().Contain($"Binding '{ReportContact}' had install type 3; it is now 0.",
			because: "the install type change is a warning");
		receipt.Warnings.Should().Contain($"Binding '{ReportContact}' keyed on 'Caption'; it now keys on Id.",
			because: "the key change is a warning");
		receipt.Warnings.Should().Contain(warning => warning.Contains("are now updated on install") && warning.Contains("'MacrosList'"),
			because: "each newly marked column is named");
		receipt.Warnings.Should().Contain($"Binding '{ReportContact}': column(s) 'CreatedBy' were dropped from the binding.",
			because: "the dropped column is named");
	}

	[Test]
	[Description("A reused binding storing a long-text column of runtime type MaxSizeText (29), such as MacrosList, is re-saved and keeps the column.")]
	public void Bind_Should_Keep_A_Stored_MaxSizeText_Column() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_env.AddBinding(_env.Target, ReportSchema, ReportContact, [printable.Id], FakeEnvironment.FullShape(ReportSchema));

		// Act
		Action act = () => BindIds(printable.Id);

		// Assert
		FakeEnvironment.ColumnType(ReportSchema, "MacrosList").Should().Be(29, because: "the fixture models MacrosList as MaxSizeText");
		act.Should().NotThrow(because: "MaxSizeText is ordinary text, not a hash or a secret");
		_env.Saves.Single().Schema.ColumnNames.Should().Contain("MacrosList", because: "the stored column is kept");
	}

	[TestCase("UsrHash", "HashText")]
	[TestCase("UsrSecret", "SecureText")]
	[Description("A reused binding storing a HashText (23) or SecureText (24) column is refused before any save, naming the column and its runtime type.")]
	public void Bind_Should_Refuse_A_Stored_Hash_Or_Secret_Column(string column, string runtimeType) {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		StoredBindingShape stored = new(0, [FakeEnvironment.Stored(ReportSchema, "Id", isKey: true), FakeEnvironment.Stored(ReportSchema, column)]);
		_env.AddBinding(_env.Target, ReportSchema, ReportContact, [printable.Id], stored);

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		message.Should().Contain($"Binding '{ReportContact}' stores column '{column}' of runtime type {runtimeType}",
				because: "the refusal names the binding, the column and its runtime type")
			.And.EndWith(NothingChanged, because: "the refusal comes before any save");
		AssertNoSave();
	}

	[Test]
	[Description("Stored ids that no longer exist live are named in a warning and stay bound.")]
	public void Bind_Should_Warn_About_Stored_Ids_That_Are_Gone() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		Guid gone = Guid.NewGuid();
		_env.GoneIds.Add(gone);
		_env.AddBinding(_env.Target, ReportSchema, ReportContact, [gone], FakeEnvironment.FullShape(ReportSchema));

		// Act
		PrintableBindingReceipt receipt = BindIds(printable.Id);

		// Assert
		receipt.Warnings.Should().Contain(warning => warning.Contains(gone.ToString()) && warning.Contains("no longer exist"),
			because: "the gone id is named");
		_env.Saves.Single().Ids.Should().Contain(gone.ToString(), because: "a stored id is never dropped silently");
	}

	#endregion

	#region TC-U-22 Collisions

	[Test]
	[Description("A printable bound in another editable package is refused, naming that package.")]
	public void Bind_Should_Refuse_A_Printable_Bound_In_Another_Editable_Package() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_env.AddBinding(_env.OtherEditable, ReportSchema, ReportContact, [printable.Id]);

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		message.Should().Contain($"already bound in package '{FakeEnvironment.OtherEditableName}', which is editable",
			because: "the refusal names the other editable package");
		AssertNoSave();
	}

	[Test]
	[Description("A table part bound in another editable package is refused, naming that package.")]
	public void Bind_Should_Refuse_A_Table_Part_Bound_In_Another_Editable_Package() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		PrintableTablePartRow part = _env.AddTablePart(printable, "Activities");
		_env.AddBinding(_env.OtherEditable, TableSchema, TableContact, [part.Id]);

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		message.Should().Contain("table part 'Activities'", because: "the refusal names the table part")
			.And.Contain($"package '{FakeEnvironment.OtherEditableName}'", because: "the refusal names the other package");
		AssertNoSave();
	}

	[Test]
	[Description("A printable named by id and bound only in a non-editable package is allowed when the target depends on that package.")]
	public void Bind_Should_Allow_A_Product_Printable_With_The_Dependency() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contract");
		_env.AddBinding(_env.Product, ReportSchema, "SysModuleReport_Contract", [printable.Id]);
		_env.Closure.Add(_env.Product);

		// Act
		PrintableBindingReceipt receipt = BindIds(printable.Id);

		// Assert
		_env.Saves.Single().Ids.Should().Equal([printable.Id.ToString()], because: "the dependency orders the install");
		receipt.Bindings.Should().ContainSingle(because: "the printable is bound");
	}

	[Test]
	[Description("A printable named by id and bound only in a non-editable package the target does not depend on is refused, naming the missing package.")]
	public void Bind_Should_Refuse_A_Product_Printable_Without_The_Dependency() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contract");
		_env.AddBinding(_env.Product, ReportSchema, "SysModuleReport_Contract", [printable.Id]);

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		message.Should().StartWith($"Printable 'Contract' ({printable.Id}) is bound only in non-editable package(s) '{FakeEnvironment.ProductName}'",
			because: "the refusal leads with the printable and names the missing dependency")
			.And.Contain($"Add a dependency of '{FakeEnvironment.TargetName}' on '{FakeEnvironment.ProductName}'",
				because: "the refusal names the remedy");
		AssertNoSave();
	}

	[TestCase("Creatio", 0)]
	[TestCase(Maintainer, 1)]
	[Description("A non-editable target is refused before any save, with the reason.")]
	public void Bind_Should_Refuse_A_Non_Editable_Target(string maintainer, int installType) {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_env.SetTarget(maintainer, installType);

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		message.Should().StartWith($"Package '{FakeEnvironment.TargetName}' is not editable:", because: "the refusal names the target")
			.And.Contain("is foreign", because: "the shared check's reason is included");
		AssertNoSave();
		_reader.DidNotReceiveWithAnyArgs().ReadDependencyClosure(default);
	}

	[Test]
	[Description("An unknown target package is refused before any other read.")]
	public void Bind_Should_Refuse_An_Unknown_Target() {
		// Arrange
		BindPrintableRequest request = new("UsrMissing", [Guid.NewGuid().ToString()], null);

		// Act
		string message = RefusalOf(() => _binder.Bind(request));

		// Assert
		message.Should().Contain("Package 'UsrMissing' was not found", because: "the refusal names the package");
		AssertNoSave();
	}

	#endregion

	#region TC-U-24 Column check at the binder

	[Test]
	[Description("A column-check error refuses the call before any save, and the columns each save sends are checked for both schemas.")]
	public void Bind_Should_Refuse_A_Column_Check_Error_Before_Any_Save() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_env.AddTablePart(printable, "Activities");
		_columnCheck.Check(Arg.Any<PrintableCheckScope>(), Arg.Any<PrintableRow>(),
				Arg.Any<IReadOnlyList<PrintableTablePartRow>>(), Arg.Any<PrintableColumnReferenceSet>(),
				Arg.Any<PrintableColumnCheckSession>())
			.Returns(new PrintableColumnCheckResult(["field 'X': column 'Contact.UsrX' is not available; it is defined in 'UsrOther'."], []));

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		message.Should().Contain("column 'Contact.UsrX'", because: "the refusal carries the column-check error")
			.And.EndWith(NothingChanged, because: "no save ran");
		AssertNoSave();
		_columnCheck.Received(1).CheckBoundColumns(Arg.Is<PrintableCheckScope>(scope => scope.Target.UId == FakeEnvironment.TargetUId),
			ReportSchema, Arg.Is<IReadOnlyCollection<string>>(columns => SameColumns(columns, ExpectedReportColumns)),
			Arg.Any<PrintableColumnCheckSession>());
		_columnCheck.Received(1).CheckBoundColumns(Arg.Any<PrintableCheckScope>(), TableSchema,
			Arg.Is<IReadOnlyCollection<string>>(columns => SameColumns(columns, ExpectedTableColumns)),
			Arg.Any<PrintableColumnCheckSession>());
	}

	[Test]
	[Description("Column-check warnings reach the receipt, and one check session is shared by every printable of the call.")]
	public void Bind_Should_Pass_Column_Check_Warnings_And_Share_One_Session() {
		// Arrange
		PrintableRow first = _env.AddPrintable("First card");
		PrintableRow second = _env.AddPrintable("Second card");
		_columnCheck.Check(Arg.Any<PrintableCheckScope>(), Arg.Any<PrintableRow>(),
				Arg.Any<IReadOnlyList<PrintableTablePartRow>>(), Arg.Any<PrintableColumnReferenceSet>(),
				Arg.Any<PrintableColumnCheckSession>())
			.Returns(new PrintableColumnCheckResult([], ["column 1234 was not found"]));

		// Act
		PrintableBindingReceipt receipt = BindIds(first.Id, second.Id);

		// Assert
		receipt.Warnings.Should().ContainSingle(warning => warning == "column 1234 was not found",
			because: "a column-check warning is reported once");
		PrintableColumnCheckSession[] sessions = _columnCheck.ReceivedCalls()
			.SelectMany(call => call.GetArguments()).OfType<PrintableColumnCheckSession>().Distinct().ToArray();
		sessions.Should().ContainSingle(because: "designer reads are cached per call");
	}

	#endregion

	#region TC-U-25 Pre-checks and dependencies

	[Test]
	[Description("A module row not bound in the target or its dependency closure is refused before any save, naming the module.")]
	public void Bind_Should_Refuse_An_Unbound_Module_Before_Any_Save() {
		// Arrange
		Guid moduleId = Guid.NewGuid();
		PrintableRow printable = _env.AddPrintable("Contact card", moduleId: moduleId);

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		message.Should().Contain($"(module {moduleId})", because: "the refusal names the module")
			.And.Contain("Bind the SysModule row", because: "the refusal names the remedy");
		AssertNoSave();
		_reader.Received().ReadSnapshotRowIds("SysModule", FakeEnvironment.ColumnUId("SysModule", "Id"),
			Arg.Is<IReadOnlyCollection<Guid>>(packages => packages.Contains(FakeEnvironment.TargetUId)));
	}

	[Test]
	[Description("AutoAddPackageDependenciesValidateException from the first save is a refusal with the dependency list and the dependency difference.")]
	public void Bind_Should_Report_An_Auto_Add_Dependencies_Refusal() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_env.DependencyReads.Add(["CrtBase", "CrtOrder"]);
		_env.OnSave = save => {
			if (save.Name == ReportContact) {
				throw new InvalidOperationException(
					"Terrasoft.Core.AutoAddPackageDependenciesValidateException: package 'UsrTarget' needs 'CrtOrder'.");
			}
		};

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		message.Should().StartWith("The environment refused to add the package dependencies", because: "the lead names the refusal")
			.And.Contain("needs 'CrtOrder'", because: "the platform's dependency list is quoted")
			.And.Contain($"The environment changed the dependencies of '{FakeEnvironment.TargetName}': added 'CrtOrder'.",
				because: "the dependency difference is listed")
			.And.NotContain(NothingChanged, because: "a save was sent and a dependency changed");
		_writer.DidNotReceiveWithAnyArgs().DeleteBinding(default, default);
	}

	[Test]
	[Description("The dependencies are read before and after the saves, and the difference is listed in the receipt.")]
	public void Bind_Should_List_The_Dependency_Difference_In_The_Receipt() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_env.DependencyReads.Add(["CrtOrder"]);

		// Act
		PrintableBindingReceipt receipt = BindIds(printable.Id);

		// Assert
		receipt.DependenciesAdded.Should().Equal(["CrtOrder"], because: "the environment added a dependency during the save");
		receipt.DependenciesRemoved.Should().Equal(["CrtBase"], because: "a dependency that disappeared is listed too");
		_reader.Received(2).ReadDirectDependencyNames(FakeEnvironment.TargetUId);
	}

	#endregion

	#region TC-U-26 Failure part-way

	[Test]
	[Description("Save 1's own post-save check fails after save 1 created the binding: the binding is deleted and the message names the missing column.")]
	public void Bind_Should_Delete_A_Created_Binding_When_Its_Own_Check_Fails() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_env.AddTablePart(printable, "Activities");
		_env.DropAfterSave[ReportContact] = "FileName";

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		_writer.Received(1).DeleteBinding(Arg.Is<PackageRef>(package => package.UId == FakeEnvironment.TargetUId), ReportContact);
		_env.Saves.Select(save => save.Name).Should().Equal([ReportContact], because: "the table binding is never saved after the failure");
		message.Should().Contain("column(s) 'FileName' are not stored", because: "the cause is named")
			.And.Contain($"'{ReportContact}' created by this call were deleted", because: "the cleanup is named")
			.And.Contain("No package dependency changed.", because: "every failure states the dependency difference")
			.And.NotContain(NothingChanged, because: "a save ran");
	}

	[Test]
	[Description("The second save fails after the first binding was created: the first binding is deleted.")]
	public void Bind_Should_Delete_The_Created_Report_Binding_When_The_Table_Save_Fails() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_env.AddTablePart(printable, "Activities");
		_env.OnSave = save => {
			if (save.Name == TableContact) {
				throw new InvalidOperationException("SaveSchema failed");
			}
		};

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		_writer.Received(1).DeleteBinding(Arg.Any<PackageRef>(), ReportContact);
		_writer.DidNotReceive().DeleteBinding(Arg.Any<PackageRef>(), TableContact);
		message.Should().StartWith($"Binding '{TableContact}' of package '{FakeEnvironment.TargetName}' failed at the save of the table parts: SaveSchema failed.",
			because: "the lead names the binding, the step and the cause")
			.And.NotContain(NothingChanged, because: "a save ran");
	}

	[Test]
	[Description("The first binding existed before: it is kept, and the message names it, the binding that was not saved, and the export warning.")]
	public void Bind_Should_Keep_An_Existing_Report_Binding_When_The_Table_Save_Fails() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_env.AddTablePart(printable, "Activities");
		_env.AddBinding(_env.Target, ReportSchema, ReportContact, [printable.Id], FakeEnvironment.FullShape(ReportSchema));
		_env.OnSave = save => {
			if (save.Name == TableContact) {
				throw new InvalidOperationException("SaveSchema failed");
			}
		};

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		_writer.DidNotReceiveWithAnyArgs().DeleteBinding(default, default);
		message.Should().Contain($"'{ReportContact}' existed before and were saved, so they were kept", because: "the kept binding is named")
			.And.Contain($"binding '{TableContact}' was not saved", because: "the unsaved binding is named")
			.And.Contain(DoNotExport, because: "the package must not be exported in this state");
	}

	[Test]
	[Description("When the delete fails too, the message names both failures and delete-data-binding-db.")]
	public void Bind_Should_Name_Both_Failures_When_The_Delete_Fails() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_env.AddTablePart(printable, "Activities");
		_env.OnSave = save => {
			if (save.Name == TableContact) {
				throw new InvalidOperationException("SaveSchema failed");
			}
		};
		_env.DeleteFailure = "delete refused";

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		message.Should().Contain("SaveSchema failed", because: "the save failure is named")
			.And.Contain($"binding '{ReportContact}': delete refused", because: "the delete failure is named")
			.And.Contain($"delete-data-binding-db --package {FakeEnvironment.TargetName}", because: "the remedy command is named")
			.And.Contain(DoNotExport, because: "the package must not be exported with a half pair");
	}

	[Test]
	[Description("Each failure lists the dependency difference the environment made during the saves.")]
	public void Bind_Should_List_The_Dependency_Difference_In_A_Failure() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_env.AddTablePart(printable, "Activities");
		_env.DependencyReads.Add(["CrtBase", "CrtOrder"]);
		_env.OnSave = save => {
			if (save.Name == TableContact) {
				throw new InvalidOperationException("SaveSchema failed");
			}
		};

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		message.Should().EndWith($"The environment changed the dependencies of '{FakeEnvironment.TargetName}': added 'CrtOrder'.",
			because: "the dependency difference closes every failure");
	}

	[Test]
	[Description("A cancellation requested during save 1 does not stop save 2 or the post-check.")]
	public void Bind_Should_Ignore_A_Cancellation_After_The_First_Save() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_env.AddTablePart(printable, "Activities");
		using CancellationTokenSource cancellation = new();
		_env.OnSave = save => {
			if (save.Name == ReportContact) {
				cancellation.Cancel();
			}
		};

		// Act
		PrintableBindingReceipt receipt = _binder.Bind(
			new BindPrintableRequest(FakeEnvironment.TargetName, [printable.Id.ToString()], null), cancellation.Token);

		// Assert
		_env.Saves.Select(save => save.Name).Should().Equal([ReportContact, TableContact],
			because: "stopping between the saves would leave half a pair");
		receipt.Bindings.Single().TableBinding.Should().Be(TableContact, because: "the call completed");
	}

	[Test]
	[Description("A cancellation requested before the first save is honored and nothing is saved.")]
	public void Bind_Should_Honor_A_Cancellation_Before_The_First_Save() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		using CancellationTokenSource cancellation = new();
		cancellation.Cancel();

		// Act
		Action act = () => _binder.Bind(new BindPrintableRequest(FakeEnvironment.TargetName, [printable.Id.ToString()], null),
			cancellation.Token);

		// Assert
		act.Should().Throw<OperationCanceledException>(because: "cancellation is honored until the first save");
		AssertNoSave();
	}

	#endregion

	#region TC-U-27 Post-check and result

	[Test]
	[Description("A snapshot without the template file of a printable fails the post-check, and the bindings this call created are deleted.")]
	public void Bind_Should_Fail_When_The_Snapshot_Has_No_File() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_env.AddTablePart(printable, "Activities");
		_env.SnapshotWithoutFile.Add(printable.Id);

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		message.Should().Contain("failed at the check after the saves", because: "the step is named")
			.And.Contain($"holds no template file for printable 'Contact card' ({printable.Id})", because: "the cause is named");
		_writer.Received(1).DeleteBinding(Arg.Any<PackageRef>(), TableContact);
		_writer.Received(1).DeleteBinding(Arg.Any<PackageRef>(), ReportContact);
	}

	[Test]
	[Description("A table part missing from the table binding's snapshot fails the post-check.")]
	public void Bind_Should_Fail_When_A_Table_Part_Is_Not_In_The_Snapshot() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		PrintableTablePartRow part = _env.AddTablePart(printable, "Activities");
		_env.SnapshotMissingRows.Add(part.Id);

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		message.Should().Contain($"'Activities ({part.Id})' are not in the snapshot of binding '{TableContact}'",
			because: "the unbound table part is named");
	}

	[Test]
	[Description("A snapshot template whose hash differs from the downloaded one fails with 'changed during the run'.")]
	public void Bind_Should_Fail_When_The_Template_Changed_During_The_Run() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_env.SnapshotTemplates[printable.Id] = Encoding.UTF8.GetBytes("another template");

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		message.Should().Contain("changed during the run", because: "the mismatch message names the race");
		_env.ReadSnapshotCalls.Should().Contain(call => call.Binding == ReportContact
			&& call.FileColumnUId == FakeEnvironment.ColumnUId(ReportSchema, "File")
			&& call.IdColumnUId == FakeEnvironment.ColumnUId(ReportSchema, "Id"),
			because: "the post-check reads the report snapshot by its Id and File column UIds");
	}

	[Test]
	[Description("The receipt names the package, the binding pair, the printables with their table-part count, the bound count, the ISO 8601 ModifiedOn values, the dependency difference and the warnings.")]
	public void Bind_Should_Return_The_Receipt_Fields() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_env.AddTablePart(printable, "Activities");
		_env.AddTablePart(printable, "Calls");

		// Act
		PrintableBindingReceipt receipt = BindIds(printable.Id);

		// Assert
		receipt.Package.Should().Be(FakeEnvironment.TargetName, because: "the receipt names the target");
		EntityPrintableBinding binding = receipt.Bindings.Should().ContainSingle(because: "one entity was bound").Subject;
		binding.Should().BeEquivalentTo(new EntityPrintableBinding("Contact", ReportContact, TableContact,
				[new BoundPrintable(printable.Id, "Contact card", 2, PrintableTestData.Sha256(_env.Templates[printable.Id]))],
				1, "2025-12-09T10:00:00Z", "2025-12-09T10:01:00Z"),
			because: "the receipt carries the binding names, the printables with the stored template's hash, the count and "
				+ "the converted ModifiedOn values");
		receipt.DependenciesAdded.Should().BeEmpty(because: "no dependency changed");
		receipt.DependenciesRemoved.Should().BeEmpty(because: "no dependency changed");
		receipt.Warnings.Should().BeEmpty(because: "a clean bind has no warnings");
	}

	[TestCase("/Date(1765274400000)/", "2025-12-09T10:00:00Z")]
	[TestCase("/Date(1765274400000+0200)/", "2025-12-09T10:00:00Z")]
	[TestCase("2025-12-09T10:00:00", "2025-12-09T10:00:00")]
	[TestCase("", "")]
	[TestCase(null, null)]
	[Description("A snapshot's /Date(ms)/ ModifiedOn becomes ISO 8601 UTC, and any other value passes through unchanged.")]
	public void FormatModifiedOn_Should_Convert_The_Snapshot_Date(string raw, string expected) {
		// Arrange
		string formatted;

		// Act
		formatted = PrintableBinder.FormatModifiedOn(raw);

		// Assert
		formatted.Should().Be(expected, because: "the receipt carries an ISO 8601 UTC time or the raw value");
	}

	[Test]
	[Description("Execute returns 0 and logs the receipt as JSON on success.")]
	public void Execute_Should_Return_Zero_On_Success() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		BindPrintableOptions options = new() { PackageName = FakeEnvironment.TargetName, PrintableIds = [printable.Id.ToString()] };

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(0, because: "the binding succeeded");
		_logger.Received(1).WriteInfo(Arg.Is<string>(text => text.Contains($"\"report-binding\":\"{ReportContact}\"")
			&& text.Contains("\"package\":\"UsrTarget\"")));
	}

	[Test]
	[Description("Execute returns 1 and logs the refusal message as an error.")]
	public void Execute_Should_Return_One_On_Refusal() {
		// Arrange
		BindPrintableOptions options = new() { PackageName = FakeEnvironment.TargetName, EntityName = "Order" };

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(1, because: "the call was refused");
		_logger.Received(1).WriteError(Arg.Is<string>(text => text.Contains("No MS Word printable of entity 'Order'")
			&& text.EndsWith(NothingChanged)));
		_logger.DidNotReceiveWithAnyArgs().WriteInfo(default);
	}

	[Test]
	[Description("Warnings the binding writer reports for a save, such as the platform's already-bound warning, are added to the receipt; the log is not read.")]
	public void Command_Bind_Should_Add_Save_Warnings_To_The_Receipt() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_logMessages.Add(new WarningMessage("logged before the call"));
		_env.OnSave = save => save.Warnings.Add("The record is already bound in package CrtBase.");
		BindPrintableOptions options = new() { PackageName = FakeEnvironment.TargetName, PrintableIds = [printable.Id.ToString()] };

		// Act
		PrintableBindingReceipt receipt = _command.Bind(options);

		// Assert
		receipt.Warnings.Should().Contain("The record is already bound in package CrtBase.",
			because: "a platform save warning reaches a caller that reads only the receipt");
		receipt.Warnings.Should().NotContain("logged before the call", because: "the receipt does not read the log");
	}

	#endregion

	#region Shared bindings, rollback ownership and pre-save refusals

	[Test]
	[Description("Two entities whose printables share one existing report binding and one existing table binding of the target send the union of the stored and the selected ids in every save through them.")]
	public void Bind_Should_Send_The_Union_Of_Ids_Through_Bindings_Two_Entities_Share() {
		// Arrange
		PrintableRow contactFirst = _env.AddPrintable("Contact first");
		PrintableRow contactSecond = _env.AddPrintable("Contact second");
		PrintableRow account = _env.AddPrintable("Account card", entity: "Account");
		PrintableTablePartRow contactFirstPart = _env.AddTablePart(contactFirst, "Activities");
		PrintableTablePartRow contactSecondPart = _env.AddTablePart(contactSecond, "Calls");
		PrintableTablePartRow accountPart = _env.AddTablePart(account, "Contacts");
		_env.AddBinding(_env.Target, ReportSchema, "UsrSharedReports", [contactFirst.Id, account.Id],
			FakeEnvironment.FullShape(ReportSchema));
		_env.AddBinding(_env.Target, TableSchema, "UsrSharedTables", [contactFirstPart.Id, accountPart.Id],
			FakeEnvironment.FullShape(TableSchema));
		string[] expectedReportIds = [contactFirst.Id.ToString(), account.Id.ToString(), contactSecond.Id.ToString()];
		string[] expectedTableIds = [contactFirstPart.Id.ToString(), accountPart.Id.ToString(), contactSecondPart.Id.ToString()];

		// Act
		PrintableBindingReceipt receipt = BindIds(contactFirst.Id, contactSecond.Id, account.Id);

		// Assert
		List<SaveCall> reportSaves = _env.Saves.Where(save => save.Name == "UsrSharedReports").ToList();
		reportSaves.Should().HaveCount(2, because: "each entity saves its report binding, and both reuse the shared one");
		reportSaves.Should().AllSatisfy(save => save.Ids.Should().Equal(expectedReportIds,
			because: "every save through the shared report binding sends the stored ids plus every selected id"));
		List<SaveCall> tableSaves = _env.Saves.Where(save => save.Name == "UsrSharedTables").ToList();
		tableSaves.Should().HaveCount(2, because: "each entity saves its table binding, and both reuse the shared one");
		tableSaves.Should().AllSatisfy(save => save.Ids.Should().Equal(expectedTableIds,
			because: "every save through the shared table binding sends the stored ids plus every selected table part"));
		receipt.Bindings.Select(binding => binding.Entity).Should().Equal(["Contact", "Account"],
			because: "both entities were bound");
	}

	[Test]
	[Description("A column a reused binding stores outside the D5 set is checked with the D5 columns, and a column-check error on it refuses the call before any save.")]
	public void Bind_Should_Check_A_Stored_Extra_Column_And_Refuse_Its_Error_Before_Any_Save() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		StoredBindingShape stored = new(0, [
			.. FakeEnvironment.FullShape(ReportSchema).Columns,
			FakeEnvironment.Stored(ReportSchema, "UsrPrintMode")
		]);
		_env.AddBinding(_env.Target, ReportSchema, ReportContact, [printable.Id], stored);
		_columnCheck.CheckBoundColumns(Arg.Any<PrintableCheckScope>(), ReportSchema,
				Arg.Is<IReadOnlyCollection<string>>(columns => columns.Contains("UsrPrintMode")),
				Arg.Any<PrintableColumnCheckSession>())
			.Returns(new PrintableColumnCheckResult(
				["binding of 'SysModuleReport': bound column 'SysModuleReport.UsrPrintMode' is not available; it is defined in 'UsrOther'."],
				[]));

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		_columnCheck.Received(1).CheckBoundColumns(Arg.Any<PrintableCheckScope>(), ReportSchema,
			Arg.Is<IReadOnlyCollection<string>>(columns => SameColumns(columns, ExpectedReportColumns.Append("UsrPrintMode"))),
			Arg.Any<PrintableColumnCheckSession>());
		message.Should().Contain("'SysModuleReport.UsrPrintMode'", because: "the refusal carries the error on the stored column")
			.And.EndWith(NothingChanged, because: "the refusal comes before any save");
		AssertNoSave();
	}

	[Test]
	[Description("The table save fails after the report binding was created, and the package now registers another binding under that name: it is not deleted, and the message says it is no longer the one this call created.")]
	public void Bind_Should_Not_Delete_A_Created_Binding_That_Was_Replaced() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_env.AddTablePart(printable, "Activities");
		_env.OnSave = save => {
			if (save.Name == TableContact) {
				_env.Bindings.RemoveAll(binding => binding.Name == ReportContact);
				_env.AddBinding(_env.Target, ReportSchema, ReportContact, [printable.Id]);
				throw new InvalidOperationException("SaveSchema failed");
			}
		};

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		_writer.DidNotReceiveWithAnyArgs().DeleteBinding(default, default);
		message.Should().Contain($"binding '{ReportContact}' is no longer the one this call created",
				because: "a binding another run replaced is not this call's to delete")
			.And.Contain($"delete-data-binding-db --package {FakeEnvironment.TargetName}", because: "the remedy command is named")
			.And.NotContain("created by this call were deleted", because: "nothing was deleted");
	}

	[Test]
	[Description("The table save fails after the report binding was created, and the package no longer registers it: no delete is sent, and the binding is reported as no longer in the package, not as deleted.")]
	public void Bind_Should_Report_A_Created_Binding_That_Is_Already_Gone_As_Gone() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_env.AddTablePart(printable, "Activities");
		_env.OnSave = save => {
			if (save.Name == TableContact) {
				_env.Bindings.RemoveAll(binding => binding.Name == ReportContact);
				throw new InvalidOperationException("SaveSchema failed");
			}
		};

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		_writer.DidNotReceiveWithAnyArgs().DeleteBinding(default, default);
		message.Should().Contain($"Binding(s) '{ReportContact}' created by this call were no longer in the package, so "
				+ "nothing was deleted.", because: "a created binding the package no longer registers needs no delete")
			.And.NotContain("created by this call were deleted", because: "clio deleted nothing")
			.And.NotContain("is no longer the one this call created", because: "no other binding took its name");
	}

	[Test]
	[Description("The create save of the report binding throws, but the package registers the binding afterwards: the message says it may have been committed and names delete-data-binding-db, and no delete is sent.")]
	public void Bind_Should_Report_A_Create_Save_That_May_Have_Been_Committed() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_env.OnSave = save => {
			if (save.Name == ReportContact) {
				_env.AddBinding(_env.Target, ReportSchema, ReportContact, [printable.Id]);
				throw new InvalidOperationException("The request timed out");
			}
		};

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		_writer.DidNotReceiveWithAnyArgs().DeleteBinding(default, default);
		message.Should().Contain($"Binding '{ReportContact}' exists in package '{FakeEnvironment.TargetName}' now",
				because: "the binding the failed save may have created is named")
			.And.Contain("may have been committed", because: "the message says why it is not deleted")
			.And.Contain($"delete-data-binding-db --package {FakeEnvironment.TargetName} --binding-name {ReportContact}",
				because: "the remedy command is named with the binding")
			.And.Contain(DoNotExport, because: "the package must not be exported in this state");
	}

	[Test]
	[Description("A template that is not a .docx document is refused before any save, quoting the start of the bytes.")]
	public void Bind_Should_Refuse_A_Template_That_Is_Not_A_Docx() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_env.Templates[printable.Id] = Encoding.UTF8.GetBytes("<html><body>Error</body></html>");

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		message.Should().Contain($"'Contact card' ({printable.Id}) starts with \"<html><body>Error</body></html>\"",
				because: "the refusal names the printable and quotes the start of its template")
			.And.Contain("is not a .docx document", because: "the refusal names the cause")
			.And.EndWith(NothingChanged, because: "the refusal comes before any save");
		AssertNoSave();
	}

	[Test]
	[Description("A D5 column whose runtime type is HashText (23) on this environment is refused for a new binding before any save.")]
	public void Bind_Should_Refuse_A_D5_Column_Retyped_HashText_On_A_New_Binding() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_env.RetypedColumns[(ReportSchema, "FileName")] = 23;

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		message.Should().Contain($"Binding '{ReportContact}' stores column 'FileName' of runtime type HashText",
				because: "the refusal names the binding, the column and its runtime type")
			.And.EndWith(NothingChanged, because: "the refusal comes before any save");
		AssertNoSave();
	}

	[Test]
	[Description("When the dependency read after every save throws, the command still returns the receipt with exit code 0 and a warning that the dependencies could not be read afterwards.")]
	public void Execute_Should_Return_The_Receipt_When_The_Dependency_Read_After_The_Saves_Fails() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_reader.ReadDirectDependencyNames(Arg.Any<Guid>()).Returns(
			_ => ["CrtBase"],
			_ => throw new InvalidOperationException("dependency read failed"));
		BindPrintableOptions options = new() { PackageName = FakeEnvironment.TargetName, PrintableIds = [printable.Id.ToString()] };

		// Act
		int exitCode = _command.Execute(options);

		// Assert
		exitCode.Should().Be(0, because: "every binding was saved; only the read afterwards failed");
		_env.Saves.Should().ContainSingle(because: "the report binding was saved");
		_logger.Received(1).WriteInfo(Arg.Is<string>(text => text.Contains($"\"report-binding\":\"{ReportContact}\"")
			&& text.Contains("could not be read afterwards: dependency read failed")));
		_logger.DidNotReceiveWithAnyArgs().WriteError(default);
	}

	[Test]
	[Description("A cancellation requested after the pre-checks and before the template download stops the call before any template is read or any save is sent.")]
	public void Bind_Should_Honor_A_Cancellation_Before_The_Template_Download() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		using CancellationTokenSource cancellation = new();
		_columnCheck.CheckBoundColumns(Arg.Any<PrintableCheckScope>(), Arg.Any<string>(),
				Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<PrintableColumnCheckSession>())
			.Returns(_ => {
				cancellation.Cancel();
				return new PrintableColumnCheckResult([], []);
			});

		// Act
		Action act = () => _binder.Bind(new BindPrintableRequest(FakeEnvironment.TargetName, [printable.Id.ToString()], null),
			cancellation.Token);

		// Assert
		act.Should().Throw<OperationCanceledException>(because: "cancellation is honored until the first save");
		_reader.DidNotReceive().ReadTemplate(Arg.Any<Guid>());
		AssertNoSave();
	}

	[Test]
	[Description("A cancellation requested while the first template downloads stops the call before the next template and before any save.")]
	public void Bind_Should_Honor_A_Cancellation_Between_Template_Downloads() {
		// Arrange
		PrintableRow first = _env.AddPrintable("First card");
		PrintableRow second = _env.AddPrintable("Second card");
		using CancellationTokenSource cancellation = new();
		byte[] firstTemplate = _env.Templates[first.Id];
		_reader.ReadTemplate(first.Id).Returns(_ => {
			cancellation.Cancel();
			return firstTemplate;
		});

		// Act
		Action act = () => _binder.Bind(new BindPrintableRequest(FakeEnvironment.TargetName,
			[first.Id.ToString(), second.Id.ToString()], null), cancellation.Token);

		// Assert
		act.Should().Throw<OperationCanceledException>(because: "cancellation is checked before each template download");
		_reader.DidNotReceive().ReadTemplate(second.Id);
		AssertNoSave();
	}

	#endregion

	#region Carried printables and the Maintainer read

	[Test]
	[Description("A re-run for one printable lists, under carried-printables, the printables the reused binding already held, with the hash of the template the binding now stores.")]
	public void Bind_Should_List_The_Printables_The_Binding_Already_Held() {
		// Arrange
		PrintableRow earlier = _env.AddPrintable("Earlier card");
		PrintableRow added = _env.AddPrintable("Added card");
		_env.AddBinding(_env.Target, ReportSchema, ReportContact, [earlier.Id], FakeEnvironment.FullShape(ReportSchema));

		// Act
		PrintableBindingReceipt receipt = BindIds(added.Id);

		// Assert
		EntityPrintableBinding binding = receipt.Bindings.Should().ContainSingle(because: "one entity was bound").Subject;
		binding.Printables.Select(printable => printable.Id).Should().Equal([added.Id],
			because: "printables lists only the selected printables");
		binding.CarriedPrintables.Should().BeEquivalentTo(
			[new CarriedPrintable(earlier.Id, "Earlier card", PrintableTestData.Sha256(_env.Templates[earlier.Id]))],
			because: "the save re-snapshots the earlier printable, so the receipt names it with its stored template's hash");
	}

	[Test]
	[Description("A clean bind into a new binding carries no printable and reads no other printable rows.")]
	public void Bind_Should_Carry_Nothing_Into_A_New_Binding() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");

		// Act
		PrintableBindingReceipt receipt = BindIds(printable.Id);

		// Assert
		receipt.Bindings.Single().CarriedPrintables.Should().BeEmpty(because: "a new binding holds only the selected printable");
		_reader.Received(1).ReadPrintables(Arg.Any<IReadOnlyCollection<Guid>>());
	}

	[Test]
	[Description("A printable of another type held by the reused binding is re-saved as it is with a warning, and its template is neither read nor checked.")]
	public void Bind_Should_Warn_About_A_Held_Printable_Of_Another_Type() {
		// Arrange
		PrintableRow excel = _env.AddPrintable("Contact excel", typeId: OtherTypeId);
		PrintableRow added = _env.AddPrintable("Added card");
		_env.Templates[excel.Id] = [];
		_env.AddBinding(_env.Target, ReportSchema, ReportContact, [excel.Id], FakeEnvironment.FullShape(ReportSchema));

		// Act
		PrintableBindingReceipt receipt = BindIds(added.Id);

		// Assert
		receipt.Bindings.Single().CarriedPrintables.Should().BeEmpty(
			because: "only MS Word printables are checked and listed as carried");
		receipt.Warnings.Should().ContainSingle(warning => warning.Contains("are not MS Word printables"),
				because: "the caller learns that the save ships the other printable as it is")
			.Which.Should().Contain(excel.Id.ToString(), because: "the warning names the printable");
		_reader.DidNotReceive().ReadTemplate(excel.Id);
	}

	[Test]
	[Description("A failed read of a carried printable's template refuses the call before any save, naming the printable and its binding.")]
	public void Bind_Should_Name_The_Carried_Printable_Whose_Template_Cannot_Be_Read() {
		// Arrange
		PrintableRow earlier = _env.AddPrintable("Earlier card");
		PrintableRow added = _env.AddPrintable("Added card");
		_env.AddBinding(_env.Target, ReportSchema, ReportContact, [earlier.Id], FakeEnvironment.FullShape(ReportSchema));
		_reader.ReadTemplate(earlier.Id).Returns(_ => throw new InvalidOperationException("download failed."));

		// Act
		string message = RefusalOf(() => BindIds(added.Id));

		// Assert
		message.Should().Contain($"'Earlier card' ({earlier.Id})", because: "the refusal names the carried printable")
			.And.Contain($"binding '{ReportContact}'", because: "the refusal names the binding that holds it")
			.And.Contain("could not be read: download failed.", because: "the refusal keeps the cause")
			.And.EndWith(NothingChanged, because: "the refusal comes before any save");
		AssertNoSave();
	}

	[Test]
	[Description("A printable held by a report binding two entities share is listed as carried once, by the entity whose save comes last.")]
	public void Bind_Should_List_A_Printable_Held_By_A_Shared_Binding_Once() {
		// Arrange
		PrintableRow contact = _env.AddPrintable("Contact card");
		PrintableRow held = _env.AddPrintable("Held card");
		PrintableRow account = _env.AddPrintable("Account card", entity: "Account");
		_env.AddBinding(_env.Target, ReportSchema, "UsrSharedReports", [contact.Id, held.Id, account.Id],
			FakeEnvironment.FullShape(ReportSchema));

		// Act
		PrintableBindingReceipt receipt = BindIds(contact.Id, account.Id);

		// Assert
		receipt.Bindings.Should().HaveCount(2, because: "two entities were bound");
		receipt.Bindings.SelectMany(binding => binding.CarriedPrintables).Select(printable => printable.Id)
			.Should().Equal([held.Id], because: "the shared binding's held printable is listed once");
		receipt.Bindings.Last().CarriedPrintables.Should().ContainSingle(
			because: "the last save of the shared binding is the one whose post-check covers the held printable");
	}

	[Test]
	[Description("A shared binding whose later save stores another template for a printable an earlier entity checked fails the post-check, naming that printable.")]
	public void Bind_Should_Fail_When_A_Shared_Binding_Template_Changed_Between_Saves() {
		// Arrange
		PrintableRow contact = _env.AddPrintable("Contact card");
		PrintableRow account = _env.AddPrintable("Account card", entity: "Account");
		_env.AddBinding(_env.Target, ReportSchema, "UsrSharedReports", [contact.Id, account.Id],
			FakeEnvironment.FullShape(ReportSchema));
		// Contact's save comes first; Account's later save of the same binding re-snapshots Contact's row.
		_env.SnapshotTemplates[contact.Id] = Encoding.UTF8.GetBytes("another template");
		_env.SnapshotTemplatesFromReportRead = 2;

		// Act
		string message = RefusalOf(() => BindIds(contact.Id, account.Id));

		// Assert
		message.Should().Contain(
			$"the template of printable 'Contact card' ({contact.Id}) changed during the run",
			because: "the later save re-snapshots the printable the earlier entity checked, and the post-check names it")
			.And.StartWith("Binding 'UsrSharedReports' of package",
				because: "the failure of the post-check names the binding whose save carried the changed template");
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("A printable the reused binding already holds whose template is a PDF or empty refuses the call before any save, naming the binding and the printable.")]
	public void Bind_Should_Refuse_When_A_Carried_Template_Is_Not_A_Docx(bool pdf) {
		// Arrange
		PrintableRow earlier = _env.AddPrintable("Earlier card");
		PrintableRow added = _env.AddPrintable("Added card");
		_env.Templates[earlier.Id] = pdf ? PrintableTestData.Pdf : [];
		_env.AddBinding(_env.Target, ReportSchema, ReportContact, [earlier.Id], FakeEnvironment.FullShape(ReportSchema));

		// Act
		string message = RefusalOf(() => BindIds(added.Id));

		// Assert
		message.Should().Contain($"Binding(s) '{ReportContact}' also hold printables this call did not select",
				because: "the refusal names the binding whose save would carry the printable")
			.And.Contain(pdf ? $"'Earlier card' ({earlier.Id}) starts with [untrusted-source-text begin] \"%PDF-1.7\"" : $"'Earlier card' ({earlier.Id}) has no template",
				because: "the refusal names the carried printable and the cause, fencing bytes the caller did not select as untrusted text")
			.And.Contain("delete-data-binding-db", because: "the refusal names the removal route")
			.And.EndWith(NothingChanged, because: "the refusal comes before any save");
		AssertNoSave();
	}

	[Test]
	[Description("A carried printable whose stored template differs from the one checked fails the post-check with 'changed during the run'.")]
	public void Bind_Should_Fail_When_A_Carried_Template_Changed_During_The_Run() {
		// Arrange
		PrintableRow earlier = _env.AddPrintable("Earlier card");
		PrintableRow added = _env.AddPrintable("Added card");
		_env.AddBinding(_env.Target, ReportSchema, ReportContact, [earlier.Id], FakeEnvironment.FullShape(ReportSchema));
		_env.SnapshotTemplates[earlier.Id] = Encoding.UTF8.GetBytes("another template");

		// Act
		string message = RefusalOf(() => BindIds(added.Id));

		// Assert
		message.Should().Contain($"the template of printable 'Earlier card' ({earlier.Id}) changed during the run",
			because: "the post-check compares the carried printable's stored template with the checked one");
	}

	[Test]
	[Description("A stored id whose printable no longer exists is not read as a carried printable; the gone-id warning stays.")]
	public void Bind_Should_Not_Carry_A_Gone_Printable() {
		// Arrange
		PrintableRow added = _env.AddPrintable("Added card");
		Guid gone = Guid.NewGuid();
		_env.GoneIds.Add(gone);
		_env.AddBinding(_env.Target, ReportSchema, ReportContact, [gone], FakeEnvironment.FullShape(ReportSchema));

		// Act
		PrintableBindingReceipt receipt = BindIds(added.Id);

		// Assert
		receipt.Bindings.Single().CarriedPrintables.Should().BeEmpty(because: "a gone printable has no row to carry");
		receipt.Warnings.Should().Contain(warning => warning.Contains(gone.ToString()),
			because: "the gone id is still reported");
	}

	[Test]
	[Description("A failed read of the Maintainer system setting is refused with the read failure and the missing administrator rights as the usual cause, before any save.")]
	public void Bind_Should_Name_Missing_Rights_When_The_Maintainer_Setting_Cannot_Be_Read() {
		// Arrange
		PrintableRow printable = _env.AddPrintable("Contact card");
		_editability.ReadSystemMaintainer().Returns(_ => throw new InvalidOperationException("SelectQuery failed: denied"));

		// Act
		string message = RefusalOf(() => BindIds(printable.Id));

		// Assert
		message.Should().StartWith($"The Maintainer system setting could not be read, so whether package '{FakeEnvironment.TargetName}' is editable cannot be checked: SelectQuery failed: denied.",
				because: "the refusal names the failing read and its cause")
			.And.Contain("system administrator rights", because: "the usual cause is a user without administrator rights")
			.And.NotContain("The printables could not be read", because: "the generic read message named the wrong read")
			.And.EndWith(NothingChanged, because: "the refusal comes before any save");
		AssertNoSave();
	}

	#endregion

	#region Fake environment

	private sealed record SaveCall(PackageRef Package, string Name, string SchemaName, DataBindingDbSchema Schema,
		IReadOnlyList<string> Ids, Guid? ExistingUId, DataBindingColumnPolicy Policy, int InstallType,
		ICollection<string> Warnings);

	private sealed record SnapshotCall(string Binding, Guid IdColumnUId, Guid FileColumnUId);

	/// <summary>A stateful environment behind the reader and writer substitutes.</summary>
	private sealed class FakeEnvironment {
		internal const string TargetName = "UsrTarget";
		internal const string ProductName = "CrtOrderContractMgmtApp";
		internal const string OtherEditableName = "UsrOther";
		internal static readonly Guid TargetUId = Guid.Parse("50000000-0000-4000-8000-000000000001");

		private static readonly Dictionary<string, (string Name, int Type)[]> RuntimeColumns = new() {
			[ReportSchema] = [
				("Id", 0), ("Caption", 1), ("Type", 10), ("SysEntitySchema", 10), ("SysModule", 10), ("ShowInCard", 12),
				("ShowInSection", 12), ("ConvertInPDF", 12), ("TypeColumnValue", 0), ("MacrosList", 29),
				("MacrosSettings", 30), ("File", 13), ("FileName", 1), ("Description", 1), ("UsrHash", 23),
				("UsrSecret", 24), ("CreatedBy", 10), ("ModifiedBy", 10), ("CreatedOn", 7), ("UsrPrintMode", 4)
			],
			[TableSchema] = [
				("Id", 0), ("SysModuleReport", 10), ("Name", 1), ("Caption", 1), ("ObjectId", 0), ("ReferenceColumn", 1),
				("ReferenceColumnCaption", 1), ("ObjectColumnPath", 1), ("ObjectColumnCaption", 1), ("IsEmptyTableHide", 12),
				("MacrosList", 29), ("MacrosSettings", 30), ("Filter", 13), ("FilterSettings", 30), ("CreatedBy", 10),
				("ModifiedBy", 10)
			],
			["SysModule"] = [("Id", 0), ("Caption", 1)]
		};

		private int _dependencyReadIndex;

		internal PrintablePackageInfo Target { get; private set; } = new(TargetUId, TargetName, Maintainer, 0);
		internal PrintablePackageInfo Product { get; } = new(Guid.Parse("50000000-0000-4000-8000-000000000002"), ProductName, "Creatio", 1);
		internal PrintablePackageInfo OtherEditable { get; } = new(Guid.Parse("50000000-0000-4000-8000-000000000003"), OtherEditableName, Maintainer, 0);
		internal PrintablePackageInfo CrtBase { get; } = new(Guid.Parse("50000000-0000-4000-8000-000000000004"), "CrtBase", "Creatio", 1);
		internal List<PrintablePackageInfo> Closure { get; } = [];
		internal List<PrintableRow> Printables { get; } = [];
		internal List<PrintableTablePartRow> TableParts { get; } = [];
		internal Dictionary<Guid, byte[]> Templates { get; } = [];
		internal Dictionary<Guid, byte[]> SnapshotTemplates { get; } = [];

		/// <summary>The report snapshot read (1-based) from which <see cref="SnapshotTemplates"/> apply.</summary>
		internal int SnapshotTemplatesFromReportRead { get; set; } = 1;
		internal HashSet<Guid> SnapshotWithoutFile { get; } = [];
		internal HashSet<Guid> SnapshotMissingRows { get; } = [];
		internal List<PrintableSchemaBinding> Bindings { get; } = [];
		internal Dictionary<Guid, List<Guid>> BoundIds { get; } = [];
		internal Dictionary<Guid, StoredBindingShape> StoredShapes { get; } = [];
		internal HashSet<Guid> SavedUIds { get; } = [];
		internal Dictionary<string, string> DropAfterSave { get; } = [];
		internal HashSet<Guid> BoundModules { get; } = [];
		internal HashSet<Guid> GoneIds { get; } = [];
		internal List<List<string>> DependencyReads { get; } = [["CrtBase"]];
		internal List<SaveCall> Saves { get; } = [];
		internal List<SnapshotCall> ReadSnapshotCalls { get; } = [];
		internal Action<SaveCall> OnSave { get; set; }
		/// <summary>Runtime data-value types that replace the fixture's, keyed by schema and column.</summary>
		internal Dictionary<(string Schema, string Column), int> RetypedColumns { get; } = [];
		internal string DeleteFailure { get; set; }

		internal FakeEnvironment() {
			Closure.Add(Target);
			Closure.Add(CrtBase);
		}

		internal static Guid ColumnUId(string schema, string column) =>
			new(MD5.HashData(Encoding.UTF8.GetBytes($"{schema}.{column}")));

		internal static int ColumnType(string schema, string column) =>
			RuntimeColumns[schema].Single(entry => entry.Name == column).Type;

		internal static StoredBindingColumn Stored(string schema, string column, bool isKey = false, bool isForceUpdate = false) =>
			new(ColumnUId(schema, column), column, isKey, isForceUpdate);

		/// <summary>The shape a binding this command saved before stores: D5 columns, key Id, the D5 marks.</summary>
		internal static StoredBindingShape FullShape(string schema) {
			string[] columns = schema == ReportSchema ? ExpectedReportColumns : ExpectedTableColumns;
			return new StoredBindingShape(0, columns.Select(name => Stored(schema, name, isKey: name == "Id",
				isForceUpdate: name != "Id" && (schema != ReportSchema || name != "Caption"))).ToList());
		}

		internal void SetTarget(string maintainer, int installType) {
			Closure.Remove(Target);
			Target = Target with { Maintainer = maintainer, InstallType = installType };
			Closure.Insert(0, Target);
		}

		internal PrintableRow AddPrintable(string caption, string entity = "Contact", Guid? moduleId = null,
			string moduleEntity = null, Guid? typeId = null) {
			Guid? moduleEntityUId = moduleEntity is null ? null : Guid.NewGuid();
			PrintableRow row = new(Guid.NewGuid(), caption, typeId ?? MsWordTypeId, entity, moduleId, moduleEntity,
				moduleEntityUId, null, null);
			Printables.Add(row);
			Templates[row.Id] = [.. PrintableTestData.Docx, .. row.Id.ToByteArray()];
			return row;
		}

		internal PrintableTablePartRow AddTablePart(PrintableRow printable, string name) {
			PrintableTablePartRow part = new(Guid.NewGuid(), printable.Id, name, Guid.NewGuid(), null, null, null, null, false, null);
			TableParts.Add(part);
			return part;
		}

		internal Guid AddBinding(PrintablePackageInfo package, string schema, string name, IEnumerable<Guid> ids,
			StoredBindingShape shape = null) {
			Guid uid = Guid.NewGuid();
			Bindings.Add(new PrintableSchemaBinding(uid, name, schema, package));
			BoundIds[uid] = [.. ids];
			if (shape is not null) {
				StoredShapes[uid] = shape;
			}
			return uid;
		}

		private PrintableSchemaBinding TargetBinding(string name) =>
			Bindings.SingleOrDefault(binding => binding.Package.UId == TargetUId && binding.Name == name);

		private DataBindingDbSchema Schema(string name) {
			List<DataBindingSchemaColumn> columns = RuntimeColumns[name]
				.Select(entry => new DataBindingSchemaColumn(ColumnUId(name, entry.Name), entry.Name,
					RetypedColumns.GetValueOrDefault((name, entry.Name), entry.Type), null))
				.ToList();
			return new DataBindingDbSchema(ColumnUId(name, "schema"), name, columns.Select(column => column.Name).ToList(), columns);
		}

		private IReadOnlyList<string> NextDependencies() {
			List<string> names = DependencyReads[Math.Min(_dependencyReadIndex, DependencyReads.Count - 1)];
			_dependencyReadIndex++;
			return names;
		}

		private Guid Save(SaveCall call) {
			Saves.Add(call);
			OnSave?.Invoke(call);
			Guid uid = call.ExistingUId ?? Guid.NewGuid();
			if (call.ExistingUId is null) {
				Bindings.Add(new PrintableSchemaBinding(uid, call.Name, call.SchemaName, Target));
			}
			BoundIds[uid] = call.Ids.Select(Guid.Parse).ToList();
			StoredShapes[uid] = new StoredBindingShape(call.InstallType, call.Schema.SchemaColumns
				.Where(column => !(DropAfterSave.TryGetValue(call.Name, out string dropped) && dropped == column.Name))
				.Select(column => new StoredBindingColumn(column.UId, column.Name,
					call.Policy.KeyColumns.Contains(column.Name), call.Policy.ForceUpdateColumns.Contains(column.Name),
					column.TemplateDataTypeValueUId ?? Guid.Empty))
				.ToList());
			SavedUIds.Add(uid);
			return uid;
		}

		private PrintableBindingSnapshot Snapshot(string bindingName, Guid idColumnUId, Guid fileColumnUId) {
			ReadSnapshotCalls.Add(new SnapshotCall(bindingName, idColumnUId, fileColumnUId));
			PrintableSchemaBinding binding = TargetBinding(bindingName);
			List<Guid> ids = binding is null ? [] : BoundIds[binding.UId].Where(id => !SnapshotMissingRows.Contains(id)).ToList();
			bool replaced = ReadSnapshotCalls.Count(call => call.FileColumnUId != Guid.Empty) >= SnapshotTemplatesFromReportRead;
			Dictionary<Guid, string> hashes = fileColumnUId == Guid.Empty
				? []
				: ids.Where(id => Templates.ContainsKey(id) && !SnapshotWithoutFile.Contains(id))
					.ToDictionary(id => id, id => PrintableTestData.Sha256(
						(replaced ? SnapshotTemplates.GetValueOrDefault(id) : null) ?? Templates[id]));
			string modifiedOn = binding?.SchemaName == TableSchema ? TableModifiedRaw : ReportModifiedRaw;
			return new PrintableBindingSnapshot(modifiedOn, ids, hashes);
		}

		internal void Wire(IPrintableBindingReader reader, IPackageDataBindingWriter writer) {
			reader.ReadPackage(Arg.Any<string>()).Returns(call =>
				new[] { Target, Product, OtherEditable, CrtBase }.FirstOrDefault(package =>
					string.Equals(package.Name, call.Arg<string>(), StringComparison.OrdinalIgnoreCase)));
			reader.ReadDependencyClosure(Arg.Any<PrintablePackageInfo>()).Returns(_ => Closure.ToList());
			reader.ReadDirectDependencyNames(Arg.Any<Guid>()).Returns(_ => NextDependencies());
			reader.ReadPrintables(Arg.Any<IReadOnlyCollection<Guid>>()).Returns(call =>
				Printables.Where(row => call.Arg<IReadOnlyCollection<Guid>>().Contains(row.Id)).ToList());
			reader.ReadMsWordPrintables().Returns(_ => Printables.Where(row => row.TypeId == MsWordTypeId).ToList());
			reader.ReadTableParts(Arg.Any<IReadOnlyCollection<Guid>>()).Returns(call =>
				TableParts.Where(part => call.Arg<IReadOnlyCollection<Guid>>().Contains(part.PrintableId)).ToList());
			reader.ReadTemplate(Arg.Any<Guid>()).Returns(call => Templates.GetValueOrDefault(call.Arg<Guid>()) ?? []);
			reader.ReadBindings(Arg.Any<string>()).Returns(call =>
				Bindings.Where(binding => binding.SchemaName == call.Arg<string>()).ToList());
			reader.ReadBoundIds(Arg.Any<PrintableSchemaBinding>()).Returns(call =>
				BoundIds.GetValueOrDefault(call.Arg<PrintableSchemaBinding>().UId)?.ToList() ?? []);
			reader.ReadSnapshotRowIds(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<IReadOnlyCollection<Guid>>()).Returns(call =>
				call.ArgAt<string>(0) == "SysModule" ? BoundModules.ToList() : []);
			reader.ReadSnapshot(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<Guid>()).Returns(call =>
				Snapshot(call.ArgAt<string>(1), call.ArgAt<Guid>(2), call.ArgAt<Guid>(3)));

			writer.FetchSchema(Arg.Any<string>()).Returns(call => Schema(call.Arg<string>()));
			writer.FindBinding(Arg.Any<Guid>(), Arg.Any<string>()).Returns(call => {
				PrintableSchemaBinding binding = Bindings.SingleOrDefault(candidate =>
					candidate.Package.UId == call.ArgAt<Guid>(0) && candidate.Name == call.ArgAt<string>(1));
				return binding is null ? null : new PackageDataBindingRef(binding.UId, binding.SchemaName);
			});
			writer.ReadStoredShape(Arg.Any<PackageRef>(), Arg.Any<Guid>()).Returns(call =>
				StoredShapes.GetValueOrDefault(call.ArgAt<Guid>(1)));
			writer.FindExistingRowIds(Arg.Any<string>(), Arg.Any<IReadOnlyCollection<Guid>>()).Returns(call =>
				call.ArgAt<IReadOnlyCollection<Guid>>(1).Where(id => !GoneIds.Contains(id)).ToList());
			writer.SaveBindingWithInstallType(Arg.Any<PackageRef>(), Arg.Any<string>(), Arg.Any<DataBindingContent>(),
					Arg.Any<Guid?>(), Arg.Any<DataBindingColumnPolicy>(), Arg.Any<int>(), Arg.Any<ICollection<string>>())
				.Returns(call => {
					DataBindingContent content = call.ArgAt<DataBindingContent>(2);
					return Save(new SaveCall(call.ArgAt<PackageRef>(0), call.ArgAt<string>(1), content.EntitySchemaName,
						content.Schema, content.BoundRecordIds.ToList(), call.ArgAt<Guid?>(3),
						call.ArgAt<DataBindingColumnPolicy>(4), call.ArgAt<int>(5), call.ArgAt<ICollection<string>>(6)));
				});
			writer.When(target => target.DeleteBinding(Arg.Any<PackageRef>(), Arg.Any<string>())).Do(call => {
				if (DeleteFailure is not null) {
					throw new InvalidOperationException(DeleteFailure);
				}
				Bindings.RemoveAll(binding => binding.Package.UId == TargetUId && binding.Name == call.ArgAt<string>(1));
			});
		}
	}

	#endregion
}
