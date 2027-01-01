using Clio.UserEnvironment;
using Clio.Utilities;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;
using Clio.Common;
using Clio.Common.db;
using Clio.Common.DbHub;
using Clio.Common.IIS;
using Clio.Command.McpServer.Knowledge;
using ConsoleTables;
using YamlDotNet.Serialization;
using FileSystem = System.IO.Abstractions.FileSystem;
using IFileSystem = System.IO.Abstractions.IFileSystem;

namespace Clio
{
	/// <summary>Authentication flow configured for a Creatio environment.</summary>
	public enum OAuthFlow { ClientCredentials, AuthorizationCode }

	public class EnvironmentSettings
	{
		private IdentityServiceAttachment _identityService = new();

		/// <summary>Optional local identity component; empty values mean none is attached.</summary>
		[YamlIgnore] // Local deletion authority must not travel in portable environment manifests.
		public IdentityServiceAttachment IdentityService {
			get => _identityService;
			set => _identityService = value ?? new IdentityServiceAttachment();
		}

		/// <summary>
		/// Members of this environment that the running clio build does not know, kept so that a save
		/// writes them back instead of deleting them.
		/// </summary>
		/// <remarks>
		/// A newer clio adding a property is NOT a bind failure - Json.NET ignores an unknown member
		/// silently - so nothing reports it, and the next save by an older build would drop it. That is the
		/// same data loss as an unbindable section, minus the diagnostic. Carrying the members verbatim
		/// makes an older build a lossless pass-through instead.
		/// </remarks>
		[Newtonsoft.Json.JsonExtensionData]
		[System.Text.Json.Serialization.JsonIgnore]
		[YamlIgnore]
		public IDictionary<string, JToken> AdditionalData { get; set; }

		[System.Runtime.Serialization.OnDeserialized]
		private void RemoveDeclaredOverflowMembers(System.Runtime.Serialization.StreamingContext context) =>
			Clio.Common.JsonOverflowMembers.RemoveDeclaredMembers(this, AdditionalData);

		/// <summary>
		/// Returns a full copy of this environment, INCLUDING members this clio build does not know.
		/// </summary>
		/// <remarks>
		/// Through serialization rather than member by member, and that is the whole point: a hand-written
		/// copy silently drops whatever the author did not list, and the members most easily forgotten are
		/// the ones nothing references by name - the <see cref="AdditionalData"/> overflow bag a newer clio
		/// filled, and the rarely used keys beside it. An edit-and-save flow that rebuilds an environment
		/// this way would delete them, which is exactly what the bag exists to prevent.
		/// </remarks>
		/// <returns>A copy carrying every member of the original.</returns>
		public EnvironmentSettings Clone() =>
			JsonConvert.DeserializeObject<EnvironmentSettings>(JsonConvert.SerializeObject(this),
				// Strings stay strings: a credential that looks like an ISO timestamp would otherwise come
				// back through the overflow bag as a re-formatted DateTime.
				new JsonSerializerSettings { DateParseHandling = DateParseHandling.None })
			?? new EnvironmentSettings();

		[YamlMember(Alias = "url")]
		public string Uri {
			get; set;
		}

		public string DbName {
			get; set;
		}

		public string BackupFilePath {
			get; set;
		}


		public string Login {
			get; set;
		}

		public string Password {
			get; set;
		}

		public string Maintainer {
			get; set;
		}

		public bool IsNetCore {
			get; set;
		}

		public string ClientId {
			get; set;
		}

		public string DbServerKey {
			get; set;
		}

		[Newtonsoft.Json.JsonIgnore]
		public DbServer DbServer {
			get; set;
		}

		public string ClientSecret {
			get; set;
		}

		public string WorkspacePathes {
			get; set;
		}

		private string _authAppUri;
		[YamlMember(Alias = "authappurl")]
		public string AuthAppUri {
			get {
				if (string.IsNullOrEmpty(_authAppUri)) {
					if (Uri?.ToLower().Contains(".creatio.com") ?? false) {
						return Uri?.ToLower().Replace(".creatio.com", "-is.creatio.com/connect/token");
					}
				}
				return _authAppUri;
			}
			set {
				_authAppUri = value;
			}
		}

		[YamlIgnore]
		[Newtonsoft.Json.JsonIgnore]
		public string SimpleloginUri {
			get {
				if(Uri == null) {
					return "";
				}
				var cleanUri = Uri;
				if (!string.IsNullOrEmpty(cleanUri)) {
					var domain = ".creatio.com";
					var index = cleanUri.IndexOf(domain);
					if (index != -1) {
						cleanUri = cleanUri.Substring(0, index + domain.Length);
					}
				}
				var simpleLoginUriText = cleanUri.TrimEnd('/') + (IsNetCore ? "/Shell/?simplelogin=true" : "/0/Shell/?simplelogin=true");
				return simpleLoginUriText;
			}
		}

		// Credential-passthrough secret fields (FR-01/FR-02/FR-18). Carried on an ephemeral,
		// per-request EnvironmentSettings only; mirror the SimpleloginUri secret discipline
		// ([YamlIgnore] + [Newtonsoft.Json.JsonIgnore]) so they are never persisted to
		// appsettings.json and never appear in ShowSettingsTo output. Also [System.Text.Json...JsonIgnore]
		// (review, belt-and-suspenders) so a future System.Text.Json serialization of these settings — the
		// serializer the MCP tool DTOs use — can never emit the transient token/cookie either.
		/// <summary>
		/// The bearer token clio presents instead of logging in: either a per-request passthrough value, or
		/// the <c>AccessToken</c> member of this environment's own entry in <c>appsettings.json</c>.
		/// </summary>
		/// <remarks>
		/// A value assigned through this property is transient and is never serialized. A value read from
		/// the settings file lives in <see cref="StoredAccessToken"/>, which writes it back unchanged so a
		/// save does not delete it, and is returned here only while no transient value is set.
		/// </remarks>
		[YamlIgnore]
		[Newtonsoft.Json.JsonIgnore]
		[System.Text.Json.Serialization.JsonIgnore]
		public string AccessToken {
			get => _accessToken ?? StoredAccessToken;
			set => _accessToken = value;
		}

		private string _accessToken;

