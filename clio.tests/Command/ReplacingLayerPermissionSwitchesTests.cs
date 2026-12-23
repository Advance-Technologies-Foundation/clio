using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using Clio.Command;
using Clio.Command.EntitySchemaDesigner;
using Clio.Common;
using Clio.Common.EntitySchema;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Property("Module", "Command")]
internal sealed class ReplacingLayerPermissionSwitchesTests : BaseClioModuleTests {
	private const string SchemaName = "UsrVehicle";
	private const string PackageName = "UsrPkg";
	private static readonly RemoteCommandOptions Options = new() { TimeOut = 12345 };
	private FindEntitySchemaCommand _finder = null!;
	private IRuntimeEntitySchemaReader _reader = null!;
	private IRetryDelay _retryDelay = null!;
	private IReplacingLayerPermissionSwitches _switches = null!;

	protected override void AdditionalRegistrations(IServiceCollection services) {
		base.AdditionalRegistrations(services);
		_finder = Substitute.For<FindEntitySchemaCommand>(Substitute.For<IApplicationClient>(),
			Substitute.For<IServiceUrlBuilder>(), Substitute.For<ILogger>());
		_reader = Substitute.For<IRuntimeEntitySchemaReader>();
		services.AddTransient(_ => _finder);
		services.AddTransient(_ => _reader);
		_retryDelay = Substitute.For<IRetryDelay>();
		services.AddTransient(_ => _retryDelay);
	}

	public override void Setup() {
		base.Setup();
		_switches = Container.GetRequiredService<IReplacingLayerPermissionSwitches>();
		LayersAreIn("BasePkg");
	}

	private void LayersAreIn(params string[] packages) => _finder
		.FindSchemas(Arg.Is<FindEntitySchemaOptions>(query => query.SchemaName == SchemaName), Options.TimeOut)
		.Returns(Array.ConvertAll(packages,
			package => new EntitySchemaSearchResult(SchemaName, package, "Maintainer", "BaseEntity")));

	private void RuntimeSwitchesAre(bool? operations, bool? columns, bool? records) {
		RuntimeEntitySchemaResult runtime = Runtime(operations, columns, records);
		_reader.GetByName(SchemaName, Options.TimeOut).Returns(runtime);
	}

	private static RuntimeEntitySchemaResult Runtime(bool? operations, bool? columns, bool? records) =>
		new(Guid.NewGuid(), SchemaName, Guid.NewGuid(), null, null, [], AdministratedByOperations: operations,
			AdministratedByColumns: columns, AdministratedByRecords: records);

	private static EntityDesignSchemaDto Layer(bool operations, bool columns, bool records) => new() {
		Name = SchemaName, ExtendParent = true, AdministratedByOperations = operations,
		AdministratedByColumns = columns, AdministratedByRecords = records
	};

	private static (bool Operations, bool Columns, bool Records) SwitchesOf(EntityDesignSchemaDto schema) =>
		(schema.AdministratedByOperations, schema.AdministratedByColumns, schema.AdministratedByRecords);

	[Test]
	[Description("A layer the package does not hold yet gets each of the three switches from the running object, in every combination, although the designer returned the opposite values.")]
	public void ApplyWhenNew_ShouldTakeTheRuntimeSwitches_WhenThePackageHoldsNoLayer([Values] bool operations,
		[Values] bool columns, [Values] bool records) {
		// Arrange
		RuntimeSwitchesAre(operations, columns, records);
		EntityDesignSchemaDto layer = Layer(!operations, !columns, !records);

		// Act
		_switches.ApplyWhenNew(layer, PackageName, Options);

		// Assert
		SwitchesOf(layer).Should().Be((operations, columns, records),
			because: "a new layer must not change the permissions the object has on the site");
	}

