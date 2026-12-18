using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Serialization;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using ModelContextProtocol.Server;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// Guards the aliases <c>get-tool-contract</c> publishes against the binding code (row 93): every second spelling an
/// MCP argument record binds is marked, every mark names a real argument, and every marked alias reaches the
/// contract of every tool that binds the record, at the scope it is bound at.
/// </summary>
[TestFixture]
[Category("Unit")]
public sealed class McpArgumentAliasContractTests {

	[Test]
	[Description("Every argument property that is a second spelling of another (an *Alias or Legacy* property, or one described as 'Alias for ...') carries [McpArgumentAlias], so a new alias cannot be bound without reaching the contract.")]
	public void Every_Alias_Property_Of_A_Tool_Argument_Record_Should_Be_Marked() {
		// Act
		string[] unmarked = [.. ArgumentRecords()
			.SelectMany(type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
			.Where(property => property.GetCustomAttribute<JsonPropertyNameAttribute>() is not null)
			.Where(LooksLikeAlias)
			.Where(property => property.GetCustomAttribute<McpArgumentAliasAttribute>() is null)
			.Select(property => $"{property.DeclaringType!.Name}.{property.Name}")
			.Distinct()
			.OrderBy(name => name, StringComparer.Ordinal)];

		// Assert
		string.Join(Environment.NewLine, unmarked).Should().BeEmpty(
			because: "an alias the binding reads but the contract does not list is a clio rule a caller has to copy");
	}

	[Test]
	[Description("Every [McpArgumentAlias] names an argument its own record binds, and has a known status.")]
	public void Every_Alias_Mark_Should_Name_An_Argument_Of_Its_Record() {
		// Act
		string[] broken = [.. ArgumentRecords()
			.SelectMany(type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
				.Select(property => (Type: type, Property: property,
					Mark: property.GetCustomAttribute<McpArgumentAliasAttribute>())))
			.Where(entry => entry.Mark is not null)
			.Where(entry => !JsonNames(entry.Type).Contains(entry.Mark!.CanonicalName)
				|| entry.Mark.Status is not (McpArgumentAliasAttribute.Accepted or McpArgumentAliasAttribute.Rejected)
				|| string.IsNullOrWhiteSpace(entry.Mark.Message))
			.Select(entry => $"{entry.Type.Name}.{entry.Property.Name} -> {entry.Mark!.CanonicalName}")
			.Distinct()];

		// Assert
		string.Join(Environment.NewLine, broken).Should().BeEmpty(
			because: "an alias of an argument the record does not bind would send the caller to a name clio ignores");
	}

	[Test]
	[Description("The contract of every registered tool lists every alias its argument records mark, with the mark's status, and no hand-written alias of the same spelling says otherwise.")]
	public void Every_Tool_Contract_Should_List_The_Aliases_Its_Binding_Marks() {
		// Arrange
		McpToolInvokerRegistry registry = EmittedSchemaProbe.BuildProductionRegistry();
		List<string> missing = [];
		int checkedAliases = 0;

		// Act
		foreach (string toolName in registry.ToolNames.OrderBy(name => name, StringComparer.Ordinal)) {
			MethodInfo? method = ToolMethod(toolName);
			if (method is null) {
				continue;
			}
			IReadOnlyList<ToolContractAlias> marked = McpArgumentAliasCatalog.Derive(method);
			if (marked.Count == 0) {
				continue;
			}
			ToolContractDefinition contract = ToolContractCatalog.GetContracts([toolName], registry).Tools.Single();
			foreach (ToolContractAlias alias in marked) {
				checkedAliases++;
				ToolContractAlias[] published = [.. contract.Aliases.Where(entry =>
					string.Equals(entry.Scope, alias.Scope, StringComparison.OrdinalIgnoreCase)
					&& string.Equals(entry.CanonicalName, alias.CanonicalName, StringComparison.OrdinalIgnoreCase)
					&& string.Equals(entry.Alias, alias.Alias, StringComparison.OrdinalIgnoreCase))];
				if (published.Length != 1 || published[0] != alias) {
					missing.Add($"{toolName}: {alias.Scope} {alias.Alias} -> {alias.CanonicalName} ({alias.Status}); "
						+ $"published {published.Length}");
				}
			}
		}

		// Assert
		checkedAliases.Should().BeGreaterThan(0, because: "the registry has tools whose records mark aliases");
		string.Join(Environment.NewLine, missing).Should().BeEmpty(
			because: "get-tool-contract must state each alias exactly as the binding reads it");
	}

	[TestCase("create-entity-schema", "columns[]", "data-value-type", "type", McpArgumentAliasAttribute.Accepted)]
	[TestCase("create-entity-schema", "columns[]", "column-name", "name", McpArgumentAliasAttribute.Accepted)]
	[TestCase("create-entity-schema", "parameter", "title", "title-localizations", McpArgumentAliasAttribute.Accepted)]
	[TestCase("update-entity-schema", "operations[]", "name", "column-name", McpArgumentAliasAttribute.Accepted)]
	[TestCase("update-entity-schema", "operations[]", "description", "description-localizations", McpArgumentAliasAttribute.Rejected)]
	[TestCase("modify-entity-schema-column", "parameter", "is-required", "required", McpArgumentAliasAttribute.Accepted)]
	[TestCase("sync-schemas", "operations[].columns[]", "reference-schema", "reference-schema-name", McpArgumentAliasAttribute.Accepted)]
	[TestCase("sync-schemas", "operations[].update-operations[]", "caption", "title-localizations", McpArgumentAliasAttribute.Accepted)]
	[Description("Nested aliases carry the scope of the array they are bound in, so a caller can tell a column alias from a top-level argument.")]
	public void Contract_Should_Publish_A_Nested_Alias_At_Its_Binding_Scope(
		string toolName, string scope, string alias, string canonicalName, string status) {
		// Arrange
		McpToolInvokerRegistry registry = EmittedSchemaProbe.BuildProductionRegistry();

		// Act
		ToolContractDefinition contract = ToolContractCatalog.GetContracts([toolName], registry).Tools.Single();

		// Assert
		contract.Aliases.Should().ContainSingle(entry => entry.Scope == scope && entry.Alias == alias
				&& entry.CanonicalName == canonicalName,
			because: "the alias is bound at that scope").Which.Status.Should().Be(status,
			because: "the status is the one the binding applies");
	}

	[Test]
	[Description("Every mark on a record the independent walker reaches is published by some tool's contract, with its alias, canonical name and status, so no walker limit can hide a mark (PR #2083 review).")]
	public void Every_Mark_The_Independent_Walker_Finds_Should_Be_Published() {
		// Arrange
		McpToolInvokerRegistry registry = EmittedSchemaProbe.BuildProductionRegistry();
		ToolContractAlias[] published = [.. registry.ToolNames
			.SelectMany(toolName => ToolContractCatalog.GetContracts([toolName], registry).Tools.Single().Aliases)];

		// Act
		string[] unpublished = [.. ArgumentRecords()
			.SelectMany(type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
			.Select(property => (Json: property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name,
				Mark: property.GetCustomAttribute<McpArgumentAliasAttribute>(), property.DeclaringType))
			.Where(entry => entry.Json is not null && entry.Mark is not null)
			.Where(entry => !published.Any(alias => alias.Alias == entry.Json
				&& alias.CanonicalName == entry.Mark!.CanonicalName && alias.Status == entry.Mark.Status))
			.Select(entry => $"{entry.DeclaringType!.Name}.{entry.Json} -> {entry.Mark!.CanonicalName}")
			.Distinct()];

		// Assert
		unpublished.Should().BeEmpty(because: "a mark that no contract publishes is an alias callers are never told about");
	}

	[Test]
	[Description("create-entity-schema reads 'title' and a column's 'caption' as the en-US title when no title-localizations are sent, as the accepted aliases promise (PR #2083 review).")]
	public void Create_Path_Should_Read_Title_And_Caption_As_The_EnUs_Title() {
		// Arrange
		CreateEntitySchemaArgs args = new("UsrPkg", "UsrVehicle", null!, "dev",
			Columns: [new CreateEntitySchemaColumnArgs("UsrModel", "Text") { LegacyCaption = "Model" }]) {
			LegacyTitle = "Vehicle"
		};

		// Act
		Clio.Command.CreateEntitySchemaOptions options = CreateEntitySchemaTool.CreateOptions(args, null, false);

		// Assert
		options.TitleLocalizations.Should().ContainKey("en-US", because: "the alias fills the en-US title")
			.WhoseValue.Should().Be("Vehicle", because: "title is read as the en-US title");
		options.Columns.Should().ContainSingle(because: "one column was sent")
			.Which.Should().Contain("Model", because: "the column's caption is read as its en-US title");
	}

	private static bool LooksLikeAlias(PropertyInfo property) =>
		// "Alias" alone is a value named alias (a knowledge source's alias), not a second spelling of an argument.
		(property.Name.EndsWith("Alias", StringComparison.Ordinal) && property.Name != "Alias")
		|| property.Name.StartsWith("Legacy", StringComparison.Ordinal)
		|| (property.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()?.Description ?? string.Empty)
			.StartsWith("Alias for ", StringComparison.Ordinal);

	private static HashSet<string> JsonNames(Type type) =>
		[.. type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
			.Select(property => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name)
			.Where(name => name is not null)!];

	private static MethodInfo? ToolMethod(string toolName) =>
		McpToolSchemaCatalog.TryGetToolMethod(toolName, out MethodInfo? method) ? method : null;

	// Every clio record an MCP tool binds JSON into, reached from the tool methods' parameters through nested
	// objects and arrays of objects. Walked here independently of McpArgumentAliasCatalog so the guard does not
	// trust the walker it guards.
	private static IEnumerable<Type> ArgumentRecords() {
		Assembly clio = typeof(McpArgumentAliasCatalog).Assembly;
		HashSet<Type> seen = [];
		Queue<Type> pending = new(clio.GetTypes()
			.SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
			.Where(method => method.GetCustomAttribute<McpServerToolAttribute>() is not null)
			.SelectMany(method => method.GetParameters())
			.Select(parameter => parameter.ParameterType));
		while (pending.Count > 0) {
			Type type = pending.Dequeue();
			Type candidate = ElementType(type) ?? type;
			if (candidate.Assembly != clio || !candidate.IsClass || !seen.Add(candidate)) {
				continue;
			}
			foreach (PropertyInfo property in candidate.GetProperties(BindingFlags.Public | BindingFlags.Instance)) {
				pending.Enqueue(property.PropertyType);
			}
		}
		return seen;
	}

	private static Type? ElementType(Type type) =>
		type == typeof(string)
			? null
			: type.GetInterfaces().Append(type)
				.FirstOrDefault(candidate => candidate.IsGenericType
					&& candidate.GetGenericTypeDefinition() == typeof(IEnumerable<>))
				?.GetGenericArguments()[0];
}