		// The settings-file half of AccessToken (issue #1624). It was not bound at all before, so a token
		// written into an environment's entry was ignored on read and dropped on the next save, and the
		// environment fell through to a forms login with no credentials. Private, so neither YAML nor
		// System.Text.Json sees it, and only a value that came FROM the file can ever go back to it: a
		// passthrough token assigned through AccessToken never reaches this member.
		[YamlIgnore]
		[System.Text.Json.Serialization.JsonIgnore]
		[Newtonsoft.Json.JsonProperty(nameof(AccessToken), NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
		private string StoredAccessToken {
			get; set;
		}

		[YamlIgnore]
		[Newtonsoft.Json.JsonIgnore]
		[System.Text.Json.Serialization.JsonIgnore]
		public string AccessTokenType {
			get; set;
		} = Clio.Common.AuthenticationScheme.Bearer;

		[YamlIgnore]
		[Newtonsoft.Json.JsonIgnore]
		[System.Text.Json.Serialization.JsonIgnore]
		public string Cookie {
			get; set;
		}

		/// <summary>Configured OAuth authentication flow.</summary>
		public OAuthFlow AuthFlow { get; set; } = OAuthFlow.ClientCredentials;
		/// <summary>Optional loopback callback port for authorization-code sign-in.</summary>
		public int? RedirectPort { get; set; }
		/// <summary>Registered OAuth redirect URI used by authorization-code sign-in.</summary>
		public string RedirectUri { get; set; }
		/// <summary>Ephemeral environment name used in local diagnostics.</summary>
		[YamlIgnore, Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
		public string EnvironmentName { get; set; }

		/// <summary>
		/// A support external-access token minted by the grantor site (work.creatio.com) for one
		/// <c>ExternalAccess</c> grant, exchanged once for a Creatio session at
		/// <c>ServiceModel/AuthService.svc/OAuthTokenLogin</c>.
		/// </summary>
		/// <remarks>
		/// This is NOT an API bearer token and must never be sent as one: the customer site's
		/// <c>OAuthAuthorizationHelper</c> requires an <c>OAuthClientApp</c> row for the token's
		/// client id, which an external-access token does not have, so every API call would fail.
		/// Carries the same secret discipline as <see cref="AccessToken"/> — it is never written to
		/// appsettings.json and never appears in settings output.
		/// See spec/external-access-login/external-access-login-spec.md.
		/// </remarks>
		[YamlIgnore]
		[Newtonsoft.Json.JsonIgnore]
		[System.Text.Json.Serialization.JsonIgnore]
		public string ExternalAccessToken {
			get; set;
		}

		internal void Merge(EnvironmentSettings environment) {
			if (!environment.IdentityService.IsEmpty) {
				IdentityService = environment.IdentityService;
			}
			if (!string.IsNullOrEmpty(environment.Login)) {
				Login = environment.Login;
			}
			if (!string.IsNullOrEmpty(environment.Uri)) {
				Uri = environment.Uri;
			}
			if (!string.IsNullOrEmpty(environment.Password)) {
				Password = environment.Password;
			}
			if (!string.IsNullOrEmpty(environment.Maintainer)) {
				Maintainer = environment.Maintainer;
			}
			if (environment.Safe.HasValue) {
				Safe = environment.Safe;
			}
			if (environment.DeveloperModeEnabled.HasValue) {
				DeveloperModeEnabled = environment.DeveloperModeEnabled;
			}
			IsNetCore = environment.IsNetCore;
			ClientId = environment.ClientId;
			ClientSecret = environment.ClientSecret;
			AuthAppUri = environment.AuthAppUri;
			AuthFlow = environment.AuthFlow;
			RedirectPort = environment.RedirectPort;
			RedirectUri = environment.RedirectUri;
			WorkspacePathes = environment.WorkspacePathes;

			if (!string.IsNullOrWhiteSpace(environment.EnvironmentPath)) {
				EnvironmentPath = environment.EnvironmentPath;
			}
			
			if (!string.IsNullOrEmpty(environment.DbName)) {
				DbName = environment.DbName;
			}
			if (!string.IsNullOrEmpty(environment.DbServerKey)) {
				DbServerKey = environment.DbServerKey;
			}
			if (environment.DbServer?.Uri != null) {
				if (DbServer == null) {
					DbServer = new DbServer();
				}
				DbServer.Uri = environment.DbServer.Uri;
			}
			if (!string.IsNullOrEmpty(environment.BackupFilePath)) {
				BackupFilePath = environment.BackupFilePath;
			}
		}

		public bool? Safe {
			get; set;
		}


		public bool? DeveloperModeEnabled {
			get; set;
		}

		[Newtonsoft.Json.JsonIgnore]
		public bool IsDevMode {
			get => DeveloperModeEnabled ?? false;
		}


		//[Newtonsoft.Json.JsonIgnore]
		public string EnvironmentPath { get; set; } = string.Empty;

		public virtual EnvironmentSettings Fill(EnvironmentOptions options, IInteractiveConsole interactiveConsole) {
			var result = new EnvironmentSettings();
			result.IdentityService = IdentityService;
			result.Uri = string.IsNullOrEmpty(options.Uri) ? this.Uri : options.Uri;
			result.IsNetCore = options.IsNetCore ?? this.IsNetCore;
			result.DeveloperModeEnabled = options.DeveloperModeEnabled ?? this.DeveloperModeEnabled;
			result.Login = string.IsNullOrEmpty(options.Login) ? this.Login : options.Login;
			result.Password = string.IsNullOrEmpty(options.Password) ? this.Password : options.Password;
			result.ClientId = string.IsNullOrEmpty(options.ClientId) ? this.ClientId : options.ClientId;
			result.ClientSecret = string.IsNullOrEmpty(options.ClientSecret) ? this.ClientSecret : options.ClientSecret;
			result.AuthAppUri = string.IsNullOrEmpty(options.AuthAppUri) ? this.AuthAppUri : options.AuthAppUri;
			result.AuthFlow = this.AuthFlow;
			result.RedirectPort = this.RedirectPort;
			result.RedirectUri = this.RedirectUri;
			result.Maintainer =
				string.IsNullOrEmpty(options.Maintainer) ? this.Maintainer : options.Maintainer;
			// Never inherited from the stored environment: an external-access token is per-invocation
			// and is never persisted, so it can only come from the command line.
			result.ExternalAccessToken = options.ExternalAccessToken;
			// A bearer-only environment has nothing else to authenticate with: dropping the token here
			// sent every command down a forms login carrying no user name at all (issue #1624).
			// The factory prefers any bearer over login/password or client credentials, so the stored
			// token is carried only when it is the one credential this call can use (see CanCarryStoredAccessToken).
			if (CanCarryStoredAccessToken(options)) {
				result.AccessToken = this.AccessToken;
				result.AccessTokenType = this.AccessTokenType;
			}
			if (this.Safe.HasValue && this.Safe.Value
				&& !interactiveConsole.Prompt($"You try to apply the action on the production site {this.Uri}")) {
				// Non-interactive hosts (MCP stdio / CI) fail closed here instead of blocking on
				// Console.ReadKey() or killing the process via Environment.Exit(). A dedicated
				// exception lets the MCP BaseTool convert this into a structured error.
				throw new SafeEnvironmentConfirmationRequiredException(this.Uri);
			}
			result.WorkspacePathes = string.IsNullOrEmpty(options.WorkspacePathes) ? this.WorkspacePathes : options.WorkspacePathes;

			ApplyDbServerOptions(result, options);
			return result;
		}

		// The stored token is carried only when all of these hold:
		// - the caller passed no explicit credential for this call (login, password, client credentials or an
		//   external-access token): explicit per-call credentials win, and an external-access token next to an
		//   access token is rejected by ExternalAccessSettingsGuard;
		// - the environment itself stores no login/password or client credentials: the factory tries the bearer
		//   first with no re-login, so a stale token would otherwise lock out the credentials that still work;
		// - the call targets the stored Uri: a bearer must never be presented to a host the caller named instead.
		private bool CanCarryStoredAccessToken(EnvironmentOptions options) =>
			!HasExplicitCredentials(options)
			&& !HasStoredCredentials()
			&& (string.IsNullOrEmpty(options.Uri) || IsSameUri(options.Uri, this.Uri));

		private static bool HasExplicitCredentials(EnvironmentOptions options) =>
			!string.IsNullOrEmpty(options.Login)
			|| !string.IsNullOrEmpty(options.Password)
			|| !string.IsNullOrEmpty(options.ClientId)
			|| !string.IsNullOrEmpty(options.ClientSecret)
			|| !string.IsNullOrEmpty(options.ExternalAccessToken);

		private bool HasStoredCredentials() =>
			!string.IsNullOrEmpty(this.Login)
			|| !string.IsNullOrEmpty(this.Password)
			|| !string.IsNullOrEmpty(this.ClientId)
			|| !string.IsNullOrEmpty(this.ClientSecret);

		private static bool IsSameUri(string first, string second) =>
			System.Uri.TryCreate(first?.Trim().TrimEnd('/'), UriKind.Absolute, out Uri left)
			&& System.Uri.TryCreate(second?.Trim().TrimEnd('/'), UriKind.Absolute, out Uri right)
			&& left.Equals(right);

		private static void ApplyDbServerOptions(EnvironmentSettings result, EnvironmentOptions options) {
			if (System.Uri.TryCreate(options.DbServerUri, UriKind.Absolute, out Uri uri)) {
				result.DbServer ??= new DbServer();
				result.DbServer.Uri = uri;
			}
			if (!string.IsNullOrWhiteSpace(options.DbWorknigFolder)) {
				result.DbServer ??= new DbServer();
				result.DbServer.WorkingFolder = options.DbWorknigFolder;
			}
			if (!string.IsNullOrWhiteSpace(options.DbUser)) {
				result.DbServer ??= new DbServer();
				result.DbServer.Login = options.DbUser;
			}
			if (!string.IsNullOrWhiteSpace(options.DbPassword)) {
				result.DbServer ??= new DbServer();
				result.DbServer.Password = options.DbPassword;
			}
			if (!string.IsNullOrEmpty(options.BackUpFilePath)) {
				result.BackupFilePath = options.BackUpFilePath;
			}
			if (!string.IsNullOrEmpty(options.DbName)) {
				result.DbName = options.DbName;
			}
		}
	}

	/// <summary>
	/// Product telemetry upload configuration stored under the "telemetry" settings key.
	/// </summary>
	public class TelemetrySettings
	{
		/// <summary>
		/// Master switch for product telemetry uploads. <c>false</c> disables uploading entirely —
		/// even with the shipped default endpoint and granted consent; <c>null</c> (the key absent,
		/// the default) leaves uploading enabled. Overridden by the <c>CLIO_TELEMETRY_ENABLED</c>
		/// environment variable.
		/// </summary>
		[JsonProperty("enabled")]
		public bool? Enabled { get; set; }

		/// <summary>
		/// Full OTLP/HTTP logs endpoint URL (for example https://telemetry.example.com/v1/logs);
		/// must be https, or http only for a loopback host. Overrides the shipped production default;
		/// when empty the default endpoint is used unless uploading is disabled via <see cref="Enabled"/>.
		/// </summary>
		[JsonProperty("endpoint")]
		public string Endpoint { get; set; }

		/// <summary>
		/// Optional public ingest key sent as the X-Ingest-Key request header.
		/// </summary>
		[JsonProperty("ingest-key")]
		public string IngestKey { get; set; }
	}

	/// <summary>
	/// Default values applied to the <c>deploy-creatio</c> command when the corresponding option is not
	/// supplied on the command line. Stored under the <c>deploy-creatio-defaults</c> settings key.
	/// </summary>
	/// <remarks>
	/// These defaults let the Windows Explorer context-menu action ("clio: deploy Creatio"), which invokes
	/// <c>clio deploy-creatio --zip-file "%1"</c> with no other arguments, target a local database and Redis
	/// instead of falling back to a Kubernetes cluster. Explicit command-line options always take precedence.
	/// </remarks>
	public class DeployCreatioDefaults
	{
		/// <summary>Built-in inclusive start of the automatic IIS site-port range.</summary>
		public const int DefaultSitePortRangeStart = 40100;

		/// <summary>Built-in inclusive end of the automatic IIS site-port range.</summary>
		public const int DefaultSitePortRangeEnd = 40199;

		/// <summary>
		/// Gets or sets the default local database server name (a key in the <c>db</c> settings block)
		/// used when <c>--db-server-name</c> is omitted.
		/// </summary>
		[JsonProperty("db-server-name")]
		public string DbServerName { get; set; }

		/// <summary>
		/// Gets or sets the default local Redis server name (a key in the <c>redis</c> settings block)
		/// used when <c>--redis-server-name</c> is omitted.
		/// </summary>
		[JsonProperty("redis-server-name")]
		public string RedisServerName { get; set; }

		/// <summary>
		/// Gets or sets the default site name used when <c>--site-name</c> is omitted. When left empty,
		/// interactive deployment prompts for the site name.
		/// </summary>
		[JsonProperty("site-name")]
		public string SiteName { get; set; }

		/// <summary>
		/// Gets or sets the default site port used when <c>--site-port</c> is omitted. A <c>null</c> value
		/// means no default port is configured.
		/// </summary>
		[JsonProperty("site-port")]
		public int? SitePort { get; set; }

		/// <summary>
		/// Gets or sets the inclusive IIS site-port range used when neither an explicit nor configured fixed
		/// site port is available. The array must contain exactly the start and end ports.
		/// </summary>
		[JsonProperty("site-port-range")]
		public int[] SitePortRange { get; set; }

		/// <summary>
		/// Gets or sets the default deployment method (<c>auto</c>, <c>iis</c>, or <c>dotnet</c>) used when
		/// <c>--deployment</c> is omitted or left at its <c>auto</c> default.
		/// </summary>
		[JsonProperty("deployment")]
		public string DeploymentMethod { get; set; }

		/// <summary>
		/// Determines whether every default value is empty, meaning no deploy-creatio defaults are configured.
		/// </summary>
		/// <returns><c>true</c> when no default is set; otherwise <c>false</c>.</returns>
		[Newtonsoft.Json.JsonIgnore]
		public bool IsEmpty =>
			string.IsNullOrWhiteSpace(DbServerName)
			&& string.IsNullOrWhiteSpace(RedisServerName)
			&& string.IsNullOrWhiteSpace(SiteName)
			&& !SitePort.HasValue
			&& SitePortRange is not { Length: > 0 }
			&& string.IsNullOrWhiteSpace(DeploymentMethod);

		/// <summary>Creates deployment defaults containing Clio's built-in automatic IIS port range.</summary>
		/// <returns>A new defaults object with an independent two-element range array.</returns>
		public static DeployCreatioDefaults CreateWithDefaultSitePortRange() => new() {
			SitePortRange = [DefaultSitePortRangeStart, DefaultSitePortRangeEnd]
		};
	}

	/// <summary>
	/// Configures how agents reconcile observed behavior with Clio knowledge and report discrepancies.
	/// </summary>
	public sealed class KnowledgeFeedbackSettings {
		/// <summary>Gets or sets the requested policy mode: <c>ask</c>, <c>auto</c>, or <c>off</c>.</summary>
		[JsonProperty("mode")]
		public string Mode { get; set; } = "ask";

		/// <summary>Gets or sets the exact GitHub repository URL where an agent should file reports.</summary>
		[JsonProperty("destination")]
		public string Destination { get; set; } =
			"https://github.com/Advance-Technologies-Foundation/clio";

		/// <summary>Gets or sets the report detail policy: <c>full</c> or <c>sanitized</c>.</summary>
		[JsonProperty("reporting-scope")]
		public string ReportingScope { get; set; } = "sanitized";

		/// <summary>
		/// Gets or sets the standing approval that authorizes automatic reporting under one exact
		/// reporting-policy article hash.
		/// </summary>
		[JsonProperty("standing-approval", NullValueHandling = NullValueHandling.Ignore)]
		public KnowledgeFeedbackStandingApproval StandingApproval { get; set; }
	}

	/// <summary>
	/// Records the exact reporting-policy guidance a user approved for automatic issue filing.
	/// </summary>
	public sealed class KnowledgeFeedbackStandingApproval {
		/// <summary>Gets or sets the SHA-256 of the exact reporting-policy article that was approved.</summary>
		[JsonProperty("policy-hash")]
		public string PolicyHash { get; set; }
	}

	public class Settings
	{
		/// <summary>
		/// Supported container image CLIs for build-docker-image.
		/// </summary>
		/// <summary>
		/// Default container image CLI used by build-docker-image.
		/// </summary>
		public const string DefaultContainerImageCli = "docker";

		public Settings() {
			Environments = new Dictionary<string, EnvironmentSettings>();
			Features = new Dictionary<string, bool>();
			Knowledge = new KnowledgeConfiguration();
			KnowledgeFeedback = new KnowledgeFeedbackSettings();
			Autoupdate = new AutoUpdateSettings();
		}

		//TODO: This wont work for Mac and Linux
		private const string DefaultCreatioProductFolder = @"C:\CreatioProductBuild";
		private string _creatioProductFolder;

		[JsonProperty("creatio-products")]
		public string CreatioProductFolder {
			get => string.IsNullOrWhiteSpace(_creatioProductFolder) ? DefaultCreatioProductFolder : _creatioProductFolder;
			set => _creatioProductFolder = value;
		}

		// Get platform-specific default IIS root path
		private static string GetDefaultIisRootPath() {
			if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
				return @"C:\inetpub\wwwroot\clio";
			}
			// For macOS and Linux, use a sensible local path
			// These platforms typically don't use IIS, so this is mainly for consistency
			if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) {
				return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".clio", "iis-root");
			}
			// Linux
			return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".clio", "iis-root");
		}

		private string _iISClioRootPath;

		[JsonProperty("iis-clio-root-path")]
		public string IISClioRootPath {
			get => string.IsNullOrWhiteSpace(_iISClioRootPath) ? GetDefaultIisRootPath() : _iISClioRootPath;
			set => _iISClioRootPath = value;
		}