	[Test]
	[Description("A layer the package already holds keeps its stored switches in every combination, and the running object is not read.")]
	public void ApplyWhenNew_ShouldKeepTheStoredSwitches_WhenThePackageHoldsTheLayer([Values] bool operations,
		[Values] bool columns, [Values] bool records) {
		// Arrange
		LayersAreIn("BasePkg", "usrpkg");
		RuntimeSwitchesAre(!operations, !columns, !records);
		EntityDesignSchemaDto layer = Layer(operations, columns, records);

		// Act
		_switches.ApplyWhenNew(layer, PackageName, Options);

		// Assert
		SwitchesOf(layer).Should().Be((operations, columns, records),
			because: "the stored switches of an existing layer may have been set on purpose");
		_reader.ReceivedCalls().Should().BeEmpty(because: "an existing layer does not need the running object");
	}

	[Test]
	[Description("A schema that does not replace its parent is left alone without any request.")]
	public void ApplyWhenNew_ShouldReadNothing_WhenTheSchemaDoesNotReplaceItsParent() {
		// Arrange
		_finder.ClearReceivedCalls();
		EntityDesignSchemaDto schema = Layer(true, false, true);
		schema.ExtendParent = false;

		// Act
		_switches.ApplyWhenNew(schema, PackageName, Options);

		// Assert
		SwitchesOf(schema).Should().Be((true, false, true), because: "the object's own schema holds its own switches");
		_finder.ReceivedCalls().Should().BeEmpty(because: "only a replacing layer needs the check");
		_reader.ReceivedCalls().Should().BeEmpty(because: "only a new replacing layer needs the running object");
	}

	private static IEnumerable<TestCaseData> ReadFailures() {
		yield return new TestCaseData(new InvalidOperationException("the read failed")).SetArgDisplayNames("refused");
		yield return new TestCaseData(new AggregateException(new HttpRequestException("the read failed")))
			.SetArgDisplayNames("transport");
		yield return new TestCaseData(new WebException("the read failed")).SetArgDisplayNames("connection");
		yield return new TestCaseData(new JsonException("the read failed")).SetArgDisplayNames("not JSON");
		yield return new TestCaseData(new TimeoutException("the read failed")).SetArgDisplayNames("timeout");
	}

