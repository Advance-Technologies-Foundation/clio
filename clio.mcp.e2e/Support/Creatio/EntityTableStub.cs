using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Clio.Mcp.E2E.Support.Creatio;

/// <summary>
/// One object of a <see cref="CreatioSiteStub"/> with its rows and the package data that binds them, as far as
/// sync-schemas reads and writes them. The object is there once the designer has saved it.
/// </summary>
/// <param name="name">The schema name of the object.</param>
internal sealed class EntityTableStub(string name) : IDisposable {

	private const string SchemaUId = "bbbbbbbb-0000-0000-0000-000000000001";
	private const string IdColumnUId = "bbbbbbbb-0000-0000-0000-000000000002";
	private const string NameColumnUId = "bbbbbbbb-0000-0000-0000-000000000003";
	private const string ParentUId = "bbbbbbbb-0000-0000-0000-000000000004";

	private readonly Lock _lock = new();
	private readonly List<(string Id, string? Name)> _rows = [];
	private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly ManualResetEventSlim _released = new();
	private volatile bool _goesOn;
	private string? _design;
	private (string UId, string Name)? _binding;
	private string _boundIds = "[]";
	private string _boundColumns = "[]";

	/// <summary>The Name of the row whose insert gets no answer, and is not stored, until <see cref="LetGo"/>.</summary>
	public string? StopsAt { get; set; }

	/// <summary>Ends when the insert of <see cref="StopsAt"/> has come.</summary>
	public Task Stopped => _stopped.Task;

	/// <summary>The Name of every row, in the order they were written.</summary>
	public IReadOnlyList<string?> Names {
		get {
			lock (_lock) {
				return [.. _rows.Select(row => row.Name)];
			}
		}
	}

	/// <summary>How many of the rows the package data ships.</summary>
	public int BoundRows {
		get {
			lock (_lock) {
				return _rows.Count(row => _boundIds.Contains(row.Id, StringComparison.OrdinalIgnoreCase));
			}
		}
	}

	/// <summary>Answers a request that is about this object.</summary>
	/// <param name="path">The requested path.</param>
	/// <param name="request">The request body.</param>
	/// <returns>The answer, or <see langword="null"/> when the request is about something else.</returns>
	public string? AnswerTo(string path, string request) {
		if (path.EndsWith("/InsertQuery", StringComparison.OrdinalIgnoreCase) && IsAbout(request, name)) {
			return Insert(request);
		}
		lock (_lock) {
			if (path.EndsWith("/SelectQuery", StringComparison.OrdinalIgnoreCase)) {
				return Select(request);
			}
			if (path.Contains("/EntitySchemaDesignerService.svc/", StringComparison.OrdinalIgnoreCase)
				|| path.EndsWith("/IsODataBuildRunning", StringComparison.OrdinalIgnoreCase)) {
				return Design(path[(path.LastIndexOf('/') + 1)..], request);
			}
			if (path.EndsWith("/RuntimeEntitySchemaRequest", StringComparison.OrdinalIgnoreCase)) {
				return request.Contains($"\"{name}\"", StringComparison.Ordinal) ? Schema() : null;
			}
			if (path.EndsWith("/SchemaDataDesignerService.svc/GetBoundSchemaData", StringComparison.OrdinalIgnoreCase)) {
				return JsonSerializer.Serialize(new {
					success = true,
					items = JsonSerializer.Serialize(_rows.Where(row => _boundIds.Contains(row.Id, StringComparison.OrdinalIgnoreCase))
						.Select(row => new { row.Id, row.Name }))
				});
			}
			if (!path.EndsWith("/SchemaDataDesignerService.svc/SaveSchema", StringComparison.OrdinalIgnoreCase)) {
				return null;
			}
			using JsonDocument saved = JsonDocument.Parse(request);
			_binding = (saved.RootElement.GetProperty("uId").GetString()!, saved.RootElement.GetProperty("name").GetString()!);
			_boundIds = saved.RootElement.GetProperty("boundRecordIds").GetRawText();
			_boundColumns = JsonSerializer.Serialize(saved.RootElement.GetProperty("columns").EnumerateArray().Select(column => new {
				ColumnUId = column.GetProperty("uId").GetString(),
				ColumnName = column.GetProperty("name").GetString(),
				IsKey = column.GetProperty("isKey").GetBoolean(),
				IsForceUpdate = column.GetProperty("isForceUpdate").GetBoolean(),
				DataValueTypeUId = column.GetProperty("dataValueTypeUId").GetString()
			}));
			return """{"success":true}""";
		}
	}

