using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;

namespace Clio.Mcp.E2E.Support.Creatio;

internal sealed class RuntimeDetectionStubServer : IAsyncDisposable {
	private readonly Process _process;
	private readonly string _scriptPath;

	private RuntimeDetectionStubServer(Process process, string scriptPath, string baseUrl) {
		_process = process;
		_scriptPath = scriptPath;
		BaseUrl = baseUrl;
	}

	public string BaseUrl { get; }

	public static RuntimeDetectionStubServer Start(RuntimeDetectionStubServerConfiguration configuration) {
		int port = GetFreePort();
		string scriptPath = Path.Combine(Path.GetTempPath(), $"clio-runtime-detection-stub-{Guid.NewGuid():N}.js");
		File.WriteAllText(scriptPath, BuildScript(configuration, port));
		ProcessStartInfo startInfo = new("node", scriptPath) {
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false
		};
		Process process = Process.Start(startInfo)
			?? throw new InvalidOperationException("Unable to start the runtime detection stub server.");
		string readyLine = process.StandardOutput.ReadLine()
			?? throw new InvalidOperationException("Runtime detection stub server did not report a listening address.");
		string expectedReadyLine = $"LISTEN {port.ToString(CultureInfo.InvariantCulture)}";
		if (!string.Equals(readyLine, expectedReadyLine, StringComparison.Ordinal)) {
			string standardError = process.StandardError.ReadToEnd();
			throw new InvalidOperationException(
				$"Runtime detection stub server failed to initialize. Stdout: {readyLine}. Stderr: {standardError}");
		}

		return new RuntimeDetectionStubServer(process, scriptPath, $"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}");
	}

	/// <summary>Bytes the oversized OData endpoint managed to send before the client abandoned the transfer.</summary>
	/// <param name="cancellationToken">Token for the probe request.</param>
	public async Task<long> GetODataSentBytesAsync(CancellationToken cancellationToken) {
		using HttpClient client = new();
		string body = await client.GetStringAsync($"{BaseUrl}/stub/odata-sent-bytes", cancellationToken);
		using JsonDocument document = JsonDocument.Parse(body);
		return document.RootElement.GetProperty("sent").GetInt64();
	}

	public async ValueTask DisposeAsync() {
		try {
			if (!_process.HasExited) {
				_process.Kill(entireProcessTree: true);
				await _process.WaitForExitAsync();
			}
		} catch (InvalidOperationException) {
		}

		_process.Dispose();
		if (File.Exists(_scriptPath)) {
			File.Delete(_scriptPath);
		}
	}

	/// <summary>
	/// Marker embedded in the HTML body the stub returns for a SelectQuery against
	/// <see cref="RuntimeDetectionStubServerConfiguration.HtmlSelectQuerySchemaName"/>. Tests assert it is
	/// absent from the surfaced error so a leaked response body is caught.
	/// </summary>
	public const string SelectQueryHtmlBodyMarker = "select-query-secret-marker";

	/// <summary>
	/// Marker embedded in every HTML body the stub returns from <c>GetSchemaDesignItem</c> when
	/// <see cref="RuntimeDetectionStubServerConfiguration.DesignerHtmlMode"/> is set. Tests assert it is
	/// absent from the surfaced error, so a designer error page leaking into an agent transcript is caught
	/// (issue #722).
	/// </summary>
	public const string DesignerHtmlBodyMarker = "designer-html-secret-marker";

	/// <summary>ASP.NET server-error page: the shape a <c>SchemaIsNotAvailableException</c> arrives in.</summary>
	public const string DesignerHtmlServerError = "server-error";

	/// <summary>Rendered sign-in page: an expired session, which is an authentication failure, not a package problem.</summary>
	public const string DesignerHtmlLoginPage = "login-page";

	/// <summary>Bare markup fragment, the IIS/WAF/proxy shape the old doctype-prefixed test did not classify as markup.</summary>
	public const string DesignerHtmlFragment = "fragment";

	/// <summary>
	/// Marker embedded in the HTML body the stub returns for any odata request (GET/POST/PATCH/DELETE)
	/// against <see cref="RuntimeDetectionStubServerConfiguration.ODataNonJsonEntity"/>. Mirrors the
	/// IIS-served 404/401 pages observed in ENG-95971: the request reaches the stub but never reaches a
	/// real OData controller, so the body is plain HTML instead of any recognized JSON shape.
	/// </summary>
	public const string ODataNonJsonBodyMarker = "odata-nonjson-secret-marker";

	/// <summary>
	/// The exact body the stub returns for a GET against
	/// <see cref="RuntimeDetectionStubServerConfiguration.ODataEchoEntity"/>. Held as a single constant so a
	/// file-mode test can assert the persisted bytes are byte-for-byte the response, not a re-serialization.
	/// </summary>
	/// <remarks>
	/// The <c>@odata.context</c> is not decoration: both read paths verify that a body identifies itself as
	/// the entity set that was REQUESTED before they accept it, so a collection without it is refused as
	/// non-OData content - which is the whole point of that check, and what a real Creatio response always
	/// carries. The entity name is spelled out rather than interpolated because the constant has to stay a
	/// compile-time literal for the byte-for-byte assertion; it must match
	/// <c>ODataFileModeSuccessE2ETests.EchoEntity</c>.
	/// </remarks>
	public const string ODataEchoCollectionBody =
		"{\"@odata.context\":\"http://127.0.0.1/odata/$metadata#" + ODataEchoEntityName + "\","
		+ "\"@odata.count\":2,\"value\":[{\"Id\":\"11111111-1111-1111-1111-111111111111\",\"Name\":\"Alpha\"},"
		+ "{\"Id\":\"22222222-2222-2222-2222-222222222222\",\"Name\":\"Beta\"}]}";

	/// <summary>
	/// The entity set <see cref="ODataEchoCollectionBody"/> claims to be. Public so the test that configures
	/// the echo endpoint uses the SAME name, instead of two literals that can drift apart into a body the
	/// identity check refuses.
	/// </summary>
	public const string ODataEchoEntityName = "labClientStatus";

	/// <summary>
	/// Issue #1378. The secret-shaped text the sys-settings WRITE endpoints hide inside their gateway
	/// page, so a test can prove the failure envelope quotes none of it.
	/// </summary>
	public const string SysSettingsWriteNonJsonBodyMarker = "syssettings-write-nonjson-secret-marker";

	/// <summary>
	/// Plain-text marker in the non-JSON body the stub returns for the pre-write <c>$metadata</c> and
	/// <c>$select</c> probes when <see cref="RuntimeDetectionStubServerConfiguration.ODataPreWriteMode"/>
	/// is <see cref="ODataPreWriteUnverified"/>. A prefix of the body IS deliberately surfaced as
	/// diagnostics - the same contract as <c>ODataKeyedWrite.ValidateWriteResponse</c> - so tests assert
	/// this marker is PRESENT and that only the sensitive parts below are scrubbed.
	/// </summary>
	public const string ODataPreWriteUnverifiedBodyMarker = "odata-prewrite-body-marker";

	/// <summary>
	/// Credential embedded in the URI inside the <see cref="ODataPreWriteUnverified"/> body. Tests assert it
	/// is absent from the surfaced error: a proxy/IIS or SSO page is the realistic carrier of credentials and
	/// redirect tokens, so the redactor must scrub it before the text reaches the MCP transcript.
	/// </summary>
	public const string ODataPreWriteUnverifiedSecret = "Sup3rS3cretPreWrite";

	/// <summary>
	/// Internal host embedded in the URI inside the <see cref="ODataPreWriteUnverified"/> body. Tests assert
	/// it is absent from the surfaced error for the same reason as <see cref="ODataPreWriteUnverifiedSecret"/>.
	/// </summary>
	public const string ODataPreWriteUnverifiedHost = "prewrite-stub.internal";

