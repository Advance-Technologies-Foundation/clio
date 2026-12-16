#nullable enable
namespace Clio.Command.Localization;

using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Clio.Common;
using Clio.Package;

/// <summary>The site's default culture, or why it could not be read.</summary>
/// <param name="Culture">The culture name, or <see langword="null"/> when it could not be read.</param>
/// <param name="FailureReason">Why it could not be read, or <see langword="null"/>.</param>
public sealed record PrimaryCultureResult(string? Culture, string? FailureReason);

/// <summary>
/// Reads the site's default culture the way the platform resolves it: the All-employees value of the
/// <c>PrimaryCulture</c> system setting, or <c>en-US</c> when the setting has no value. A user sees a localizable value
/// in their own culture, else in this one.
/// </summary>
public interface IPrimaryCultureReader {

	/// <summary>Reads the default culture.</summary>
	/// <returns>
	/// The culture name, or <see langword="null"/> with the reason when it could not be read (for example no read access
	/// to system settings, or a setting that points at a culture the user cannot read): a wrong culture is never assumed.
	/// </returns>
	PrimaryCultureResult Read();
}

/// <inheritdoc />
public sealed class PrimaryCultureReader(IApplicationClient applicationClient, IServiceUrlBuilder serviceUrlBuilder)
	: IPrimaryCultureReader {

	private const string PrimaryCultureSettingCode = "PrimaryCulture";

	/// <summary>The culture the platform falls back to when <c>PrimaryCulture</c> has no value.</summary>
	internal const string PlatformFallbackCulture = "en-US";

	/// <inheritdoc />
	public PrimaryCultureResult Read() {
		try {
			JsonArray settingRows = ReadRows(SelectQueryHelper.BuildSelectQuery(
				"SysSettingsValue",
				[new SelectQueryHelper.SelectQueryColumnDefinition("GuidValue", "GuidValue")],
				[
					new SelectQueryHelper.SelectQueryFilterDefinition(
						"SysSettings.Code", PrimaryCultureSettingCode, SelectQueryHelper.TextDataValueType),
					new SelectQueryHelper.SelectQueryFilterDefinition(
						"SysAdminUnit", SysAdminUnitIds.AllEmployees.ToString(), SelectQueryHelper.GuidDataValueType)
				]));
			string? cultureId = settingRows.FirstOrDefault()?["GuidValue"]?.GetValue<string>();
			if (string.IsNullOrEmpty(cultureId) || (Guid.TryParse(cultureId, out Guid id) && id == Guid.Empty)) {
				return new PrimaryCultureResult(PlatformFallbackCulture, null);
			}

			JsonArray cultureRows = ReadRows(SelectQueryHelper.BuildSelectQuery(
				"SysCulture",
				[new SelectQueryHelper.SelectQueryColumnDefinition("Name", "Name")],
				[new SelectQueryHelper.SelectQueryFilterDefinition("Id", cultureId, SelectQueryHelper.GuidDataValueType)]));
			// A setting that points at a culture this user cannot read leaves the default unknown, not en-US.
			string? cultureName = cultureRows.FirstOrDefault()?["Name"]?.GetValue<string>();
			return cultureName is null
				? new PrimaryCultureResult(null,
					$"{PrimaryCultureSettingCode} points at culture '{cultureId}', which the connected user cannot read")
				: new PrimaryCultureResult(cultureName, null);
		}
		catch (Exception exception) when (exception is not OperationCanceledException) {
			return new PrimaryCultureResult(null, exception.Message);
		}
	}

	private JsonArray ReadRows(object query) {
		string url = serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.Select);
		string response = applicationClient.ExecutePostRequest(url, JsonSerializer.Serialize(query));
		DataServiceResponse.ThrowIfUnsuccessful(response, "SelectQuery");
		return JsonNode.Parse(response)?["rows"] as JsonArray ?? [];
	}
}
