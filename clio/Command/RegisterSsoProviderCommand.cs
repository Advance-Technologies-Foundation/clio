using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Clio.Common;
using CommandLine;

namespace Clio.Command;

#region Class: RegisterSsoProviderOptions

/// <summary>
///     Options for the <c>register-sso-provider</c> command.
/// </summary>
[Verb("register-sso-provider", Aliases = ["sso-register-provider"],
	HelpText = "Register a new OIDC SSO provider in Creatio")]
public class RegisterSsoProviderOptions : IdentityCommandOptions
{

	[Option("code", Required = true,
		HelpText = "Unique provider code used as the lookup key (must match ^[A-Za-z0-9._-]{1,64}$)")]
	public string Code { get; set; }

	[Option("name", Required = true, HelpText = "Display name for the SSO provider")]
	public string Name { get; set; }

	[Option("issuer-url", Required = true, HelpText = "OIDC issuer / authority URL (must be https://)")]
	public string Url { get; set; }

	[Option("oidc-client-id", Required = true, HelpText = "OAuth client ID registered with the provider")]
	public string OidcClientId { get; set; }

	[Option("oidc-client-secret", Required = false,
		HelpText = "OAuth client secret. Prefer --oidc-client-secret-file or the CLIO_OIDC_CLIENT_SECRET env var to avoid shell-history exposure")]
	public string OidcClientSecret { get; set; }

	[Option("oidc-client-secret-file", Required = false,
		HelpText = "Path to a file containing the OIDC client secret. Mutually exclusive with --oidc-client-secret")]
	public string OidcClientSecretFile { get; set; }

	[Option("discovery-url", Required = false,
		HelpText = "OIDC discovery endpoint (defaults to <url>/.well-known/openid-configuration; must be https://)")]
	public string DiscoveryUrl { get; set; }

	[Option("logout-url", Required = false, HelpText = "End-session endpoint URL for single logout (must be https://)")]
	public string LogoutUrl { get; set; }

	/// <summary>
	///     Turns on Just-In-Time provisioning of employees for the provider. Sent to the server only
	///     when set; never sent as <c>false</c>, so the server default applies when omitted.
	/// </summary>
	[Option("use-jit", Required = false, Default = false,
		HelpText = "Turn on Just-In-Time provisioning of employees (company users) for this provider: "
			+ "a user who signs in through it is created or updated in Creatio without administrator approval. "
			+ "When omitted the flag is not sent and the server default applies")]
	public bool UseJit { get; set; }

	/// <summary>
	///     Turns on Just-In-Time provisioning of external (portal) users for the provider. Sent to the
	///     server only when set; never sent as <c>false</c>, so the server default applies when omitted.
	/// </summary>
	[Option("ssp-use-jit", Required = false, Default = false,
		HelpText = "Turn on Just-In-Time provisioning of external (portal) users for this provider: "
			+ "a portal user who signs in through it is created or updated in Creatio without administrator approval. "
			+ "When omitted the flag is not sent and the server default applies")]
	public bool SspUseJit { get; set; }

	/// <summary>
	///     Command-line tokens that belong to no option. The command has no positional arguments, so
	///     any token here is a mistake, most often a value written after a switch such as
	///     <c>--use-jit false</c>.
	/// </summary>
	[Value(0, Hidden = true, Required = false)]
	public IEnumerable<string> UnexpectedArguments { get; set; }

}

#endregion

#region Class: RegisterSsoProviderCommand

/// <summary>
///     Registers a new OIDC SSO provider in Creatio by posting to the <c>api/SsoProvider/Register</c>
///     controller. The operation is create-only: a provider whose <c>--code</c> already exists is
///     rejected by the server (surfaced as a non-zero exit with the server error message).
/// </summary>
public class RegisterSsoProviderCommand : RemoteCommand<RegisterSsoProviderOptions>
{

	private const string OidcClientSecretEnvVar = "CLIO_OIDC_CLIENT_SECRET";

	/// <summary>
	///     Initializes a new instance of the <see cref="RegisterSsoProviderCommand" /> class.
	/// </summary>
	public RegisterSsoProviderCommand(IApplicationClient applicationClient, EnvironmentSettings settings)
		: base(applicationClient, settings) { }

	/// <summary>
	///     Relative service path. <see cref="RemoteCommand{T}.ServiceUri" /> prepends
	///     <see cref="RemoteCommand{T}.RootPath" />, which follows the standard Creatio convention:
	///     the <c>0/</c> workspace prefix is added for .NET Framework hosts and omitted for .NET Core
	///     hosts. Set the environment's runtime flag (<c>--IsNetCore</c>) to match the target instance.
	/// </summary>
	protected override string ServicePath => "/api/SsoProvider/Register";