	/// <summary>Stores the row at <see cref="StopsAt"/> and answers its insert, so its caller goes on.</summary>
	public void LetGo() {
		_goesOn = true;
		_released.Set();
	}

	/// <inheritdoc />
	public void Dispose() => _released.Set();

	private string? Design(string method, string request) {
		switch (method) {
			case "CheckUniqueSchemaName":
				return _design is null ? """{"success":true,"value":true}""" : """{"success":true,"value":false}""";
			case "IsODataBuildRunning":
				return """{"success":true,"value":false}""";
			case "CreateNewSchema":
				return $$$"""{"success":true,"schema":{"uId":"{{{SchemaUId}}}","columns":[]}}""";
			case "GetAvailableParentSchemas":
				return $$"""{"success":true,"items":[{"uId":"{{ParentUId}}","name":"BaseEntity"}]}""";
			case "AssignParentSchema":
				return JsonSerializer.Serialize(new {
					success = true,
					schema = new { uId = SchemaUId, columns = Array.Empty<object>(), parentSchema = new { uId = ParentUId, name = "BaseEntity" } }
				});
			case "SaveSchema":
				_design = request;
				return $$"""{"success":true,"schemaUid":"{{SchemaUId}}"}""";
			case "GetSchemaDesignItem" when _design is not null:
				return $"{{\"success\":true,\"schema\":{_design}}}";
			default:
				return null;
		}
	}

	private static bool IsAbout(string request, string schema) =>
		request.Contains($"\"rootSchemaName\":\"{schema}\"", StringComparison.Ordinal);

	private string Insert(string request) {
		using JsonDocument insert = JsonDocument.Parse(request);
		JsonElement values = insert.RootElement.GetProperty("columnValues").GetProperty("items");
		string? rowName = Read(values, "Name");
		if (rowName is not null && rowName == StopsAt) {
			_stopped.TrySetResult();
			_released.Wait();
			if (!_goesOn) {
				return """{"success":false}""";
			}
		}
		lock (_lock) {
			_rows.Add((Read(values, "Id")!, rowName));
		}
		return """{"success":true,"rowsAffected":1}""";
	}

	private static string? Read(JsonElement values, string column) =>
		values.TryGetProperty(column, out JsonElement value)
			? value.GetProperty("parameter").GetProperty("value").GetString()
			: null;

	private string? Select(string request) {
		if (IsAbout(request, "SysSchema")) {
			return _design is not null && request.Contains($"\"{name}\"", StringComparison.Ordinal)
				? Rows(new { Id = SchemaUId, UId = SchemaUId, Name = name, PackageName = "UsrProbe", PackageMaintainer = "stub",
					ParentSchemaName = "BaseEntity", Caption = name })
				: null;
		}
		if (IsAbout(request, "SysCulture")) {
			return Rows(new { Name = "en-US", Active = true });
		}
		if (IsAbout(request, "SysPackageSchemaData")) {
			return _binding is { } binding && (request.Contains($"\"{binding.Name}\"", StringComparison.Ordinal)
					|| request.Contains(binding.UId, StringComparison.OrdinalIgnoreCase))
				? Rows(new { Id = binding.UId, binding.UId, binding.Name, EntitySchemaName = name, InstallType = 0 })
				: Rows<object>();
		}
		if (IsAbout(request, "SysPackageSchemaDataColumn")) {
			return $$"""{"success":true,"rows":{{_boundColumns}}}""";
		}
		if (!IsAbout(request, name)) {
			return null;
		}
		// The read of the names has no filter by a row; the look-up of one Id names it.
		bool readsNames = request.Contains("\"columnPath\":\"Name\"", StringComparison.Ordinal);
		return Rows([.. _rows.Where(row => readsNames || request.Contains(row.Id, StringComparison.OrdinalIgnoreCase))
			.Select(row => new { row.Id, row.Name })]);
	}

	private static string Rows<T>(params T[] rows) => JsonSerializer.Serialize(new { success = true, rowConfig = new { }, rows });

	private string Schema() => JsonSerializer.Serialize(new {
		success = true,
		schema = new {
			uId = SchemaUId,
			name,
			primaryColumnUId = IdColumnUId,
			columns = new {
				Items = new Dictionary<string, object> {
					[IdColumnUId] = new { uId = IdColumnUId, name = "Id", dataValueType = 0 },
					[NameColumnUId] = new { uId = NameColumnUId, name = "Name", dataValueType = 28 }
				}
			}
		}
	});
}
