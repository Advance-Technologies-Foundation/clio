namespace Clio.Command {
	using System;
	using System.Collections.Generic;
	using System.IO;
	using System.Linq;
	using System.Net;
	using System.Net.Http;
	using System.Net.Sockets;
	using System.Threading;
	using System.Threading.Tasks;
	using Clio.Common;
	using Clio.Package;
	using Newtonsoft.Json;
	using Newtonsoft.Json.Linq;

	internal static class PageSchemaMetadataHelper {
		/// <summary>
		/// Canonical user-facing error for a syntactically invalid schema name. Shared by every
		/// call site that pairs with <see cref="IsValidSchemaName"/> so the message stays identical
		/// across the CLI and MCP surfaces (project-context.md: no hardcoded user-facing strings).
		/// </summary>
		internal const string SchemaNameFormatError =
			"schema-name must start with a letter and contain only letters, digits, or underscores";

		private const string ExpressionTypeKey = "expressionType";
		private const string ColumnPathKey = "columnPath";
		private const string SelectQueryUrl = "/DataService/json/SyncReply/SelectQuery";

		/// <summary>
		/// Operation label opening every transport/auth message produced by <see cref="ExecuteSelectQuery"/>,
		/// matching the label the other guarded <c>SelectQuery</c> call sites use.
		/// </summary>
		private const string SelectQueryOperationName = "SelectQuery";

		private const string FilterTypeKey = "filterType";
		private const string IsEnabledKey = "isEnabled";
		private const string ItemsKey = "items";
		private const string RootSchemaNameKey = "rootSchemaName";
		private const string OperationTypeKey = "operationType";
		private const string FiltersKey = "filters";
		private const string ColumnsKey = "columns";
		private const string RowCountKey = "rowCount";
		private const string ExpressionKey = "expression";
		private const string SysSchemaName = "SysSchema";
		private const string ManagerNameColumnPath = "ManagerName";
		private const string ClientUnitSchemaManagerName = "ClientUnitSchemaManager";
		private const string AddonSchemaManagerName = "AddonSchemaManager";
		private const string ByManagerFilterKey = "byManager";
		private const string ByNameFilterKey = "byName";
		private const string ByUIdFilterKey = "byUId";
		private const string SysPackageNameColumnPath = "SysPackage.Name";
		private const string SysPackageUIdColumnPath = "SysPackage.UId";
		private const string SchemaMetadataQueryFailedMessage = "Failed to query schema metadata";
		private const string PackageNameColumn = "PackageName";
		private const int ComparisonTypeEqual = 3;

		/// <summary>
		/// Executes a DataService <c>SelectQuery</c> and classifies the outcome into three distinct states, so
		/// that a failure to reach or authenticate against the environment is never reported as an answer about
		/// the requested data:
		/// <list type="bullet">
		/// <item><description><c>(rows, true, null)</c> — the service answered <c>success:true</c>.</description></item>
		/// <item><description><c>(empty, false, null)</c> — the service answered, and rejected the query
		/// (<c>success:false</c>). Only this state may be reported with a lookup-specific message.</description></item>
		/// <item><description><c>(empty, false, message)</c> — the request never produced a usable answer: the call
		/// timed out, the transport failed, the body was empty, or the body was an HTML login/error page instead of
		/// JSON. The message names the cause and the endpoint and must be surfaced verbatim.</description></item>
		/// </list>
		/// </summary>
		/// <param name="applicationClient">Authenticated Creatio HTTP client.</param>
		/// <param name="serviceUrlBuilder">Environment-aware URL builder.</param>
		/// <param name="query">DataService <c>SelectQuery</c> request body.</param>
		/// <param name="requireRowsArray">Whether an answer without a rows array is an error.</param>
		/// <param name="requestTimeout">Request timeout in milliseconds; no limit by default.</param>
		/// <returns>The selected rows, whether the service answered successfully, and the transport/auth error when there is one.</returns>
		/// <remarks>
		/// The non-JSON body messages come from <see cref="ServiceResponseJsonGuard"/> — the same authority the
		/// <c>SelectQuery</c> path fixed by ENG-93365 uses — so an expired session that answers with a login page
		/// produces one classified message across both copies of this plumbing rather than two divergent texts.
		/// Only the transport families that genuinely mean "this environment did not answer" are converted into a
		/// message (mirroring <c>CreatioVersionProvider.IsSoftDegradable</c>); every other exception propagates by
		/// design, because turning an unexpected programming error into a lookup failure is what hid these failures
		/// in the first place.
		/// </remarks>
		private static (JArray rows, bool success, string transportError) ExecuteSelectQuery(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			JObject query,
			bool requireRowsArray = false,
			int requestTimeout = Timeout.Infinite) {
			string url = serviceUrlBuilder.Build(SelectQueryUrl);
			string responseJson;
			try {
				responseJson = applicationClient.ExecutePostRequest(url, query.ToString(Formatting.None), requestTimeout);
			} catch (Exception ex) when (IsTimeout(ex)) {
				return (new JArray(), false, BuildTimeoutMessage(url, ex));
			} catch (Exception ex) when (IsTransportFailure(ex)) {
				return (new JArray(), false, BuildTransportMessage(url, ex));
			}

			if (string.IsNullOrWhiteSpace(responseJson))
				return (new JArray(), false,
					ServiceResponseJsonGuard.BuildEmptyBodyMessage(SelectQueryOperationName, url));

			JObject response;
			try {
				response = JObject.Parse(responseJson);
			} catch (JsonException parseException) {
				return (new JArray(), false, ServiceResponseJsonGuard.BuildNonJsonMessage(
					SelectQueryOperationName, url, responseJson, parseException));
			}

			if (!ReadSuccessFlag(response))
				return (new JArray(), false, null);
			if (response["rows"] is JArray rows)
				return (rows, true, null);
			return requireRowsArray
				? (new JArray(), false, $"{SelectQueryOperationName} at {url} reported success without a rows array.")
				: (new JArray(), true, null);
		}

		/// <summary>
		/// Reads the DataService <c>success</c> flag leniently, exactly as the previous catch-all did: a missing
		/// flag or a value Newtonsoft cannot convert to a boolean counts as a rejected query, not as an unexpected
		/// failure. Keeping this conversion lenient is what lets the bare <c>catch</c> disappear without turning an
		/// oddly shaped-but-answered response into a propagating exception.
		/// </summary>
		/// <param name="response">Parsed DataService response body.</param>
		/// <returns><see langword="true"/> when the service reported success.</returns>
		private static bool ReadSuccessFlag(JObject response) {
			JToken successToken = response["success"];
			if (successToken is null)
				return false;
			try {
				return successToken.Value<bool>();
			} catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException) {
				return false;
			}
		}

		/// <summary>
		/// Returns whether the exception means the request was sent but no response arrived in time. A read timeout
		/// reaches this code either as a <see cref="TaskCanceledException"/> (HttpClient-shaped clients) or as a
		/// <see cref="WebException"/> with <see cref="WebExceptionStatus.Timeout"/> (WebRequest-shaped clients), so
		/// both are classified as a timeout and kept distinct from a refused or failed connection.
		/// </summary>
		/// <param name="exception">Exception raised by the application client.</param>
		/// <returns><see langword="true"/> when the failure is a timeout.</returns>
		private static bool IsTimeout(Exception exception) =>
			exception is TaskCanceledException
				or TimeoutException
				|| (exception is WebException webException && webException.Status == WebExceptionStatus.Timeout);

		/// <summary>
		/// Returns whether the exception is one of the transport families that mean "this environment did not
		/// answer" — an HTTP error status, a refused or dropped connection, or a stream failure. Mirrors
		/// <c>CreatioVersionProvider.IsSoftDegradable</c> minus the JSON families, which are classified by the
		/// response-body branch instead.
		/// </summary>
		/// <param name="exception">Exception raised by the application client.</param>
		/// <returns><see langword="true"/> when the failure is a transport failure.</returns>
		private static bool IsTransportFailure(Exception exception) =>
			exception is HttpRequestException
				or WebException
				or SocketException
				or IOException;

		/// <summary>Builds the caller-actionable message for a <c>SelectQuery</c> that timed out.</summary>
		/// <param name="url">Endpoint the request was sent to.</param>
		/// <param name="exception">The timeout raised by the application client.</param>
		/// <returns>The message to surface.</returns>
		private static string BuildTimeoutMessage(string url, Exception exception) =>
			$"{SelectQueryOperationName} timed out before the environment answered (URL: {url}). "
			+ $"Detail: {SensitiveErrorTextRedactor.Redact(exception.GetReadableMessageException())}. "
			+ "This says nothing about the requested schema or package — retry the request, and if it persists "
			+ "check the environment health (healthcheck) and whether the target instance is still responding.";

		/// <summary>Builds the caller-actionable message for a <c>SelectQuery</c> that failed in transport.</summary>
		/// <param name="url">Endpoint the request was sent to.</param>
		/// <param name="exception">The transport failure raised by the application client.</param>
		/// <returns>The message to surface.</returns>
		private static string BuildTransportMessage(string url, Exception exception) =>
			$"{SelectQueryOperationName} could not be completed against the environment (URL: {url}). "
			+ $"Transport error: {SensitiveErrorTextRedactor.Redact(exception.GetReadableMessageException())}. "
			+ "This says nothing about the requested schema or package — verify that the environment is registered "
			+ "with valid credentials (reg-web-app, then healthcheck), that the site is running and reachable, and "
			+ "retry the request.";

		private static JObject BuildComparisonFilter(string columnPath, int comparisonType, int dataValueType, JToken value) =>
			new JObject {
				[FilterTypeKey] = 1, ["comparisonType"] = comparisonType, [IsEnabledKey] = true,
				["leftExpression"] = new JObject { [ExpressionTypeKey] = 0, [ColumnPathKey] = columnPath },
				["rightExpression"] = new JObject { [ExpressionTypeKey] = 2,
					["parameter"] = new JObject { ["dataValueType"] = dataValueType, ["value"] = value } }
			};

		private static JObject BuildEqFilter(string columnPath, int dataValueType, JToken value) =>
			BuildComparisonFilter(columnPath, ComparisonTypeEqual, dataValueType, value);

		private static JObject BuildFilterGroup(params (string key, JObject filter)[] filters) {
			var items = new JObject();
			foreach ((string key, JObject filter) in filters)
				items[key] = filter;
			return new JObject {
				[FilterTypeKey] = 6, ["logicalOperation"] = 0, [IsEnabledKey] = true,
				[ItemsKey] = items
			};
		}

		private static JObject BuildUIdColumnSelection() =>
			new JObject {
				[ItemsKey] = new JObject {
					["UId"] = new JObject {
						[ExpressionKey] = new JObject { [ExpressionTypeKey] = 0, [ColumnPathKey] = "UId" }
					}
				}
			};

		internal static bool IsValidSchemaName(string name) {
			if (string.IsNullOrEmpty(name) || !char.IsLetter(name[0]))
				return false;
			return name.All(c => char.IsLetterOrDigit(c) || c == '_');
		}

		internal static bool SchemaNameExists(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			string schemaName) {
			(JToken row, _) = QuerySysSchemaRow(applicationClient, serviceUrlBuilder, schemaName, ("UId", "UId"));
			return row != null;
		}

		internal static string FindExistingSchemaInPackage(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			string schemaName,
			string packageUId) {
			var (uId, _) = QueryExistingSchemaInPackage(
				applicationClient,
				serviceUrlBuilder,
				schemaName,
				packageUId);
			return uId;
		}

		internal static (string uId, string error) QueryExistingSchemaInPackage(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			string schemaName,
			string packageUId) {
			if (string.IsNullOrWhiteSpace(schemaName) || string.IsNullOrWhiteSpace(packageUId))
				return (null, null);
			var (rows, success, transportError) = ExecuteSelectQuery(
				applicationClient, serviceUrlBuilder, BuildExistingSchemaInPackageQuery(schemaName, packageUId));
			if (transportError is not null)
				return (null, transportError);
			if (!success)
				return (null, "Failed to query schema metadata in target package.");
			return (rows.Count > 0 ? rows[0]?["UId"]?.ToString() : null, null);
		}

		/// <summary>
		/// Strict form of <see cref="QueryExistingSchemaInPackage"/> for a check whose "absent" answer authorizes a
		/// write: absence is proven only by a successful response that carries an empty <c>rows</c> array. A
		/// response without a <c>rows</c> array, or a returned row whose <c>UId</c> is not a valid GUID, is an
		/// inconclusive read and comes back as an error, never as "absent".
		/// </summary>
		/// <returns>The existing schema UId (<c>null</c> when proven absent), or the error that made the read
		/// inconclusive.</returns>
		internal static (string uId, string error) QueryExistingSchemaInPackageStrict(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			string schemaName,
			string packageUId) {
			if (string.IsNullOrWhiteSpace(schemaName) || string.IsNullOrWhiteSpace(packageUId))
				return (null, "The page schema name or the target package UId is unknown.");
			var (rows, success, error) = ExecuteSelectQuery(
				applicationClient, serviceUrlBuilder, BuildExistingSchemaInPackageQuery(schemaName, packageUId),
				requireRowsArray: true);
			if (error is not null)
				return (null, error);
			if (!success)
				return (null, "Failed to query schema metadata in target package.");
			if (rows.Count == 0)
				return (null, null);
			string uId = rows[0]?["UId"]?.ToString();
			return Guid.TryParse(uId, out Guid parsed) && parsed != Guid.Empty
				? (uId, null)
				: (null, "The schema metadata query returned a row without a valid UId.");
		}

		private static JObject BuildExistingSchemaInPackageQuery(string schemaName, string packageUId) =>
			new() {
				[RootSchemaNameKey] = SysSchemaName, [OperationTypeKey] = 0,
				[FiltersKey] = BuildFilterGroup(
					(ByNameFilterKey, BuildEqFilter("Name", 1, schemaName)),
					(ByManagerFilterKey, BuildEqFilter(ManagerNameColumnPath, 1, ClientUnitSchemaManagerName)),
					("byPackage", BuildEqFilter(SysPackageUIdColumnPath, 0, packageUId))),
				[ColumnsKey] = BuildUIdColumnSelection(),
				[RowCountKey] = 1
			};

		internal static string QueryPackageName(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			string packageUId) {
			if (string.IsNullOrWhiteSpace(packageUId))
				return null;
			// PackageService resolves virtual packages from the platform cache as well as stored packages.
			// A SysPackage query alone cannot name a destination before its first schema save.
			try {
				string url = serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetPackageProperties);
				string json = applicationClient.ExecutePostRequest(url, JsonConvert.SerializeObject(packageUId));
				if (!string.IsNullOrWhiteSpace(json)) {
					JObject response = JObject.Parse(json);
					JToken nameToken = (response["package"] as JObject)?["name"];
					string name = nameToken?.Type == JTokenType.String ? nameToken.Value<string>() : null;
					if (ReadSuccessFlag(response) && !string.IsNullOrWhiteSpace(name)) {
						return name;
					}
				}
			} catch (Exception ex) when (ex is JsonException || IsTimeout(ex) || IsTransportFailure(ex)) {
				// Optional display metadata must not prevent a page read on older/restricted servers.
				// Retain the existing best-effort stored-package lookup below.
			}
			var query = new JObject {
				[RootSchemaNameKey] = "SysPackage", [OperationTypeKey] = 0,
				[FiltersKey] = BuildFilterGroup((ByUIdFilterKey, BuildEqFilter("UId", 0, packageUId))),
				[ColumnsKey] = new JObject {
					[ItemsKey] = new JObject {
						["Name"] = new JObject { [ExpressionKey] = new JObject { [ExpressionTypeKey] = 0, [ColumnPathKey] = "Name" } }
					}
				},
				[RowCountKey] = 1
			};
			// Deliberately best-effort: this lookup only decorates a get-page response with a friendly package
			// name, and its string-returning signature has no channel for an error. A transport failure therefore
			// still degrades to "package name unknown" here rather than failing the whole call — the callers that
			// DO have an error channel are the ones that now report the classified transport message.
			var (rows, _, _) = ExecuteSelectQuery(applicationClient, serviceUrlBuilder, query);
			return rows.Count > 0 ? rows[0]?["Name"]?.ToString() : null;
		}

		internal static (string uId, string error) QueryPackageUId(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			string packageName,
			int requestTimeout = Timeout.Infinite) {
			var query = new JObject {
				[RootSchemaNameKey] = "SysPackage", [OperationTypeKey] = 0,
				[FiltersKey] = BuildFilterGroup((ByNameFilterKey, BuildEqFilter("Name", 1, packageName))),
				[ColumnsKey] = BuildUIdColumnSelection(),
				[RowCountKey] = 1
			};
			var (rows, success, transportError) = ExecuteSelectQuery(applicationClient, serviceUrlBuilder, query,
				requestTimeout: requestTimeout);
			if (transportError is not null)
				return (null, transportError);
			if (!success)
				return (null, "Failed to query SysPackage");
			if (rows.Count == 0)
				return (null, $"Package '{packageName}' not found in the target environment.");
			string uId = rows[0]["UId"]?.ToString();
			if (string.IsNullOrWhiteSpace(uId))
				return (null, $"Package '{packageName}' has no UId in the SysPackage response.");
			return (uId, null);
		}

		/// <summary>
		/// Reads <c>SysPackage.HierarchyLevel</c> of a package: the rank the platform orders the layers of a schema
		/// by, lowest first, so the layer of the package with the highest level wins.
		/// </summary>
		/// <param name="applicationClient">Client of the target environment.</param>
		/// <param name="serviceUrlBuilder">URL builder of the target environment.</param>
		/// <param name="packageName">The package name.</param>
		/// <returns>The level, or <c>null</c> and the error: a transport failure, a failed query, no row, or no
		/// numeric level.</returns>
		internal static (int? level, string error) QueryPackageHierarchyLevel(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			string packageName) {
			var query = new JObject {
				[RootSchemaNameKey] = "SysPackage", [OperationTypeKey] = 0,
				[FiltersKey] = BuildFilterGroup((ByNameFilterKey, BuildEqFilter("Name", 1, packageName))),
				[ColumnsKey] = BuildColumnSelection((HierarchyLevelColumn, HierarchyLevelColumn)),
				[RowCountKey] = 1
			};
			var (rows, success, transportError) = ExecuteSelectQuery(applicationClient, serviceUrlBuilder, query);
			if (transportError is not null)
				return (null, transportError);
			if (!success)
				return (null, "Failed to query SysPackage");
			if (rows.Count == 0)
				return (null, $"Package '{packageName}' not found in the target environment.");
			JToken level = rows[0][HierarchyLevelColumn];
			return level is { Type: JTokenType.Integer }
				? (level.Value<int>(), null)
				: (null, $"Package '{packageName}' has no HierarchyLevel in the SysPackage response.");
		}

		private const string HierarchyLevelColumn = "HierarchyLevel";

		/// <summary>
		/// Resolves a page (client-unit) schema <c>UId</c> back to its <c>Name</c> via the DataService
		/// SelectQuery endpoint. Used by <c>get-related-page-addon</c> to surface friendly page names for the
		/// UIds stored in the RelatedPage add-on metadata. Returns <c>null</c> when the UId is empty or the
		/// schema is not found. (The forward name-to-UId resolution the write path needs is package- and
		/// replacement-aware and lives in <see cref="PageSchemaResolver"/>, not here.)
		/// </summary>
		/// <remarks>
		/// Like the other <c>SysSchema</c> lookups in this helper, schema resolution intentionally uses the
		/// DataService <c>SelectQuery</c> over <c>SysSchema</c> rather than a ClioGate endpoint — the established,
		/// repo-consistent pattern (the same primitive backs <c>create-page-business-rules</c> and
		/// <c>create-page</c>), none of which introduce a ClioGate dependency (reserved for privileged
		/// write/elevated operations). Trade-off: the caller needs DataService read access to <c>SysSchema</c>
		/// (a full schema-management user); a restricted solution-management user without that access would get a
		/// SecurityException. This is a pre-existing, repo-wide limitation, accepted for consistency.
		/// </remarks>
		internal static string QueryPageSchemaNameByUId(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			string pageSchemaUId) {
			if (string.IsNullOrWhiteSpace(pageSchemaUId)) {
				return null;
			}
			(JToken row, _) = QuerySysSchemaRowByUId(applicationClient, serviceUrlBuilder, pageSchemaUId, ("Name", "Name"));
			return row?["Name"]?.ToString();
		}

		/// <summary>
		/// Resolves an object name to the <c>UId</c> of its base schema. An object has one <c>SysSchema</c> row per
		/// package that replaces it, and only the base row's UId (<c>ExtendParent = false</c>) is a valid reference: the
		/// server fails to generate a page that points at a replacing layer.
		/// </summary>
		/// <param name="applicationClient">Authenticated Creatio HTTP client.</param>
		/// <param name="serviceUrlBuilder">Environment-aware URL builder.</param>
		/// <param name="entitySchemaName">The object name.</param>
		/// <returns>The base schema UId, or the error that prevented the lookup.</returns>
		internal static (string uId, string error) QueryEntitySchemaUId(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			string entitySchemaName) {
			var query = new JObject {
				[RootSchemaNameKey] = SysSchemaName, [OperationTypeKey] = 0,
				[FiltersKey] = BuildFilterGroup(
					(ByNameFilterKey, BuildEqFilter("Name", 1, entitySchemaName)),
					(ByManagerFilterKey, BuildEqFilter(ManagerNameColumnPath, 1, "EntitySchemaManager")),
					("byBaseLayer", BuildEqFilter(ClassicEntitySchemaQuery.ExtendParentColumn, 12, false))),
				[ColumnsKey] = BuildUIdColumnSelection(),
				[RowCountKey] = 1
			};
			var (rows, success, transportError) = ExecuteSelectQuery(applicationClient, serviceUrlBuilder, query);
			if (transportError is not null)
				return (null, transportError);
			if (!success)
				return (null, "Failed to query entity schema metadata");
			if (rows.Count == 0)
				return (null, $"Entity schema '{entitySchemaName}' not found.");
			return (rows[0]["UId"]?.ToString(), null);
		}

		/// <summary>
		/// Reads the <c>EntityConnection</c> rows of an object ordered by <c>Position</c> (then <c>Id</c>) — the
		/// fallback the Object designer uses when <c>EntityConnectionsService.GetConnections</c> is unavailable. The
		/// rows are the baseline table only: the <c>EntityConnections</c> add-on items and removals are NOT applied.
		/// </summary>
		/// <param name="applicationClient">Authenticated Creatio HTTP client.</param>
		/// <param name="serviceUrlBuilder">Environment-aware URL builder.</param>
		/// <param name="entitySchemaUId">The object's schema UId (<c>EntityConnection.SysEntitySchemaUId</c>).</param>
		/// <returns>The connection column UIds in row order, or the error that prevented the read.</returns>
		internal static (System.Collections.Generic.IReadOnlyList<Guid> columnUIds, string error) QueryEntityConnectionColumnUIds(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			Guid entitySchemaUId) {
			var query = new JObject {
				[RootSchemaNameKey] = "EntityConnection", [OperationTypeKey] = 0,
				[FiltersKey] = BuildFilterGroup(
					("bySchema", BuildEqFilter("SysEntitySchemaUId", 0, entitySchemaUId.ToString("D")))),
				[ColumnsKey] = new JObject {
					[ItemsKey] = new JObject {
						["ColumnUId"] = new JObject {
							[ExpressionKey] = new JObject { [ExpressionTypeKey] = 0, [ColumnPathKey] = "ColumnUId" }
						},
						["Position"] = new JObject {
							["orderDirection"] = 1,
							["orderPosition"] = 0,
							[ExpressionKey] = new JObject { [ExpressionTypeKey] = 0, [ColumnPathKey] = "Position" }
						},
						["Id"] = new JObject {
							// Stable tiebreaker for rows with the same position, as the Object designer orders them.
							["orderDirection"] = 1,
							["orderPosition"] = 1,
							[ExpressionKey] = new JObject { [ExpressionTypeKey] = 0, [ColumnPathKey] = "Id" }
						}
					}
				},
				[RowCountKey] = -1
			};
			var (rows, success, transportError) = ExecuteSelectQuery(applicationClient, serviceUrlBuilder, query);
			if (transportError is not null)
				return (null, transportError);
			if (!success)
				return (null, "Failed to query EntityConnection");
			var columnUIds = new System.Collections.Generic.List<Guid>();
			foreach (JToken row in rows) {
				if (Guid.TryParse(row?["ColumnUId"]?.ToString(), out Guid columnUId) && columnUId != Guid.Empty
					&& !columnUIds.Contains(columnUId)) {
					columnUIds.Add(columnUId);
				}
			}
			return (columnUIds, null);
		}

		/// <summary>
		/// Sends a designer request keeping the HTTP status, and parses the answer; an answer that is not JSON
		/// is recorded as the site's refusal before the parser's exception leaves, because it fails the call.
		/// </summary>
		/// <param name="client">The client to send through.</param>
		/// <param name="url">The designer endpoint.</param>
		/// <param name="body">The JSON request body.</param>
		/// <param name="recordRefusal">Whether a non-JSON answer is recorded; <see langword="false"/> for an
		/// advisory read whose failure the caller tolerates.</param>
		/// <param name="soleWrite">Whether this request is the call's sole write, so a non-JSON refusal is recorded
		/// through <see cref="SiteResponseCapture.RecordRefusalOfSoleWrite"/>; the caller guarantees what that
		/// method requires. The request is always sent with a single attempt.</param>
		/// <param name="replayAllowed">Whether an expired-session answer may re-send the request after signing in
		/// again; <see langword="false"/> for a save whose pre-save check must not be bypassed by a replay (a
		/// <c>require-checksum</c> save): the session is refreshed, the expired-session answer is returned, and the
		/// request is not sent again.</param>
		/// <returns>The parsed answer, and the answer as sent back for the caller to record when it refuses.</returns>
		internal static (JObject Parsed, SiteHttpResponse Answer) PostDesignerRequest(IApplicationClient client,
			string url, string body, bool recordRefusal = true, bool soleWrite = false, bool replayAllowed = true) {
			SiteHttpResponse answer = replayAllowed
				? SiteCall.Post(client, url, body, maxAttempts: DesignerRequestAttempts)
				: SiteCall.NonReplayablePost(client, url, body, maxAttempts: DesignerRequestAttempts);
			try {
				return (JObject.Parse(answer.Body ?? string.Empty), answer);
			}
			catch (JsonReaderException) {
				if (soleWrite) {
					SiteResponseCapture.RecordRefusalOfSoleWrite(answer, DesignerRequestAttempts);
				}
				else if (recordRefusal) {
					SiteResponseCapture.RecordRefusal(answer);
				}
				throw;
			}
		}

		/// <summary>The attempt count of every <see cref="PostDesignerRequest"/>: one, never retried.</summary>
		internal const int DesignerRequestAttempts = 1;

		// A designer service describes a broken reference as source, reference and package, without a message.
		private static string DescribeValidationError(JToken error) {
			string text = error["message"]?.ToString() ?? error["caption"]?.ToString();
			return string.IsNullOrWhiteSpace(text) && error["source"] is not null
				? $"{error["source"]} -> {error["reference"]} ({error["package"]})"
				: text;
		}

		internal static string ParseSaveErrorMessage(JObject saveResponse, string defaultMessage) {
			string errorMessage = defaultMessage;
			if (saveResponse["errorInfo"] is JObject errorInfo) {
				string infoMessage = errorInfo["message"]?.ToString();
				if (!string.IsNullOrWhiteSpace(infoMessage))
					errorMessage = infoMessage;
			}
			if (saveResponse["validationErrors"] is JArray validationErrors && validationErrors.Count > 0) {
				string messages = string.Join("; ", validationErrors
					.Select(DescribeValidationError)
					.Where(m => !string.IsNullOrWhiteSpace(m)));
				if (messages.Length > 0)
					errorMessage = messages;
			}
			if (saveResponse["addonsErrors"] is JArray addonsErrors && addonsErrors.Count > 0)
				errorMessage = string.Join("; ", addonsErrors.Select(e => e.ToString()));
			return errorMessage;
		}

		/// <summary>
		/// Queries the <c>SysSchema</c> row of one schema layer: the schema <paramref name="schemaUId"/> stored in
		/// the package <paramref name="packageName"/>. Unlike <see cref="QuerySysSchemaRowByUId"/> it does not
		/// filter by schema manager, so it answers for any schema type, and it pins the package because the same
		/// schema UId can be stored in several packages.
		/// </summary>
		/// <param name="applicationClient">Authenticated Creatio HTTP client.</param>
		/// <param name="serviceUrlBuilder">Environment-aware URL builder.</param>
		/// <param name="schemaUId">Schema identifier.</param>
		/// <param name="packageName">Name of the package that stores the layer.</param>
		/// <param name="columns">Column projections as (alias, columnPath) pairs.</param>
		/// <returns>The matching row, or <c>null</c> with a non-empty error when the query fails or no row matches.</returns>
		internal static (JToken row, string error) QuerySysSchemaLayerRow(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			Guid schemaUId,
			string packageName,
			params (string alias, string path)[] columns) {
			var columnsItems = new JObject();
			foreach ((string alias, string path) in columns) {
				columnsItems[alias] = new JObject {
					[ExpressionKey] = new JObject { [ExpressionTypeKey] = 0, [ColumnPathKey] = path }
				};
			}
			var query = new JObject {
				[RootSchemaNameKey] = SysSchemaName, [OperationTypeKey] = 0,
				[FiltersKey] = BuildFilterGroup(
					(ByUIdFilterKey, BuildEqFilter("UId", 0, schemaUId.ToString())),
					("byPackage", BuildEqFilter(SysPackageNameColumnPath, 1, packageName))),
				[ColumnsKey] = new JObject { [ItemsKey] = columnsItems },
				[RowCountKey] = 1
			};
			var (rows, success, transportError) = ExecuteSelectQuery(applicationClient, serviceUrlBuilder, query);
			if (transportError is not null)
				return (null, transportError);
			if (!success)
				return (null, SchemaMetadataQueryFailedMessage);
			if (rows.Count == 0)
				return (null, $"Schema '{schemaUId}' not found in package '{packageName}'");
			return (rows[0], null);
		}

		/// <summary>
		/// Queries a single <c>SysSchema</c> row by schema <c>UId</c> via the DataService SelectQuery endpoint.
		/// </summary>
		/// <param name="applicationClient">Authenticated Creatio HTTP client.</param>
		/// <param name="serviceUrlBuilder">Environment-aware URL builder.</param>
		/// <param name="schemaUId">Schema identifier (GUID string) used as the filter value.</param>
		/// <param name="columns">Column projections as (alias, columnPath) pairs, e.g. ("Checksum", "Checksum").</param>
		/// <returns>The first matching row, or <c>null</c> with a non-empty error when the query fails or no row matches.</returns>
		internal static (JToken row, string error) QuerySysSchemaRowByUId(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			string schemaUId,
			params (string alias, string path)[] columns) {
			(JToken row, string error, _) = QuerySysSchemaRowByUIdWithStatus(
				applicationClient, serviceUrlBuilder, schemaUId, columns);
			return (row, error);
		}

		/// <summary>
		/// Same query as <see cref="QuerySysSchemaRowByUId"/>, and also tells a schema that does not exist apart
		/// from a query that failed, without matching the error text.
		/// </summary>
		/// <returns>
		/// The first matching row; or <c>null</c> with a non-empty error and <c>notFound</c> = <c>true</c> when the
		/// query succeeded and no row matched; or <c>null</c> with a non-empty error and <c>notFound</c> =
		/// <c>false</c> when the query itself failed.
		/// </returns>
		internal static (JToken row, string error, bool notFound) QuerySysSchemaRowByUIdWithStatus(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			string schemaUId,
			params (string alias, string path)[] columns) =>
			QuerySysSchemaRowByUIdWithStatus(applicationClient, serviceUrlBuilder, schemaUId, false, columns);

		/// <summary>
		/// Same as <see cref="QuerySysSchemaRowByUIdWithStatus(IApplicationClient, IServiceUrlBuilder, string, (string alias, string path)[])"/>;
		/// with <paramref name="requireRowsArray"/> a successful response without a <c>rows</c> array is a failed
		/// query (<c>notFound</c> = <c>false</c>), never "no row matched". A check whose "not found" answer drives a
		/// verdict (require-checksum reports <c>schema-deleted-externally</c> from it) needs that strict form.
		/// </summary>
		/// <param name="applicationClient">Authenticated Creatio HTTP client.</param>
		/// <param name="serviceUrlBuilder">Environment-aware URL builder.</param>
		/// <param name="schemaUId">Schema identifier (GUID string) used as the filter value.</param>
		/// <param name="requireRowsArray">Whether a successful response must carry a <c>rows</c> array.</param>
		/// <param name="columns">Column projections as (alias, columnPath) pairs.</param>
		internal static (JToken row, string error, bool notFound) QuerySysSchemaRowByUIdWithStatus(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			string schemaUId,
			bool requireRowsArray,
			params (string alias, string path)[] columns) {
			JObject query = BuildSysSchemaByUIdQuery(schemaUId, null, 1, columns);
			var (rows, success, transportError) = ExecuteSelectQuery(
				applicationClient, serviceUrlBuilder, query, requireRowsArray);
			if (transportError is not null)
				return (null, transportError, false);
			if (!success)
				return (null, SchemaMetadataQueryFailedMessage, false);
			if (rows.Count == 0)
				return (null, $"Schema '{schemaUId}' not found", true);
			return (rows[0], null, false);
		}

		/// <summary>
		/// Same as <see cref="QuerySysSchemaRowByUId"/>, scoped to the package that holds the row when
		/// <paramref name="packageUId"/> is known: the same schema UId can be stored in several packages, and
		/// the UId-only query returns whichever row comes first. A blank <paramref name="packageUId"/> falls back
		/// to the UId-only query.
		/// </summary>
		/// <param name="applicationClient">Authenticated Creatio HTTP client.</param>
		/// <param name="serviceUrlBuilder">Environment-aware URL builder.</param>
		/// <param name="schemaUId">Schema identifier (GUID string) used as the filter value.</param>
		/// <param name="packageUId">UId of the package that holds the row, or blank when unknown.</param>
		/// <param name="columns">Column projections as (alias, columnPath) pairs.</param>
		/// <returns>The first matching row, or <c>null</c> with a non-empty error.</returns>
		internal static (JToken row, string error) QuerySysSchemaRowByUIdInPackage(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			string schemaUId,
			string packageUId,
			params (string alias, string path)[] columns) {
			if (string.IsNullOrWhiteSpace(packageUId))
				return QuerySysSchemaRowByUId(applicationClient, serviceUrlBuilder, schemaUId, columns);
			JObject query = BuildSysSchemaByUIdQuery(schemaUId, packageUId, 1, columns);
			var (rows, success, transportError) = ExecuteSelectQuery(applicationClient, serviceUrlBuilder, query);
			if (transportError is not null)
				return (null, transportError);
			if (!success)
				return (null, SchemaMetadataQueryFailedMessage);
			return rows.Count == 0 ? (null, $"Schema '{schemaUId}' not found in package '{packageUId}'") : (rows[0], null);
		}

		/// <summary>
		/// Returns EVERY client unit <c>SysSchema</c> row with the given UId, each with the UId of the package that
		/// holds it in the <see cref="SchemaPackageUIdColumn"/> column. Strict: a successful response without a
		/// <c>rows</c> array is a failed query. A require-checksum comparison uses it to compare the row that the
		/// save overwrites rather than the first row a UId-only query happens to return.
		/// </summary>
		/// <param name="applicationClient">Authenticated Creatio HTTP client.</param>
		/// <param name="serviceUrlBuilder">Environment-aware URL builder.</param>
		/// <param name="schemaUId">Schema identifier (GUID string) used as the filter value.</param>
		/// <param name="columns">Column projections as (alias, columnPath) pairs.</param>
		/// <returns>The rows (possibly empty), or <c>null</c> with a non-empty error when the query failed.</returns>
		internal static (JArray rows, string error) QuerySysSchemaRowsByUIdStrict(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			string schemaUId,
			params (string alias, string path)[] columns) {
			(string alias, string path)[] withPackage = [.. columns, (SchemaPackageUIdColumn, SysPackageUIdColumnPath)];
			JObject query = BuildSysSchemaByUIdQuery(schemaUId, null, -1, withPackage);
			var (rows, success, transportError) = ExecuteSelectQuery(
				applicationClient, serviceUrlBuilder, query, requireRowsArray: true);
			if (transportError is not null)
				return (null, transportError);
			return success ? (rows, null) : (null, SchemaMetadataQueryFailedMessage);
		}

		/// <summary>
		/// Queries every client unit <c>SysSchema</c> row of a schema <c>UId</c>. The same UId can be stored in
		/// several packages, so a caller that must read the layer of one package picks the row by its package.
		/// </summary>
		/// <param name="applicationClient">Authenticated Creatio HTTP client.</param>
		/// <param name="serviceUrlBuilder">Environment-aware URL builder.</param>
		/// <param name="schemaUId">Schema identifier (GUID string) used as the filter value.</param>
		/// <param name="columns">Column projections as (alias, columnPath) pairs.</param>
		/// <returns>At least one row, or <c>null</c> with a non-empty error when the query fails or no row matches.</returns>
		internal static (JArray rows, string error) QuerySysSchemaRowsByUId(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			string schemaUId,
			params (string alias, string path)[] columns) {
			JObject query = BuildSysSchemaByUIdQuery(schemaUId, null, AllRows, columns);
			var (rows, success, transportError) = ExecuteSelectQuery(applicationClient, serviceUrlBuilder, query);
			if (transportError is not null)
				return (null, transportError);
			if (!success)
				return (null, SchemaMetadataQueryFailedMessage);
			return rows.Count == 0 ? (null, $"Schema '{schemaUId}' not found") : (rows, null);
		}

		/// <summary>Alias of the package UId column in <see cref="QuerySysSchemaRowsByUIdStrict"/> rows.</summary>
		internal const string SchemaPackageUIdColumn = "PackageUId";

		private static JObject BuildSysSchemaByUIdQuery(string schemaUId, string packageUId, int rowCount,
			(string alias, string path)[] columns) {
			var filters = new List<(string key, JObject filter)> {
				(ByUIdFilterKey, BuildEqFilter("UId", 0, schemaUId)),
				(ByManagerFilterKey, BuildEqFilter(ManagerNameColumnPath, 1, ClientUnitSchemaManagerName))
			};
			if (!string.IsNullOrWhiteSpace(packageUId))
				filters.Add(("bySchemaPackage", BuildEqFilter(SysPackageUIdColumnPath, 0, packageUId)));
			return new JObject {
				[RootSchemaNameKey] = SysSchemaName, [OperationTypeKey] = 0,
				[FiltersKey] = BuildFilterGroup([.. filters]),
				[ColumnsKey] = BuildColumnSelection(columns),
				[RowCountKey] = rowCount
			};
		}

		/// <summary>
		/// Returns the package name of a persisted add-on schema (<c>AddonSchemaManager</c>) by its UId, or
		/// <c>null</c> when no such add-on row exists — the case for the unsaved add-on the add-on designer hands out
		/// for a package that has no layer of its own yet.
		/// </summary>
		/// <param name="applicationClient">Client of the target environment.</param>
		/// <param name="serviceUrlBuilder">URL builder of the target environment.</param>
		/// <param name="addonSchemaUId">The add-on schema UId (GUID string).</param>
		/// <returns>The package name or <c>null</c>, and a non-empty error when the query itself failed.</returns>
		internal static (string packageName, string error) QueryAddonSchemaPackageName(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			string addonSchemaUId) {
			var query = new JObject {
				[RootSchemaNameKey] = SysSchemaName, [OperationTypeKey] = 0,
				[FiltersKey] = BuildFilterGroup(
					(ByUIdFilterKey, BuildEqFilter("UId", 0, addonSchemaUId)),
					(ByManagerFilterKey, BuildEqFilter(ManagerNameColumnPath, 1, AddonSchemaManagerName))),
				[ColumnsKey] = new JObject {
					[ItemsKey] = new JObject {
						[PackageNameColumn] = new JObject {
							[ExpressionKey] = new JObject { [ExpressionTypeKey] = 0, [ColumnPathKey] = SysPackageNameColumnPath }
						}
					}
				},
				[RowCountKey] = 1
			};
			var (rows, success, transportError) = ExecuteSelectQuery(applicationClient, serviceUrlBuilder, query);
			if (transportError is not null)
				return (null, transportError);
			if (!success)
				return (null, "Failed to query add-on schema metadata");
			return (rows.Count == 0 ? null : rows[0][PackageNameColumn]?.ToString(), null);
		}

		/// <summary>
		/// Returns every persisted layer of an add-on schema (<c>AddonSchemaManager</c>) with the name and UId of
		/// the package that holds it.
		/// </summary>
		/// <param name="applicationClient">Client of the target environment.</param>
		/// <param name="serviceUrlBuilder">URL builder of the target environment.</param>
		/// <param name="addonSchemaName">The add-on schema name, for example <c>EmailMiniPageAppearanceSettings</c>.</param>
		/// <returns>The layers, and a non-empty error when the query itself failed.</returns>
		internal static (IReadOnlyList<(string packageName, string packageUId)> layers,
			string error) QueryAddonSchemaLayers(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			string addonSchemaName) {
			var query = new JObject {
				[RootSchemaNameKey] = SysSchemaName, [OperationTypeKey] = 0,
				[FiltersKey] = BuildFilterGroup(
					(ByNameFilterKey, BuildEqFilter("Name", 1, addonSchemaName)),
					(ByManagerFilterKey, BuildEqFilter(ManagerNameColumnPath, 1, AddonSchemaManagerName))),
				[ColumnsKey] = BuildColumnSelection((PackageNameColumn, SysPackageNameColumnPath), ("PackageUId", SysPackageUIdColumnPath)),
				[RowCountKey] = -1
			};
			var (rows, success, transportError) = ExecuteSelectQuery(applicationClient, serviceUrlBuilder, query);
			if (transportError is not null)
				return ([], transportError);
			if (!success)
				return ([], "Failed to query add-on schema layers");
			return (rows.Select(row => (packageName: row[PackageNameColumn]?.ToString(),
					packageUId: row["PackageUId"]?.ToString()))
				.Where(layer => !string.IsNullOrWhiteSpace(layer.packageName))
				.ToList(), null);
		}

		/// <summary>
		/// Returns every direct package dependency of the environment as (package name, name of the package it
		/// depends on).
		/// </summary>
		/// <param name="applicationClient">Client of the target environment.</param>
		/// <param name="serviceUrlBuilder">URL builder of the target environment.</param>
		/// <returns>The dependencies, and a non-empty error when the query itself failed.</returns>
		internal static (IReadOnlyList<(string packageName, string dependsOnPackageName)>
			dependencies, string error) QueryPackageDependencies(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder) {
			var query = new JObject {
				[RootSchemaNameKey] = "SysPackageDependency", [OperationTypeKey] = 0,
				[ColumnsKey] = BuildColumnSelection((PackageNameColumn, SysPackageNameColumnPath),
					("DependsOnPackageName", "DependOnPackage.Name")),
				[RowCountKey] = -1
			};
			var (rows, success, transportError) = ExecuteSelectQuery(applicationClient, serviceUrlBuilder, query);
			if (transportError is not null)
				return ([], transportError);
			if (!success)
				return ([], "Failed to query package dependencies");
			return (rows.Select(row => (packageName: row[PackageNameColumn]?.ToString(),
					dependsOnPackageName: row["DependsOnPackageName"]?.ToString()))
				.Where(dependency => !string.IsNullOrWhiteSpace(dependency.packageName)
					&& !string.IsNullOrWhiteSpace(dependency.dependsOnPackageName))
				.ToList(), null);
		}

		/// <summary>
		/// The package and every package it depends on, directly or not, case-insensitively; a cycle ends the walk.
		/// </summary>
		/// <param name="packageName">The package to start from.</param>
		/// <param name="dependencies">Direct dependencies, as <see cref="QueryPackageDependencies"/> returns them.</param>
		internal static HashSet<string> PackageReach(string packageName,
			IReadOnlyList<(string packageName, string dependsOnPackageName)> dependencies) {
			ILookup<string, string> direct = dependencies.ToLookup(dependency => dependency.packageName,
				dependency => dependency.dependsOnPackageName, StringComparer.OrdinalIgnoreCase);
			var reach = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { packageName };
			var pending = new Queue<string>([packageName]);
			while (pending.Count > 0) {
				foreach (string next in direct[pending.Dequeue()].Where(reach.Add)) {
					pending.Enqueue(next);
				}
			}
			return reach;
		}

		private static JObject BuildColumnSelection(params (string alias, string path)[] columns) {
			var items = new JObject();
			foreach ((string alias, string path) in columns) {
				items[alias] = new JObject {
					[ExpressionKey] = new JObject { [ExpressionTypeKey] = 0, [ColumnPathKey] = path }
				};
			}
			return new JObject { [ItemsKey] = items };
		}

		/// <summary>The <c>rowCount</c> of <see cref="QuerySysSchemaRows"/> that returns every row.</summary>
		internal const int AllRows = -1;

		internal static (JToken row, string error) QuerySysSchemaRow(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			string schemaName,
			params (string alias, string path)[] columns) {
			(JArray rows, string error) = QuerySysSchemaRows(applicationClient, serviceUrlBuilder, schemaName, 1, columns);
			return (rows?[0], error);
		}

		/// <summary>
		/// Reads the client-unit <c>SysSchema</c> rows of a page name, one per package variant, in no set order.
		/// </summary>
		/// <param name="applicationClient">Client of the target environment.</param>
		/// <param name="serviceUrlBuilder">URL builder of the target environment.</param>
		/// <param name="schemaName">The page schema name.</param>
		/// <param name="rowCount">The most rows to return; <see cref="AllRows"/> returns them all.</param>
		/// <param name="columns">The columns to select, as (alias, column path).</param>
		/// <returns>At least one row, or <c>null</c> and the error: a transport failure, a failed query, or no row.</returns>
		internal static (JArray rows, string error) QuerySysSchemaRows(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			string schemaName,
			int rowCount,
			params (string alias, string path)[] columns) {
			var columnsItems = new JObject();
			foreach ((string alias, string path) in columns) {
				columnsItems[alias] = new JObject {
					[ExpressionKey] = new JObject { [ExpressionTypeKey] = 0, [ColumnPathKey] = path }
				};
			}
			var query = new JObject {
				[RootSchemaNameKey] = SysSchemaName, [OperationTypeKey] = 0,
				[FiltersKey] = new JObject {
					[FilterTypeKey] = 6, ["logicalOperation"] = 0, [IsEnabledKey] = true,
					["trimDateTimeParameterToDate"] = false,
					[ItemsKey] = new JObject {
						["filter0"] = new JObject {
							[FilterTypeKey] = 1, ["comparisonType"] = 3, [IsEnabledKey] = true,
							["trimDateTimeParameterToDate"] = false,
							["leftExpression"] = new JObject {[ExpressionTypeKey] = 0, [ColumnPathKey] = "Name"},
							["rightExpression"] = new JObject {[ExpressionTypeKey] = 2,
								["parameter"] = new JObject {["dataValueType"] = 1, ["value"] = schemaName}}
						},
						["filter1"] = new JObject {
							[FilterTypeKey] = 1, ["comparisonType"] = 3, [IsEnabledKey] = true,
							["trimDateTimeParameterToDate"] = false,
							["leftExpression"] = new JObject {[ExpressionTypeKey] = 0, [ColumnPathKey] = ManagerNameColumnPath},
							["rightExpression"] = new JObject {[ExpressionTypeKey] = 2,
								["parameter"] = new JObject {["dataValueType"] = 1, ["value"] = ClientUnitSchemaManagerName}}
						}
					}
				},
				[ColumnsKey] = new JObject { [ItemsKey] = columnsItems },
				[RowCountKey] = rowCount
			};
			// Route through the shared, guarded ExecuteSelectQuery (like QuerySysSchemaRowByUId and every other
			// lookup in this helper) instead of a raw ExecutePostRequest + JObject.Parse: an expired session that
			// returns an HTML/redirect body then surfaces as an auth/transport error naming the login page and the
			// endpoint, rather than as a raw "Unexpected character '<'" parse failure or as a lookup failure that
			// would send the caller looking at their schema.
			var (rows, success, transportError) = ExecuteSelectQuery(applicationClient, serviceUrlBuilder, query);
			if (transportError is not null)
				return (null, transportError);
			if (!success)
				return (null, SchemaMetadataQueryFailedMessage);
			if (rows.Count == 0)
				return (null, $"Schema '{schemaName}' not found");
			return (rows, null);
		}

		/// <summary>
		/// Reads the <c>SysSchema</c> rows named <paramref name="schemaName"/> across every package, layer and manager
		/// type. Zero rows is a normal answer, not an error; an error means the query was rejected, no answer arrived, or the reply carried no rows array, so a caller that must
		/// not miss a duplicate treats it as a failed check.
		/// </summary>
		internal static (JArray rows, string error) QuerySysSchemaRowsByNameAnyManager(
			IApplicationClient applicationClient,
			IServiceUrlBuilder serviceUrlBuilder,
			string schemaName,
			params (string alias, string path)[] columns) {
			var query = new JObject {
				[RootSchemaNameKey] = SysSchemaName, [OperationTypeKey] = 0,
				[FiltersKey] = BuildFilterGroup((ByNameFilterKey, BuildEqFilter("Name", 1, schemaName))),
				[ColumnsKey] = BuildColumnSelection(columns),
				[RowCountKey] = AllRows
			};
			var (rows, success, transportError) = ExecuteSelectQuery(applicationClient, serviceUrlBuilder, query, requireRowsArray: true);
			if (transportError is not null)
				return (null, transportError);
			if (!success)
				return (null, SchemaMetadataQueryFailedMessage);
			return (rows, null);
		}
	}
}
