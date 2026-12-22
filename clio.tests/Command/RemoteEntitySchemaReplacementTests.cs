using System;
using System.Collections.Generic;
using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using Clio.Command.Localization;
using Clio.Common;
using Clio.Common.EntitySchema;
using Clio.Package;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;
using DesignerResponse = Clio.Command.EntitySchemaDesigner.DesignerResponse<Clio.Command.EntitySchemaDesigner.EntityDesignSchemaDto>;
using SaveDesignItemDesignerResponse = Clio.Command.EntitySchemaDesigner.SaveDesignItemDesignerResponse;

namespace Clio.Tests.Command;

[TestFixture]
[Property("Module", "Command")]
internal sealed class RemoteEntitySchemaReplacementTests : BaseClioModuleTests {
	private IRemoteEntitySchemaDesignerClient _designer = null!;
	private FindEntitySchemaCommand _finder = null!;
	private IApplicationPackageListProvider _packages = null!;
	private IRuntimeEntitySchemaReader _runtimeReader = null!;
	private IRemoteEntitySchemaCreator _creator = null!;
	private List<(bool Operations, bool Columns, bool Records)> _savedSwitches = null!;
	private static readonly Guid PackageUId = Guid.Parse("11111111-1111-1111-1111-111111111111");

	protected override void AdditionalRegistrations(IServiceCollection services) {
		base.AdditionalRegistrations(services);
		_designer = Substitute.For<IRemoteEntitySchemaDesignerClient>();
		_finder = Substitute.For<FindEntitySchemaCommand>(Substitute.For<IApplicationClient>(),
			Substitute.For<IServiceUrlBuilder>(), Substitute.For<ILogger>());
		_packages = Substitute.For<IApplicationPackageListProvider>();
		IEntitySchemaCaptionCultureResolver captions = Substitute.For<IEntitySchemaCaptionCultureResolver>();
		captions.ResolveEffectiveCulture(Arg.Any<RemoteCommandOptions>(), Arg.Any<string>()).Returns("en-US");
		services.AddTransient(_ => _designer);
		services.AddTransient(_ => _finder);
		services.AddTransient(_ => _packages);
		_runtimeReader = Substitute.For<IRuntimeEntitySchemaReader>();
		services.AddTransient(_ => _runtimeReader);
		services.AddTransient(_ => Substitute.For<IRetryDelay>());
		services.AddTransient(_ => captions);
		services.AddTransient(_ => Substitute.For<IEntitySchemaPublisher>());
		ICreatioCultureCatalog cultures = Substitute.For<ICreatioCultureCatalog>();
		cultures.GetCultures().Returns([new CreatioCulture("en-US", true)]);
		services.AddTransient(_ => cultures);
	}

	public override void Setup() {
		base.Setup();
		_creator = Container.GetRequiredService<IRemoteEntitySchemaCreator>();
		_packages.GetPackages().Returns([new PackageInfo(new PackageDescriptor {
			Name = "UsrPkg", UId = PackageUId
		}, string.Empty, [])]);
	}

	[Test]
	[Description("Creates a replacement through the native designer despite a same-name schema in another package.")]
	public void Create_ShouldSaveReplacement_WhenBaseExistsInAnotherPackage() {
		// Arrange
		Guid parentUId = Guid.NewGuid();
		List<EntityDesignSchemaDto> saved = SetupDesigner(extendParent: true, parentUId);
		// Act
		_creator.Create(new CreateEntitySchemaOptions { Package = "UsrPkg", SchemaName = "Account",
			Title = "Account", ExtendParent = true, ParentSchemaName = "Account" });
		// Assert
		saved.Should().ContainSingle(because: "a base schema in another package must permit one replacement save");
		saved[0].ExtendParent.Should().BeTrue(because: "the native replacement flag must survive metadata application");
		saved[0].Package.UId.Should().Be(PackageUId, because: "the replacement belongs to the requested package");
		saved[0].ParentSchema.UId.Should().Be(parentUId, because: "the native parent identity must be preserved");
	}

	[Test]
	[Description("Rejects a duplicate replacement in the requested package before any designer request.")]
	public void Create_ShouldRejectDuplicate_WhenReplacementAlreadyExistsInTargetPackage() {
		// Arrange
		_finder.FindSchemas(Arg.Any<FindEntitySchemaOptions>()).Returns([
			new EntitySchemaSearchResult("Account", "usrpkg", "Customer", "Account")]);
		Action create = () => _creator.Create(new CreateEntitySchemaOptions { Package = "UsrPkg",
			SchemaName = "Account", Title = "Account", ExtendParent = true, ParentSchemaName = "Account" });
		// Act / Assert
		create.Should().Throw<InvalidOperationException>(because: "create-only calls must not overwrite an existing replacement")
			.WithMessage("*already exists*", because: "the caller must receive an actionable duplicate diagnostic");
		_designer.ReceivedCalls().Should().BeEmpty(because: "duplicate rejection must precede all designer work");
	}

