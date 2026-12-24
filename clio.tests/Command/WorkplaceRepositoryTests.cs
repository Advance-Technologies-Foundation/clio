using System;
using System.Linq;
using System.Text;
using Clio.Command;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>
/// Behaviour of <see cref="WorkplaceRepository"/> that does not depend on a live environment: the client-type
/// fallback for a translated profile, and finding a row in a binding's bound data.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class WorkplaceRepositoryTests {

	private const string IdColumnUId = "ae0e45ca-c495-4fe7-a39d-3ab7278e1617";
	private const string MobileId = "be8ab9ee-344e-4a56-8c97-41c84f22bd88";
	private const string WebId = "195785b4-f55a-4e72-ace3-6480b54c8fa5";

	[TestCase("Mobile", MobileId)]
	[TestCase("Web", WebId)]
	[Description("Falls back to the seeded client-type id when the profile culture translates SysApplicationClientType.Name.")]
	public void FindClientTypeId_ShouldUseSeededId_WhenNameIsTranslated(string name, string expected) {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($$"""
				{"success":true,"rows":[{"Id":"{{MobileId}}","Name":"Мобільний"},{"Id":"{{WebId}}","Name":"Веб"}]}
				""");
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>()).Returns("http://host/DataService/Select");
		WorkplaceRepository repository = new(client, urlBuilder);

		// Act
		Guid? id = repository.FindClientTypeId(name);

		// Assert
		id.Should().Be(Guid.Parse(expected), because: "the seeded row exists even when its name is translated");
	}

	[Test]
	[Description("A confirmed select without a rows list throws (APD-20804): read as no bindings, it let a move drop the package's My applications bindings while a placement still needed them.")]
	public void FindBindingNames_ShouldThrow_WhenTheAnswerHasNoRows() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success":true}""");
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>()).Returns("http://host/DataService/Select");
		WorkplaceRepository repository = new(client, urlBuilder);

		// Act
		Action act = () => repository.FindBindingNames(Guid.NewGuid(), WorkplacePlacementService.SectionPlacementSchema);

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "an answer without rows says nothing about the bindings")
			.WithMessage("*SysPackageSchemaData*rows*", because: "the message names what could not be read");
	}

	[TestCase("""{"success":true,"rows":[{"Name":"SysModuleInWorkplace_UsrOrders"},{}]}""")]
	[TestCase("""{"success":true,"rows":[{"Name":"SysModuleInWorkplace_UsrOrders"},{"Name":null}]}""")]
	[TestCase("""{"success":true,"rows":[{"Name":"SysModuleInWorkplace_UsrOrders"},{"Name":"  "}]}""")]
	[Description("The strict list never drops a nameless row: it reports the list incomplete (APD-20804).")]
	public void ListBindingNames_ShouldReportIncomplete_WhenARowHasNoName(string answer) {
		// Arrange
		WorkplaceRepository repository = RepositoryAnswering(answer);

		// Act
		BindingNameList list = repository.ListBindingNames(Guid.NewGuid(), "SysModuleInWorkplace");

		// Assert
		list.Names.Should().Equal(["SysModuleInWorkplace_UsrOrders"], because: "the named binding is still listed");
		list.Incomplete.Should().Contain("without a name", because: "a nameless row may be a binding the caller needs");
	}

	[Test]
	[Description("The strict list reports a read that fills the row limit as incomplete, and asks for that limit.")]
	public void ListBindingNames_ShouldReportIncomplete_WhenTheRowLimitIsReached() {
		// Arrange
		string rows = string.Join(",", Enumerable.Range(0, WorkplaceRepository.BindingNameReadLimit)
			.Select(index => $$"""{"Name":"B{{index}}"}"""));
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($$"""{"success":true,"rows":[{{rows}}]}""");
		WorkplaceRepository repository = new(client, SelectUrl());

		// Act
		BindingNameList list = repository.ListBindingNames(Guid.NewGuid(), "SysModuleInWorkplace");

		// Assert
		list.Incomplete.Should().Contain("limit", because: "a full page may have more rows");
		client.Received().ExecutePostRequest(Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains($"\"rowCount\":{WorkplaceRepository.BindingNameReadLimit}")),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("Reads every direct package dependency and skips a row with a blank package name.")]
	public void FindPackageDependencies_ShouldReturnEveryDependency() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""
				{"success":true,"rows":[
					{"PackageName":"UsrOrdersApp","DependsOnPackageName":"CrtOrder"},
					{"PackageName":"CrtOrder","DependsOnPackageName":"CrtBase"},
					{"PackageName":null,"DependsOnPackageName":"CrtBase"}]}
				""");
		WorkplaceRepository repository = new(client, SelectUrl());

		// Act
		var dependencies = repository.FindPackageDependencies();

		// Assert
		dependencies.Should().Equal([("UsrOrdersApp", "CrtOrder"), ("CrtOrder", "CrtBase")],
			because: "a row without a package name says nothing");
	}

	[Test]
	[Description("Throws when the dependency read fails, so the caller can tell an unknown answer from no dependencies.")]
	public void FindPackageDependencies_ShouldThrow_WhenTheReadFails() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success":false}""");
		WorkplaceRepository repository = new(client, SelectUrl());

		// Act
		Action act = () => repository.FindPackageDependencies();

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*package dependencies*",
			because: "a failed read must not read as a package with no dependencies");
	}

	[Test]
	[Description("Answers several rows from one read of the schema's bindings, and leaves out a row no binding ships.")]
	public void FindBindingsShippingRows_ShouldAnswerEveryRowFromOneRead() {
		// Arrange
		Guid bound = Guid.NewGuid();
		Guid unbound = Guid.NewGuid();
		string data = Convert.ToBase64String(Encoding.UTF8.GetBytes(BoundData(bound, Guid.NewGuid())));
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($$"""{"success":true,"rows":[{"PackageName":"CrtBase","Name":"SysAdminUnit_Roles","Data":"{{data}}"}]}""");
		WorkplaceRepository repository = new(client, SelectUrl());

		// Act
		var shipping = repository.FindBindingsShippingRows("SysAdminUnit", [bound, unbound]);

		// Assert
		shipping.Should().ContainKey(bound).WhoseValue.Should().Equal([new PackageBindingRecord("CrtBase", "SysAdminUnit_Roles")]);
		shipping.Should().NotContainKey(unbound, because: "no binding ships that row");
		client.Received(1).ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(),
			Arg.Any<int>());
	}

	[Test]
	[Description("Refuses to answer several rows from a read that filled its row limit, since it may have missed a binding.")]
	public void FindBindingsShippingRows_ShouldThrow_WhenTheRowLimitIsReached() {
		// Arrange
		string rows = string.Join(",", Enumerable.Range(0, WorkplaceRepository.BindingNameReadLimit)
			.Select(index => $$"""{"PackageName":"P{{index}}","Name":"B{{index}}","Data":null}"""));
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($$"""{"success":true,"rows":[{{rows}}]}""");
		WorkplaceRepository repository = new(client, SelectUrl());

		// Act
		Action act = () => repository.FindBindingsShippingRows("SysAdminUnit", [Guid.NewGuid()]);

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*SysAdminUnit*limit*",
			because: "a partial read could make a bound role look unbound");
	}

	[Test]
	[Description("Refuses to answer several rows when a binding came back without a name, which may be the one that ships a row.")]
	public void FindBindingsShippingRows_ShouldThrow_WhenABindingHasNoName() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success":true,"rows":[{"PackageName":"CrtBase","Name":null,"Data":null}]}""");
		WorkplaceRepository repository = new(client, SelectUrl());

		// Act
		Action act = () => repository.FindBindingsShippingRows("SysAdminUnit", [Guid.NewGuid()]);

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*without a package or binding name*",
			because: "a nameless binding cannot be ruled out as the one that ships the row");
	}

	[Test]
	[Description("A complete strict list has no reason.")]
	public void ListBindingNames_ShouldBeComplete_WhenEveryRowHasAName() {
		// Act
		BindingNameList list = RepositoryAnswering("""{"success":true,"rows":[{"Name":"A"},{"Name":"B"}]}""")
			.ListBindingNames(Guid.NewGuid(), "SysModuleInWorkplace");

		// Assert
		list.Incomplete.Should().BeNull(because: "every row was read");
		list.Names.Should().Equal(["A", "B"], because: "both bindings are listed");
	}

	private static IServiceUrlBuilder SelectUrl() {
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>()).Returns("http://host/DataService/Select");
		return urlBuilder;
	}

	private static WorkplaceRepository RepositoryAnswering(string answer) {
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(answer);
		return new WorkplaceRepository(client, SelectUrl());
	}

	[Test]
	[Description("A confirmed select with an empty rows list is no rows.")]
	public void FindBindingNames_ShouldReturnNone_WhenRowsAreEmpty() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success":true,"rows":[]}""");
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>()).Returns("http://host/DataService/Select");
		WorkplaceRepository repository = new(client, urlBuilder);

		// Act
		var names = repository.FindBindingNames(Guid.NewGuid(), WorkplacePlacementService.SectionPlacementSchema);

		// Assert
		names.Should().BeEmpty(because: "the site answered with no rows");
	}

	[Test]
	[Description("Finds the row by its Id cell in the bound data, also behind a byte-order mark.")]
	public void BindingDataShipsRow_ShouldMatchIdCell() {
		// Arrange
		Guid row = Guid.NewGuid();
		string data = "﻿" + BoundData(row, Guid.NewGuid());

		// Act
		bool? ships = WorkplaceRepository.BindingDataShipsRow(data, row);

		// Assert
		ships.Should().BeTrue(because: "the row's Id cell carries the id");
	}

	[Test]
	[Description("Decodes base64 bound data before matching.")]
	public void BindingDataShipsRow_ShouldDecodeBase64() {
		// Arrange
		Guid row = Guid.NewGuid();
		string data = Convert.ToBase64String(Encoding.UTF8.GetBytes(BoundData(row, Guid.NewGuid())));

		// Act
		bool? ships = WorkplaceRepository.BindingDataShipsRow(data, row);

		// Assert
		ships.Should().BeTrue(because: "the binary column may arrive base64-encoded");
	}

	[Test]
	[Description("Does not match an id that appears only as a lookup value, and reports unreadable data as unknown rather than as not shipped.")]
	public void BindingDataShipsRow_ShouldIgnoreLookupValuesAndBadData() {
		// Arrange
		Guid lookup = Guid.NewGuid();
		string data = BoundData(Guid.NewGuid(), lookup);

		// Act
		bool? lookupMatches = WorkplaceRepository.BindingDataShipsRow(data, lookup);
		bool? badDataMatches = WorkplaceRepository.BindingDataShipsRow("not json", lookup);
		bool? missingDataMatches = WorkplaceRepository.BindingDataShipsRow(null, lookup);

		// Assert
		lookupMatches.Should().BeFalse(because: "only the Id cell identifies the bound row");
		badDataMatches.Should().BeNull(because: "a safety check must not read unparseable data as 'not shipped'");
		missingDataMatches.Should().BeNull(because: "missing data says nothing about the binding");
	}

	[Test]
	[Description("Bound data with a lone UTF-16 surrogate, which JsonDocument refuses with an ArgumentException, is reported as unknown.")]
	public void BindingDataShipsRow_ShouldReportUnknown_WhenDataHasALoneSurrogate() {
		// Arrange
		Guid row = Guid.NewGuid();
		string data = BoundData(row, Guid.NewGuid()).Replace("My applications", "My \uD800 applications");

		// Act
		bool? ships = WorkplaceRepository.BindingDataShipsRow(data, row);

		// Assert
		ships.Should().BeNull(because: "one unreadable binding must be listed as unverified, not fail the whole scan");
	}

	private static string BoundData(Guid id, Guid lookup) => $$"""
		{"PackageData":[{"Row":[
		  {"SchemaColumnUId":"{{IdColumnUId}}","Value":"{{id}}"},
		  {"SchemaColumnUId":"0e3d3857-2203-40e4-b1ec-8e972007650e","Value":"{{lookup}}","DisplayValue":"My applications"}
		]}]}
		""";
}
