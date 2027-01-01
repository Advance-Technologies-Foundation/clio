using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Clio.Command;

/// <summary>
/// Tells whose page a <c>.clio-pages</c> baseline is when the credentials came with the request (<c>mcp-http</c>
/// credential passthrough). Such a request names neither a registered environment nor a URI, and those are what a
/// baseline is otherwise matched by.
/// </summary>
public interface IPageBaselineRequestIdentity {

	/// <summary>
	/// The site and the person of the current request as one opaque mark that is stored with the baseline, or
	/// <see langword="null"/> when the request brought no credentials of its own. The same person on the same site has
	/// the same mark in every request. It shows neither the address, the login nor a credential.
	/// </summary>
	string Current { get; }
}

/// <inheritdoc />
/// <param name="credentials">The credentials of the current request.</param>
/// <param name="targetNormalizer">Writes the address of a site in one way.</param>
public sealed class PageBaselineRequestIdentity(
	ICredentialContextAccessor credentials, ISessionTargetNormalizer targetNormalizer) : IPageBaselineRequestIdentity {

	// The workspace a .NET Framework site serves its API from; callers write the site's address with and without it.
	private const string WorkspacePath = "/0";

	/// <inheritdoc />
	public string Current => credentials.Current is { } request ? Mark([GetSite(request.Url), .. GetPerson(request.Auth)]) : null;

	private static string Mark(string[] parts) =>
		Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(parts))));

	private string GetSite(string url) {
		try {
			string site = targetNormalizer.Normalize(url);
			return site.EndsWith(WorkspacePath, StringComparison.Ordinal) ? site[..^WorkspacePath.Length] : site;
		}
		catch (EnvironmentResolutionException) {
			// An address with no normal form stays a site of its own: at worst a check does not run, and says so.
			return url;
		}
	}

	// Never the password: a guess at it could be checked against the mark in the file.
	private static string[] GetPerson(CredentialMaterial auth) => auth.Kind switch {
		CredentialKind.LoginPassword => ["login", auth.Login],
		CredentialKind.AccessToken => GetTokenOwner(auth.AccessToken),
		_ => [auth.Kind.ToString(), auth.Cookie]
	};

	// A host renews its token while a person works on a page, so the token itself would end the check in the middle of
	// a chat. Its signature is the site's business: a forged token gets no page there, so it gets no baseline either.
	private static string[] GetTokenOwner(string token) {
		JsonWebToken claims;
		try {
			claims = new JsonWebToken(token);
		}
		catch (ArgumentException) {
			return ["token", token];
		}
		if (!string.IsNullOrWhiteSpace(claims.Subject)) {
			return ["subject", claims.Issuer, claims.Subject];
		}
		return claims.TryGetPayloadValue("client_id", out string client) && !string.IsNullOrWhiteSpace(client)
			? ["client", claims.Issuer, client]
			: ["token", token];
	}
}
