using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Clio.Common;

/// <summary>
/// The <c>plan-checksum</c> a destructive system setting tool returns with its preview and requires on the confirmed
/// call, so the confirmed call acts only on the facts the user saw.
/// </summary>
/// <remarks>
/// The environment URL is part of the hash because a setting installed from a package keeps the package's Id on
/// every environment that installs it: without the URL, a preview shown for one environment could authorize the same
/// call on another.
/// </remarks>
internal static class SysSettingPlanChecksum {

	private const string Version = "v1";
	private const string Prefix = "sha256:";

	/// <summary>Computes the checksum of a plan.</summary>
	/// <param name="environmentUrl">The environment's registered URL; case and a trailing slash are ignored.</param>
	/// <param name="parts">The plan's facts, in a fixed order the caller owns.</param>
	/// <returns><c>sha256:</c> followed by 64 lowercase hex digits.</returns>
	internal static string Compute(string environmentUrl, params string[] parts) {
		string normalizedUrl = (environmentUrl ?? string.Empty).Trim().TrimEnd('/').ToLowerInvariant();
		string input = string.Join("|", new[] { Version, normalizedUrl }.Concat(parts ?? []));
		byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
		return Prefix + Convert.ToHexString(hash).ToLowerInvariant();
	}
}