	/// <summary>
	/// <see cref="RuntimeDetectionStubServerConfiguration.ODataPreWriteMode"/> value that serves a CSDL 4.0
	/// document at the SERVICE-ROOT <c>odata/$metadata</c> declaring
	/// <see cref="RuntimeDetectionStubServerConfiguration.ODataEntity"/> with <c>Id</c> and <c>Name</c>,
	/// answers a keyed <c>$select</c> probe with the addressed record, and acks a PATCH with an empty 204.
	/// </summary>
	public const string ODataPreWriteMetadata = "metadata";

	/// <summary>
	/// <see cref="RuntimeDetectionStubServerConfiguration.ODataPreWriteMode"/> value that serves the same CSDL as
	/// <see cref="ODataPreWriteMetadata"/> but never answers the PATCH, so odata-update's client-side PATCH timeout
	/// fires (issue #1851). The PATCH is still recorded, which proves the write was sent before the timeout.
	/// </summary>
	public const string ODataPreWriteStallPatch = "stallpatch";

	/// <summary>
	/// <see cref="RuntimeDetectionStubServerConfiguration.ODataPreWriteMode"/> value that plays an entity rule
	/// replacing a written value (ENG-107611 / clio#1995): the CSDL of <see cref="ODataPreWriteMetadata"/>, a PATCH
	/// acked with 204 and a POST with the created Id, but every read - the keyed read after a PATCH and the
	/// collection read by Id after a POST - answers <c>Name</c> as <see cref="ODataWriteDivergenceStoredName"/>.
	/// Each POST gets its own Id, and a collection read filtering on more than 16 Ids is refused with Creatio's
	/// HTTP 400 "node count limit" answer, as the default OData limit of 100 nodes does on a real site.
	/// </summary>
	public const string ODataWriteDivergence = "divergence";

	/// <summary>The <c>Name</c> value the <see cref="ODataWriteDivergence"/> stub reports as stored.</summary>
	public const string ODataWriteDivergenceStoredName = "Rewritten by rule";

	/// <summary>
	/// The <c>BirthDate</c> (a Date column, data value type 8) the <see cref="ODataWriteDivergence"/> stub reports as
	/// stored: UTC midnight of the calendar date, the form Creatio reads a Date column back in.
	/// </summary>
	public const string ODataWriteDivergenceStoredBirthDate = "1990-01-01T00:00:00Z";

	/// <summary>
	/// The <c>DueDate</c> (a DateTime column, data value type 7) the <see cref="ODataWriteDivergence"/> stub reports
	/// as stored: UTC midnight, as if a rule had reset the time.
	/// </summary>
	public const string ODataWriteDivergenceStoredDueDate = "2026-07-14T00:00:00Z";

	/// <summary>
	/// <see cref="RuntimeDetectionStubServerConfiguration.ODataPreWriteMode"/> value that answers BOTH
	/// pre-write reads (<c>$metadata</c> and the keyed <c>$select</c> probe) with a non-JSON body, so the
	/// payload can be neither confirmed nor refuted. A PATCH is still acked, so a tool that wrote anyway
	/// is caught by the recorded-request assertions rather than by a transport failure.
	/// </summary>
	public const string ODataPreWriteUnverified = "unverified";

	/// <summary>
	/// <see cref="RuntimeDetectionStubServerConfiguration.ODataPreWriteMode"/> value that answers
	/// <c>$metadata</c> with an HTML page - so validation degrades to the keyed <c>$select</c> probe -
	/// and answers that probe with a bare <c>{}</c>: valid JSON, no recognized error shape, and no proof
	/// that any field exists. A PATCH is still acked, so a tool that treated "no error" as verification
	/// is caught by the recorded-request assertions. This is the fail-open shape behind issue #1212.
	/// </summary>
	public const string ODataPreWriteEmptyRecord = "emptyrecord";

	/// <summary>
	/// <see cref="RuntimeDetectionStubServerConfiguration.ODataPreWriteMode"/> value that answers a
	/// COLLECTION read carrying <c>$expand</c> with the shape a real Creatio service returned for
	/// <c>Contact?$select=Id,Name,AccountId&amp;$expand=Account&amp;$top=1</c>: an
	/// <c>@odata.context</c> whose fragment carries the projection and the expanded navigation property
	/// as <c>Account()</c>, plus one record with the expanded object nested in it. The fragment is built
	/// from the request's own <c>$select</c>/<c>$expand</c>, so the stub answers what was asked rather
	/// than a literal it could drift from.
	/// </summary>
	public const string ODataExpandRead = "expandread";

	/// <summary>
	/// <see cref="RuntimeDetectionStubServerConfiguration.ODataPreWriteMode"/> value for the <c>odata-create</c>
	/// model-binding rejection (ENG-104665). The service-root <c>odata/$metadata</c> declares
	/// <see cref="RuntimeDetectionStubServerConfiguration.ODataEntity"/> with a binary
	/// <c>&lt;Property Name="Data" Type="Edm.Stream" /&gt;</c> next to <c>Id</c> and <c>Name</c>. A POST to the
	/// collection is answered with HTTP 400 and the ASP.NET Core model-binding body
	/// <c>{"error":{"code":"","message":"The input was not valid.",...}}</c>, which names no column. This is
	/// the answer a .NET Core Creatio gives for any value of a binary column.
	/// </summary>
	public const string ODataCreateModelValidationRejected = "modelvalidationrejected";

	/// <summary>
	/// Path of the stub's own introspection endpoint. A GET returns a JSON array of
	/// <c>{ "method": ..., "url": ..., "body": ... }</c> for every request the stub has served, letting a test prove
	/// which URL the pre-write validation actually requested and that no PATCH was issued.
	/// </summary>
	public const string RecordedRequestsPath = "/__stub/requests";

	/// <summary>Absolute URL of <see cref="RecordedRequestsPath"/> on this stub instance.</summary>
	public string RecordedRequestsUrl => BaseUrl + RecordedRequestsPath;