	/// <inheritdoc />
	protected override string GetRequestData(RegisterSsoProviderOptions options) {
		RejectUnexpectedArguments(options);
		if (!string.IsNullOrEmpty(options.OidcClientSecret) && !string.IsNullOrEmpty(options.OidcClientSecretFile)) {
			throw new InvalidOperationException(
				"--oidc-client-secret and --oidc-client-secret-file are mutually exclusive.");
		}
		string secret = ResolveClientSecret(options);
		// Server contract is camelCase; only non-empty optional fields are sent so the server
		// applies its own defaults (e.g. the standard discovery path) for omitted values.
		Dictionary<string, object> payload = new() {
			["code"] = options.Code,
			["name"] = options.Name,
			["url"] = options.Url,
			["clientId"] = options.OidcClientId
		};
		if (!string.IsNullOrEmpty(secret)) {
			payload["clientSecret"] = secret;
		}
		if (!string.IsNullOrEmpty(options.DiscoveryUrl)) {
			payload["discoveryUrl"] = options.DiscoveryUrl;
		}
		if (!string.IsNullOrEmpty(options.LogoutUrl)) {
			payload["logoutUrl"] = options.LogoutUrl;
		}
		// The JIT flags are sent only when switched on and never as false: an explicit false would
		// override the default the server picks for the provider (for example for identity-v3), and
		// leaving the fields out keeps a server that does not know them working.
		if (options.UseJit) {
			payload["useJit"] = true;
		}
		if (options.SspUseJit) {
			payload["sspUseJit"] = true;
		}
		return JsonSerializer.Serialize(payload);
	}

	private static readonly HashSet<string> SwitchValueLiterals =
		new(StringComparer.OrdinalIgnoreCase) { "true", "false", "0", "1", "yes", "no", "on", "off" };

	// Without the catch-all the parser would drop a token after a switch, so "--use-jit false" would
	// switch JIT on while the operator asked for off. Refusing the run is the only reading that cannot
	// open provisioning by mistake.
	private static void RejectUnexpectedArguments(RegisterSsoProviderOptions options) {
		string[] unexpected = options.UnexpectedArguments?.ToArray() ?? [];
		if (unexpected.Length == 0) {
			return;
		}
		// Only on/off literals are echoed: any other stray token may be a piece of an unquoted secret,
		// and the error goes to logs.
		string[] shown = unexpected.Where(SwitchValueLiterals.Contains).Select(argument => $"'{argument}'").ToArray();
		int hidden = unexpected.Length - shown.Length;
		List<string> parts = [..shown];
		if (hidden > 0) {
			parts.Add($"{hidden} not shown");
		}
		throw new InvalidOperationException(
			$"Unexpected argument(s) that belong to no option: {string.Join(", ", parts)}. "
			+ "register-sso-provider takes no positional arguments, and its switches (such as --use-jit "
			+ "and --ssp-use-jit) take no value: pass a switch to turn it on, omit it to keep the default. "
			+ "The provider was NOT registered.");
	}

	/// <summary>
	///     Resolves the OIDC client secret in priority order: <c>--oidc-client-secret-file</c> &gt;
	///     <c>--oidc-client-secret</c> &gt; <c>CLIO_OIDC_CLIENT_SECRET</c> environment variable.
	/// </summary>
	private string ResolveClientSecret(RegisterSsoProviderOptions options) {
		if (!string.IsNullOrEmpty(options.OidcClientSecretFile)) {
			if (!File.Exists(options.OidcClientSecretFile)) {
				throw new FileNotFoundException(
					$"--oidc-client-secret-file not found: {options.OidcClientSecretFile}");
			}
			string fileSecret = File.ReadAllText(options.OidcClientSecretFile).Trim();
			if (string.IsNullOrEmpty(fileSecret)) {
				throw new InvalidOperationException(
					$"--oidc-client-secret-file is empty: {options.OidcClientSecretFile}");
			}
			return fileSecret;
		}
		if (!string.IsNullOrEmpty(options.OidcClientSecret)) {
			return options.OidcClientSecret;
		}
		return Environment.GetEnvironmentVariable(OidcClientSecretEnvVar);
	}