	[Test]
	[Description("A replacement is saved with the permission switches of the running object, not those assigned from the parent's metadata.")]
	public void Create_ShouldSaveTheRuntimeSwitches_WhenTheSchemaReplacesItsParent() {
		// Arrange
		SetupDesigner(extendParent: true, Guid.NewGuid());

		// Act
		_creator.Create(new CreateEntitySchemaOptions { Package = "UsrPkg", SchemaName = "Account",
			Title = "Account", ExtendParent = true, ParentSchemaName = "Account" });

		// Assert
		_savedSwitches.Should().Equal([(false, false, true)],
			because: "a replacement must not change the permissions the object has on the site");
	}

	[Test]
	[Description("When the running object cannot be read, the replacement is not saved.")]
	public void Create_ShouldSaveNothing_WhenTheRunningObjectCannotBeRead() {
		// Arrange
		List<EntityDesignSchemaDto> saved = SetupDesigner(extendParent: true, Guid.NewGuid());
		_runtimeReader.GetByName(Arg.Any<string>(), Arg.Any<int>())
			.Returns(_ => throw new InvalidOperationException("the read failed"));

		// Act
		Action create = () => _creator.Create(new CreateEntitySchemaOptions { Package = "UsrPkg",
			SchemaName = "Account", Title = "Account", ExtendParent = true, ParentSchemaName = "Account" });

		// Assert
		create.Should().Throw<EntitySchemaDesignerException>(because: "the assigned switches must not be saved instead")
			.WithMessage("Nothing was saved:*'Account'*", because: "the caller must learn the outcome and the object");
		saved.Should().BeEmpty(because: "the check runs before the save");
	}

	[Test]
	[Description("A new object that inherits from a parent keeps the switches assigned from it, without a read of the running parent.")]
	public void Create_ShouldKeepTheAssignedSwitches_WhenTheSchemaIsANewObject() {
		// Arrange
		SetupDesigner(extendParent: false, Guid.NewGuid());
		_designer.CheckUniqueSchemaName(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid>(),
			Arg.Any<RemoteCommandOptions>()).Returns(new Clio.Common.Responses.BoolResponse { Success = true, Value = true });

		// Act
		_creator.Create(new CreateEntitySchemaOptions { Package = "UsrPkg", SchemaName = "Account",
			Title = "Account", ParentSchemaName = "Account" });

		// Assert
		_savedSwitches.Should().Equal([(true, true, false)], because: "a new object has no running permissions yet");
		_runtimeReader.ReceivedCalls().Should().BeEmpty(because: "only a replacement needs the running object");
	}

	private List<EntityDesignSchemaDto> SetupDesigner(bool extendParent, Guid parentUId) {
		_finder.FindSchemas(Arg.Any<FindEntitySchemaOptions>()).Returns([
			new EntitySchemaSearchResult("Account", "Base", "Terrasoft", "BaseEntity")]);
		EntityDesignSchemaDto schema = new() { UId = Guid.NewGuid(), Name = "Account", ExtendParent = extendParent,
			Columns = [], InheritedColumns = [], Indexes = [] };
		_designer.CreateNewSchema(Arg.Any<CreateEntitySchemaRequestDto>(), Arg.Any<RemoteCommandOptions>())
			.Returns(new DesignerResponse { Schema = schema });
		_designer.GetAvailableParentSchemas(Arg.Any<GetAvailableSchemasRequestDto>(), Arg.Any<RemoteCommandOptions>())
			.Returns(new AvailableEntitySchemasResponse { Items = [new ManagerItemDto { UId = parentUId, Name = "Account" }] });
		_designer.AssignParentSchema(Arg.Any<AssignParentSchemaRequestDto<EntityDesignSchemaDto>>(), Arg.Any<RemoteCommandOptions>())
			.Returns(call => {
				schema.ParentSchema = new EntityDesignSchemaDto { UId = parentUId, Name = "Account" };
				schema.AdministratedByOperations = true;
				schema.AdministratedByColumns = true;
				return new DesignerResponse { Schema = schema };
			});
		_designer.SaveSchema(Arg.Any<EntityDesignSchemaDto>(), Arg.Any<RemoteCommandOptions>())
			.Returns(new SaveDesignItemDesignerResponse { SchemaUId = schema.UId });
		_designer.TryGetSchemaDesignItem(Arg.Any<GetSchemaDesignItemRequestDto>(), Arg.Any<RemoteCommandOptions>())
			.Returns(new DesignerResponse { Schema = schema });
		List<EntityDesignSchemaDto> saved = [];
		_savedSwitches = [];
		_designer.When(d => d.SaveSchema(Arg.Any<EntityDesignSchemaDto>(), Arg.Any<RemoteCommandOptions>()))
			.Do(call => {
				EntityDesignSchemaDto sent = call.Arg<EntityDesignSchemaDto>();
				saved.Add(sent);
				_savedSwitches.Add((sent.AdministratedByOperations, sent.AdministratedByColumns, sent.AdministratedByRecords));
			});
		_runtimeReader.GetByName(Arg.Any<string>(), Arg.Any<int>()).Returns(new RuntimeEntitySchemaResult(Guid.NewGuid(),
			"Account", Guid.NewGuid(), null, null, [], AdministratedByOperations: false, AdministratedByColumns: false,
			AdministratedByRecords: true));
		return saved;
	}
}
