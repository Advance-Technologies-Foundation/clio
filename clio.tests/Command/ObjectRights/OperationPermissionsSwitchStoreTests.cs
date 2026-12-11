using System;
using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using Clio.Command.ObjectRights;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command.ObjectRights;

/// <summary>
/// The store that writes an object's "Use operation permissions" switch into its schema layer through the entity schema
/// designer (QA-045): it reads the package layer first, saves only a different value, and turns a designer failure into
/// a failed result instead of an exception.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public class OperationPermissionsSwitchStoreTests {

	private IRemoteEntitySchemaColumnManager _columnManager;
	private OperationPermissionsSwitchStore _store;

	[SetUp]
	public void SetUp() {
		_columnManager = Substitute.For<IRemoteEntitySchemaColumnManager>();
		_store = new OperationPermissionsSwitchStore(_columnManager);
	}

	private void LayerHolds(bool value) {
		EntitySchemaPropertiesInfo info = (EntitySchemaPropertiesInfo)System.Runtime.CompilerServices.RuntimeHelpers
			.GetUninitializedObject(typeof(EntitySchemaPropertiesInfo));
		info = info with { AdministratedByOperations = value };
		_columnManager.GetSchemaProperties(Arg.Any<GetEntitySchemaPropertiesOptions>()).Returns(info);
	}

	[Test]
	[Description("Saves the package layer with the switch through SetSchemaProperties when the layer holds the other value, reading the named package's own layer first.")]
	public void Write_ShouldSaveTheLayer_WhenItHoldsTheOtherValue() {
		// Arrange
		LayerHolds(false);

		// Act
		OperationPermissionsSwitchResult result = _store.Write("UsrHrDocument", "UsrHrApp", true, new RemoteCommandOptions());

		// Assert
		result.Status.Should().Be(OperationPermissionsSwitchStatus.Stored, because: "the layer was saved with the value");
		_columnManager.Received(1).GetSchemaProperties(Arg.Is<GetEntitySchemaPropertiesOptions>(o =>
			o.Package == "UsrHrApp" && o.SchemaName == "UsrHrDocument"));
		_columnManager.Received(1).SetSchemaProperties(Arg.Is<SetEntitySchemaPropertiesOptions>(o =>
			o.Package == "UsrHrApp" && o.SchemaName == "UsrHrDocument" && o.AdministratedByOperations == true
			&& o.IsDBView == null && o.UseLiveEditing == null && o.PrimaryDisplayColumn == null && o.Title == null));
	}

	[Test]
	[Description("Saves nothing and publishes nothing when the package layer already holds the value.")]
	public void Write_ShouldSaveNothing_WhenTheLayerAlreadyHoldsTheValue() {
		// Arrange
		LayerHolds(true);

		// Act
		OperationPermissionsSwitchResult result = _store.Write("UsrHrDocument", "UsrHrApp", true, new RemoteCommandOptions());

		// Assert
		result.Status.Should().Be(OperationPermissionsSwitchStatus.AlreadyStored, because: "the stored value is already right");
		_columnManager.DidNotReceiveWithAnyArgs().SetSchemaProperties(default);
	}

	[Test]
	[Description("Returns a failed result carrying the designer's message, with secrets redacted, when the save or its read-back fails.")]
	public void Write_ShouldFailWithRedactedMessage_WhenTheDesignerFails() {
		// Arrange
		LayerHolds(false);
		_columnManager.When(m => m.SetSchemaProperties(Arg.Any<SetEntitySchemaPropertiesOptions>()))
			.Do(_ => throw new EntitySchemaDesignerException(
				"Use operation permissions was not persisted for schema 'UsrHrDocument'. password=hunter2"));

		// Act
		OperationPermissionsSwitchResult result = _store.Write("UsrHrDocument", "UsrHrApp", true, new RemoteCommandOptions());

		// Assert
		result.Status.Should().Be(OperationPermissionsSwitchStatus.Failed, because: "a value the layer does not hold is not stored");
		result.Error.Should().Contain("was not persisted", because: "the caller learns why");
		result.Error.Should().NotContain("hunter2", because: "error text reaching MCP output is redacted");
	}
}