		/// <summary>Gets or sets the preferred LocalMachine/My certificate thumbprint for IIS HTTPS deployment.</summary>
		[JsonProperty("iis-certificate-thumbprint")]
		public string IisCertificateThumbprint { get; set; }

		[JsonProperty("workspaces-root")]
		public string WorkspacesRoot {
			get;
			set;
		}

		/// <summary>
		/// Gets or sets the multi-source knowledge configuration.
		/// </summary>
		[JsonProperty("knowledge")]
		public KnowledgeConfiguration Knowledge { get; set; }

		/// <summary>Gets or sets agent feedback and standing-approval policy.</summary>
		[JsonProperty("knowledge-feedback")]
		public KnowledgeFeedbackSettings KnowledgeFeedback { get; set; }

		/// <summary>
		/// Gets or sets the legacy knowledge root used only for one-time migration.
		/// </summary>
		[JsonProperty("knowledge-root-path", NullValueHandling = NullValueHandling.Ignore)]
		public string LegacyKnowledgeRootPath { get; set; }

		private string _containerImageCli;

		/// <summary>
		/// Gets or sets the default container image CLI used by build-docker-image.
		/// </summary>
		[JsonProperty("container-image-cli")]
		public string ContainerImageCli {
			get => string.IsNullOrWhiteSpace(_containerImageCli) ? DefaultContainerImageCli : _containerImageCli;
			set => _containerImageCli = value;
		}

		[JsonProperty("$schema")]
		public string Schema => "./schema.json";

		public string ActiveEnvironmentKey {
			get; set;
		}


		[JsonProperty("dbConnectionStringKeys")]
		public Dictionary<string, DbServer> DbServers { get; set; }

		[JsonProperty("db")]
		public Dictionary<string, LocalDbServerConfiguration> LocalDbServers { get; set; }

		[JsonProperty("redis")]
		public Dictionary<string, LocalRedisServerConfiguration> LocalRedisServers { get; set; }

		[JsonProperty("defaultRedis")]
		public string DefaultRedisServerName { get; set; }

		/// <summary>
		/// Gets or sets the product telemetry upload configuration.
		/// </summary>
		[JsonProperty("telemetry")]
		public TelemetrySettings Telemetry { get; set; }

		/// <summary>
		/// Gets or sets the default values applied to the <c>deploy-creatio</c> command when the matching
		/// option is not supplied on the command line (used chiefly by the Explorer context-menu action).
		/// </summary>
		[JsonProperty("deploy-creatio-defaults")]
		public DeployCreatioDefaults DeployCreatioDefaults { get; set; }

		/// <summary>Gets or sets local dbHub HTTP server integration settings.</summary>
		[JsonProperty("dbhub")]
		public DbHubSettings DbHub { get; set; }

		/// <summary>Gets or sets the user's answer to page-smoke's browser question (installed, download or none).</summary>
		[JsonProperty("page-smoke-browser", NullValueHandling = NullValueHandling.Ignore)]
		public Clio.Common.BrowserSession.PageSmokeBrowserSettings PageSmokeBrowser { get; set; }

		public EnvironmentSettings GetActiveEnvironment() {
			if (string.IsNullOrEmpty(ActiveEnvironmentKey)
				|| !Environments.ContainsKey(ActiveEnvironmentKey)) {
				ActiveEnvironmentKey = Environments.First().Key;
				return Environments.First().Value;
			} else {
				return Environments[ActiveEnvironmentKey];
			}
		}

		[JsonProperty("autoupdate")]
		public AutoUpdateSettings Autoupdate {
			get; set;
		}

		/// <summary>
		/// Settings schema version used to apply one-time settings migrations.
		/// A null value denotes a legacy file written before migrations were introduced.
		/// </summary>
		public int? SettingsVersion {
			get; set;
		}

		/// <summary>
		/// Top-level settings members that the running clio build does not know, kept so that a save
		/// writes them back instead of deleting them.
		/// </summary>
		/// <remarks>See <see cref="EnvironmentSettings.AdditionalData"/> for why this exists.</remarks>
		[Newtonsoft.Json.JsonExtensionData]
		[System.Text.Json.Serialization.JsonIgnore]
		public IDictionary<string, JToken> AdditionalData { get; set; }

		[System.Runtime.Serialization.OnDeserialized]
		private void RemoveDeclaredOverflowMembers(System.Runtime.Serialization.StreamingContext context) =>
			Clio.Common.JsonOverflowMembers.RemoveDeclaredMembers(this, AdditionalData);

		public Dictionary<string, EnvironmentSettings> Environments {
			get; set;
		}

		/// <summary>
		/// Feature flags keyed by feature name. A missing key or a <c>false</c> value means the
		/// feature is disabled. Defaults to an empty dictionary so a missing "features" key in the
		/// settings file deserializes to an empty collection rather than <c>null</c>.
		/// </summary>
		[JsonProperty("features")]
		public Dictionary<string, bool> Features {
			get; set;
		}