	/// <inheritdoc />
	protected override void ProceedResponse(string response, RegisterSsoProviderOptions options) {
		if (string.IsNullOrWhiteSpace(response)) {
			CommandSuccess = false;
			Logger.WriteError("Empty response received from server.");
			Logger.WriteError($"Endpoint: {ServiceUri}");
			return;
		}
		if (IdentityOutput.TryParseError(response, out string error, out string description)) {
			CommandSuccess = false;
			if (options.Format == IdentityOutputFormat.Json) {
				Logger.WriteLine(IdentityOutput.Pretty(response));
			}
			else {
				Logger.WriteError($"{error}: {description}");
			}
			return;
		}
		if (IsJsonObject(response)) {
			ProceedObjectResponse(response, options);
			return;
		}
		// Not a JSON object. A bare JSON string (e.g. "SsoProvider with Code 'x' already exists.") is a
		// server-side error/validation message — surface it verbatim. Anything else (an HTML login /
		// redirect page, 404 text) means the request never reached the SsoProvider controller, most
		// often a wrong runtime route (--IsNetCore mismatch) or an unauthenticated session.
		CommandSuccess = false;
		if (TryGetJsonStringMessage(response, out string message)) {
			Logger.WriteError(message);
			return;
		}
		Logger.WriteError("Unexpected non-JSON response; the provider was NOT registered.");
		Logger.WriteError($"Endpoint: {ServiceUri}");
		Logger.WriteError(
			"Verify the environment is reachable, the credentials are valid, and the runtime flag "
			+ "(--IsNetCore) matches the target instance.");
		Logger.WriteError($"Response (first 500 chars): {Truncate(response, 500)}");
	}

	/// <summary>
	///     Handles a JSON object response. A successful registration returns the provider: an object
	///     with its id (id, code and name; the casing depends on the Creatio runtime). Any other
	///     object is a refusal. A .NET Framework site, for example, answers a failed validation with
	///     <c>{"Message":"OIDC discovery endpoint is not reachable."}</c>.
	/// </summary>
	private void ProceedObjectResponse(string response, RegisterSsoProviderOptions options) {
		bool registered = DescribesProvider(response);
		if (!registered) {
			CommandSuccess = false;
		}
		if (options.Format == IdentityOutputFormat.Json) {
			Logger.WriteLine(IdentityOutput.Pretty(response));
			return;
		}
		if (registered) {
			Logger.WriteInfo($"Registered SSO provider: {options.Code}");
			return;
		}
		if (TryGetObjectMessage(response, out string refusal)) {
			Logger.WriteError(refusal);
			return;
		}
		Logger.WriteError("The server response does not describe a provider; the provider was NOT registered.");
		Logger.WriteError($"Response (first 500 chars): {Truncate(response, 500)}");
	}

	private static bool IsJsonObject(string raw) {
		try {
			using JsonDocument document = JsonDocument.Parse(raw);
			return document.RootElement.ValueKind == JsonValueKind.Object;
		}
		catch (JsonException) {
			return false;
		}
	}

	/// <summary>
	///     Tells whether a JSON object is a registered provider: it has a non-empty <c>id</c>.
	///     The name is matched without regard to case, because the casing depends on the Creatio runtime.
	/// </summary>
	private static bool DescribesProvider(string rawObject) {
		using JsonDocument document = JsonDocument.Parse(rawObject);
		foreach (JsonProperty property in document.RootElement.EnumerateObject()) {
			if (!string.Equals(property.Name, "id", StringComparison.OrdinalIgnoreCase)) {
				continue;
			}
			if (property.Value.ValueKind == JsonValueKind.String) {
				return !string.IsNullOrWhiteSpace(property.Value.GetString());
			}
			return property.Value.ValueKind == JsonValueKind.Number;
		}
		return false;
	}

	/// <summary>
	///     Reads the first non-empty string <c>message</c> of a JSON object, whatever its casing.
	/// </summary>
	private static bool TryGetObjectMessage(string rawObject, out string message) {
		message = null;
		using JsonDocument document = JsonDocument.Parse(rawObject);
		foreach (JsonProperty property in document.RootElement.EnumerateObject()) {
			if (string.Equals(property.Name, "message", StringComparison.OrdinalIgnoreCase)
				&& property.Value.ValueKind == JsonValueKind.String
				&& !string.IsNullOrWhiteSpace(property.Value.GetString())) {
				message = property.Value.GetString();
				return true;
			}
		}
		return false;
	}

	private static bool TryGetJsonStringMessage(string raw, out string message) {
		message = null;
		try {
			using JsonDocument document = JsonDocument.Parse(raw);
			if (document.RootElement.ValueKind == JsonValueKind.String) {
				message = document.RootElement.GetString();
				return !string.IsNullOrWhiteSpace(message);
			}
		}
		catch (JsonException) {
			// Not JSON at all; fall through to the generic non-JSON handling.
		}
		return false;
	}

	private static string Truncate(string value, int max) =>
		value.Length <= max ? value : value.Substring(0, max) + "…";

}

#endregion