	[TestCaseSource(nameof(ReadFailures))]
	[Description("When the running object cannot be read, the call stops after one read with an error that says nothing was saved, and the layer keeps no half-applied values.")]
	public void ApplyWhenNew_ShouldStop_WhenTheRunningObjectCannotBeRead(Exception failure) {
		// Arrange
		_reader.GetByName(SchemaName, Options.TimeOut).Throws(failure);
		EntityDesignSchemaDto layer = Layer(true, false, true);

		// Act
		Action act = () => _switches.ApplyWhenNew(layer, PackageName, Options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(because: "the designer's values must not be saved instead")
			.WithMessage($"Nothing was saved: the current permission switches of object '{SchemaName}'*the read failed",
				because: "the caller must learn that nothing was saved, for which object, and why");
		SwitchesOf(layer).Should().Be((true, false, true), because: "a failed read changes nothing");
		_reader.ReceivedCalls().Should().ContainSingle(because: "only a missing object is worth another read");
		_retryDelay.ReceivedCalls().Should().BeEmpty(because: "this failure does not pass by waiting");
	}

	[TestCase(null, true, true)]
	[TestCase(true, null, true)]
	[TestCase(true, true, null)]
	[Description("An answer without one of the switches stops the call: read as OFF, it would switch that permission off.")]
	public void ApplyWhenNew_ShouldStop_WhenTheAnswerLacksASwitch(bool? operations, bool? columns, bool? records) {
		// Arrange
		RuntimeSwitchesAre(operations, columns, records);
		EntityDesignSchemaDto layer = Layer(true, false, true);

		// Act
		Action act = () => _switches.ApplyWhenNew(layer, PackageName, Options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(because: "a missing switch is unknown, not off")
			.WithMessage("Nothing was saved:*does not contain all three switches.",
				because: "the message must state the outcome and the cause");
		SwitchesOf(layer).Should().Be((true, false, true), because: "an incomplete read changes nothing");
	}

	[Test]
	[Description("An object published moments ago answers as missing for a few seconds; the read waits and tries again.")]
	public void ApplyWhenNew_ShouldReadAgain_WhenTheObjectIsNotAtRunTimeYet() {
		// Arrange
		RuntimeEntitySchemaResult published = Runtime(true, false, true);
		_reader.GetByName(SchemaName, Options.TimeOut).Returns(
			_ => throw new RuntimeEntitySchemaNotFoundException("not found"), _ => published);
		EntityDesignSchemaDto layer = Layer(false, true, false);

		// Act
		_switches.ApplyWhenNew(layer, PackageName, Options);

		// Assert
		SwitchesOf(layer).Should().Be((true, false, true), because: "the second read answered");
		_retryDelay.ReceivedCalls().Should().ContainSingle(because: "one failed read means one wait");
	}

	[Test]
	[Description("An object that stays missing at run time stops the call after a bounded number of reads.")]
	public void ApplyWhenNew_ShouldGiveUp_WhenTheObjectStaysMissingAtRunTime() {
		// Arrange
		_reader.GetByName(SchemaName, Options.TimeOut).Throws(new RuntimeEntitySchemaNotFoundException("not found"));

		// Act
		Action act = () => _switches.ApplyWhenNew(Layer(true, false, true), PackageName, Options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(because: "waiting longer than a publish takes does not help");
		_reader.ReceivedCalls().Should().HaveCount(5, because: "the reads are bounded");
		_retryDelay.ReceivedCalls().Should().HaveCount(4, because: "there is no wait after the last read");
	}

	[Test]
	[Description("An empty list of packages is a failed read: the replaced object is held by at least one package.")]
	public void ApplyWhenNew_ShouldStop_WhenNoPackageIsListed() {
		// Arrange
		LayersAreIn();
		EntityDesignSchemaDto layer = Layer(true, false, true);

		// Act
		Action act = () => _switches.ApplyWhenNew(layer, PackageName, Options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(because: "the package may hold a layer the answer does not show")
			.WithMessage("Nothing was saved: the packages that hold*listed no package*",
				because: "the message must name the read and what was wrong with its answer");
		SwitchesOf(layer).Should().Be((true, false, true), because: "an unknown layer keeps its values");
	}

	[Test]
	[Description("When clio cannot tell whether the package holds the layer, the call stops the same way and does not read the running object.")]
	public void ApplyWhenNew_ShouldStop_WhenTheLayersCannotBeRead() {
		// Arrange
		_finder.FindSchemas(Arg.Any<FindEntitySchemaOptions>(), Arg.Any<int>())
			.Throws(new InvalidOperationException("the read failed"));

		// Act
		Action act = () => _switches.ApplyWhenNew(Layer(true, false, true), PackageName, Options);

		// Assert
		act.Should().Throw<EntitySchemaDesignerException>(because: "an unknown layer must not be treated as new or stored")
			.WithMessage($"Nothing was saved: the packages that hold object '{SchemaName}' could not be read.*the read failed",
				because: "the message must name the read that failed, not the switches");
		_reader.ReceivedCalls().Should().BeEmpty(because: "the layer check comes first");
	}

	[Test]
	[Description("A rejected sign-in keeps its own error, which carries the login diagnostics.")]
	public void Apply_ShouldKeepTheLoginError_WhenTheSignInIsRejected() {
		// Arrange
		CreatioLoginFailedException rejected = new("the login was rejected");
		_reader.GetByName(SchemaName, Options.TimeOut).Throws(rejected);

		// Act
		Action act = () => _switches.Apply(Layer(true, false, true), Options);

		// Assert
		act.Should().Throw<CreatioLoginFailedException>(because: "the credentials are the problem, not the object")
			.Which.Should().BeSameAs(rejected, because: "its message already names the cause");
	}
}
