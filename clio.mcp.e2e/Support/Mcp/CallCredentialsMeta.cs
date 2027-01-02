using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Clio.Mcp.E2E.Support.Mcp;

/// <summary>The <c>_meta</c> with which a call brings the site and the sign-in it works with.</summary>
internal static class CallCredentialsMeta {

	/// <summary>The name of the field.</summary>
	// Written out, not taken from clio: programs that start clio have this name in their code.
	internal const string Key = "com.creatio.clio/credentials";

	/// <summary>The <c>_meta</c> for a site on .NET (Core) and a user with a password.</summary>
	/// <param name="url">The address of the site.</param>
	/// <param name="user">The login.</param>
	/// <param name="password">The password.</param>
	/// <returns>The <c>_meta</c>.</returns>
	internal static JsonObject Of(string url, string user, string password) => new() {
		[Key] = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {
			url, login = user, password, isNetCore = true
		})))
	};
}