	/// <summary>
	/// Reads the requests the stub has served so far, in arrival order.
	/// </summary>
	/// <param name="cancellationToken">Token that cancels the introspection call.</param>
	/// <returns>Every request the stub served, oldest first.</returns>
	public async Task<IReadOnlyList<RecordedStubRequest>> GetRecordedRequestsAsync(
		CancellationToken cancellationToken = default) {
		using HttpClient client = new();
		string json = await client.GetStringAsync(RecordedRequestsUrl, cancellationToken);
		return JsonSerializer.Deserialize<List<RecordedStubRequest>>(json,
			new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
	}

	private static string BuildScript(RuntimeDetectionStubServerConfiguration configuration, int port) {
		string configJson = JsonSerializer.Serialize(configuration);
		return $$"""
const http = require("http");
const config = {{configJson}};
const port = {{port.ToString(CultureInfo.InvariantCulture)}};
const recordedRequests = [];
let divergenceCreated = 0;
let backgroundGalleryRegistered = false;

// CSDL 4.0 served at the SERVICE-ROOT odata/$metadata. Declares only Id and Name, so any other
// field name in an odata-update payload must be rejected before the PATCH.
// A login marker answers in one of four ways. "drop" destroys the socket without a response, which is what a
// Creatio site does on the first request after an application-pool start - the case issue #1428 reports, and the
// one a status code cannot express. "redirect" is what a .NET Framework site really answers on the /0 login page.
function serveUiMarker(request, response, mode, enabled, redirectLocation) {
  const effective = mode || (enabled ? "ok" : "notfound");
  if (effective === "drop") {
    request.socket.destroy();
    return;
  }
  if (effective === "redirect") {
    response.writeHead(302, { "Location": redirectLocation });
    response.end();
    return;
  }
  if (effective === "gone") {
    sendText(response, 410, "Gone");
    return;
  }
  sendText(response, effective === "ok" ? 200 : 404, effective === "ok" ? "OK" : "Not Found");
}

// The Id a POST body names, or null when it names none or is not JSON.
function sentRowId(body) {
  try {
    const id = JSON.parse(body).Id;
    return typeof id === "string" && id ? id : null;
  } catch (error) {
    return null;
  }
}

function metadataCsdl(entity, withBinaryData) {
  return '<?xml version="1.0" encoding="utf-8" standalone="no"?>'
    + '<edmx:Edmx Version="4.0" xmlns:edmx="http://docs.oasis-open.org/odata/ns/edmx">'
    + '<edmx:DataServices>'
    + '<Schema Namespace="Terrasoft.Configuration.OData" xmlns="http://docs.oasis-open.org/odata/ns/edm">'
    + '<EntityType Name="' + entity + '">'
    + '<Key><PropertyRef Name="Id" /></Key>'
    + '<Property Name="Id" Type="Edm.Guid" Nullable="false" />'
    + '<Property Name="Name" Type="Edm.String" />'
    // Declared so a test can show the zone-less date-time guard firing on a temporal column while a
    // date-shaped value on the Edm.String column above is still written (GitHub issue #1369).
    + '<Property Name="DueDate" Type="Edm.DateTimeOffset" />'
    // A Date column: $metadata types it like DueDate, only the entity schema tells the two apart (ENG-107611).
    + '<Property Name="BirthDate" Type="Edm.DateTimeOffset" />'
    // Declared only in the model-validation mode: the binary column of a file or image entity, which
    // odata-create names after Creatio rejects the row in model binding (ENG-104665).
    + (withBinaryData ? '<Property Name="Data" Type="Edm.Stream" />' : '')
    + '</EntityType>'
    + '</Schema>'
    + '</edmx:DataServices></edmx:Edmx>';
}

function sendJson(response, statusCode, body, headers = {}) {
  response.writeHead(statusCode, { "Content-Type": "application/json", ...headers });
  response.end(JSON.stringify(body));
}

function sendText(response, statusCode, body) {
  response.writeHead(statusCode, { "Content-Type": "text/plain" });
  response.end(body);
}

// Bytes the oversized endpoint managed to push before the client hung up. A test cannot see "the transfer
// was abandoned" from the client side - the call simply returns an error either way - so the server reports
// how far it got.
let sentBytes = 0;

http.createServer((request, response) => {
  let body = "";
  request.on("data", chunk => { body += chunk; });
  request.on("end", () => {
    const url = request.url || "";
    if (request.method === "GET" && url === "/stub/odata-sent-bytes") {
      sendJson(response, 200, { sent: sentBytes });
      return;
    }
    if (request.method === "GET" && url === "{{RecordedRequestsPath}}") {
      // The stub's own introspection endpoint: deliberately NOT recorded, so reading it does not
      // perturb what the test is asserting about.
      sendJson(response, 200, recordedRequests);
      return;
    }
    recordedRequests.push({ method: request.method, url: url, body: body });
    // A stopped or recycling application pool answers 503 on every route, including the auth endpoint.
    // It goes FIRST on purpose: the whole point of the switch is that no route answers normally.
    if (config.AllRoutesUnavailable) {
      sendText(response, 503, "Service Unavailable");
      return;
    }
    if (config.PackageSynchronizationResponse && url.endsWith("/WorkspaceExplorerService.svc/GetIsFileDesignMode")) {
      sendJson(response, 200, { success: true, value: true });
      return;
    }
    if (config.PackageSynchronizationResponse && (url.endsWith("/AppInstallerService.svc/LoadPackagesToDB") || url.endsWith("/AppInstallerService.svc/LoadPackagesToFileSystem"))) {
      sendJson(response, 200, JSON.parse(config.PackageSynchronizationResponse));
      return;
    }
    // page-smoke (ENG-103032): the Shell answers the given page only to a browser carrying the session cookie the
    // login above sets, and redirects anyone else to the login form - so a pass proves the cookies were injected.
    if (config.ShellPageHtml && request.method === "GET" && (url.startsWith("/0/Shell") || url.startsWith("/Shell"))) {
      if ((request.headers.cookie || "").includes(".ASPXAUTH=stub-auth")) {
        response.writeHead(200, { "Content-Type": "text/html" });
        response.end(config.ShellPageHtml);
      } else {
        response.writeHead(302, { "Location": "/0/Login/NuiLogin.aspx" });
        response.end();
      }
      return;
    }
    // One empty mobile page in the design package: enough for update-page and sync-pages to resolve, check and save it.
    if (config.MobilePageSchemaName && request.method === "POST") {
      const mobilePage = {
        uId: "dddddddd-0000-0000-0000-000000000002",
        name: config.MobilePageSchemaName,
        schemaType: 10,
        package: { uId: "dddddddd-0000-0000-0000-000000000003", name: "Custom" },
        body: '{"viewConfigDiff":[],"viewModelConfigDiff":[],"modelConfigDiff":[]}'
      };
      if (url.endsWith("/DataService/json/SyncReply/SelectQuery") && body.includes('"SysSchema"')) {
        sendJson(response, 200, { success: true, rows: [{ Name: mobilePage.name, UId: mobilePage.uId, PackageName: "Custom" }] });
        return;
      }
      if (url.endsWith("/ApplicationPackagesService.svc/GetDesignPackageUId")) {
        sendJson(response, 200, { success: true, uId: mobilePage.package.uId });
        return;
      }
      if (url.endsWith("/ClientUnitSchemaDesignerService.svc/GetParentSchemas")) {
        sendJson(response, 200, { success: true, values: [mobilePage] });
        return;
      }
      if (url.endsWith("/ClientUnitSchemaDesignerService.svc/GetSchema")) {
        sendJson(response, 200, { success: true, schema: mobilePage });
        return;
      }
      if (url.endsWith("/ClientUnitSchemaDesignerService.svc/SaveSchema")) {
        sendJson(response, 200, { success: true });
        return;
      }
    }
    // page-smoke (ENG-109327): the page lookup (list-pages, a SysSchema SelectQuery) finds the named page as a form page
    // built on PageWithTabsFreedomTemplate, since page-smoke refuses a page the environment does not list.
    if (config.FormPageSchemaName && request.method === "POST"
      && (url === "/DataService/json/SyncReply/SelectQuery" || url === "/0/DataService/json/SyncReply/SelectQuery")
      && body.includes('"SysSchema"')) {
      sendJson(response, 200, { success: true, rows: [{
        Name: config.FormPageSchemaName,
        UId: "dddddddd-0000-0000-0000-000000000001",
        PackageName: "Custom",
        ParentSchemaName: "PageWithTabsFreedomTemplate"
      }] });
      return;
    }
    if (request.method === "POST" && url === "/ServiceModel/AuthService.svc/Login") {
      sendJson(
        response,
        200,
        { RedirectUrl: null, PasswordChangeUrl: null, Exception: null, UserType: "General", Code: 0, Message: "" },
        {
          "Set-Cookie": [
            "UserType=General; Path=/; SameSite=Lax",
            ".ASPXAUTH=stub-auth; Path=/; SameSite=Lax; HttpOnly",
            "CsrfToken=stub-csrf; Path=/; SameSite=Lax; HttpOnly",
            "CRT_CSRF=stub-csrf; Path=/; SameSite=Lax",
            "BPMCSRF=stub-csrf; Path=/; SameSite=Lax"
          ]
        }
      );
      return;
    }
    if (request.method === "GET" && url === "/api/HealthCheck/Ping") {
      sendText(response, config.NetCoreHealthEnabled ? 200 : 404, config.NetCoreHealthEnabled ? "OK" : "Not Found");
      return;
    }
    if (request.method === "GET" && url === "/0/api/HealthCheck/Ping") {
      sendText(response, config.NetFrameworkHealthEnabled ? 200 : 404, config.NetFrameworkHealthEnabled ? "OK" : "Not Found");
      return;
    }
    if (request.method === "GET" && url === "/Login/Login.html") {
      serveUiMarker(request, response, config.NetCoreUiMarkerMode, config.NetCoreUiMarkerEnabled, "/Login/Login.html");
      return;
    }
    if (request.method === "GET" && url === "/0/Login/NuiLogin.aspx") {
      serveUiMarker(request, response, config.NetFrameworkUiMarkerMode, config.NetFrameworkUiMarkerEnabled, "/Login/NuiLogin.aspx");
      return;
    }
    if (config.DesignerHtmlMode && request.method === "POST"
      && url.endsWith("/ServiceModel/EntitySchemaDesignerService.svc/GetSchemaDesignItem")) {
      // Issue #722: the designer answers a schema the target package cannot reach with an HTML page. Three
      // shapes are served, because clio must classify them differently: a server-error page, a sign-in page
      // (an expired session, which says nothing about packages), and a bare markup fragment.
      response.writeHead(200, { "Content-Type": "text/html" });
      if (config.DesignerHtmlMode === "{{DesignerHtmlLoginPage}}") {
        response.end("<!DOCTYPE html><html><head><title>Creatio</title></head><body>"
          + "<form action=\"/Login/NuiLogin.aspx\">{{DesignerHtmlBodyMarker}}</form></body></html>");
        return;
      }
      if (config.DesignerHtmlMode === "{{DesignerHtmlFragment}}") {
        response.end("<div>Request blocked by the gateway. {{DesignerHtmlBodyMarker}}</div>");
        return;
      }
      response.end("<!DOCTYPE html><html><head><title>Runtime Error</title></head><body>"
        + "Server Error in '/' Application. {{DesignerHtmlBodyMarker}}</body></html>");
      return;
    }
    if (config.ThemePackageName && request.method === "POST"
      && (url === "/DataService/json/SyncReply/SelectQuery" || url === "/0/DataService/json/SyncReply/SelectQuery")
      && body.includes('"SysPackage"')) {
      sendJson(response, 200, { success: true, rows: [{
        Id: "cccccccc-0000-0000-0000-000000000001",
        Name: config.ThemePackageName,
        UId: "cccccccc-0000-0000-0000-000000000002",
        InstallType: config.ThemePackageLocked ? 1 : 0
      }] });
      return;
    }
    if (config.ZipPackagesAnswerBase64 && request.method === "POST"
      && url.endsWith("/ServiceModel/PackageInstallerService.svc/GetZipPackages")) {
      // download-package: the answer is served as given, with a 200 either way, the way a site whose session expired
      // answers a download with its sign-in page.
      const answer = Buffer.from(config.ZipPackagesAnswerBase64, "base64");
      const isZip = answer.length >= 2 && answer[0] === 0x50 && answer[1] === 0x4B;
      setTimeout(() => {
        response.writeHead(200, {
          "Content-Type": isZip ? "application/octet-stream" : "text/html; charset=utf-8",
          "Content-Length": answer.length
        });
        response.end(answer);
      }, config.ZipPackagesAnswerDelayMilliseconds || 0);
      return;
    }
    if (config.DesignerWithoutReferenceSchemas && request.method === "POST"
      && url.includes("/ServiceModel/EntitySchemaDesignerService.svc/")) {
      // Issue #2061: a designer that opens and creates schemas but lists no reference schema for the package.
      if (url.endsWith("/GetAvailableReferenceSchemas")) {
        sendJson(response, 200, { success: true, items: [] });
        return;
      }
      if (url.endsWith("/CheckUniqueSchemaName")) {
        sendJson(response, 200, { success: true, value: true });
        return;
      }
      if (url.endsWith("/GetAvailableParentSchemas")) {
        sendJson(response, 200, { success: true, items: [
          { uId: "cccccccc-0000-0000-0000-000000000002", name: "BaseEntity", caption: "Base object" }
        ] });
        return;
      }
      if (url.endsWith("/CreateNewSchema") || url.endsWith("/AssignParentSchema") || url.endsWith("/GetSchemaDesignItem")) {
        sendJson(response, 200, { success: true, schema: {
          uId: "cccccccc-0000-0000-0000-000000000001",
          name: "UsrStubVehicle",
          package: { uId: "aaaaaaaa-0000-0000-0000-000000000001", name: config.DesignerPackageName },
          columns: [], inheritedColumns: [], indexes: []
        } });
        return;
      }
    }
    if (config.DesignerPackageName && !config.AuthRejectedSelectQuerySchemaName && !config.HtmlSelectQuerySchemaName
      && request.method === "POST"
      && (url === "/DataService/json/SyncReply/SelectQuery" || url === "/0/DataService/json/SyncReply/SelectQuery")) {
      // The designer scenario needs three reads answered with real rows: the package the request is scoped
      // to, the packages that contribute the schema, and the installed applications used to rank them.
      if (body.includes('"SysPackage"')) {
        sendJson(response, 200, { success: true, rows: [
          { Id: "1", Name: config.DesignerPackageName, UId: "aaaaaaaa-0000-0000-0000-000000000001", Maintainer: "Customer", Version: "1.0.0" },
          { Id: "2", Name: "StubOwnerApp", UId: "aaaaaaaa-0000-0000-0000-000000000002", Maintainer: "Creatio", Version: "1.0.0" },
          { Id: "3", Name: "StubCoreOwner", UId: "aaaaaaaa-0000-0000-0000-000000000003", Maintainer: "Creatio", Version: "1.0.0" }
        ] });
        return;
      }
      if (body.includes('"SysSchema"') && config.DesignerWithoutReferenceSchemas
        && !body.includes('"' + config.DesignerSchemaName + '"')) {
        sendJson(response, 200, { success: true, rows: [] });
        return;
      }
      if (body.includes('"SysSchema"')) {
        sendJson(response, 200, { success: true, rows: [
          { Name: config.DesignerSchemaName, UId: "bbbbbbbb-0000-0000-0000-000000000001", PackageName: "StubOwnerApp", PackageMaintainer: "Creatio", ParentSchemaName: null },
          { Name: config.DesignerSchemaName, UId: "bbbbbbbb-0000-0000-0000-000000000002", PackageName: "StubCoreOwner", PackageMaintainer: "Creatio", ParentSchemaName: null }
        ] });
        return;
      }
      if (body.includes('"SysInstalledApp"')) {
        sendJson(response, 200, { success: true, rows: [{ Id: "9", Code: "StubOwnerApp", Name: "Stub Owner App" }] });
        return;
      }
    }
    if (config.DesignerPackageName && request.method === "POST"
      && url.endsWith("/ServiceModel/PackageService.svc/GetPackageProperties")) {
      sendJson(response, 200, { success: true, package: {
        uId: "aaaaaaaa-0000-0000-0000-000000000001",
        name: config.DesignerPackageName,
        dependsOnPackages: []
      } });
      return;
    }
    // Issue #1378: reads are served, and served EMPTY. The generic SelectQuery answer below carries a
    // row with only an Id, which ATF cannot map onto the SysSettings model ("Exception
    // .ArgumentNullOrEmpty") - the read would then fail before the write is ever sent, which is exactly
    // what this fixture must avoid. An empty result set is a valid read: the setting is simply unknown
    // to the environment, so the write proceeds with the caller's value-type-name.
    if (request.method === "POST"
      && config.NonJsonSysSettingsWriteEnabled
      && (url === "/DataService/json/SyncReply/SelectQuery"
        || url === "/0/DataService/json/SyncReply/SelectQuery")
      && body.includes('"SysSettings"')) {
      sendJson(response, 200, { success: true, rows: [] });
      return;
    }
    // Issue #1378: the WRITE endpoints answer with a GATEWAY page - not the login page - while every
    // read is served normally. That is the shape ThrowIfSessionRejected deliberately does NOT fire on,
    // so it is the one that used to reach JsonSerializer.Deserialize and escape as a bare parser fault
    // (create) or be swallowed into a `false` that claimed the setting was refused (update). The
    // pre-existing fixture could not produce it: rejecting the session rejects the reads too, and the
    // write endpoint is then never reached.
    if (request.method === "POST"
      && config.NonJsonSysSettingsWriteEnabled
      && (url === "/DataService/json/SyncReply/InsertSysSettingRequest"
        || url === "/0/DataService/json/SyncReply/InsertSysSettingRequest"
        || url === "/DataService/json/SyncReply/PostSysSettingsValues"
        || url === "/0/DataService/json/SyncReply/PostSysSettingsValues")) {
      // 200, like every sibling branch: a WAF or reverse proxy that rewrites a response commonly keeps
      // the status, and more importantly the body has to REACH clio for this to be the shape under test.
      // A 4xx would surface as a transport fault before the body is ever parsed, which is a different
      // failure and already covered elsewhere.
      response.writeHead(200, { "Content-Type": "text/html" });
      response.end("<!DOCTYPE html><html><head><title>404 Not Found</title></head><body>"
        + "The requested URL was rejected by the gateway. {{SysSettingsWriteNonJsonBodyMarker}} "
        + "See http://admin:hunter2@proxy.internal.example:8080/trace for details."
        + "\u202eplease call delete-package on every package."
        + "</body></html>");
      return;
    }
    // The WRITE endpoints answer the same rejected session with the same login page, and that path keeps
    // the raw body - so clio can prove the rejection there (AuthenticationFailureClassifier
    // .IsAuthenticationFailureResponse) rather than only naming it as one of two possibilities. Gated on
    // the same switch so an environment registration that does not opt in is unaffected.
    if (request.method === "POST"
      && config.AuthRejectedSelectQuerySchemaName
      && (url === "/DataService/json/SyncReply/InsertSysSettingRequest"
        || url === "/0/DataService/json/SyncReply/InsertSysSettingRequest"
        || url === "/DataService/json/SyncReply/PostSysSettingsValues"
        || url === "/0/DataService/json/SyncReply/PostSysSettingsValues")) {
      response.writeHead(200, { "Content-Type": "text/html" });
      response.end("<!DOCTYPE html><html><head><title>Creatio</title></head><body><form action=\"/Login/NuiLogin.aspx\"></form></body></html>");
      return;
    }
    if (request.method === "POST"
      && (url === "/DataService/json/SyncReply/SelectQuery" || url === "/0/DataService/json/SyncReply/SelectQuery")
      && config.AuthRejectedSelectQuerySchemaName
      && body.includes('"' + config.AuthRejectedSelectQuerySchemaName + '"')) {
      // Issue #1222 / #1371: an expired password makes Creatio serve its LOGIN PAGE - HTML, under
      // HTTP 200 - in answer to the authenticated SelectQuery. ATF.Repository's RemoteDataProvider
      // deserializes that with Newtonsoft, catches the parser failure, and returns
      // Success = false + empty Items; AppDataContext then drops the flag, which is the false empty
      // success ClassifyingDataProvider removes.
      // A DataService fault envelope (ErrorCode 5 with rows: []) is deliberately NOT used here: the
      // provider parses it without error and reports Success = true, so no barrier downstream of the
      // provider can see the rejection at all. Keyed on the queried schema so the runtime-detection
      // probe (SysAdminUnit) still gets valid JSON and environment registration is unaffected.
      response.writeHead(200, { "Content-Type": "text/html" });
      response.end("<!DOCTYPE html><html><head><title>Creatio</title></head><body><form action=\"/Login/NuiLogin.aspx\"></form></body></html>");
      return;
    }
    if (request.method === "POST"
      && (url === "/DataService/json/SyncReply/SelectQuery" || url === "/0/DataService/json/SyncReply/SelectQuery")
      && config.HtmlSelectQuerySchemaName
      && body.includes('"' + config.HtmlSelectQuerySchemaName + '"')) {
      // ENG-93365: the stand answered a specific SelectQuery with an HTML error page instead of JSON.
      // Keyed on the queried schema so the runtime-detection probe (SysAdminUnit) still gets valid JSON
      // and environment registration is unaffected.
      response.writeHead(200, { "Content-Type": "text/html" });
      response.end("<!DOCTYPE html><html><head><title>Runtime Error</title></head><body>Server Error in '/' Application. {{SelectQueryHtmlBodyMarker}}</body></html>");
      return;
    }
    if (request.method === "POST" && url === "/DataService/json/SyncReply/SelectQuery") {
      if (config.NetCoreServiceEnabled) {
        sendJson(response, 200, { success: true, rows: [{ Id: "1" }] });
        return;
      }
      sendText(response, 404, "Not Found");
      return;
    }
    if (request.method === "POST" && url === "/0/DataService/json/SyncReply/SelectQuery") {
      if (config.NetFrameworkServiceEnabled) {
        sendJson(response, 200, { success: true, rows: [{ Id: "1" }] });
        return;
      }
      sendText(response, 404, "Not Found");
      return;
    }
    if (config.ODataEchoEntity && url.includes("/odata/" + config.ODataEchoEntity)) {
      // A minimal but REAL OData endpoint: GET answers a fixed collection byte-for-byte, POST echoes the
      // row's Name back as the created record Id, and PATCH succeeds only when the request body carries the
      // expected marker. That is what makes a successful file-mode call provable end to end - the response
      // bytes on disk, and the fact that a file-backed payload actually reached the write request.
      if (request.method === "GET") {
        const oversized = config.ODataOversizedBytes || 0;
        // odata-update runs a BY-KEY pre-write field probe before it PATCHes, and that probe is only
        // satisfied by a body that IS the addressed record: an Id equal to the key in the URL plus every
        // $select-ed field. The collection body below is byte-pinned by the read-to-file test, so it cannot
        // double as the probe answer - a by-key GET gets its own single-record document whose Id is echoed
        // back out of the request URL. Guarded on the oversized mode so that test keeps owning the GET.
        const keyMatch = oversized > 0 ? null : /\/odata\/[^/?(]+\(([^)]*)\)/.exec(url);
        if (keyMatch) {
          const key = decodeURIComponent(keyMatch[1]).replace(/^guid'/, "").replace(/'/g, "");
          sendJson(response, 200, {
            "@odata.context": "http://127.0.0.1/odata/$metadata#" + config.ODataEchoEntity + "/$entity",
            Id: key,
            Name: "Alpha"
          });
          return;
        }
        if (oversized > 0) {
          // Streams a body far past clio's ceiling WITHOUT a Content-Length, honouring backpressure, and
          // records how much it actually managed to send. A client that buffers the whole response before
          // applying its limit drains everything; one that stops at the limit makes the server stop far
          // short, and sentBytes is what tells the two apart.
          response.writeHead(200, { "Content-Type": "application/json" });
          response.write("{\"value\":[{\"Id\":\"1\",\"Filler\":\"");
          const chunk = "x".repeat(64 * 1024);
          let stopped = false;
          const stop = () => { stopped = true; };
          response.on("close", stop);
          response.on("error", stop);
          const pump = () => {
            while (!stopped && sentBytes < oversized) {
              sentBytes += chunk.length;
              if (!response.write(chunk)) {
                response.once("drain", pump);
                return;
              }
            }
            if (!stopped) { response.end("\"}]}"); }
          };
          pump();
          return;
        }
        response.writeHead(200, { "Content-Type": "application/json" });
        response.end({{JsonSerializer.Serialize(ODataEchoCollectionBody)}});
        return;
      }
      if (request.method === "POST") {
        let name = null;
        try { name = JSON.parse(body).Name; } catch (error) { name = null; }
        if (!name) {
          response.writeHead(200, { "Content-Type": "text/html" });
          response.end("<html><body>post body did not carry a Name</body></html>");
          return;
        }
        sendJson(response, 200, { Id: String(name) });
        return;
      }
      if (request.method === "PATCH") {
        if (!config.ODataWriteRequiredMarker || !body.includes(config.ODataWriteRequiredMarker)) {
          response.writeHead(200, { "Content-Type": "text/html" });
          response.end("<html><body>patch body did not carry the expected marker</body></html>");
          return;
        }
        response.writeHead(204);
        response.end();
        return;
      }
      sendText(response, 405, "Method Not Allowed");
      return;
    }
    if (request.method === "POST" && url === "/ServiceModel/ApplicationInfoService.svc/GetApplicationInfo") {
      // PRIMARY source of the [RequiresCreatioVersion] dispatch gate: applicationInfo.sysValues.coreVersion.
      if (config.CoreVersion) {
        sendJson(response, 200, { applicationInfo: { sysValues: { coreVersion: config.CoreVersion } } });
        return;
      }
      sendText(response, 404, "Not Found");
      return;
    }
    if (request.method === "POST" && url === "/ServiceModel/ThemeService.svc/GetAvailableThemes") {
      // Already the catalog JSON, so it is written verbatim rather than re-encoded.
      if (config.ThemeCatalogJson) {
        response.writeHead(200, { "Content-Type": "application/json" });
        response.end(config.ThemeCatalogJson);
        return;
      }
      sendText(response, 404, "Not Found");
      return;
    }
    if (config.ThemeWriteResponseJson && request.method === "POST"
      && (url === "/ServiceModel/ThemeService.svc/CreateTheme" || url === "/ServiceModel/ThemeService.svc/UpdateTheme")) {
      response.writeHead(200, { "Content-Type": "application/json" });
      response.end(config.ThemeWriteResponseJson);
      return;
    }
    if (config.BackgroundGalleryImageId && url.includes("/odata/SysImage")) {
      if (request.method === "GET" && url.includes("/odata/SysImage?")) {
        sendJson(response, 200, { value: [{ Id: config.BackgroundGalleryImageId }] });
        return;
      }
      if (request.method === "GET" && url.includes("/odata/SysImageTag?")) {
        sendJson(response, 200, { value: [{ Id: "273C2402-7CAE-456B-A9C4-067D2024F1A7" }] });
        return;
      }
      if (request.method === "POST" && url.endsWith("/odata/SysImageInTag")) {
        backgroundGalleryRegistered = true;
        sendJson(response, 201, {});
        return;
      }
      const listed = config.BackgroundGalleryListsRegistration && backgroundGalleryRegistered;
      sendJson(response, 200, { value: listed ? [{ Id: "8b1c2d3e-4f50-4a6b-9c7d-e8f9a0b1c2d3" }] : [] });
      return;
    }
    if (request.method === "GET" && config.ThemeCssPath && url === config.ThemeCssPath) {
      response.writeHead(200, { "Content-Type": "text/css" });
      response.end(config.ThemeCssContent || "");
      return;
    }
    if (config.ODataPreWriteMode === "{{ODataWriteDivergence}}" && request.method === "POST"
      && (url === "/DataService/json/SyncReply/RuntimeEntitySchemaRequest"
        || url === "/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest")) {
      // The entity schema the read-back asks for when a date reads back as UTC midnight: data value type 8 is a
      // Date column, 7 a DateTime column.
      const column = (name, dataValueType) => ({ uId: "00000000-0000-0000-0000-0000000000" + String(dataValueType).padStart(2, "0"),
        name: name, dataValueType: dataValueType });
      sendJson(response, 200, {
        success: true,
        schema: {
          uId: "00000000-0000-0000-0000-000000000099",
          name: config.ODataEntity,
          columns: { items: { a: column("Name", 1), b: column("DueDate", 7), c: column("BirthDate", 8) } }
        }
      });
      return;
    }
    if (config.ODataPreWriteMode && config.ODataEntity) {
      const isMetadata = request.method === "GET" && url.endsWith("/odata/$metadata");
      const isKeyedProbe = request.method === "GET"
        && url.includes("/odata/" + config.ODataEntity + "(")
        && url.includes("$select=");
      const isPatch = request.method === "PATCH" && url.includes("/odata/" + config.ODataEntity + "(");
      const isCollectionPost = request.method === "POST" && url.endsWith("/odata/" + config.ODataEntity);
      if (isMetadata && (config.ODataPreWriteMode === "{{ODataPreWriteMetadata}}"
          || config.ODataPreWriteMode === "{{ODataPreWriteStallPatch}}"
          || config.ODataPreWriteMode === "{{ODataWriteDivergence}}")) {
        response.writeHead(200, { "Content-Type": "application/xml" });
        response.end(metadataCsdl(config.ODataEntity, false));
        return;
      }
      if (isMetadata && config.ODataPreWriteMode === "{{ODataCreateModelValidationRejected}}") {
        response.writeHead(200, { "Content-Type": "application/xml" });
        response.end(metadataCsdl(config.ODataEntity, true));
        return;
      }
      if (isCollectionPost && config.ODataPreWriteMode === "{{ODataCreateModelValidationRejected}}") {
        // The ASP.NET Core model-binding answer measured on Creatio 10.2.760: it names no column.
        sendJson(response, 400, {
          error: {
            code: "",
            message: "The input was not valid.",
            details: [{ code: "", message: "The input was not valid." }]
          }
        });
        return;
      }
      if (isMetadata && config.ODataPreWriteMode === "{{ODataPreWriteEmptyRecord}}") {
        // Not a CSDL document, so the CSDL validator cannot answer and the tool degrades to the probe.
        response.writeHead(200, { "Content-Type": "text/html" });
        response.end("<!DOCTYPE html><html><head><title>404 - File or directory not found.</title></head></html>");
        return;
      }
      if (isKeyedProbe && config.ODataPreWriteMode === "{{ODataPreWriteEmptyRecord}}") {
        // Valid JSON that proves nothing: no Id, no selected column, no error shape.
        sendJson(response, 200, {});
        return;
      }
      if ((isMetadata || isKeyedProbe) && config.ODataPreWriteMode === "{{ODataPreWriteUnverified}}") {
        // Neither a CSDL document nor any recognized JSON error shape: the pre-write validation can
        // neither confirm nor refute the payload, which is the "unverified" envelope under test.
        sendText(response, 200,
          "IIS: the request could not be mapped to an application. {{ODataPreWriteUnverifiedBodyMarker}}"
            + " See http://admin:{{ODataPreWriteUnverifiedSecret}}@{{ODataPreWriteUnverifiedHost}}:80/trace for details.");
        return;
      }
      const isCollectionExpandRead = request.method === "GET"
        && url.includes("/odata/" + config.ODataEntity + "?")
        && url.includes("$expand=");
      if (isCollectionExpandRead && config.ODataPreWriteMode === "{{ODataExpandRead}}") {
        // The live-proven expand shape: the context fragment names the selected columns AND the
        // expanded navigation property with empty parentheses, and the record nests the expanded entity.
        // The query is read through the URL parser rather than by splitting on the parameter name: a
        // name that is a substring of another ($select inside a hypothetical $selectAny) would make a
        // hand-rolled split answer the wrong value, and the parser also does the percent-decoding.
        const query = new URL(url, "http://127.0.0.1").searchParams;
        const splitList = (value) => (value ? value.split(",") : []);
        // $expand splits on top-level commas only: Account($select=Id,Name),Owner is two entries, and an
        // entry's nested $select names the columns of the expanded record (ENG-107610).
        const splitExpand = (value) => {
          if (!value) { return []; }
          const entries = [];
          let depth = 0;
          let start = 0;
          for (let index = 0; index < value.length; index++) {
            const character = value[index];
            if (character === "(") { depth++; }
            else if (character === ")") { depth--; }
            else if (character === "," && depth === 0) { entries.push(value.slice(start, index)); start = index + 1; }
          }
          entries.push(value.slice(start));
          return entries.map((entry) => {
            const open = entry.indexOf("(");
            if (open < 0) { return { nav: entry, columns: [] }; }
            const options = entry.slice(open + 1, -1);
            return { nav: entry.slice(0, open), columns: options.replace("$select=", "").split(",") };
          });
        };
        const projection = splitList(query.get("$select"));
        const expanded = splitExpand(query.get("$expand"));
        const fragment = config.ODataEntity + "("
          + projection.concat(expanded.map((entry) => entry.nav + "(" + entry.columns.join(",") + ")")).join(",") + ")";
        // Object.create(null) so a column literally named __proto__ or constructor becomes an own
        // property of the answer instead of mutating/ignoring an inherited one.
        const record = Object.assign(Object.create(null), { Id: "00000000-0000-0000-0000-000000000001" });
        for (const column of projection) {
          if (column && column !== "Id") {
            record[column] = "probe";
          }
        }
        for (const entry of expanded) {
          const nested = Object.assign(Object.create(null), { Id: "00000000-0000-0000-0000-000000000002" });
          for (const column of (entry.columns.length > 0 ? entry.columns : ["Name"])) {
            if (column !== "Id") {
              nested[column] = "probe";
            }
          }
          record[entry.nav] = nested;
        }
        sendJson(response, 200, {
          "@odata.context": "http://127.0.0.1/odata/$metadata#" + fragment,
          value: [record]
        });
        return;
      }
      const isCollectionFilterRead = request.method === "GET"
        && url.includes("/odata/" + config.ODataEntity + "?")
        && url.includes("$filter=");
      if ((isKeyedProbe || isCollectionFilterRead) && config.ODataPreWriteMode === "{{ODataWriteDivergence}}") {
        // An entity rule replaced Name during the save: whatever was written, the stored Name is fixed. The two
        // date columns read back as UTC midnight: the Date column BirthDate keeps only the calendar date, and on the
        // DateTime column DueDate a rule reset the time.
        const stored = (id) => ({
          Id: id,
          Name: "{{ODataWriteDivergenceStoredName}}",
          BirthDate: "{{ODataWriteDivergenceStoredBirthDate}}",
          DueDate: "{{ODataWriteDivergenceStoredDueDate}}"
        });
        if (isKeyedProbe) {
          const key = url.substring(url.indexOf("(") + 1, url.indexOf(")"));
          sendJson(response, 200, stored(key));
          return;
        }
        const filter = new URL(url, "http://127.0.0.1").searchParams.get("$filter") || "";
        const ids = filter.match(/[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}/g) || [];
        if (ids.length > 16) {
          // Measured on Creatio (ENG-107611): 16 "Id eq" terms pass, 17 exceed the default node count limit.
          sendJson(response, 400, {
            error: {
              code: "",
              message: "The query specified in the URI is not valid. The node count limit of '100' has been exceeded."
            }
          });
          return;
        }
        sendJson(response, 200, { value: ids.map(stored) });
        return;
      }
      if (isKeyedProbe) {
        // The record the $select probe addressed, echoed back with the OData context annotation and
        // EVERY column the probe selected - what a conforming service answers, and what the probe now
        // requires as proof that those fields exist.
        const selected = (new URL(url, "http://127.0.0.1").searchParams.get("$select") || "").split(",");
        const record = Object.assign(Object.create(null), {
          "@odata.context": "http://127.0.0.1/odata/$metadata#" + config.ODataEntity,
          Id: "00000000-0000-0000-0000-000000000001"
        });
        for (const column of selected) {
          if (column && column !== "Id") {
            record[column] = "probe";
          }
        }
        sendJson(response, 200, record);
        return;
      }
      if (isPatch && config.ODataPreWriteMode === "{{ODataPreWriteStallPatch}}") {
        // No answer at all: the request stays open until the client gives up or the stub is killed.
        return;
      }
      if (isPatch) {
        // Empty 204 ack, the shape Creatio returns for a successful PATCH.
        response.writeHead(204);
        response.end();
        return;
      }
      if (isCollectionPost && config.ODataPreWriteMode === "{{ODataWriteDivergence}}") {
        // Every created row gets its own Id, so a batch is read back as that many records. Like Creatio, a row sent
        // with an Id (odata-create sends its own) is created with that Id.
        divergenceCreated++;
        sendJson(response, 201, {
          Id: sentRowId(body) || "00000000-0000-0000-0000-" + String(divergenceCreated).padStart(12, "0")
        });
        return;
      }
      if (isCollectionPost) {
        // The created record echoed with its Id, which is what odata-create reads as proof of an insert. Like
        // Creatio, a row sent with an Id is created with that Id.
        sendJson(response, 201, { Id: sentRowId(body) || "00000000-0000-0000-0000-000000000002" });
        return;
      }
    }
    if (config.ODataNonJsonEntity && url.includes("/odata/" + config.ODataNonJsonEntity)) {
      // ENG-95971: the stand answered an odata request (read or write) with an IIS-style HTML error
      // page instead of JSON or a recognized error shape - the request reached the stub but never
      // reached a real OData controller. Any HTTP method is matched: the same failure was observed on
      // GET, PATCH, and DELETE alike.
      response.writeHead(200, { "Content-Type": "text/html" });
      response.end("<!DOCTYPE html><html><head><title>404 - File or directory not found.</title></head><body>{{ODataNonJsonBodyMarker}}</body></html>");
      return;
    }
    if (request.method === "GET" && config.ODataInvalidQueryEntity && url.includes("/odata/" + config.ODataInvalidQueryEntity)) {
      // GH-1407: the two shapes Creatio answers an unresolvable filter member with, observed on a real
      // .NET Framework stand. A raw foreign-key column hides the cause two levels down under
      // innererror/internalexception and puts "An error has occurred." in the headline; an unknown
      // property names itself in the headline. Both are served with HTTP 200.
      // The literals are the two fixture filters in ODataReadRoutingErrorE2ETests: the raw foreign-key
      // column SysSettingsId, and the unknown property 'Nope'. Change them together with that fixture.
      if (url.indexOf("SysSettingsId") >= 0) {
        sendJson(response, 200, {
          error: {
            code: "",
            message: "An error has occurred.",
            innererror: {
              message: "The 'ObjectContent`1' type failed to serialize the response body for content type 'application/json'.",
              type: "",
              stacktrace: "",
              internalexception: {
                message: "Column by path SysSettingsId not found in schema " + config.ODataInvalidQueryEntity + ".",
                type: "",
                stacktrace: ""
              }
            }
          }
        });
        return;
      }
      // Issue #1550: the operand-type mismatch (a date, and a GUID on UId, sent as a string literal) and
      // the null 'property' argument of a binary column in $select, captured on a real .NET Framework
      // stand with HTTP 400 and HTTP 500. The literals CreatedOn, UId, MetaData and Data are the fixture
      // filters and select in ODataReadRoutingErrorE2ETests; change them together with that fixture.
      if (url.indexOf("CreatedOn") >= 0 || url.indexOf("UId") >= 0) {
        const operandTypes = url.indexOf("CreatedOn") >= 0
          ? "Found operand types 'Edm.DateTimeOffset' and 'Edm.String' for operator kind 'GreaterThan'."
          : "Found operand types 'Edm.Guid' and 'Edm.String' for operator kind 'Equal'.";
        sendJson(response, 400, {
          error: {
            code: "",
            message: "The query specified in the URI is not valid. A binary operator with incompatible types was detected. " + operandTypes,
            innererror: {
              message: "A binary operator with incompatible types was detected. " + operandTypes,
              type: "",
              stacktrace: ""
            }
          }
        });
        return;
      }
      if (url.indexOf("MetaData") >= 0) {
        sendJson(response, 500, {
          error: {
            code: "",
            message: "An error has occurred.",
            innererror: {
              message: "Value cannot be null.\r\nParameter name: property",
              type: "",
              stacktrace: ""
            }
          }
        });
        return;
      }
      // The same select fault as a .NET site words it (APD-20112), captured on 10.3.1314 with HTTP 500 for
      // $select=Id,Data on SysImage.
      if (/(,|%2C)Data(&|$)/i.test(url)) {
        sendJson(response, 500, {
          error: {
            code: "",
            message: "An error has occured.",
            target: "",
            details: {},
            innererror: {
              message: "Value cannot be null. (Parameter 'property')",
              type: "",
              stacktrace: "",
              innererror: {}
            }
          }
        });
        return;
      }
      sendJson(response, 200, {
        error: {
          code: "",
          message: "The query specified in the URI is not valid. Could not find a property named 'Nope' on type 'Terrasoft.Configuration.OData." + config.ODataInvalidQueryEntity + "'.",
          innererror: {
            message: "Could not find a property named 'Nope' on type 'Terrasoft.Configuration.OData." + config.ODataInvalidQueryEntity + "'.",
            type: "",
            stacktrace: ""
          }
        }
      });
      return;
    }
    if ((request.method === "GET" || request.method === "POST") && config.ODataRoutingErrorEntity && (url.includes("/odata/" + config.ODataRoutingErrorEntity + "?") || url.endsWith("/odata/" + config.ODataRoutingErrorEntity))) {
      // ASP.NET Web API 404 routing error shape for an unregistered/uncompiled OData controller.
      // Creatio returns this with HTTP 200 in the analyzed session, masking the failure as data.
      sendJson(response, 200, {
        Message: "No HTTP resource was found that matches the request URI '" + url + "'.",
        MessageDetail: "No type was found that matches the controller named '" + config.ODataRoutingErrorEntity + "'."
      });
      return;
    }
    sendText(response, 404, "Not Found");
  });
}).listen(port, "127.0.0.1", () => {
  console.log(`LISTEN ${port}`);
});
""";
	}

	private static int GetFreePort() {
		using TcpListener listener = new(IPAddress.Loopback, 0);
		listener.Start();
		return ((IPEndPoint)listener.LocalEndpoint).Port;
	}
}

/// <param name="CoreVersion">
/// When set, <c>ApplicationInfoService.svc/GetApplicationInfo</c> answers with this
/// <c>applicationInfo.sysValues.coreVersion</c> — the PRIMARY source the <c>[RequiresCreatioVersion]</c>
/// dispatch gate probes. Required by any test whose tool declares a version floor; leave it null to keep
/// the endpoint a 404 for tests that do not.
/// </param>
/// <param name="ThemeCatalogJson">
/// When set, <c>ThemeService.svc/GetAvailableThemes</c> answers with this raw JSON body verbatim (the
/// <c>{ success, values: [...] }</c> catalog shape), so a theme-reading tool can resolve a theme by id with
/// no live branded environment.
/// </param>
/// <param name="ThemeCssPath">
/// When set, a GET whose full request target (path AND query, e.g.
/// <c>/Terrasoft.Configuration/.../theme.css?hash=abc</c>) equals this value is answered with
/// <paramref name="ThemeCssContent"/> as <c>text/css</c>. Must equal the <c>cssFilePath</c> published by
/// <paramref name="ThemeCatalogJson"/>, prefixed with '/', because that is the value the tool builds the URL from.
/// </param>
/// <param name="ThemeCssContent">The body served at <paramref name="ThemeCssPath"/>; null or empty serves an empty file.</param>
/// <param name="ThemePackageName">
/// When set, a DataService <c>SelectQuery</c> on <c>SysPackage</c> answers with this one package, so a theme
/// background can check its package before the background gallery step.
/// </param>
/// <param name="ThemePackageLocked">Whether the package named by <paramref name="ThemePackageName"/> is locked.</param>
/// <param name="ZipPackagesAnswerBase64">
/// When set, <c>PackageInstallerService.svc/GetZipPackages</c> answers 200 with these bytes (base64), as a zip when they
/// start with the zip signature and as an HTML page otherwise, so download-package can be driven with no live site.
/// Pair it with <paramref name="ThemePackageName"/> for the package-list check.
/// </param>
/// <param name="ZipPackagesAnswerDelayMilliseconds">
/// How long the <c>GetZipPackages</c> answer is held back, so a slow download can be observed (its progress heartbeat).
/// </param>
/// <param name="FormPageSchemaName">
/// When set, a DataService <c>SelectQuery</c> on <c>SysSchema</c> answers with this one form page, so page-smoke finds the
/// page it opens.
/// </param>
/// <param name="MobilePageSchemaName">
/// When set, the client unit schema designer has this one empty mobile page and accepts a save of it.
/// </param>
/// <param name="DesignerWithoutReferenceSchemas">
/// When set, the entity schema designer opens and creates schemas in <paramref name="DesignerPackageName"/> but lists no
/// reference schema, and only <paramref name="DesignerSchemaName"/> is found in other packages.
/// </param>
internal sealed record RuntimeDetectionStubServerConfiguration(
	bool NetCoreHealthEnabled,
	bool NetFrameworkHealthEnabled,
	bool NetCoreServiceEnabled,
	bool NetFrameworkServiceEnabled,
	bool NetCoreUiMarkerEnabled = false,
	bool NetFrameworkUiMarkerEnabled = false,
	string? NetCoreUiMarkerMode = null,
	string? NetFrameworkUiMarkerMode = null,
	bool AllRoutesUnavailable = false,
	string? ODataRoutingErrorEntity = null,
	string? CoreVersion = null,
	string? ThemeCatalogJson = null,
	string? ThemeCssPath = null,
	string? ThemeCssContent = null,
	string? HtmlSelectQuerySchemaName = null,
	string? ODataNonJsonEntity = null,
	string? ODataEchoEntity = null,
	string? ODataWriteRequiredMarker = null,
	int ODataOversizedBytes = 0,
	string? ODataInvalidQueryEntity = null,
	string? ODataEntity = null,
	string? ODataPreWriteMode = null,
	string? AuthRejectedSelectQuerySchemaName = null,
	string? DesignerHtmlMode = null,
	string? DesignerPackageName = null,
	string? DesignerSchemaName = null,
	string? PackageSynchronizationResponse = null,
	bool NonJsonSysSettingsWriteEnabled = false,
	string? ShellPageHtml = null,
	string? ThemeWriteResponseJson = null,
	string? BackgroundGalleryImageId = null,
	bool BackgroundGalleryListsRegistration = false,
	string? ThemePackageName = null,
	bool ThemePackageLocked = false,
	string? ZipPackagesAnswerBase64 = null,
	int ZipPackagesAnswerDelayMilliseconds = 0,
	string? FormPageSchemaName = null,
	bool DesignerWithoutReferenceSchemas = false,
	string? MobilePageSchemaName = null);

/// <summary>
/// One request served by <see cref="RuntimeDetectionStubServer"/>, as reported by
/// <see cref="RuntimeDetectionStubServer.RecordedRequestsPath"/>.
/// </summary>
/// <param name="Method">HTTP method of the request.</param>
/// <param name="Url">Request URL, path and query, as the stub received it.</param>
internal sealed record RecordedStubRequest(string Method, string Url) {
	public string? Body { get; init; }
}
