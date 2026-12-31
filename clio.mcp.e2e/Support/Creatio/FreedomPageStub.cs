using System;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Clio.Mcp.E2E.Support.Creatio;

/// <summary>
/// One web Freedom UI page of a <see cref="CreatioSiteStub"/>. It is read and saved through the requests the page tools
/// send, its checksum changes with every save, and <see cref="ChangeBySomebodyElse"/> stands for a colleague who saves
/// it in the designer.
/// </summary>
/// <param name="name">The schema name of the page.</param>
internal sealed class FreedomPageStub(string name) {

	private const string PageUId = "aaaaaaaa-0000-0000-0000-000000000001";
	private const string PackageUId = "33333333-3333-3333-3333-333333333333";
	private const string PackageName = "UsrProbe";
	private const string CulturesAnswer = """
		{"success":true,"rowConfig":{},"rows":[{"Name":"en-US","Active":true},{"Name":"es-ES","Active":true}]}
		""";

	private readonly Lock _lock = new();
	// Its own, so that no checksum of one page is ever the checksum of another.
	private readonly string _checksumPrefix = Guid.NewGuid().ToString("N");
	private JsonObject _schema = new() {
		["uId"] = PageUId,
		["name"] = name,
		["body"] = BuildBody(name, "first"),
		["package"] = new JsonObject { ["uId"] = PackageUId, ["name"] = PackageName },
		["localizableStrings"] = new JsonArray(),
		["caption"] = new JsonArray(),
		["schemaType"] = 9
	};
	private int _version = 1;

	/// <summary>The stored page body.</summary>
	public string Body {
		get {
			lock (_lock) {
				return _schema["body"]!.GetValue<string>();
			}
		}
	}

	/// <summary>Builds a body the page tools accept, told apart by the handler it carries.</summary>
	/// <param name="name">The schema name of the page.</param>
	/// <param name="mark">What tells this body from another one.</param>
	/// <returns>The page body.</returns>
	public static string BuildBody(string name, string mark) =>
		$"define(\"{name}\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ {{ return {{ "
		+ "viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, "
		+ "viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, "
		+ "modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, "
		+ $"handlers: /**SCHEMA_HANDLERS*/[{{ request: \"usr.{mark}\", handler: async (request, next) => next?.handle(request) }}]/**SCHEMA_HANDLERS*/, "
		+ "converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, "
		+ "validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });";

	/// <summary>Saves the page past clio, as a colleague does in the designer.</summary>
	/// <param name="mark">What tells the colleague's body from another one.</param>
	/// <returns>The body the page has now.</returns>
	public string ChangeBySomebodyElse(string mark) {
		string body = BuildBody(name, mark);
		lock (_lock) {
			_schema["body"] = body;
			_version++;
		}
		return body;
	}

	/// <summary>Answers a request that is about this page.</summary>
	/// <param name="path">The requested path.</param>
	/// <param name="request">The request body.</param>
	/// <returns>The answer, or <see langword="null"/> when the request is about something else.</returns>
	public string? AnswerTo(string path, string request) {
		lock (_lock) {
			if (path.EndsWith("/SelectQuery", StringComparison.OrdinalIgnoreCase)) {
				return request.Contains("\"rootSchemaName\":\"SysSchema\"", StringComparison.Ordinal) ? SchemaRow()
					: request.Contains("\"rootSchemaName\":\"SysCulture\"", StringComparison.Ordinal) ? CulturesAnswer
					: null;
			}
			if (path.EndsWith("/GetDesignPackageUId", StringComparison.OrdinalIgnoreCase)) {
				return new JsonObject { ["success"] = true, ["uId"] = PackageUId }.ToJsonString();
			}
			if (path.EndsWith("/GetParentSchemas", StringComparison.OrdinalIgnoreCase)) {
				return new JsonObject { ["success"] = true, ["values"] = new JsonArray(_schema.DeepClone()) }.ToJsonString();
			}
			if (path.EndsWith("/ClientUnitSchemaDesignerService.svc/GetSchema", StringComparison.OrdinalIgnoreCase)) {
				return new JsonObject { ["success"] = true, ["schema"] = _schema.DeepClone() }.ToJsonString();
			}
			if (!path.EndsWith("/ClientUnitSchemaDesignerService.svc/SaveSchema", StringComparison.OrdinalIgnoreCase)) {
				return null;
			}
			_schema = JsonNode.Parse(request)!.AsObject();
			_version++;
			return """{"success":true}""";
		}
	}

	// A superset of the columns the page tools select: they read them by name.
	private string SchemaRow() => JsonSerializer.Serialize(new {
		success = true,
		rowConfig = new { },
		rows = new[] {
			new {
				Id = PageUId, UId = PageUId, Name = name, PackageName, PackageUId, ParentSchemaName = "PageWithTabsFreedomTemplate",
				ManagerName = "ClientUnitSchemaManager", Checksum = $"{_checksumPrefix}-{_version}",
				ModifiedOn = $"2026-01-01T00:00:{_version:00}"
			}
		}
	});
}