		public string RemoteArtefactServerPath
		{
			get;
			set;
		}
	}

	public class SettingsRepository : ISettingsRepository
	{
		private const string FileName = "appsettings.json";
		private const string SchemaFileName = "schema.json";
		// RAISED with the publish retry window, not independently. One lock hold can spend that window
		// SettingsUpdateAttemptLimit times (3 x 5 s = 15 s), so at 30 s a SECOND process queued behind a
		// worst-case holder still fits and a THIRD does not — and "the settings lock timed out" is a far
		// more confusing failure than the contention it was queued behind. Doubling the publish window
		// halved that headroom, so the timeout doubles with it and the relationship stays the one the
		// comment on SettingsPublishRetryPolicy states: window x attempts must stay well under this.
		internal const int SettingsLockTimeoutSeconds = 60;
		internal const int SettingsUpdateAttemptLimit = 3;
		private static readonly object SchemaFileLock = new ();
		private static readonly ConcurrentDictionary<string, object> ProcessSettingsLocks = new();
		[ThreadStatic]
		private static HashSet<string> _heldSettingsLocks;

		private Settings _settings = new ();
		private readonly IFileSystem _fileSystem;
		private readonly ISettingsBootstrapService _settingsBootstrapService;
		// Used by GetEnvironment to confirm Safe-environment operations without deadlocking a
		// non-interactive host. Null only for the internal/direct (non-DI) construction sites that
		// never call GetEnvironment; those fall back to RealInteractiveConsole.Shared.
		private readonly IInteractiveConsole _interactiveConsole;
		private readonly SettingsPublishRetryPolicy _publishRetryPolicy = SettingsPublishRetryPolicy.Default;
		private EnvironmentSettings _requestEnvironment;
		public static string AppSettingsFolderPath {
			get {
				// CLIO_HOME, when set, overrides the entire root verbatim. This is the single
				// source of truth for clio's home directory; see ClioRuntimePaths and
				// docs/architecture/clio-home-consolidation.md.
				var clioHome = Environment.GetEnvironmentVariable("CLIO_HOME");
				if (!string.IsNullOrWhiteSpace(clioHome)) {
					return clioHome;
				}
				var userPath = Environment.GetEnvironmentVariable(
					RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ?
						"LOCALAPPDATA" : "HOME");
				var assy = Assembly.GetEntryAssembly();
				var companyName = assy.GetCustomAttributes<AssemblyCompanyAttribute>()
					.FirstOrDefault();
				var product = assy.GetCustomAttributes<AssemblyProductAttribute>()
					.FirstOrDefault();
				if (userPath == null) {
					userPath = "";
				}
				return Path.Combine(userPath, companyName?.Company, product?.Product);
			}
		}

		public static string AppSettingsFile => Path.Combine(AppSettingsFolderPath, FileName);
		public string AppSettingsFilePath => AppSettingsFile;

		internal static IFileSystem FileSystem { get; set; } = new FileSystem();

		internal static string SchemaFilePath => Path.Combine(AppSettingsFolderPath, SchemaFileName);

		public SettingsRepository(IFileSystem fileSystem = null, ISettingsBootstrapService settingsBootstrapService = null, IInteractiveConsole interactiveConsole = null) {
			_interactiveConsole = interactiveConsole;
			_fileSystem = fileSystem ?? FileSystem;
			if (fileSystem != null) {
				FileSystem = fileSystem;
			}
			ISettingsBootstrapService bootstrapService = settingsBootstrapService;
			if (bootstrapService == null) {
				bootstrapService = new SettingsBootstrapService(_fileSystem);
			}
			_settingsBootstrapService = bootstrapService;
			SettingsBootstrapResult bootstrapResult = ExecuteWithSettingsLock(_fileSystem, bootstrapService.GetResult);
			_settings = bootstrapResult.Settings ?? new Settings();
			EnsureSettingsCollections();
			AttachDbServers(_settings);
			TrySaveSchema(_fileSystem);
		}

		/// <summary>
		/// Initializes a repository whose contended-publish retry policy is stated explicitly, so a test
		/// can observe the exhausted-publish path without waiting out the production deadline.
		/// </summary>
		/// <param name="fileSystem">The file system the repository reads and writes settings through.</param>
		/// <param name="publishRetryPolicy">The window and jitter draw a refused publish retries with.</param>
		internal SettingsRepository(IFileSystem fileSystem, SettingsPublishRetryPolicy publishRetryPolicy)
			: this(fileSystem) {
			_publishRetryPolicy = publishRetryPolicy;
		}

		/// <summary>
		/// Makes every lookup without a name answer the site of the one request this repository's container was built
		/// for, instead of the active registered environment.
		/// </summary>
		/// <remarks>
		/// A request that brings its own credentials names no environment, and a service deep in its call may still ask
		/// for "the environment" by a blank name. The active one would be another site, reached with the credentials
		/// stored on this host.
		/// </remarks>
		/// <param name="requestEnvironment">The site and the credentials of the request.</param>
		internal void AnswerUnnamedLookupsWith(EnvironmentSettings requestEnvironment) {
			ArgumentNullException.ThrowIfNull(requestEnvironment);
			_requestEnvironment = requestEnvironment;
		}

		/// <inheritdoc />
		public SettingsReloadResult Reload() {
			// The bootstrap service reads the file on every call (it never caches) and already takes the
			// settings file lock, which is re-entrant for this thread — so a concurrent reg-web-app from
			// another process or thread either finishes before this read starts or waits for it, and a
			// partially written file is never observed.
			SettingsBootstrapResult result;
			try {
				// Explicitly the NON-repairing read: GetResult writes the file back when a migration is
				// pending or the file is missing, and this method is called by a ReadOnly MCP tool on every
				// invocation. A read must not rewrite appsettings.json.
				result = _settingsBootstrapService.GetResultWithoutRepairs();
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
				or TimeoutException or Newtonsoft.Json.JsonException) {
				return new SettingsReloadResult(false, null, BuildReloadWarning(exception.Message));
			}
			SettingsBootstrapReport report = result?.Report;
			// "file-missing" is as much a reason to keep the current snapshot as "broken": the non-repairing
			// read does not create the file, so it hands back an empty (not an authoritative) Settings, and
			// replacing the live one with it would silently clear every registered environment.
			if (result is null
				|| string.Equals(report?.Status, "broken", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(report?.Status, SettingsBootstrapService.FileMissingStatus,
					StringComparison.OrdinalIgnoreCase)) {
				string issue = report?.Issues?.FirstOrDefault()?.Message
					?? $"{FileName} could not be read.";
				return new SettingsReloadResult(false, report, BuildReloadWarning(issue));
			}
			// Same post-load normalization the constructor and UpdateSettingsIfChanged apply: without it a
			// hand-edited file can leave Features/Knowledge null and drops the OrdinalIgnoreCase rebuild
			// that IsFeatureEnabled depends on. It runs on a LOCAL snapshot, and only the fully initialized
			// object is published — a concurrent reader either sees the whole old snapshot or the whole new
			// one, never one with null Environments/Features halfway through normalization.
			Settings fresh = NormalizeSettings(result.Settings);
			AttachDbServers(fresh);
			_settings = fresh;
			return new SettingsReloadResult(true, report, null);
		}

		private static string BuildReloadWarning(string reason) =>
			$"Could not re-read {AppSettingsFile}: {reason} The previously loaded settings are still in use.";

		internal static Settings CreateDefaultSettings(Settings settings = null) {
			Settings result = settings ?? new Settings();
			result.Environments ??= new Dictionary<string, EnvironmentSettings>();
			result.Environments.Clear();
			result.Environments.Add("dev", new EnvironmentSettings {
				Login = "Supervisor",
				Password = "Supervisor",
				Uri = "http://localhost"
			});
			result.ActiveEnvironmentKey = "dev";
			return result;
		}

		internal static void AttachDbServers(Settings settings) {
			if (settings?.Environments == null || settings.DbServers == null) {
				return;
			}
			foreach (EnvironmentSettings environment in settings.Environments.Values) {
				if (!string.IsNullOrWhiteSpace(environment?.DbServerKey)
					&& settings.DbServers.TryGetValue(environment.DbServerKey, out DbServer dbServer)) {
					environment.DbServer = dbServer;
				}
			}
		}

		internal static void SaveSettings(IFileSystem fileSystem, Settings settings, string expectedContent = null,
			bool verifyExpectedContent = false, SettingsPublishRetryPolicy publishRetryPolicy = null) {
			SettingsPublishRetryPolicy policy = publishRetryPolicy ?? SettingsPublishRetryPolicy.Default;
			ExecuteWithSettingsLock(fileSystem, () => {
				SaveSettingsUnlocked(fileSystem, settings, expectedContent, verifyExpectedContent, policy);
				return true;
			});
		}

		private static void SaveSettingsUnlocked(IFileSystem fileSystem, Settings settings, string expectedContent,
			bool verifyExpectedContent, SettingsPublishRetryPolicy policy) {
			if (!fileSystem.Directory.Exists(AppSettingsFolderPath)) {
				fileSystem.Directory.CreateDirectory(AppSettingsFolderPath);
			}
			bool isRealFileSystem = fileSystem is FileSystem;
			(System.Security.AccessControl.FileSecurity windowsFileSecurity, UnixFileMode? unixFileMode) =
				GetSettingsFileSecurity(isRealFileSystem);
			string tempFilePath = Path.Combine(AppSettingsFolderPath,
				$".{FileName}.{Guid.NewGuid():N}.tmp");
			try {
				WriteSettingsTempFile(fileSystem, tempFilePath, settings, isRealFileSystem,
					windowsFileSecurity, unixFileMode);
				CommitSettingsFile(fileSystem, tempFilePath, expectedContent, verifyExpectedContent,
					isRealFileSystem, policy);
			}
			finally {
				// SWALLOWED ON PURPOSE, and this is the only place in the save path where that is right.
				// The original failure is the one the caller has to see: a write error, an exhausted
				// publish retry, SettingsFileChangedException. An unguarded Delete in `finally` REPLACES
				// whichever of those was in flight if it throws itself, and the Exists/Delete pair is racy
				// by construction - a concurrent clio in its own finally, or a virus scanner holding the
				// handle, is enough. The cost of losing the cleanup is one orphaned .tmp beside
				// appsettings.json; the cost of losing the original exception is an operator told the
				// wrong thing about why their save failed.
				try {
					if (fileSystem.File.Exists(tempFilePath)) {
						fileSystem.File.Delete(tempFilePath);
					}
				}
				catch (IOException) {
					// See the comment above: the orphaned .tmp is the cheaper loss.
				}
				catch (UnauthorizedAccessException) {
					// See the comment above: the orphaned .tmp is the cheaper loss.
				}
			}
			TrySaveSchema(fileSystem);
		}

		private static void TrySaveSchema(IFileSystem fileSystem) {
			try {
				SaveSchema(fileSystem);
			}
			catch (IOException) {
				// The schema is a derived editor aid. A locked/read-only schema must not block clio commands.
			}
			catch (UnauthorizedAccessException) {
				// The schema is a derived editor aid. A locked/read-only schema must not block clio commands.
			}
		}

		private static (System.Security.AccessControl.FileSecurity WindowsFileSecurity, UnixFileMode? UnixFileMode)
			GetSettingsFileSecurity(bool isRealFileSystem) {
			if (!isRealFileSystem || !System.IO.File.Exists(AppSettingsFile)) {
				return (null, null);
			}
			FileInfo settingsFile = new(AppSettingsFile);
			if (settingsFile.LinkTarget != null) {
				throw new IOException(
					$"Refusing to replace symbolic-link settings file '{AppSettingsFile}'.");
			}
			return RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
				? (settingsFile.GetAccessControl(), null)
				: (null, System.IO.File.GetUnixFileMode(AppSettingsFile));
		}

		// Publishing the finished temp file over appsettings.json is rename(2) on Unix and
		// MoveFileEx / ReplaceFile on Windows. Only the second can be REFUSED by a reader that already holds
		// the destination open: it needs DELETE access there, and File.ReadAllText opens with FileShare.Read,
		// a share mode that denies exactly that.
		//
		// This is the same defect, and the same measurement, as FileSystem.PublishAtomicReplacement — six
		// concurrent writers against one reader loop failed 108-113 of 180 publishes on Windows 11 with a
		// bare move and 0 of 180 with this retry, while the identical probe on macOS failed 0 of 180 either
		// way. It surfaced here only after story 20 fixed the e2e fixture's inert isolation: while those
		// registrations were landing in the SHARED suite catalog, the failure was attributed to fixtures
		// fighting each other, and the test could not show that clio's own writer has the same exposure.
		//
		// Bounded by a DEADLINE rather than an attempt count, for the reason measured there: an earlier
		// 12-attempt version was observed needing 13, 15 and 16. Only contention shapes are retried, so a
		// genuine ACL error still surfaces unchanged, and SettingsFileChangedException — the optimistic
		// concurrency signal — is deliberately NOT caught: it means another writer won, which is a real
		// answer the caller must see rather than something to spin on.
		//
		// The window, the backoff curve and the wording of the exhausted-publish failure come from
		// Clio.Common.AtomicPublishRetry so this loop and FileSystem.PublishAtomicReplacement cannot
		// drift. READ THE COMMENT ON AtomicPublishRetry.DefaultWindow BEFORE TUNING IT: the retry is the
		// only mechanism Windows offers against a foreign reader, so no window makes exit 0 a guarantee.
		// One bound is local, though — ExecuteWithSettingsLock holds the settings lock across the
		// publish, and UpdateSettingsIfChanged can spend the window SettingsUpdateAttemptLimit times
		// inside one lock hold, so Window * SettingsUpdateAttemptLimit must stay well under
		// SettingsLockTimeoutSeconds or a concurrent clio process starts timing out on the lock instead.
		/// <summary>
		/// The window and the jitter draw a contended settings publish uses. Injected as a whole so a
		/// test can bound the contended path without waiting out the production deadline and without
		/// mutating process-wide state.
		/// </summary>
		/// <param name="Window">How long a refused publish keeps retrying.</param>
		/// <param name="NextBackoffJitterMilliseconds">
		/// Draws the jittered tail of the backoff, given an exclusive upper bound.
		/// </param>
		internal sealed record SettingsPublishRetryPolicy(TimeSpan Window,
			Func<int, int> NextBackoffJitterMilliseconds) {

			internal static SettingsPublishRetryPolicy Default { get; } =
				new(AtomicPublishRetry.DefaultWindow, Random.Shared.Next);
		}

		private static void PublishSettingsFile(Action publish, SettingsPublishRetryPolicy policy) {
			long startedAt = Stopwatch.GetTimestamp();
			int attempt = 1;
			// Bounded by the elapsed-time deadline below, not by `attempt` — a plain for-loop stop
			// condition cannot express that, so this is a while(true) with an explicit increment
			// (Sonar S1994: the loop's exit is time-based, not counter-based).
			while (true) {
				try {
					publish();
					return;
				}
				catch (Exception e) when (e is not SettingsFileChangedException
					&& (e is UnauthorizedAccessException || (e is IOException && e is not FileNotFoundException
						&& e is not DirectoryNotFoundException))) {
					TimeSpan elapsed = Stopwatch.GetElapsedTime(startedAt);
					if (elapsed >= policy.Window) {
						if (!AtomicPublishRetry.CanDescribeExhausted(e)) {
							throw;
						}
						throw AtomicPublishRetry.DescribeExhausted(e, AppSettingsFile, elapsed, attempt);
					}
					Thread.Sleep(AtomicPublishRetry.NextBackoffMilliseconds(attempt,
						policy.NextBackoffJitterMilliseconds));
					attempt++;
				}
			}
		}

		private static void CommitSettingsFile(IFileSystem fileSystem, string tempFilePath, string expectedContent,
			bool verifyExpectedContent, bool isRealFileSystem, SettingsPublishRetryPolicy policy) {
			if (!verifyExpectedContent) {
				PublishOverExisting(fileSystem, tempFilePath, isRealFileSystem, policy);
				return;
			}
			if (expectedContent == null) {
				MoveNewSettingsFile(fileSystem, tempFilePath, policy);
				return;
			}

			using (Stream currentSettingsStream = OpenCurrentSettings(fileSystem)) {
				using StreamReader reader = new(currentSettingsStream, Encoding.UTF8,
					detectEncodingFromByteOrderMarks: true, leaveOpen: true);
				string currentContent = reader.ReadToEnd();
				if (!string.Equals(currentContent, expectedContent, StringComparison.Ordinal)) {
					throw new SettingsFileChangedException();
				}
				if (isRealFileSystem) {
					PublishSettingsFile(() => fileSystem.File.Replace(tempFilePath, AppSettingsFile,
						destinationBackupFileName: null, ignoreMetadataErrors: true), policy);
					return;
				}
			}
			PublishOverExisting(fileSystem, tempFilePath, isRealFileSystem, policy);
		}

		// The FIRST-WRITE branch, and it is retried like every other publish. It was not, and the gap was
		// invisible because the other branches are the ones the concurrency test exercises: this one runs
		// when the caller has no expected content, which SettingsBootstrapService does on the path that
		// creates the file. A first write races a reader exactly as a replacement does — the bootstrap
		// probe itself reads the file — so leaving it bare meant "the settings publish is protected" was
		// true of three branches out of four.
		//
		// The SettingsFileChangedException screen stays OUTSIDE the retry on purpose: a move refused
		// because the destination now exists is not contention, it is somebody else having created the
		// file, and retrying that would turn a correct "reload and try again" into a five-second stall
		// ending in the same answer.
		// MEASURED on Windows 10.0.26200, 2026-08-19, because the two are NOT interchangeable there and
		// the difference decides whether a concurrent reader can be tolerated at all:
		//
		//   reader holds FileShare.Read              File.Replace REFUSED   File.Move(overwrite) REFUSED
		//   reader holds ReadWrite | Delete          File.Replace ALLOWED   File.Move(overwrite) REFUSED
		//
		// So File.Move(overwrite: true) is refused even by a reader that cooperates fully, while
		// File.Replace goes through — and no retry window can rescue Move, because nothing the reader
		// can do makes it legal. Publishing over an EXISTING file therefore uses Replace whenever the
		// file system is the real one. Move stays for the substituted file system, which has no Windows
		// sharing semantics to respect, and for the case where the destination does not exist yet, which
		// Replace cannot express (it requires a destination to replace).
		private static void PublishOverExisting(IFileSystem fileSystem, string tempFilePath,
			bool isRealFileSystem, SettingsPublishRetryPolicy policy) {
			if (isRealFileSystem && fileSystem.File.Exists(AppSettingsFile)) {
				PublishSettingsFile(() => fileSystem.File.Replace(tempFilePath, AppSettingsFile,
					destinationBackupFileName: null, ignoreMetadataErrors: true), policy);
				return;
			}
			PublishSettingsFile(() => fileSystem.File.Move(tempFilePath, AppSettingsFile, overwrite: true),
				policy);
		}

		private static void MoveNewSettingsFile(IFileSystem fileSystem, string tempFilePath,
			SettingsPublishRetryPolicy policy) {
			try {
				PublishSettingsFile(() => fileSystem.File.Move(tempFilePath, AppSettingsFile), policy);
			}
			catch (IOException) when (fileSystem.File.Exists(AppSettingsFile)) {
				throw new SettingsFileChangedException();
			}
		}

		private static Stream OpenCurrentSettings(IFileSystem fileSystem) {
			try {
				return fileSystem.File.Open(AppSettingsFile, FileMode.Open,
					FileAccess.Read, FileShare.Read | FileShare.Delete);
			}
			catch (FileNotFoundException) {
				throw new SettingsFileChangedException();
			}
		}

		private static void WriteSettingsTempFile(IFileSystem fileSystem, string tempFilePath, Settings settings,
			bool isRealFileSystem, System.Security.AccessControl.FileSecurity windowsFileSecurity,
			UnixFileMode? unixFileMode) {
			JsonSerializer serializer = new() {
				Formatting = Formatting.Indented,
				NullValueHandling = NullValueHandling.Ignore
			};
			if (!isRealFileSystem) {
				using StreamWriter mockWriter = fileSystem.File.CreateText(tempFilePath);
				serializer.Serialize(mockWriter, settings);
				mockWriter.Flush();
				return;
			}

			FileStreamOptions options = new() {
				Mode = FileMode.CreateNew,
				Access = FileAccess.Write,
				Share = FileShare.None
			};
			if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
				options.UnixCreateMode = unixFileMode ?? (UnixFileMode.UserRead | UnixFileMode.UserWrite);
			}
			using FileStream stream = new(tempFilePath, options);
			if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && windowsFileSecurity != null) {
				new FileInfo(tempFilePath).SetAccessControl(windowsFileSecurity);
			}
			using (StreamWriter fileWriter = new(stream, new UTF8Encoding(false), leaveOpen: true)) {
				serializer.Serialize(fileWriter, settings);
				fileWriter.Flush();
			}
			stream.Flush(flushToDisk: true);
		}

		private static void SaveSchema(IFileSystem fileSystem) {
			lock (SchemaFileLock) {
				if (!fileSystem.Directory.Exists(AppSettingsFolderPath)) {
					fileSystem.Directory.CreateDirectory(AppSettingsFolderPath);
				}
				string baseDir = AppDomain.CurrentDomain.BaseDirectory;
				string tplPath = Path.Combine(baseDir, "tpl", "jsonschema", "schema.json.tpl");
				if (!fileSystem.File.Exists(tplPath)) {
					return;
				}
				string templateContent = fileSystem.File.ReadAllText(tplPath);
				if (fileSystem.File.Exists(SchemaFilePath)
					&& string.Equals(fileSystem.File.ReadAllText(SchemaFilePath), templateContent, StringComparison.Ordinal)) {
					return;
				}
				string temporaryPath = SchemaFilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
				try {
					fileSystem.File.WriteAllText(temporaryPath, templateContent, new UTF8Encoding(false));
					fileSystem.File.Move(temporaryPath, SchemaFilePath, overwrite: true);
				}
				finally {
					if (fileSystem.File.Exists(temporaryPath)) {
						fileSystem.File.Delete(temporaryPath);
					}
				}
			}
		}

		private void EnsureSettingsCollections() {
			_settings = NormalizeSettings(_settings);
		}

		// Takes the instance to normalize as a parameter rather than reading the field, so a caller that
		// is building a replacement snapshot (Reload) can finish it on a local variable and publish it
		// with a single reference assignment — readers never observe a half-initialized _settings.
		private static Settings NormalizeSettings(Settings settings) {
			Settings result = settings ?? new Settings();
			result.Environments ??= new Dictionary<string, EnvironmentSettings>();
			result.Features ??= new Dictionary<string, bool>();
			result.Knowledge ??= new KnowledgeConfiguration();
			result.KnowledgeFeedback ??= new KnowledgeFeedbackSettings();
			result.Autoupdate ??= new AutoUpdateSettings();
			result.Autoupdate.Clio ??= new AutoUpdatePolicy { Enabled = false, FrequencyMinutes = 480 };
			result.Autoupdate.Knowledge ??= new AutoUpdatePolicy { FrequencyMinutes = 60 };
			result.Autoupdate.Toolkit ??= new AutoUpdatePolicy { Enabled = false, FrequencyMinutes = 60 };
			if (result.Autoupdate.Clio.FrequencyMinutes <= 0) result.Autoupdate.Clio.FrequencyMinutes = 480;
			if (result.Autoupdate.Knowledge.FrequencyMinutes <= 0) result.Autoupdate.Knowledge.FrequencyMinutes = 60;
			if (result.Autoupdate.Toolkit.FrequencyMinutes <= 0) result.Autoupdate.Toolkit.FrequencyMinutes = 60;
			result.Knowledge.Sources ??= new Dictionary<string, KnowledgeSourceConfiguration>(
				StringComparer.OrdinalIgnoreCase);
			result.Knowledge.TopicPins ??= new Dictionary<string, string>(StringComparer.Ordinal);
			EnsureFeaturesComparer(result);
			EnsureKnowledgeComparers(result);
			return result;
		}

		private static void EnsureKnowledgeComparers(Settings settings) {
			if (!ReferenceEquals(settings.Knowledge.Sources.Comparer, StringComparer.OrdinalIgnoreCase)) {
				Dictionary<string, KnowledgeSourceConfiguration> sources = new(StringComparer.OrdinalIgnoreCase);
				foreach ((string alias, KnowledgeSourceConfiguration source) in settings.Knowledge.Sources) {
					sources[alias] = source;
				}
				settings.Knowledge.Sources = sources;
			}
			if (!ReferenceEquals(settings.Knowledge.TopicPins.Comparer, StringComparer.Ordinal)) {
				settings.Knowledge.TopicPins = new Dictionary<string, string>(
					settings.Knowledge.TopicPins,
					StringComparer.Ordinal);
			}
		}

		// Feature keys are compared case-insensitively (see ISettingsRepository.IsFeatureEnabled).
		// JSON deserialization hands back an ordinal-comparer dictionary, so rebuild it once with an
		// OrdinalIgnoreCase comparer. This makes IsFeatureEnabled/SetFeature/GetFeatures all
		// case-insensitive in one place; the convention is: the command writes the key as-given and
		// lookups never depend on casing. The rebuild is idempotent and skipped once applied.
		private static void EnsureFeaturesComparer(Settings settings) {
			if (ReferenceEquals(settings.Features.Comparer, StringComparer.OrdinalIgnoreCase)) {
				return;
			}
			// Rebuild manually rather than via the Dictionary(IDictionary, IEqualityComparer) copy-constructor:
			// that constructor THROWS ArgumentException if the source (e.g. a hand-edited appsettings.json)
			// contains two keys differing only by case. A manual last-wins assignment never throws.
			Dictionary<string, bool> rebuilt = new(StringComparer.OrdinalIgnoreCase);
			// On a case-collision the last-enumerated value wins; this is acceptable because such a
			// state only arises from a manual appsettings.json edit (the command never writes colliding keys).
			foreach (KeyValuePair<string, bool> kvp in settings.Features) {
				rebuilt[kvp.Key] = kvp.Value;
			}
			settings.Features = rebuilt;
		}

		private void UpdateSettings(Action<Settings> mutation) => UpdateSettingsIfChanged(settings => {
			mutation(settings);
			return true;
		});

		private void UpdateSettingsIfChanged(Func<Settings, bool> mutation) {
			ExecuteWithSettingsLock(_fileSystem, () => {
				for (int attempt = 0; attempt < SettingsUpdateAttemptLimit; attempt++) {
					if (!TryReloadSettingsForUpdate(attempt, out string expectedContent)) {
						continue;
					}
					AttachDbServers(_settings);
					EnsureSettingsCollections();
					bool changed = mutation(_settings);
					EnsureSettingsCollections();
					if (!changed) {
						return true;
					}
					if (TrySaveMutatedSettings(expectedContent, attempt)) {
						return true;
					}
					// An editor changed the file after it was reloaded. Retry the mutation against that version.
				}
				throw new InvalidOperationException("Settings update retry loop ended unexpectedly.");
			});
		}

		// Returns false only when the reload is retryable; the final attempt reports unreadable content instead.
		private bool TryReloadSettingsForUpdate(int attempt, out string expectedContent) {
			try {
				_settings = LoadLatestSettings(out expectedContent);
				return true;
			}
			catch (Newtonsoft.Json.JsonException) when (attempt < SettingsUpdateAttemptLimit - 1) {
				Thread.Sleep(10);
				expectedContent = null;
				return false;
			}
			catch (Newtonsoft.Json.JsonException exception) {
				throw new InvalidOperationException(
					"Cannot update settings because appsettings.json changed to unreadable content. "
					+ $"Fix or delete {AppSettingsFile} and retry.", exception);
			}
		}

		// Returns false only when the optimistic-concurrency check failed and another attempt remains.
		private bool TrySaveMutatedSettings(string expectedContent, int attempt) {
			try {
				SaveSettings(_fileSystem, _settings, expectedContent, verifyExpectedContent: true,
					_publishRetryPolicy);
				return true;
			}
			catch (SettingsFileChangedException) {
				if (attempt == SettingsUpdateAttemptLimit - 1) {
					throw new IOException(
						"appsettings.json kept changing while clio was updating it. Try the command again.");
				}
				return false;
			}
		}

		private Settings LoadLatestSettings(out string expectedContent) {
			SettingsBootstrapResult latest = _settingsBootstrapService.GetResult();
			// A shape mismatch is NOT a reason to write. The load is deliberately tolerant so the
			// environments still resolve (issue #1462), which means the status is "issues-detected" and no
			// longer refuses the write on its own - but serializing the model this build produced would
			// silently drop whichever section it could not bind. Refuse, and say what actually fixes it.
			if (latest.Report.ShapeMismatch is SettingsIssue shapeMismatch) {
				throw new SettingsShapeMismatchException(
					$"Cannot update settings ({SettingsBootstrapService.SettingsShapeMismatchCode}): "
					+ $"{shapeMismatch.Message} Until then clio writes nothing at all - including its own "
					+ "automatic update schedule - so 'clio update-cli' is the way out when no resident "
					+ "process is holding the old build.");
			}
			if (string.Equals(latest.Report.Status, "broken", StringComparison.OrdinalIgnoreCase)) {
				string issue = latest.Report.Issues.FirstOrDefault()?.Message
					?? "appsettings.json is unreadable.";
				throw new InvalidOperationException(
					$"Cannot update settings because {issue} Fix or delete {AppSettingsFile} and retry.");
			}

			expectedContent = _fileSystem.File.ReadAllText(AppSettingsFile);
			// DateParseHandling.None for the same reason as in the bootstrap load: this model is about to
			// be SERIALIZED BACK over the file, so any string Json.NET decides is a timestamp on the way in
			// is rewritten in its own format on the way out - an ISO-looking password, or any such value a
			// newer clio parked in an overflow bag, would be silently replaced.
			return JsonConvert.DeserializeObject<Settings>(expectedContent,
					new JsonSerializerSettings { DateParseHandling = DateParseHandling.None })
				?? throw new Newtonsoft.Json.JsonSerializationException(
					"appsettings.json did not contain a settings object.");
		}

		internal static T ExecuteWithSettingsLock<T>(IFileSystem fileSystem, Func<T> action) {
			string lockFilePath = $"{AppSettingsFile}.lock";
			object processLock = ProcessSettingsLocks.GetOrAdd(lockFilePath, _ => new object());
			Stopwatch stopwatch = Stopwatch.StartNew();
			if (!Monitor.TryEnter(processLock, TimeSpan.FromSeconds(SettingsLockTimeoutSeconds))) {
				throw new TimeoutException(
					$"Timed out waiting to update {AppSettingsFile}. Another clio operation may still be using settings.");
			}
			try {
				_heldSettingsLocks ??= [];
				if (_heldSettingsLocks.Contains(lockFilePath)) {
					return action();
				}

				if (!fileSystem.Directory.Exists(AppSettingsFolderPath)) {
					fileSystem.Directory.CreateDirectory(AppSettingsFolderPath);
				}
				Stream lockStream = null;
				while (lockStream == null) {
					try {
						lockStream = fileSystem.File.Open(lockFilePath, FileMode.OpenOrCreate,
							FileAccess.ReadWrite, FileShare.None);
					}
					catch (IOException) when (stopwatch.Elapsed < TimeSpan.FromSeconds(SettingsLockTimeoutSeconds)) {
						Thread.Sleep(50);
					}
					catch (IOException exception) {
						throw new TimeoutException(
							$"Timed out waiting to update {AppSettingsFile}. Another clio process may still be updating settings.",
							exception);
					}
				}

				using (lockStream) {
					_heldSettingsLocks.Add(lockFilePath);
					try {
						return action();
					}
					finally {
						_heldSettingsLocks.Remove(lockFilePath);
					}
				}
			}
			finally {
				Monitor.Exit(processLock);
			}
		}

		internal sealed class SettingsFileChangedException : IOException { }

		public void ShowSettingsTo(TextWriter streamWriter, string environment = null, bool showShort = false) {
			EnsureSettingsCollections();
			JsonSerializer serializer = new () {
				Formatting = Formatting.Indented,
				NullValueHandling = NullValueHandling.Ignore
			};
			
			if (string.IsNullOrEmpty(environment) && showShort) {
				streamWriter.WriteLine($"\"appsetting file path: {AppSettingsFilePath}\"");
				
				ConsoleTable t = new () {
					Columns = { "Name", "Url" },
				};
				
				_settings.Environments.Select(e=> new {
					name = e.Key,
					url = e.Value.Uri,
				}).ToList().ForEach(e => {
					t.Rows.Add([e.name, e.url]);
				});
				ConsoleLogger.Instance.PrintTable(t);
				return;
			}
			
			if (string.IsNullOrEmpty(environment) && !showShort) {
				streamWriter.WriteLine($"\"appsetting file path: {AppSettingsFilePath}\"");
				serializer.Serialize(streamWriter, _settings);
			} else {
				string actualKey = FindEnvironmentKey(environment);
				if (actualKey == null) {
					throw new KeyNotFoundException($"Environment '{environment}' not found");
				}
				serializer.Serialize(streamWriter, _settings.Environments[actualKey]);
			}
		}

		public EnvironmentSettings GetEnvironment(string name = null) {
			EnsureSettingsCollections();
			if (string.IsNullOrWhiteSpace(name)) {
				if (_requestEnvironment is not null) {
					return _requestEnvironment;
				}
				string activeEnvironment = _settings.ActiveEnvironmentKey;
				if (!string.IsNullOrWhiteSpace(activeEnvironment)
					&& _settings.Environments.TryGetValue(activeEnvironment, out EnvironmentSettings activeEnvironmentSettings)) {
					return activeEnvironmentSettings;
				}
				throw new InvalidOperationException(
					$"Active environment is not configured. Repair {AppSettingsFilePath} or register an environment.");
			}
			string actualKey = FindEnvironmentKey(name);
			if (actualKey != null) {
				return _settings.Environments[actualKey];
			}
			// Create new environment if it doesn't exist
			var environment = new EnvironmentSettings();
			_settings.Environments[name] = environment;
			return environment;
		}


		private string FindEnvironmentKey(string name) {
			if (string.IsNullOrWhiteSpace(name)) {
				return null;
			}
			return _settings.Environments.Keys.FirstOrDefault(key => string.Equals(key, name, StringComparison.OrdinalIgnoreCase));
		}

		public EnvironmentSettings FindEnvironment(string name = null) {
			EnsureSettingsCollections();
			if (string.IsNullOrWhiteSpace(name)) {
				if (_requestEnvironment is not null) {
					return _requestEnvironment;
				}
				string activeEnvironment = _settings.ActiveEnvironmentKey;
				if (!string.IsNullOrWhiteSpace(activeEnvironment)
					&& _settings.Environments.TryGetValue(activeEnvironment, out EnvironmentSettings activeEnv)) {
					return activeEnv;
				}
				return null;
			}
			string actualKey = FindEnvironmentKey(name);
			if (actualKey != null && _settings.Environments.TryGetValue(actualKey, out EnvironmentSettings environment)) {
				return environment;
			}
			return null;
		}

		public EnvironmentSettings GetEnvironment(EnvironmentOptions options) {
			// Resolve against this repository's own settings (loaded from the filesystem it was
			// constructed with). Earlier this method built a new SettingsRepository(), which re-reads
			// the shared static FileSystem and made the result depend on global state — a race that
			// broke parallel unit tests.
			bool hasExplicitEnvironment = !string.IsNullOrWhiteSpace(options.Environment);
			bool hasDirectUri = !string.IsNullOrEmpty(options.Uri);
			if (_requestEnvironment is not null && !hasExplicitEnvironment && !hasDirectUri) {
				// As it is, without the options laid over it: Fill leaves out a session cookie.
				return _requestEnvironment;
			}
			EnvironmentSettings envSettings;
			if (hasExplicitEnvironment) {
				envSettings = FindEnvironment(options.Environment);
			} else if (hasDirectUri) {
				envSettings = null;
			} else {
				envSettings = FindEnvironment(null);
			}
			if (envSettings == null) {
				string envName = options.Environment ?? GetDefaultEnvironmentName();
				if (!IsEnvironmentExists(envName) && !hasDirectUri) {
					throw NoSuchEnvironment(envName);
				}
				envSettings = new EnvironmentSettings();
			}
			EnvironmentSettings result = envSettings.Fill(options, _interactiveConsole ?? RealInteractiveConsole.Shared);
			result.EnvironmentName = options.Environment ?? GetDefaultEnvironmentName();
			return result;
		}

		private Exception NoSuchEnvironment(string name) {
			if (!string.IsNullOrWhiteSpace(name)) {
				return new Exception(
					$"Active environment '{name}' is not found in the registered environments. " +
					$"Run 'clio set-active-environment <name>' to fix this, or pass --environment <name>.");
			}
			var allEnvs = GetAllEnvironments();
			if (allEnvs.Count == 0) {
				return new Exception(
					"No environments are registered. Run 'clio reg-web-app --name <name> --url <url>' to register an environment first.");
			}
			string envList = string.Join(", ", allEnvs.Keys);
			return new Exception(
				$"No active environment configured. Run 'clio set-active-environment <name>' to activate one of the registered environments ({envList}), or pass --environment <name>.");
		}

		public string GetDefaultEnvironmentName() {
			EnsureSettingsCollections();
			return _requestEnvironment is null ? _settings.ActiveEnvironmentKey : null;
		}

		public bool IsEnvironmentExists(string name) {
			EnsureSettingsCollections();
			return !string.IsNullOrWhiteSpace(name) && FindEnvironmentKey(name) != null;
		}

		public string GetActualEnvironmentName(string name) {
			EnsureSettingsCollections();
			return FindEnvironmentKey(name);
		}

		public string FindEnvironmentNameByUri(string uri) {
			EnsureSettingsCollections();
			if (string.IsNullOrWhiteSpace(uri)) {
				return null;
			}
			string safeUri = uri.TrimEnd('/');
			return _settings.Environments.FirstOrDefault(pair => pair.Value.Uri == safeUri).Key;
		}

		public bool GetAutoupdate() {
			return _settings.Autoupdate.Clio.Enabled;
		}

		public void SetAutoupdate(bool value) {
			UpdateSettings(settings => settings.Autoupdate.Clio.Enabled = value);
		}

		public bool TryScheduleAutoupdate(AutoUpdateTarget target, DateTimeOffset now) {
			bool due = false;
			UpdateSettingsIfChanged(settings => {
				AutoUpdatePolicy policy = GetPolicy(settings.Autoupdate, target);
				due = policy.Enabled && (policy.NextRun is null || now > policy.NextRun.Value);
				if (due) {
					policy.NextRun = now.AddMinutes(Math.Max(1, policy.FrequencyMinutes));
				}
				return due;
			});
			return due;
		}

		public bool IsAutoupdateDue(AutoUpdateTarget target, DateTimeOffset now) {
			// Re-read first, like TryScheduleAutoupdate does through UpdateSettingsIfChanged. The two are
			// asked about the same schedule within microseconds of each other, and a constructor-time
			// snapshot would let them disagree - the deferral notice describing a policy the scheduler
			// never saw.
			Reload();
			EnsureSettingsCollections();
			AutoUpdatePolicy policy = GetPolicy(_settings.Autoupdate, target);
			return policy.Enabled && (policy.NextRun is null || now > policy.NextRun.Value);
		}

		private static AutoUpdatePolicy GetPolicy(AutoUpdateSettings settings, AutoUpdateTarget target) => target switch {
			AutoUpdateTarget.Clio => settings.Clio,
			AutoUpdateTarget.Knowledge => settings.Knowledge,
			AutoUpdateTarget.Toolkit => settings.Toolkit,
			_ => throw new ArgumentOutOfRangeException(nameof(target))
		};

		public bool IsFeatureEnabled(string featureName) {
			if (string.IsNullOrWhiteSpace(featureName)) {
				return false;
			}
			EnsureSettingsCollections();
			return _settings.Features.TryGetValue(featureName, out bool enabled) && enabled;
		}

		public void SetFeature(string featureName, bool enabled) {
			if (string.IsNullOrWhiteSpace(featureName)) {
				throw new ArgumentException("Feature name must be a non-empty value.", nameof(featureName));
			}
			UpdateSettings(settings => settings.Features[featureName] = enabled);
		}

		public IReadOnlyDictionary<string, bool> GetFeatures() {
			EnsureSettingsCollections();
			return new Dictionary<string, bool>(_settings.Features, StringComparer.OrdinalIgnoreCase);
		}

		public void ConfigureEnvironment(string name, EnvironmentSettings environment) {
			UpdateSettings(settings => {
				if (string.IsNullOrEmpty(name)) {
					if (settings.Environments.Count == 0) {
						_settings = settings = CreateDefaultSettings(settings);
					}
					settings.GetActiveEnvironment().Merge(environment);
				} else if (!settings.Environments.TryAdd(name, environment)) {
					settings.Environments[name].Merge(environment);
				} else if (string.IsNullOrWhiteSpace(settings.ActiveEnvironmentKey)) {
					settings.ActiveEnvironmentKey = name;
				}
			});
		}

		public void SetActiveEnvironment(string activeEnvironment) {
			UpdateSettings(settings => settings.ActiveEnvironmentKey = activeEnvironment);
		}

		public void RemoveEnvironment(string environment) {
			UpdateSettings(settings => {
				string actualKey = settings.Environments.Keys.FirstOrDefault(key =>
					string.Equals(key, environment, StringComparison.OrdinalIgnoreCase));
				if (actualKey == null) {
					throw new KeyNotFoundException($"Application \"{environment}\" not found");
				}
				if (settings.Environments.Remove(actualKey)
					&& string.Equals(settings.ActiveEnvironmentKey, actualKey, StringComparison.OrdinalIgnoreCase)) {
					settings.ActiveEnvironmentKey = settings.Environments.Keys.FirstOrDefault();
				}
			});
		}

		public bool RemoveEnvironmentIfPathMatches(string environment, string expectedEnvironmentPath) {
			bool removed = false;
			UpdateSettingsIfChanged(settings => {
				string actualKey = settings.Environments.Keys.FirstOrDefault(key =>
					string.Equals(key, environment, StringComparison.OrdinalIgnoreCase));
				if (actualKey is null
					|| !EnvironmentPathsMatch(settings.Environments[actualKey].EnvironmentPath,
						expectedEnvironmentPath)) {
					return false;
				}
				removed = settings.Environments.Remove(actualKey);
				if (removed && string.Equals(settings.ActiveEnvironmentKey, actualKey,
					StringComparison.OrdinalIgnoreCase)) {
					settings.ActiveEnvironmentKey = settings.Environments.Keys.FirstOrDefault();
				}
				return removed;
			});
			return removed;
		}

		public bool EnvironmentPathMatches(string environment, string expectedEnvironmentPath) {
			bool matches = false;
			UpdateSettingsIfChanged(settings => {
				string actualKey = settings.Environments.Keys.FirstOrDefault(key =>
					string.Equals(key, environment, StringComparison.OrdinalIgnoreCase));
				matches = actualKey is not null
					&& EnvironmentPathsMatch(settings.Environments[actualKey].EnvironmentPath,
						expectedEnvironmentPath);
				return false;
			});
			return matches;
		}

		/// <inheritdoc />
		public bool UpdateIdentityAttachment(string environment, string expectedEnvironmentPath,
			IdentityServiceAttachment expected, IdentityServiceAttachment replacement,
			bool clearMatchingCredentials = false) {
			bool updated = false;
			UpdateSettingsIfChanged(settings => {
				updated = false;
				string key = settings.Environments.Keys.FirstOrDefault(item =>
					string.Equals(item, environment, StringComparison.OrdinalIgnoreCase));
				if (key is null) {
					return false;
				}
				EnvironmentSettings target = settings.Environments[key];
				if (!EnvironmentPathsMatch(target.EnvironmentPath, expectedEnvironmentPath)
					|| target.IdentityService != expected) {
					return false;
				}
				if (clearMatchingCredentials && System.Uri.TryCreate(target.AuthAppUri, UriKind.Absolute, out Uri token)
					&& System.Uri.TryCreate(expected.Uri?.TrimEnd('/') + "/connect/token", UriKind.Absolute, out Uri owned)
					&& token.Equals(owned)) {
					target.AuthAppUri = string.Empty;
					target.ClientId = string.Empty;
					target.ClientSecret = string.Empty;
				}
				target.IdentityService = replacement;
				updated = true;
				return true;
			});
			return updated;
		}

		public EnvironmentSettings FindCurrentEnvironment(string environment) {
			EnvironmentSettings result = null;
			UpdateSettingsIfChanged(settings => {
				string actualKey = settings.Environments.Keys.FirstOrDefault(key =>
					string.Equals(key, environment, StringComparison.OrdinalIgnoreCase));
				result = actualKey is null ? null : settings.Environments[actualKey];
				return false;
			});
			return result;
		}

		private static bool TryNormalizeAbsolutePath(string path, out string normalizedPath) {
			normalizedPath = null;
			try {
				if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) {
					return false;
				}
				normalizedPath = DirectoryPathIdentity.Normalize(path);
				return true;
			}
			catch (Exception exception) when (exception is ArgumentException or NotSupportedException
				or PathTooLongException or InvalidOperationException) {
				return false;
			}
		}

		private static bool EnvironmentPathsMatch(string firstPath, string secondPath) {
			StringComparison comparison = OperatingSystem.IsWindows()
				? StringComparison.OrdinalIgnoreCase
				: StringComparison.Ordinal;
			if (TryNormalizeLexicalAbsolutePath(firstPath, out string firstLexical)
				&& TryNormalizeLexicalAbsolutePath(secondPath, out string secondLexical)
				&& string.Equals(firstLexical, secondLexical, comparison)) {
				return true;
			}
			return TryNormalizeAbsolutePath(firstPath, out string firstPhysical)
				&& TryNormalizeAbsolutePath(secondPath, out string secondPhysical)
				&& string.Equals(firstPhysical, secondPhysical, comparison);
		}

		private static bool TryNormalizeLexicalAbsolutePath(string path, out string normalizedPath) {
			normalizedPath = null;
			try {
				if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) {
					return false;
				}
				normalizedPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar,
					Path.AltDirectorySeparatorChar);
				return true;
			}
			catch (Exception exception) when (exception is ArgumentException or NotSupportedException
				or PathTooLongException) {
				return false;
			}
		}

		public static void OpenSettingsFile() {
			FileManager.OpenFile(AppSettingsFile);
		}

		public void OpenFile() {
			OpenSettingsFile();
		}

		public Dictionary<string, EnvironmentSettings> GetAllEnvironments() {
			EnsureSettingsCollections();
			return _settings?.Environments == null
				? new Dictionary<string, EnvironmentSettings>()
				: new Dictionary<string, EnvironmentSettings>(_settings.Environments);
		}

		void ISettingsRepository.RemoveAllEnvironment() {
			UpdateSettings(settings => {
				settings.Environments.Clear();
				settings.ActiveEnvironmentKey = null;
			});
		}

		public string GetIISClioRootPath() {
			return _settings.IISClioRootPath;
		}
		public string GetCreatioProductsFolder() {
			return _settings.CreatioProductFolder;
		}

		public string GetRemoteArtefactServerPath() {
			return _settings.RemoteArtefactServerPath;
		}

		public string GetWorkspacesRoot() {
			return _settings.WorkspacesRoot;
		}

		public string GetKnowledgeRootPath() {
			EnsureSettingsCollections();
			if (!string.IsNullOrWhiteSpace(_settings.Knowledge.RootPath)) {
				return _settings.Knowledge.RootPath;
			}
			if (string.IsNullOrWhiteSpace(_settings.LegacyKnowledgeRootPath)) {
				return null;
			}
			string migrated = NormalizeKnowledgeRootPath(_settings.LegacyKnowledgeRootPath, "knowledge-root-path");
			UpdateSettings(settings => {
				settings.Knowledge ??= new KnowledgeConfiguration();
				if (string.IsNullOrWhiteSpace(settings.Knowledge.RootPath)) {
					settings.Knowledge.RootPath = migrated;
				}
				settings.LegacyKnowledgeRootPath = null;
			});
			return _settings.Knowledge.RootPath;
		}

		public void SetKnowledgeRootPath(string path) {
			string normalized = NormalizeKnowledgeRootPath(path, nameof(path));
			UpdateSettings(settings => {
				settings.Knowledge ??= new KnowledgeConfiguration();
				settings.Knowledge.RootPath = normalized;
				settings.LegacyKnowledgeRootPath = null;
			});
		}

		public string GetOrCreateKnowledgeRootPath(string defaultPath) {
			string normalizedDefault = NormalizeKnowledgeRootPath(defaultPath, nameof(defaultPath));
			string resolved = null;
			UpdateSettings(settings => {
				settings.Knowledge ??= new KnowledgeConfiguration();
				// Precedence: the current root wins, then the legacy root being migrated, then the caller default.
				string candidate = settings.Knowledge.RootPath;
				if (string.IsNullOrWhiteSpace(candidate)) {
					candidate = settings.LegacyKnowledgeRootPath;
				}
				if (string.IsNullOrWhiteSpace(candidate)) {
					candidate = normalizedDefault;
				}
				resolved = NormalizeKnowledgeRootPath(candidate, "knowledge.root-path");
				settings.Knowledge.RootPath = resolved;
				settings.LegacyKnowledgeRootPath = null;
			});
			return resolved;
		}

		/// <inheritdoc />
		public Clio.Common.BrowserSession.PageSmokeBrowserSettings GetPageSmokeBrowser() {
			Clio.Common.BrowserSession.PageSmokeBrowserSettings stored = _settings.PageSmokeBrowser;
			return stored is null ? null : new Clio.Common.BrowserSession.PageSmokeBrowserSettings {
				Choice = stored.Choice,
				Path = stored.Path,
				DecidedAt = stored.DecidedAt
			};
		}

		/// <inheritdoc />
		public void SetPageSmokeBrowser(Clio.Common.BrowserSession.PageSmokeBrowserSettings value) =>
			UpdateSettings(settings => settings.PageSmokeBrowser = value);

		/// <inheritdoc />
		public KnowledgeConfiguration GetKnowledgeConfiguration() {
			GetKnowledgeRootPath();
			EnsureSettingsCollections();
			return KnowledgeSourceConfigurationValidator.ValidateAndClone(_settings.Knowledge);
		}

		/// <inheritdoc />
		public void SetKnowledgeConfiguration(KnowledgeConfiguration configuration) {
			KnowledgeConfiguration validated = KnowledgeSourceConfigurationValidator.ValidateAndClone(configuration);
			UpdateSettings(settings => {
				settings.Knowledge = KnowledgeSourceConfigurationValidator.ValidateAndClone(validated);
				settings.LegacyKnowledgeRootPath = null;
			});
		}

		/// <inheritdoc />
		public void UpsertKnowledgeSource(string alias, KnowledgeSourceConfiguration source) {
			KnowledgeSourceConfigurationValidator.ValidateAlias(alias);
			KnowledgeSourceConfiguration validated = KnowledgeSourceConfigurationValidator.ValidateAndClone(source);
			UpdateSettings(settings => {
				settings.Knowledge ??= new KnowledgeConfiguration();
				settings.Knowledge.Sources ??= new Dictionary<string, KnowledgeSourceConfiguration>(
					StringComparer.OrdinalIgnoreCase);
				Dictionary<string, KnowledgeSourceConfiguration> sources = new(
					settings.Knowledge.Sources,
					StringComparer.OrdinalIgnoreCase);
				sources[alias] = validated;
				KnowledgeConfiguration candidate = new() {
					RootPath = settings.Knowledge.RootPath,
					Sources = sources,
					TopicPins = settings.Knowledge.TopicPins ?? new Dictionary<string, string>(StringComparer.Ordinal)
				};
				settings.Knowledge = KnowledgeSourceConfigurationValidator.ValidateAndClone(candidate);
				settings.LegacyKnowledgeRootPath = null;
			});
		}

		/// <inheritdoc />
		public bool TryAddKnowledgeSource(string alias, KnowledgeSourceConfiguration source) {
			KnowledgeSourceConfigurationValidator.ValidateAlias(alias);
			KnowledgeSourceConfiguration validated = KnowledgeSourceConfigurationValidator.ValidateAndClone(source);
			bool added = false;
			UpdateSettings(settings => {
				settings.Knowledge ??= new KnowledgeConfiguration();
				settings.Knowledge.Sources ??= new Dictionary<string, KnowledgeSourceConfiguration>(
					StringComparer.OrdinalIgnoreCase);
				if (settings.Knowledge.Sources.ContainsKey(alias)
						|| settings.Knowledge.Sources.Values.Any(candidate => string.Equals(
							candidate.LibraryId,
							validated.LibraryId,
							StringComparison.OrdinalIgnoreCase))) {
					return;
				}
				settings.Knowledge.Sources[alias] = validated;
				settings.Knowledge = KnowledgeSourceConfigurationValidator.ValidateAndClone(settings.Knowledge);
				settings.LegacyKnowledgeRootPath = null;
				added = true;
			});
			return added;
		}

		/// <inheritdoc />
		public KnowledgeSourceConfiguration EnsureKnowledgeSource(
			string alias,
			KnowledgeSourceConfiguration source) {
			KnowledgeSourceConfigurationValidator.ValidateAlias(alias);
			KnowledgeSourceConfiguration canonical =
				KnowledgeSourceConfigurationValidator.ValidateAndClone(source);
			KnowledgeSourceConfiguration persisted = null;
			UpdateSettingsIfChanged(settings => {
				settings.Knowledge ??= new KnowledgeConfiguration();
				settings.Knowledge.Sources ??= new Dictionary<string, KnowledgeSourceConfiguration>(
					StringComparer.OrdinalIgnoreCase);
				settings.Knowledge.Sources.TryGetValue(alias, out KnowledgeSourceConfiguration existingSource);
				KeyValuePair<string, KnowledgeSourceConfiguration>? existingLibrary = settings.Knowledge.Sources
					.Where(pair => string.Equals(
						pair.Value.LibraryId,
						canonical.LibraryId,
						StringComparison.OrdinalIgnoreCase))
					.Select(pair => (KeyValuePair<string, KnowledgeSourceConfiguration>?)pair)
					.FirstOrDefault();
				existingSource ??= existingLibrary?.Value;
				bool enabled = existingSource?.Enabled ?? canonical.Enabled;
				KnowledgeSourceConfiguration ensured =
					KnowledgeSourceConfigurationValidator.ValidateAndClone(canonical);
				ensured.Enabled = enabled;
				settings.Knowledge.Sources.TryGetValue(alias, out KnowledgeSourceConfiguration current);
				bool alreadyCanonical = current is not null
					&& settings.Knowledge.Sources.Count(pair =>
					string.Equals(pair.Key, alias, StringComparison.OrdinalIgnoreCase)
					|| string.Equals(pair.Value.LibraryId, canonical.LibraryId, StringComparison.OrdinalIgnoreCase)) == 1
					&& KnowledgeSourcesEqual(current, ensured);
				if (alreadyCanonical) {
					persisted = KnowledgeSourceConfigurationValidator.ValidateAndClone(current);
					return false;
				}
				string[] conflicts = settings.Knowledge.Sources
					.Where(pair => string.Equals(pair.Key, alias, StringComparison.OrdinalIgnoreCase)
						|| string.Equals(pair.Value.LibraryId, canonical.LibraryId, StringComparison.OrdinalIgnoreCase))
					.Select(pair => pair.Key)
					.ToArray();
				foreach (string conflict in conflicts) {
					settings.Knowledge.Sources.Remove(conflict);
				}
				settings.Knowledge.Sources[alias] = ensured;
				settings.Knowledge = KnowledgeSourceConfigurationValidator.ValidateAndClone(settings.Knowledge);
				settings.LegacyKnowledgeRootPath = null;
				persisted = KnowledgeSourceConfigurationValidator.ValidateAndClone(
					settings.Knowledge.Sources[alias]);
				return true;
			});
			return persisted;
		}

		/// <inheritdoc />
		public bool RemoveKnowledgeSource(string alias) {
			KnowledgeSourceConfigurationValidator.ValidateAlias(alias);
			bool removed = false;
			UpdateSettings(settings => {
				settings.Knowledge ??= new KnowledgeConfiguration();
				settings.Knowledge.Sources ??= new Dictionary<string, KnowledgeSourceConfiguration>(
					StringComparer.OrdinalIgnoreCase);
				removed = settings.Knowledge.Sources.Remove(alias);
				settings.LegacyKnowledgeRootPath = null;
			});
			return removed;
		}

		/// <inheritdoc />
		public bool TryRemoveKnowledgeSource(string alias, KnowledgeSourceConfiguration expected) {
			KnowledgeSourceConfigurationValidator.ValidateAlias(alias);
			KnowledgeSourceConfiguration snapshot = KnowledgeSourceConfigurationValidator.ValidateAndClone(expected);
			bool removed = false;
			UpdateSettings(settings => {
				settings.Knowledge ??= new KnowledgeConfiguration();
				settings.Knowledge.Sources ??= new Dictionary<string, KnowledgeSourceConfiguration>(
					StringComparer.OrdinalIgnoreCase);
				if (settings.Knowledge.Sources.TryGetValue(alias, out KnowledgeSourceConfiguration current)
						&& KnowledgeSourcesEqual(current, snapshot)) {
					removed = settings.Knowledge.Sources.Remove(alias);
				}
				settings.LegacyKnowledgeRootPath = null;
			});
			return removed;
		}

		/// <inheritdoc />
		public bool TrySetKnowledgeSourceBranch(
			string alias,
			KnowledgeSourceConfiguration expected,
			string branch) {
			KnowledgeSourceConfigurationValidator.ValidateAlias(alias);
			KnowledgeSourceConfiguration snapshot = KnowledgeSourceConfigurationValidator.ValidateAndClone(expected);
			if (string.IsNullOrWhiteSpace(branch)) {
				throw new ArgumentException("Knowledge Git branch cannot be empty.", nameof(branch));
			}
			bool updated = false;
			UpdateSettings(settings => {
				settings.Knowledge ??= new KnowledgeConfiguration();
				settings.Knowledge.Sources ??= new Dictionary<string, KnowledgeSourceConfiguration>(
					StringComparer.OrdinalIgnoreCase);
				if (settings.Knowledge.Sources.TryGetValue(alias, out KnowledgeSourceConfiguration current)
						&& KnowledgeSourcesEqual(current, snapshot)) {
					current.Branch = branch.Trim();
					updated = true;
				}
				settings.LegacyKnowledgeRootPath = null;
			});
			return updated;
		}

		/// <inheritdoc />
		public void SetKnowledgeSourceEnabled(string alias, bool enabled) {
			KnowledgeSourceConfigurationValidator.ValidateAlias(alias);
			UpdateSettings(settings => {
				settings.Knowledge ??= new KnowledgeConfiguration();
				settings.Knowledge.Sources ??= new Dictionary<string, KnowledgeSourceConfiguration>(
					StringComparer.OrdinalIgnoreCase);
				if (!settings.Knowledge.Sources.TryGetValue(alias, out KnowledgeSourceConfiguration source)) {
					throw new KeyNotFoundException($"Knowledge source '{alias}' is not configured.");
				}
				source.Enabled = enabled;
				settings.LegacyKnowledgeRootPath = null;
			});
		}

		private static bool KnowledgeSourcesEqual(
			KnowledgeSourceConfiguration left,
			KnowledgeSourceConfiguration right) =>
			string.Equals(left.LibraryId, right.LibraryId, StringComparison.Ordinal)
			&& left.Type == right.Type
			&& string.Equals(left.Location, right.Location, StringComparison.Ordinal)
			&& string.Equals(left.TrustedKeyId, right.TrustedKeyId, StringComparison.Ordinal)
			&& string.Equals(left.TrustedPublicKeyPath, right.TrustedPublicKeyPath, StringComparison.Ordinal)
			&& string.Equals(left.PackageId, right.PackageId, StringComparison.Ordinal)
			&& string.Equals(left.Branch, right.Branch, StringComparison.Ordinal)
			&& string.Equals(left.Tag, right.Tag, StringComparison.Ordinal)
			&& string.Equals(left.Commit, right.Commit, StringComparison.Ordinal)
			&& left.Enabled == right.Enabled
			&& left.Priority == right.Priority
			&& left.Participation == right.Participation;

		private static string NormalizeKnowledgeRootPath(string path, string parameterName) {
			if (string.IsNullOrWhiteSpace(path)) {
				throw new ArgumentException("Knowledge root path cannot be empty.", parameterName);
			}
			if (!Path.IsPathFullyQualified(path)) {
				throw new ArgumentException("Knowledge root path must be absolute.", parameterName);
			}
			return Path.GetFullPath(path);
		}

		/// <summary>
		/// Gets the configured container image CLI used by build-docker-image.
		/// </summary>
		/// <returns>The configured container image CLI name.</returns>
		public string GetContainerImageCli() {
			return _settings.ContainerImageCli;
		}

		/// <summary>
		/// Gets the product telemetry upload configuration.
		/// </summary>
		/// <returns>The configured telemetry settings; never <c>null</c>.</returns>
		public TelemetrySettings GetTelemetrySettings() {
			return _settings.Telemetry ?? new TelemetrySettings();
		}

		public LocalDbServerConfiguration GetLocalDbServer(string name) {
			if (_settings.LocalDbServers == null || !_settings.LocalDbServers.ContainsKey(name)) {
				return null;
			}
			LocalDbServerConfiguration config = _settings.LocalDbServers[name];
			return config.Enabled ? config : null;
		}

		public IEnumerable<string> GetLocalDbServerNames() {
			return _settings.LocalDbServers?
				.Where(kv => kv.Value != null && kv.Value.Enabled)
				.Select(kv => kv.Key)
				?? Enumerable.Empty<string>();
		}

		public LocalRedisServerConfiguration GetLocalRedisServer(string name) {
			if (string.IsNullOrWhiteSpace(name)) {
				return null;
			}
			if (_settings.LocalRedisServers == null || !_settings.LocalRedisServers.ContainsKey(name)) {
				return null;
			}
			LocalRedisServerConfiguration config = _settings.LocalRedisServers[name];
			return config is { Enabled: true } ? config : null;
		}

		public IEnumerable<string> GetLocalRedisServerNames() {
			return _settings.LocalRedisServers?
				.Where(kv => kv.Value != null && kv.Value.Enabled)
				.Select(kv => kv.Key)
				?? Enumerable.Empty<string>();
		}

		public string GetDefaultLocalRedisServerName() {
			return _settings.DefaultRedisServerName;
		}

		public bool HasLocalRedisServersConfiguration() {
			return _settings.LocalRedisServers is { Count: > 0 };
		}

		public DeployCreatioDefaults GetDeployCreatioDefaults() {
			return _settings.DeployCreatioDefaults ?? new DeployCreatioDefaults();
		}

		public void SetDeployCreatioDefaults(DeployCreatioDefaults defaults) {
			UpdateSettings(settings =>
				settings.DeployCreatioDefaults = defaults is null || defaults.IsEmpty ? null : defaults);
		}

		public KnowledgeFeedbackSettings GetKnowledgeFeedbackSettings() {
			return CloneKnowledgeFeedbackSettings(_settings.KnowledgeFeedback ?? new KnowledgeFeedbackSettings());
		}

		public void SetKnowledgeFeedbackSettings(KnowledgeFeedbackSettings settings) {
			ArgumentNullException.ThrowIfNull(settings);
			KnowledgeFeedbackSettings snapshot = CloneKnowledgeFeedbackSettings(settings);
			UpdateSettings(current => current.KnowledgeFeedback = CloneKnowledgeFeedbackSettings(snapshot));
		}

		public KnowledgeFeedbackSettings UpdateKnowledgeFeedbackSettings(
			Func<KnowledgeFeedbackSettings, KnowledgeFeedbackSettings> mutation) {
			ArgumentNullException.ThrowIfNull(mutation);
			KnowledgeFeedbackSettings persisted = null;
			UpdateSettings(current => {
				KnowledgeFeedbackSettings latest = CloneKnowledgeFeedbackSettings(
					current.KnowledgeFeedback ?? new KnowledgeFeedbackSettings());
				persisted = CloneKnowledgeFeedbackSettings(
					mutation(latest) ?? throw new InvalidOperationException(
						"Knowledge-feedback mutation returned no settings."));
				current.KnowledgeFeedback = CloneKnowledgeFeedbackSettings(persisted);
			});
			return CloneKnowledgeFeedbackSettings(persisted);
		}

		private static KnowledgeFeedbackSettings CloneKnowledgeFeedbackSettings(KnowledgeFeedbackSettings settings) =>
			new() {
				Mode = settings.Mode,
				Destination = settings.Destination,
				ReportingScope = settings.ReportingScope,
				StandingApproval = settings.StandingApproval is null
					? null
					: new KnowledgeFeedbackStandingApproval {
						PolicyHash = settings.StandingApproval.PolicyHash
					}
			};

		public string GetPinnedIisCertificateThumbprint() => _settings.IisCertificateThumbprint;

		public void SetPinnedIisCertificateThumbprint(string thumbprint) {
			string normalized = string.IsNullOrWhiteSpace(thumbprint)
				? null
				: WindowsIisCertificateProvider.NormalizeThumbprint(thumbprint);
			if (normalized is not null && normalized.Length != 40) {
				throw new ArgumentException("An IIS certificate thumbprint must contain exactly 40 hexadecimal characters.", nameof(thumbprint));
			}
			UpdateSettings(settings => settings.IisCertificateThumbprint = normalized);
		}

		public DbHubSettings GetDbHubSettings() {
			return (_settings.DbHub ?? new DbHubSettings()).Clone();
		}

		public void SetDbHubSettings(DbHubSettings settings) {
			ArgumentNullException.ThrowIfNull(settings);
			UpdateSettings(current => current.DbHub = settings.Clone());
		}

	}


	public class DbServer
	{
		[JsonPropertyName("uri")]
		public Uri Uri { get; set; }

		[JsonPropertyName("workingFolder")]
		public string WorkingFolder { get; set; }
		public string Password { get; internal set; }
		public string Login { get; internal set; }

		public Credentials GetCredentials() =>
			Uri.UserInfo.Split(':') switch {
				var credentials when credentials.Length == 2 => new Credentials(credentials[0], credentials[1]),
				var _ => new Credentials(Login, Password)
			};
	}

	public record Credentials(string Username, string Password);


}
