using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Clio.Command;
using Clio.Common;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Property("Module", "Command")]
public sealed class PrintableBindingReaderTests : BaseClioModuleTests {
	private const string SelectUrl = "http://localhost/select";
	private const string ModuleSchema = "SysModule";

	private static readonly Guid IdColumnUId = Guid.Parse("60000000-0000-4000-8000-000000000001");
	private static readonly Guid FileColumnUId = Guid.Parse("60000000-0000-4000-8000-000000000002");
	private static readonly Guid TargetUId = Guid.Parse("60000000-0000-4000-8000-000000000011");
	private static readonly Guid CrtBaseUId = Guid.Parse("60000000-0000-4000-8000-000000000012");
	private static readonly Guid OutsideUId = Guid.Parse("60000000-0000-4000-8000-000000000013");
	private static readonly Guid TargetBindingUId = Guid.Parse("60000000-0000-4000-8000-000000000021");
	private static readonly Guid CrtBaseBindingUId = Guid.Parse("60000000-0000-4000-8000-000000000022");
	private static readonly Guid OutsideBindingUId = Guid.Parse("60000000-0000-4000-8000-000000000023");
	private static readonly Guid TargetRow = Guid.Parse("60000000-0000-4000-8000-000000000031");
	private static readonly Guid CrtBaseRow = Guid.Parse("60000000-0000-4000-8000-000000000032");

