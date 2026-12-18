using System;
using System.Security.Cryptography;
using System.Text;

namespace Clio.Command;

/// <summary>
/// Derives the UId of the replacing schema that <c>update-page</c> creates for a page in its design package.
/// </summary>
/// <remarks>
/// <para>
/// The UId is a function of the design package and the page name, not a random value. Creatio has no
/// create-if-absent for a replacing schema: two writers that both found no replacing schema in the design
/// package used to create one each, with two random UIds, and the package then held two schemas of one page
/// (issue #2038). With one UId per (package, page) the platform itself converges them:
/// <c>SaveSchemaCommand</c> resolves the design item by UId (<c>FindDesignItem(uid) ?? CreateDesignItem</c>), so
/// a save that arrives after the first one committed updates that schema, and <c>SysSchema</c> carries the unique
/// index <c>IUSysSchemaUIdSysPackageId</c>, so a save that races the first one's insert fails instead of adding
/// a second row.
/// </para>
/// <para>
/// The value is a name-based UUID in the RFC 9562 version 8 layout over SHA-256 (version 5 would need SHA-1).
/// The package UId is normalised to its canonical Guid form when it parses as one, and both parts are compared
/// case-insensitively, the way Creatio compares UIds and schema names.
/// </para>
/// </remarks>
internal static class ReplacingSchemaUId {

	// Separates these UIds from any other name-based UId clio might derive from the same strings.
	private const string Namespace = "clio:page-replacing-schema:v1";

	/// <summary>
	/// Returns the UId the replacing schema of <paramref name="schemaName"/> gets in
	/// <paramref name="designPackageUId"/>.
	/// </summary>
	/// <param name="designPackageUId">The UId of the package the replacing schema is created in.</param>
	/// <param name="schemaName">The page schema name the replacing schema carries.</param>
	/// <returns>The UId in the <c>D</c> format, lower case.</returns>
	/// <exception cref="ArgumentException">Either argument is null or white space.</exception>
	internal static string For(string designPackageUId, string schemaName) {
		ArgumentException.ThrowIfNullOrWhiteSpace(designPackageUId);
		ArgumentException.ThrowIfNullOrWhiteSpace(schemaName);
		string package = Guid.TryParse(designPackageUId, out Guid packageGuid)
			? packageGuid.ToString("D")
			: designPackageUId.Trim().ToLowerInvariant();
		string name = schemaName.Trim().ToLowerInvariant();
		byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{Namespace}\n{package}\n{name}"));
		Span<byte> bytes = hash.AsSpan(0, 16);
		// RFC 9562: version 8 in the high nibble of octet 6, variant 10xx in octet 8 (big-endian layout).
		bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);
		bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
		return new Guid(bytes, bigEndian: true).ToString("D");
	}
}
