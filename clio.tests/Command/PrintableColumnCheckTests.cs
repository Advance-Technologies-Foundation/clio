using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Property("Module", "Command")]
public sealed class PrintableColumnCheckTests : BaseClioModuleTests {
	private const int GuidType = 0;
	private const int TextType = 1;
	private const int MoneyType = 6;
	private const int LookupType = 10;
	private static readonly Guid MsWordTypeId = Guid.Parse(ListPrintablesCommand.MsWordPrintableTypeId);

	private static readonly PrintablePackageInfo Target = Package(1, "UsrTarget", "Customer", 0);
	private static readonly PrintablePackageInfo CrtBase = Package(2, "CrtBase", "Creatio", 1);
	private static readonly PrintablePackageInfo CrtContract = Package(3, "CrtContract", "Creatio", 1);
	private static readonly PrintablePackageInfo CrtOrderContract = Package(4, "CrtOrderContractMgmtApp", "Creatio", 1);
	private static readonly PrintablePackageInfo UsrOther = Package(5, "UsrOther", "Customer", 0);

	private static readonly Guid ContactUId = Guid.Parse("20000000-0000-4000-8000-000000000001");
	private static readonly Guid ActivityUId = Guid.Parse("20000000-0000-4000-8000-000000000002");
	private static readonly Guid ActivityTypeUId = Guid.Parse("20000000-0000-4000-8000-000000000003");
	private static readonly Guid OutsideSchemaUId = Guid.Parse("20000000-0000-4000-8000-000000000004");
	private static readonly Guid ContractUId = Guid.Parse("20000000-0000-4000-8000-000000000005");
	private static readonly Guid AccountUId = Guid.Parse("20000000-0000-4000-8000-000000000006");
	private static readonly Guid UnknownUId = Guid.Parse("20000000-0000-4000-8000-0000000000ff");

	private static readonly DataBindingSchemaColumn ContactId = Column(1, "Id", GuidType);
	private static readonly DataBindingSchemaColumn ContactName = Column(2, "Name", TextType);
	private static readonly DataBindingSchemaColumn ActivityId = Column(11, "Id", GuidType);
	private static readonly DataBindingSchemaColumn ActivityContact = Column(12, "Contact", LookupType, "Contact");
	private static readonly DataBindingSchemaColumn ActivityType = Column(13, "Type", LookupType, "ActivityType");
	private static readonly DataBindingSchemaColumn ActivityTypeId = Column(21, "Id", GuidType);
	private static readonly DataBindingSchemaColumn ContractId = Column(31, "Id", GuidType);
	private static readonly DataBindingSchemaColumn ContractAccount = Column(32, "Account", LookupType, "Account");
	private static readonly DataBindingSchemaColumn ContractNumber = Column(33, "Number", TextType);
	private static readonly DataBindingSchemaColumn ContractAmount = Column(34, "Amount", MoneyType);
	private static readonly DataBindingSchemaColumn AccountId = Column(41, "Id", GuidType);
	private static readonly DataBindingSchemaColumn AccountName = Column(42, "Name", TextType);
	private static readonly Guid BoundTypeValue = Guid.Parse("40000000-0000-4000-8000-000000000001");
	private static readonly Guid UnboundTypeValue = Guid.Parse("40000000-0000-4000-8000-000000000002");