	private IApplicationClient _applicationClient;
	private IServiceUrlBuilder _serviceUrlBuilder;
	private IPrintableBindingReader _reader;
	private List<string> _requestBodies;

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		_applicationClient = Substitute.For<IApplicationClient>();
		_serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Select).Returns(SelectUrl);
		containerBuilder.AddSingleton(_applicationClient);
		containerBuilder.AddSingleton(_serviceUrlBuilder);
		containerBuilder.AddSingleton(Substitute.For<IPackageDataBindingWriter>());
		containerBuilder.AddSingleton(Substitute.For<IDataBindingSnapshotReader>());
	}

	[SetUp]
	public override void Setup() {
		base.Setup();
		_requestBodies = [];
		_reader = Container.GetRequiredService<IPrintableBindingReader>();
	}

	[TearDown]
	public override void TearDown() {
		_applicationClient.ClearReceivedCalls();
		_serviceUrlBuilder.ClearReceivedCalls();
		base.TearDown();
	}

	private static string SnapshotData(params Guid[] ids) =>
		JsonSerializer.Serialize(new {
			PackageData = ids.Select(id => new {
				Row = new[] { new { SchemaColumnUId = IdColumnUId.ToString(), Value = id.ToString() } }
			}).ToArray()
		});

	/// <summary>Answers the registration query with three bindings, one of a package outside the closure, and the data
	/// query with the snapshots of the bindings it names.</summary>
	private void ArrangeSnapshots(Dictionary<Guid, string> dataByBinding) {
		string registrations = JsonSerializer.Serialize(new {
			success = true,
			rows = new[] {
				new { UId = TargetBindingUId, PackageUId = TargetUId },
				new { UId = CrtBaseBindingUId, PackageUId = CrtBaseUId },
				new { UId = OutsideBindingUId, PackageUId = OutsideUId }
			}
		});
		_applicationClient.ExecutePostRequest(SelectUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(call => {
				string body = call.ArgAt<string>(1);
				_requestBodies.Add(body);
				if (!body.Contains("rightExpressions", StringComparison.Ordinal)) {
					return registrations;
				}
				return JsonSerializer.Serialize(new {
					success = true,
					rows = dataByBinding.Where(entry => body.Contains(entry.Key.ToString(), StringComparison.OrdinalIgnoreCase))
						.Select(entry => new {
							PackageUId = entry.Key == TargetBindingUId ? TargetUId
								: entry.Key == CrtBaseBindingUId ? CrtBaseUId : OutsideUId,
							Data = entry.Value
						})
						.ToArray()
				});
			});
	}

	[Test]
	[Description("ReadSnapshotRowIds downloads the data of the closure's bindings only: the second query is an IN filter on their UIds, without the binding of a package outside the closure.")]
	public void ReadSnapshotRowIds_Should_Download_Only_The_Closure_Bindings() {
		// Arrange
		ArrangeSnapshots(new Dictionary<Guid, string> {
			[TargetBindingUId] = SnapshotData(TargetRow),
			[CrtBaseBindingUId] = SnapshotData(CrtBaseRow),
			[OutsideBindingUId] = SnapshotData(Guid.NewGuid())
		});

		// Act
		IReadOnlyCollection<Guid> ids = _reader.ReadSnapshotRowIds(ModuleSchema, IdColumnUId, [TargetUId, CrtBaseUId]);

		// Assert
		ids.Should().BeEquivalentTo([TargetRow, CrtBaseRow], because: "only the rows of the closure's bindings are bound for the target");
		_requestBodies.Should().HaveCount(2, because: "the registrations are read first, then the data of the selected bindings");
		string dataQuery = _requestBodies[1];
		dataQuery.Should().Contain("rightExpressions", because: "the data query is an IN filter")
			.And.Contain(TargetBindingUId.ToString(), because: "the target's binding is downloaded")
			.And.Contain(CrtBaseBindingUId.ToString(), because: "a dependency's binding is downloaded")
			.And.NotContain(OutsideBindingUId.ToString(), because: "a binding of a package outside the closure is never downloaded");
	}

	[Test]
	[Description("ReadSnapshotRowIds sends no data query when no binding of the schema belongs to the closure.")]
	public void ReadSnapshotRowIds_Should_Not_Download_Data_When_The_Closure_Has_No_Binding() {
		// Arrange
		ArrangeSnapshots([]);

		// Act
		IReadOnlyCollection<Guid> ids = _reader.ReadSnapshotRowIds(ModuleSchema, IdColumnUId, [Guid.NewGuid()]);

		// Assert
		ids.Should().BeEmpty(because: "no binding of the closure holds a row");
		_requestBodies.Should().ContainSingle(because: "only the registrations are read");
	}

	[Test]
	[Description("ReadSnapshotRowIds skips a snapshot that is not valid JSON and still returns the rows of the readable ones.")]
	public void ReadSnapshotRowIds_Should_Skip_An_Invalid_Snapshot() {
		// Arrange
		ArrangeSnapshots(new Dictionary<Guid, string> {
			[TargetBindingUId] = "{ not json",
			[CrtBaseBindingUId] = SnapshotData(CrtBaseRow)
		});

		// Act
		IReadOnlyCollection<Guid> ids = null;
		Action act = () => ids = _reader.ReadSnapshotRowIds(ModuleSchema, IdColumnUId, [TargetUId, CrtBaseUId]);

		// Assert
		act.Should().NotThrow(because: "an unreadable snapshot binds nothing the check can see");
		ids.Should().BeEquivalentTo([CrtBaseRow], because: "the readable snapshot's rows are still returned");
	}

	[Test]
	[Description("ReadSnapshotRows throws InvalidOperationException naming invalid JSON.")]
	public void ReadSnapshotRows_Should_Throw_On_Invalid_Json() {
		// Arrange
		const string data = "{ not json";

		// Act
		Action act = () => PrintableBindingReader.ReadSnapshotRows(data, IdColumnUId, Guid.Empty);

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "a snapshot that is not JSON cannot be read")
			.WithMessage("The binding snapshot is not valid JSON*", because: "the message names the cause");
	}

	[Test]
	[Description("ReadSnapshotRows reads each row's primary key and the asked column's value, skips a row without a key, and ignores the leading byte-order mark.")]
	public void ReadSnapshotRows_Should_Read_The_Key_And_The_Value_Column() {
		// Arrange
		string data = "﻿" + JsonSerializer.Serialize(new {
			PackageData = new object[] {
				new { Row = new object[] {
					new { SchemaColumnUId = IdColumnUId.ToString(), Value = TargetRow.ToString() },
					new { SchemaColumnUId = FileColumnUId.ToString(), Value = "AAEC" }
				} },
				new { Row = new object[] { new { SchemaColumnUId = FileColumnUId.ToString(), Value = "AAEC" } } }
			}
		});

		// Act
		List<(Guid Id, string Value)> rows = PrintableBindingReader.ReadSnapshotRows(data, IdColumnUId, FileColumnUId);

		// Assert
		rows.Should().Equal([(TargetRow, "AAEC")], because: "the keyed row is read with its file value and the row without a key is skipped");
	}

	[TestCase(null)]
	[TestCase("")]
	[TestCase("﻿")]
	[Description("ReadSnapshotRows returns no row for an empty snapshot.")]
	public void ReadSnapshotRows_Should_Return_Nothing_For_An_Empty_Snapshot(string data) {
		// Arrange
		Guid valueColumn = Guid.Empty;

		// Act
		List<(Guid Id, string Value)> rows = PrintableBindingReader.ReadSnapshotRows(data, IdColumnUId, valueColumn);

		// Assert
		rows.Should().BeEmpty(because: "an empty snapshot holds no row");
	}
}
