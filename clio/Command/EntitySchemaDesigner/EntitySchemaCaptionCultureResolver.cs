using System;
using System.Globalization;
using Clio.Common;
using Clio.UserEnvironment;

namespace Clio.Command.EntitySchemaDesigner;

/// <summary>
/// Resolves the effective culture used for entity-schema caption/description reads and writes.
/// </summary>
internal interface IEntitySchemaCaptionCultureResolver
{
	/// <summary>
	/// Resolves the effective caption culture: an explicit override wins; otherwise the connected user's
	/// profile culture; otherwise the <c>en-US</c> fallback. Never reads the host
	/// <see cref="CultureInfo.CurrentCulture"/>. Profile-resolution failure is non-fatal — it degrades to
	/// <c>en-US</c> so scripted/CI column writes keep working.
	/// </summary>
	/// <param name="environmentOptions">Options identifying the target environment.</param>
	/// <param name="captionCultureOverride">Optional explicit culture override (e.g. <c>en-US</c>, <c>uk-UA</c>).</param>
	/// <returns>The resolved culture name.</returns>
	string ResolveEffectiveCulture(EnvironmentOptions environmentOptions, string? captionCultureOverride);
}

/// <summary>
/// Default <see cref="IEntitySchemaCaptionCultureResolver"/> implementation. Extracted from
/// <see cref="RemoteEntitySchemaColumnManager"/> so the manager stays within the constructor-parameter
/// budget and the culture-resolution policy lives in one cohesive place.
/// </summary>
internal sealed class EntitySchemaCaptionCultureResolver : IEntitySchemaCaptionCultureResolver
{
	private readonly ICurrentUserCultureResolverFactory _cultureResolverFactory;
	private readonly ISettingsRepository _settingsRepository;
	private readonly EnvironmentSettings _connectedEnvironment;
	private readonly ILogger _logger;

	public EntitySchemaCaptionCultureResolver(
		ICurrentUserCultureResolverFactory cultureResolverFactory,
		ISettingsRepository settingsRepository,
		EnvironmentSettings connectedEnvironment,
		ILogger logger) {
		_cultureResolverFactory = cultureResolverFactory;
		_settingsRepository = settingsRepository;
		_connectedEnvironment = connectedEnvironment;
		_logger = logger;
	}

	/// <inheritdoc />
	public string ResolveEffectiveCulture(EnvironmentOptions environmentOptions, string? captionCultureOverride) {
		if (!string.IsNullOrWhiteSpace(captionCultureOverride)) {
			string overrideCulture = captionCultureOverride.Trim();
			try {
				// predefinedOnly: true - the single-argument overload manufactures a fallback culture for a
				// well-formed but invented tag on ICU, so 'xx-YY' would be accepted and written.
				return CultureInfo.GetCultureInfo(overrideCulture, predefinedOnly: true).Name;
			} catch (CultureNotFoundException) {
				throw new EntitySchemaDesignerException(
					$"--caption-culture '{overrideCulture}' is not a valid culture name (e.g. en-US, uk-UA).");
			}
		}

		try {
			EnvironmentSettings settings = ResolveTargetSettings(environmentOptions);
			using IOwnedCurrentUserCultureResolver resolver = _cultureResolverFactory.CreateOwned(settings);
			CultureResolution resolution = resolver.ResolveAsync().GetAwaiter().GetResult();
			return resolution.Success ? resolution.Culture : EntitySchemaDesignerSupport.DefaultCultureName;
		} catch (Exception ex) when (ex is not OperationCanceledException
				|| ex is System.Threading.Tasks.TaskCanceledException) {
			// Best-effort (M-4): profile resolution must degrade to en-US on ANY recoverable failure — the
			// settings lookup can throw a plain Exception ("no environment registered") and the profile HTTP
			// call can time out (TaskCanceledException). The filter still lets a genuine cooperative
			// cancellation propagate, satisfying the no-bare-catch convention.
			_logger.WriteWarning(
				$"Could not resolve the user profile culture; using '{EntitySchemaDesignerSupport.DefaultCultureName}'. {ex.Message}");
			return EntitySchemaDesignerSupport.DefaultCultureName;
		}
	}

	/// <summary>
	/// Options that name no site belong to a command already connected to one: under MCP per-request credentials the
	/// site arrives in a header, and the settings repository would answer with the default registered site instead.
	/// </summary>
	private EnvironmentSettings ResolveTargetSettings(EnvironmentOptions environmentOptions) =>
		string.IsNullOrWhiteSpace(environmentOptions.Environment) && string.IsNullOrWhiteSpace(environmentOptions.Uri)
			? _connectedEnvironment
			: _settingsRepository.GetEnvironment(environmentOptions);
}