	private IDataBindingSchemaClient _schemaClient;
	private IRemoteEntitySchemaDesignerClient _designerClient;
	private IPrintableBindingReader _bindingReader;
	private IPrintableColumnCheck _check;
	private PrintableCheckScope _scope;

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		_schemaClient = Substitute.For<IDataBindingSchemaClient>();
		_designerClient = Substitute.For<IRemoteEntitySchemaDesignerClient>();
		_bindingReader = Substitute.For<IPrintableBindingReader>();
		containerBuilder.AddSingleton(_schemaClient);
		containerBuilder.AddSingleton(_designerClient);
		containerBuilder.AddSingleton(_bindingReader);
	}

	[SetUp]
	public override void Setup() {
		base.Setup();
		_check = Container.GetRequiredService<IPrintableColumnCheck>();
		// The target depends on CrtBase and CrtContract, not on CrtOrderContractMgmtApp, which adds Contract.Amount.
		_scope = new PrintableCheckScope(Target, [Target, CrtBase, CrtContract]);
		Dictionary<string, DataBindingSchema> runtime = new(StringComparer.OrdinalIgnoreCase) {
			["Contact"] = new(ContactUId, "Contact", ContactId.UId, [ContactId, ContactName]),
			["Activity"] = new(ActivityUId, "Activity", ActivityId.UId, [ActivityId, ActivityContact, ActivityType]),
			["ActivityType"] = new(ActivityTypeUId, "ActivityType", ActivityTypeId.UId, [ActivityTypeId]),
			["Contract"] = new(ContractUId, "Contract", ContractId.UId, [ContractId, ContractAccount, ContractNumber, ContractAmount]),
			["Account"] = new(AccountUId, "Account", AccountId.UId, [AccountId, AccountName]),
			["UsrOutsideSchema"] = new(OutsideSchemaUId, "UsrOutsideSchema", Guid.NewGuid(), []),
			["NoLayerSchema"] = new(Guid.NewGuid(), "NoLayerSchema", Guid.NewGuid(), [])
		};
		Dictionary<string, IReadOnlyList<PrintablePackageInfo>> layers = new(StringComparer.OrdinalIgnoreCase) {
			["Contact"] = [CrtBase],
			["Activity"] = [CrtBase],
			["ActivityType"] = [CrtBase],
			["Account"] = [CrtBase],
			["Contract"] = [CrtContract, CrtOrderContract],
			["UsrOutsideSchema"] = [UsrOther],
			["NoLayerSchema"] = []
		};
		// The designer read in a layer's context lists that layer's own columns; Id is the parent schema's, owned by no layer.
		Dictionary<(string, Guid), DataBindingSchemaColumn[]> ownColumns = new() {
			[("Contract", CrtContract.UId)] = [ContractAccount, ContractNumber],
			[("Contract", CrtOrderContract.UId)] = [ContractAmount, ContractNumber]
		};
		_schemaClient.Fetch(Arg.Any<string>()).Returns(call => runtime.TryGetValue(call.Arg<string>(), out DataBindingSchema schema)
			? schema
			: throw new InvalidOperationException("not found"));
		_bindingReader.ReadSchemaLayers(Arg.Any<string>()).Returns(call =>
			layers.TryGetValue(call.Arg<string>(), out IReadOnlyList<PrintablePackageInfo> found) ? found : []);
		_designerClient.TryGetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(), Arg.Any<RemoteCommandOptions>())
			.Returns(call => {
				GetSchemaDesignItemRequestDto request = call.Arg<GetSchemaDesignItemRequestDto>();
				DataBindingSchemaColumn[] own = ownColumns.GetValueOrDefault((request.Name, request.PackageUId)) ?? [];
				return new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto> {
					Schema = new EntityDesignSchemaDto {
						Name = request.Name,
						Columns = own.Select(column => new EntitySchemaColumnDto { UId = column.UId, Name = column.Name }).ToList()
					}
				};
			});
		Dictionary<Guid, string> names = new() {
			[ContactUId] = "Contact", [ActivityUId] = "Activity", [ActivityTypeUId] = "ActivityType",
			[OutsideSchemaUId] = "UsrOutsideSchema", [ContractUId] = "Contract", [AccountUId] = "Account"
		};
		_bindingReader.ReadSchemaName(Arg.Any<Guid>()).Returns(call => names.GetValueOrDefault(call.Arg<Guid>()));
		_bindingReader.ReadSnapshotRowIds(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<IReadOnlyCollection<Guid>>())
			.Returns([BoundTypeValue]);
	}

	[TearDown]
	public override void TearDown() {
		_schemaClient.ClearReceivedCalls();
		_designerClient.ClearReceivedCalls();
		_bindingReader.ClearReceivedCalls();
		base.TearDown();
	}

	private static PrintablePackageInfo Package(int number, string name, string maintainer, int installType) =>
		new(Guid.Parse($"10000000-0000-4000-8000-{number:D12}"), name, maintainer, installType);

	private static DataBindingSchemaColumn Column(int number, string name, int type, string referenceSchema = null) =>
		new(Guid.Parse($"30000000-0000-4000-8000-{number:D12}"), name, type, referenceSchema);

	private static PrintableRow Printable(string entity = "Contract", Guid? moduleEntityUId = null, string caption = "Contract card") =>
		new(Guid.NewGuid(), caption, MsWordTypeId, entity, moduleEntityUId is null ? null : Guid.NewGuid(), null,
			moduleEntityUId, null, null);

	private static PrintableColumnReferenceSet References(IReadOnlyList<PrintableSchemaReference> schemas = null,
		IReadOnlyList<PrintableColumnReference> columns = null, IReadOnlyList<PrintableFilterReference> filters = null,
		IReadOnlyList<string> warnings = null) =>
		new(schemas ?? [], columns ?? [], filters ?? [], warnings ?? []);

	private static PrintableColumnReference ReportPath(string owner, params MetaPathSegment[] segments) =>
		new(owner, PrintableReferenceBase.ReportEntity, null, segments);

	private PrintableColumnCheckResult Check(PrintableRow printable, PrintableColumnReferenceSet references,
		PrintableColumnCheckSession session = null) =>
		_check.Check(_scope, printable, [], references, session ?? new PrintableColumnCheckSession());

	private void AssertDesignerReads(string schema, PrintablePackageInfo layer, int count) =>
		_designerClient.Received(count).TryGetSchemaDesignItem(
			Arg.Is<GetSchemaDesignItemRequestDto>(request => request.Name == schema && request.PackageUId == layer.UId
				&& request.UseFullHierarchy),
			Arg.Any<RemoteCommandOptions>());

	[Test]
	[Description("A report entity with no layer in the closure is an error naming the schema, the package that defines it and the remedy.")]
	public void Check_Should_Refuse_A_Report_Entity_Outside_The_Closure() {
		// Arrange
		PrintableRow printable = Printable("UsrOutsideSchema");

		// Act
		PrintableColumnCheckResult result = Check(printable, References());

		// Assert
		result.Errors.Should().ContainSingle(because: "the entity is the only finding")
			.Which.Should().Contain("printable 'Contract card' (entity)", because: "the error names what references the schema")
			.And.Contain("schema 'UsrOutsideSchema'", because: "the error names the schema")
			.And.Contain("it is defined in 'UsrOther'", because: "the error names the package that defines it")
			.And.Contain("Add a dependency of 'UsrTarget'", because: "the error names the remedy");
	}

	[Test]
	[Description("A schema with at least one layer in the closure is available, even when another layer is outside it.")]
	public void Check_Should_Accept_A_Schema_With_A_Layer_In_The_Closure() {
		// Arrange
		PrintableRow printable = Printable("Contract");

		// Act
		PrintableColumnCheckResult result = Check(printable, References());

		// Assert
		result.Errors.Should().BeEmpty(because: "CrtContract, a layer of Contract, is in the closure");
	}

	[Test]
	[Description("A schema with no package layer is a warning and is treated as available.")]
	public void Check_Should_Warn_About_A_Schema_Without_Layers() {
		// Arrange
		PrintableRow printable = Printable("NoLayerSchema");

		// Act
		PrintableColumnCheckResult result = Check(printable, References());

		// Assert
		result.Errors.Should().BeEmpty(because: "a schema without layers cannot be proven outside the closure");
		result.Warnings.Should().ContainSingle(warning => warning.Contains("'NoLayerSchema' has no package layer"),
			because: "the unchecked schema is named");
	}

	[Test]
	[Description("A module entity outside the closure is an error, and an unresolved module entity UId is a warning.")]
	public void Check_Should_Check_The_Module_Entity() {
		// Arrange
		PrintableRow outside = Printable(entity: null, moduleEntityUId: OutsideSchemaUId, caption: "Outside module");
		PrintableRow unknown = Printable(entity: null, moduleEntityUId: UnknownUId, caption: "Unknown module");

		// Act
		PrintableColumnCheckResult outsideResult = Check(outside, References());
		PrintableColumnCheckResult unknownResult = Check(unknown, References());

		// Assert
		outsideResult.Errors.Should().ContainSingle(because: "the module entity is defined outside the closure")
			.Which.Should().Contain("(module entity)", because: "the error names the module entity")
			.And.Contain("'UsrOther'", because: "the error names the defining package");
		unknownResult.Errors.Should().BeEmpty(because: "a UId that does not resolve is not proven outside the closure");
		unknownResult.Warnings.Should().ContainSingle(warning => warning.Contains(UnknownUId.ToString()),
			because: "an unresolved UId is a warning naming it");
	}

	[Test]
	[Description("A macro on a column owned only by a layer outside the closure is an error naming the column and that layer; a column a closure layer owns, one owned by both, and one owned by no layer (the parent's) are available.")]
	public void Check_Should_Refuse_A_Macro_Column_Owned_Only_Outside_The_Closure() {
		// Arrange
		PrintableColumnReferenceSet references = References(columns: [
			ReportPath("printable 'Contract card', field 'Amount'", new ColumnSegment(ContractAmount.UId)),
			ReportPath("printable 'Contract card', field 'Account'", new ColumnSegment(ContractAccount.UId)),
			ReportPath("printable 'Contract card', field 'Number'", new ColumnSegment(ContractNumber.UId)),
			ReportPath("printable 'Contract card', field 'Id'", new ColumnSegment(ContractId.UId))
		]);

		// Act
		PrintableColumnCheckResult result = Check(Printable(), references);

		// Assert
		result.Errors.Should().ContainSingle(because: "only Amount is owned by no layer in the closure")
			.Which.Should().Contain("field 'Amount'", because: "the error names the field")
			.And.Contain("column 'Contract.Amount'", because: "the error names the column")
			.And.Contain("it is defined in 'CrtOrderContractMgmtApp'", because: "the error names the outside layer that owns it")
			.And.NotContain("'CrtContract'", because: "a layer in the closure is not a dependency to add");
		result.Warnings.Should().BeEmpty(because: "every UId resolves");
	}

	[Test]
	[Description("A column of a schema whose layers are all in the closure is available with no designer read.")]
	public void Check_Should_Not_Read_The_Designer_When_All_Layers_Are_In_The_Closure() {
		// Arrange
		PrintableColumnReferenceSet references = References(columns: [
			ReportPath("field 'Name'", new ColumnSegment(ContactName.UId))
		]);

		// Act
		PrintableColumnCheckResult result = Check(Printable("Contact"), references);

		// Assert
		result.Errors.Should().BeEmpty(because: "every layer of Contact is in the closure");
		_designerClient.DidNotReceiveWithAnyArgs().TryGetSchemaDesignItem(default, default);
	}

	[Test]
	[Description("A reverse path is walked through the reverse schema: a path inside the closure passes, and a column on the reverse schema owned only outside the closure is an error.")]
	public void Check_Should_Walk_A_Reverse_Path() {
		// Arrange
		PrintableColumnReferenceSet inside = References(columns: [
			ReportPath("field 'Activity type'", new ReverseSegment(ActivityUId, ActivityContact.UId, null),
				new ColumnSegment(ActivityType.UId))
		]);
		PrintableColumnReferenceSet outside = References(columns: [
			ReportPath("field 'Contract amount'", new ReverseSegment(ContractUId, ContractAccount.UId, AccountName.UId),
				new ColumnSegment(ContractAmount.UId))
		]);

		// Act
		PrintableColumnCheckResult insideResult = Check(Printable("Contact"), inside);
		PrintableColumnCheckResult outsideResult = Check(Printable("Account"), outside);

		// Assert
		insideResult.Errors.Should().BeEmpty(because: "every schema and column on the path is in the closure");
		insideResult.Warnings.Should().BeEmpty(because: "every UId on the path resolves");
		outsideResult.Errors.Should().ContainSingle(because: "Contract.Amount is owned only outside the closure")
			.Which.Should().Contain("column 'Contract.Amount'", because: "the next segment resolves against the reverse schema");
	}

	[Test]
	[Description("A table part's ObjectId outside the closure and a ReferenceColumn owned only outside it are errors.")]
	public void Check_Should_Refuse_Table_Part_References_Outside_The_Closure() {
		// Arrange
		PrintableColumnReferenceSet references = References(
			schemas: [new PrintableSchemaReference("table part 'Outside' (ObjectId)", OutsideSchemaUId)],
			columns: [new PrintableColumnReference("table part 'Contracts' (ReferenceColumn)",
				PrintableReferenceBase.TablePartObject, ContractUId, [new ColumnSegment(ContractAmount.UId)])]);

		// Act
		PrintableColumnCheckResult result = Check(Printable("Contact"), references);

		// Assert
		result.Errors.Should().HaveCount(2, because: "both table-part references are outside the closure");
		result.Errors.Should().Contain(error => error.Contains("table part 'Outside' (ObjectId)") && error.Contains("'UsrOther'"),
			because: "the ObjectId error names the table part and the defining package");
		result.Errors.Should().Contain(error => error.Contains("(ReferenceColumn)") && error.Contains("column 'Contract.Amount'"),
			because: "the ReferenceColumn resolves against the table part's ObjectId, not the report entity");
	}

	[Test]
	[Description("A FilterSettings condition on a column owned only outside the closure is an error naming the column.")]
	public void Check_Should_Refuse_A_Filter_Column_Outside_The_Closure() {
		// Arrange
		PrintableColumnReferenceSet references = References(filters: [
			new PrintableFilterReference("table part 'Contracts' (FilterSettings)", PrintableReferenceBase.TablePartObject,
				ContractUId, [], "Amount", null, [])
		]);

		// Act
		PrintableColumnCheckResult result = Check(Printable("Contact"), references);

		// Assert
		result.Errors.Should().ContainSingle(because: "the filtered column is owned only outside the closure")
			.Which.Should().Contain("(FilterSettings)", because: "the error names the filter")
			.And.Contain("column 'Contract.Amount'", because: "the error names the column")
			.And.Contain("'CrtOrderContractMgmtApp'", because: "the error names the owning package");
	}

	[Test]
	[Description("A filter lookup value that no package in the closure binds is a warning naming the value; a bound value is not.")]
	public void Check_Should_Warn_About_An_Unbound_Filter_Lookup_Value() {
		// Arrange
		PrintableColumnReferenceSet references = References(filters: [
			new PrintableFilterReference("field 'Activity type' (subFilters)", PrintableReferenceBase.ReportEntity, null,
				[new ReverseSegment(ActivityUId, ActivityContact.UId, null)], "Type", null, [BoundTypeValue, UnboundTypeValue])
		]);

		// Act
		PrintableColumnCheckResult result = Check(Printable("Contact"), references);

		// Assert
		result.Errors.Should().BeEmpty(because: "the filter column is in the closure");
		result.Warnings.Should().ContainSingle(because: "only one value is unbound")
			.Which.Should().Contain(UnboundTypeValue.ToString(), because: "the warning names the value")
			.And.Contain("'ActivityType'", because: "the warning names the lookup schema");
		_bindingReader.Received(1).ReadSnapshotRowIds("ActivityType", ActivityTypeId.UId,
			Arg.Is<IReadOnlyCollection<Guid>>(packages => packages.Count == 3 && packages.Contains(Target.UId)));
	}

	[Test]
	[Description("A column UId that does not resolve on the environment is a warning, not an error, and the reference reader's warnings are passed through.")]
	public void Check_Should_Warn_About_An_Unresolved_Column_UId() {
		// Arrange
		PrintableColumnReferenceSet references = References(
			columns: [ReportPath("field 'Gone'", new ColumnSegment(UnknownUId))],
			warnings: ["printable 'Contract card', table part 'Products' names its ReferenceColumn by caption ('Contract')"]);

		// Act
		PrintableColumnCheckResult result = Check(Printable(), references);

		// Assert
		result.Errors.Should().BeEmpty(because: "an unresolved UId is not proven outside the closure");
		result.Warnings.Should().Contain(warning => warning.Contains("field 'Gone'") && warning.Contains(UnknownUId.ToString()),
			because: "the warning names the entry and the UId");
		result.Warnings.Should().Contain(warning => warning.Contains("by caption"),
			because: "the reference reader's caption-form warning reaches the result");
	}

	[Test]
	[Description("A bound column owned only outside the closure is an error naming the bound column and the owning package.")]
	public void CheckBoundColumns_Should_Refuse_A_Bound_Column_Outside_The_Closure() {
		// Arrange
		string[] columns = ["Id", "Account", "Amount"];

		// Act
		PrintableColumnCheckResult result = _check.CheckBoundColumns(_scope, "Contract", columns, new PrintableColumnCheckSession());

		// Assert
		result.Errors.Should().ContainSingle(because: "only Amount is owned outside the closure")
			.Which.Should().Contain("bound column 'Contract.Amount'", because: "the error names the bound column")
			.And.Contain("'CrtOrderContractMgmtApp'", because: "the error names the owning package");
	}

	[Test]
	[Description("A bound schema with no layer in the closure is an error, and a bound column the runtime schema lacks is a warning.")]
	public void CheckBoundColumns_Should_Refuse_A_Schema_Outside_And_Warn_About_A_Missing_Column() {
		// Arrange
		PrintableColumnCheckSession session = new();

		// Act
		PrintableColumnCheckResult outside = _check.CheckBoundColumns(_scope, "UsrOutsideSchema", ["Id"], session);
		PrintableColumnCheckResult missing = _check.CheckBoundColumns(_scope, "Contact", ["Id", "NoSuchColumn"], session);

		// Assert
		outside.Errors.Should().ContainSingle(because: "the schema is not available to the target")
			.Which.Should().Contain("binding of 'UsrOutsideSchema'", because: "the error names the binding's schema");
		missing.Errors.Should().BeEmpty(because: "the missing column is not proven outside the closure");
		missing.Warnings.Should().ContainSingle(warning => warning.Contains("'NoSuchColumn'"),
			because: "a column the schema lacks is named in a warning");
	}

	[TestCase("Account")]
	[TestCase("Number")]
	[Description("The closure layer that owns a column is read first, and a layer outside the closure is not read when a closure layer owns the column.")]
	public void CheckBoundColumns_Should_Not_Read_Outside_Layers_When_A_Closure_Layer_Owns_The_Column(string column) {
		// Arrange
		PrintableColumnCheckSession session = new();

		// Act
		PrintableColumnCheckResult result = _check.CheckBoundColumns(_scope, "Contract", [column], session);

		// Assert
		result.Errors.Should().BeEmpty(because: "the closure layer CrtContract owns the column");
		AssertDesignerReads("Contract", CrtContract, 1);
		AssertDesignerReads("Contract", CrtOrderContract, 0);
	}

	[Test]
	[Description("For a column no closure layer owns, the closure layer is read before the layer outside the closure.")]
	public void CheckBoundColumns_Should_Read_The_Closure_Layer_Before_The_Outside_Layer() {
		// Arrange
		PrintableColumnCheckSession session = new();

		// Act
		_check.CheckBoundColumns(_scope, "Contract", ["Amount"], session);

		// Assert
		Received.InOrder(() => {
			_designerClient.TryGetSchemaDesignItem(
				Arg.Is<GetSchemaDesignItemRequestDto>(request => request.PackageUId == CrtContract.UId),
				Arg.Any<RemoteCommandOptions>());
			_designerClient.TryGetSchemaDesignItem(
				Arg.Is<GetSchemaDesignItemRequestDto>(request => request.PackageUId == CrtOrderContract.UId),
				Arg.Any<RemoteCommandOptions>());
		});
	}

	[Test]
	[Description("A column the parent schema defines is settled by one read of the parent in a closure layer's context, and no layer outside the closure is read.")]
	public void CheckBoundColumns_Should_Settle_A_Parent_Column_Without_Reading_Outside_Layers() {
		// Arrange
		PrintableColumnCheckSession session = new();
		_designerClient.TryGetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(), Arg.Any<RemoteCommandOptions>())
			.Returns(call => {
				GetSchemaDesignItemRequestDto request = call.Arg<GetSchemaDesignItemRequestDto>();
				EntityDesignSchemaDto schema = request.Name == "BaseEntity"
					? new EntityDesignSchemaDto {
						Name = "BaseEntity",
						Columns = [new EntitySchemaColumnDto { UId = ContractId.UId, Name = ContractId.Name }]
					}
					: new EntityDesignSchemaDto {
						Name = request.Name,
						Columns = request.PackageUId == CrtContract.UId
							? [new EntitySchemaColumnDto { UId = ContractAccount.UId, Name = ContractAccount.Name }]
							: [new EntitySchemaColumnDto { UId = ContractAmount.UId, Name = ContractAmount.Name }],
						ParentSchema = new EntityDesignSchemaDto { Name = "BaseEntity" }
					};
				return new Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto> { Schema = schema };
			});

		// Act
		PrintableColumnCheckResult result = _check.CheckBoundColumns(_scope, "Contract", ["Id"], session);

		// Assert
		result.Errors.Should().BeEmpty(because: "the parent schema defines Id, so every package has it");
		AssertDesignerReads("Contract", CrtContract, 1);
		AssertDesignerReads("BaseEntity", CrtContract, 1);
		AssertDesignerReads("Contract", CrtOrderContract, 0);
	}

	[Test]
	[Description("A layer whose designer read fails is a warning naming the schema and the package, not a silent pass.")]
	public void CheckBoundColumns_Should_Warn_When_A_Layer_Cannot_Be_Read() {
		// Arrange
		PrintableColumnCheckSession session = new();
		_designerClient.TryGetSchemaDesignItem(
				Arg.Is<GetSchemaDesignItemRequestDto>(request => request.PackageUId == CrtOrderContract.UId),
				Arg.Any<RemoteCommandOptions>())
			.Returns((Clio.Command.EntitySchemaDesigner.DesignerResponse<EntityDesignSchemaDto>)null);

		// Act
		PrintableColumnCheckResult result = _check.CheckBoundColumns(_scope, "Contract", ["Amount"], session);

		// Assert
		result.Warnings.Should().Contain(warning => warning.Contains("'Contract'") && warning.Contains("'CrtOrderContractMgmtApp'"),
			because: "an unread layer leaves its columns unchecked, and the caller must know");
	}

	[Test]
	[Description("Layer and designer reads are cached per session: one designer read per schema and layer across two printables and the bound-column check.")]
	public void Check_Should_Cache_Designer_Reads_Per_Session() {
		// Arrange
		PrintableColumnCheckSession session = new();
		PrintableColumnReferenceSet references = References(columns: [
			ReportPath("field 'Amount'", new ColumnSegment(ContractAmount.UId))
		]);

		// Act
		_check.Check(_scope, Printable(caption: "First"), [], references, session);
		_check.Check(_scope, Printable(caption: "Second"), [], references, session);
		_check.CheckBoundColumns(_scope, "Contract", ["Id", "Amount"], session);

		// Assert
		AssertDesignerReads("Contract", CrtOrderContract, 1);
		AssertDesignerReads("Contract", CrtContract, 1);
		_bindingReader.Received(1).ReadSchemaLayers("Contract");
		_schemaClient.Received(1).Fetch("Contract");
	}

	[Test]
	[Description("A new session reads the designer again, so the cache lives for one call only.")]
	public void Check_Should_Not_Share_The_Cache_Across_Sessions() {
		// Arrange
		PrintableColumnReferenceSet references = References(columns: [
			ReportPath("field 'Amount'", new ColumnSegment(ContractAmount.UId))
		]);

		// Act
		_check.Check(_scope, Printable(), [], references, new PrintableColumnCheckSession());
		_check.Check(_scope, Printable(), [], references, new PrintableColumnCheckSession());

		// Assert
		AssertDesignerReads("Contract", CrtOrderContract, 2);
	}
}
