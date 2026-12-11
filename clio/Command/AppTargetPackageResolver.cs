using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using Clio.Common;
using Clio.Package;

namespace Clio.Command;

/// <summary>
/// How the package an installed application writes new content into was (or could not be) predicted.
/// </summary>
public enum AppTargetPackageKind {
    /// <summary>The application is the <c>BaseApplication</c>; the platform uses the <c>CurrentPackageId</c> package.</summary>
    BaseApplicationCurrent,

    /// <summary>The application has exactly one editable package linked as <c>Current</c>.</summary>
    Current,

    /// <summary>No editable current link; the application has exactly one editable primary package.</summary>
    Primary,

    /// <summary>No editable current or primary link; the application has exactly one editable package.</summary>
    OnlyEditable,

    /// <summary>Several editable packages qualify and the platform would pick one of them in storage order.</summary>
    Ambiguous,

    /// <summary>The application has no editable package; the platform would create a new package.</summary>
    NewPackage
}

/// <summary>
/// A package of an installed application, identified by its <c>SysPackage.UId</c> and name.
/// </summary>
/// <param name="UId">Package <c>SysPackage.UId</c>.</param>
/// <param name="Name">Package name.</param>
public sealed record AppPackageReference(string UId, string Name);

/// <summary>
/// The read-only prediction of the package Creatio's <c>AppManager.GetOrInitAppCurrentPackage</c> would use for an
/// installed application.
/// </summary>
/// <param name="Kind">Which platform rule decided the outcome.</param>
/// <param name="PackageUId">Predicted package UId; <see langword="null"/> unless <see cref="IsDeterministic"/>.</param>
/// <param name="PackageName">Predicted package name; <see langword="null"/> unless <see cref="IsDeterministic"/>.</param>
/// <param name="Candidates">Names of the packages the platform could pick from when <see cref="Kind"/> is
/// <see cref="AppTargetPackageKind.Ambiguous"/>; empty otherwise.</param>
public sealed record AppTargetPackagePrediction(
    AppTargetPackageKind Kind,
    string? PackageUId,
    string? PackageName,
    IReadOnlyList<string> Candidates) {

    /// <summary>
    /// Whether the prediction names one existing package the platform will use.
    /// </summary>
    public bool IsDeterministic => Kind is not (AppTargetPackageKind.Ambiguous or AppTargetPackageKind.NewPackage)
        && !string.IsNullOrWhiteSpace(PackageName);

    /// <summary>
    /// Describes the predicted outcome for a user-facing message.
    /// </summary>
    /// <returns>A sentence fragment naming the package, the candidates, or the new-package outcome.</returns>
    public string Describe() => Kind switch {
        AppTargetPackageKind.NewPackage => "a new package would be created, because the application has no editable package",
        AppTargetPackageKind.Ambiguous =>
            $"one of the editable packages {string.Join(", ", Candidates.Select(name => $"'{name}'"))}, in an order clio cannot predict",
        _ => $"package '{PackageName}'"
    };
}

/// <summary>
/// The target package cannot be predicted from the environment's configuration, for example because the
/// <c>CurrentPackageId</c> system setting is blank or points at a missing package. A failed read of the environment
/// is not this exception: it keeps its own type, so callers can tell "no answer" from "the read failed".
/// </summary>
public sealed class AppTargetPackageNotPredictableException : InvalidOperationException {
    /// <summary>
    /// Initializes a new instance of the <see cref="AppTargetPackageNotPredictableException"/> class.
    /// </summary>
    public AppTargetPackageNotPredictableException() { }

    /// <summary>
    /// Initializes a new instance of the <see cref="AppTargetPackageNotPredictableException"/> class.
    /// </summary>
    /// <param name="message">Why the package cannot be predicted.</param>
    public AppTargetPackageNotPredictableException(string message) : base(message) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="AppTargetPackageNotPredictableException"/> class.
    /// </summary>
    /// <param name="message">Why the package cannot be predicted.</param>
    /// <param name="innerException">The exception that caused this one.</param>
    public AppTargetPackageNotPredictableException(string message, Exception innerException)
        : base(message, innerException) { }
}

/// <summary>
/// Predicts, without side effects, which package Creatio writes new application content into, and finds the
/// package a created section actually landed in.
/// </summary>
/// <remarks>
/// Every method takes the caller's already-open client and URL builder, so one call is always bound to the
/// environment of the current request. The prediction reads <c>SysPackageInInstalledApp</c>, <c>SysPackage</c>
/// and system settings only; it never calls <c>GetAppCurrentPackage</c>, which initializes the current package.
/// </remarks>
public interface IAppTargetPackageResolver {
    /// <summary>
    /// Predicts the package <c>AppManager.GetOrInitAppCurrentPackage</c> would return for the application.
    /// </summary>
    /// <param name="client">Environment-scoped application client.</param>
    /// <param name="serviceUrlBuilder">URL builder of the same environment.</param>
    /// <param name="sysSettingsManager">System-settings reader of the same environment.</param>
    /// <param name="applicationId">Installed application identifier.</param>
    /// <returns>The prediction.</returns>
    AppTargetPackagePrediction Predict(IApplicationClient client, IServiceUrlBuilder serviceUrlBuilder,
        ISysSettingsManager sysSettingsManager, string applicationId);

    /// <summary>
    /// Uses <see cref="Predict"/> to find the current package: the <c>CurrentPackageId</c> package for the base
    /// application, or the editable <c>Current</c> link the platform would keep for another application.
    /// </summary>
    /// <param name="client">Environment-scoped application client.</param>
    /// <param name="serviceUrlBuilder">URL builder of the same environment.</param>
    /// <param name="sysSettingsManager">System-settings reader of the same environment.</param>
    /// <param name="applicationId">Installed application identifier.</param>
    /// <returns>The predicted current package, or <see langword="null"/> when no current package can be resolved.</returns>
    /// <exception cref="InvalidOperationException">A read of the environment failed; it is not reported as
    /// "no current package".</exception>
    AppPackageReference? FindEditableCurrentPackage(IApplicationClient client, IServiceUrlBuilder serviceUrlBuilder,
        ISysSettingsManager sysSettingsManager, string applicationId);

    /// <summary>
    /// Finds the package a section was created in, from its <c>SysModuleEntity_&lt;SectionCode&gt;</c> data binding.
    /// The <c>ApplicationSection</c> readback cannot answer this: it returns an empty <c>PackageId</c>.
    /// </summary>
    /// <param name="client">Environment-scoped application client.</param>
    /// <param name="serviceUrlBuilder">URL builder of the same environment.</param>
    /// <param name="sectionCode">Code of the created section.</param>
    /// <param name="applicationId">Installed application identifier. Only a binding in a package linked to this
    /// application (or in <paramref name="preferredPackageUId"/>) counts: a same-named binding of another section,
    /// for example <c>SysModuleEntity_Contact</c> in a platform package, is not this section's.</param>
    /// <param name="preferredPackageUId">Package to prefer when several packages ship a binding of that name.</param>
    /// <param name="requestTimeout">Per-request timeout in milliseconds.</param>
    /// <returns>The package holding the binding, or <see langword="null"/> when no binding exists yet.</returns>
    AppPackageReference? FindSectionPackage(IApplicationClient client, IServiceUrlBuilder serviceUrlBuilder,
        string sectionCode, string applicationId, string? preferredPackageUId, int requestTimeout = Timeout.Infinite);

    /// <summary>
    /// Lists every package linked to the application through <c>SysPackageInInstalledApp</c>, editable or not.
    /// <c>delete-app</c> records them before the uninstall, so its read-back can tell which rows survived.
    /// </summary>
    /// <param name="client">Environment-scoped application client.</param>
    /// <param name="serviceUrlBuilder">URL builder of the same environment.</param>
    /// <param name="applicationId">Installed application identifier.</param>
    /// <returns>The linked packages, each once.</returns>
    /// <exception cref="InvalidOperationException">The read failed.</exception>
    IReadOnlyList<AppPackageReference> ReadApplicationPackages(IApplicationClient client,
        IServiceUrlBuilder serviceUrlBuilder, string applicationId);
}

/// <inheritdoc />
public sealed class AppTargetPackageResolver : IAppTargetPackageResolver {
    internal const string BaseApplicationSettingCode = "BaseApplication";
    internal const string CurrentPackageSettingCode = "CurrentPackageId";
    internal const string MaintainerSettingCode = "Maintainer";
    internal const string SectionEntityBindingPrefix = "SysModuleEntity_";

    /// <inheritdoc />
    public AppTargetPackagePrediction Predict(IApplicationClient client, IServiceUrlBuilder serviceUrlBuilder,
        ISysSettingsManager sysSettingsManager, string applicationId) {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(serviceUrlBuilder);
        ArgumentNullException.ThrowIfNull(sysSettingsManager);
        if (IsBaseApplication(sysSettingsManager, applicationId)) {
            return PredictBaseApplication(client, serviceUrlBuilder, sysSettingsManager);
        }

        string maintainer = ReadSystemMaintainer(sysSettingsManager);
        List<AppPackageLinkRow> editable = ReadAppPackageLinks(client, serviceUrlBuilder, applicationId)
            .Where(row => IsEditable(row, maintainer))
            .ToList();
        if (editable.Count == 0) {
            return new AppTargetPackagePrediction(AppTargetPackageKind.NewPackage, null, null, []);
        }

        List<AppPackageLinkRow> current = editable.Where(row => row.Current).ToList();
        if (current.Count == 1) {
            return Deterministic(AppTargetPackageKind.Current, current[0]);
        }

        if (current.Count > 1) {
            // The platform keeps the primary one among several editable current links and clears the others
            // (AppPackagesRepository.GetAppCurrentPackage); without exactly one primary its pick is row order.
            List<AppPackageLinkRow> primaryCurrent = current.Where(row => row.Primary).ToList();
            return primaryCurrent.Count == 1
                ? Deterministic(AppTargetPackageKind.Current, primaryCurrent[0])
                : Ambiguous(current);
        }

        List<AppPackageLinkRow> primary = editable.Where(row => row.Primary).ToList();
        if (primary.Count == 1) {
            return Deterministic(AppTargetPackageKind.Primary, primary[0]);
        }

        if (primary.Count > 1) {
            return Ambiguous(primary);
        }

        return editable.Count == 1
            ? Deterministic(AppTargetPackageKind.OnlyEditable, editable[0])
            : Ambiguous(editable);
    }

    /// <inheritdoc />
    public AppPackageReference? FindEditableCurrentPackage(IApplicationClient client,
        IServiceUrlBuilder serviceUrlBuilder, ISysSettingsManager sysSettingsManager, string applicationId) {
        try {
            AppTargetPackagePrediction prediction = Predict(client, serviceUrlBuilder, sysSettingsManager, applicationId);
            return prediction.Kind is AppTargetPackageKind.BaseApplicationCurrent or AppTargetPackageKind.Current
                ? new AppPackageReference(prediction.PackageUId, prediction.PackageName)
                : null;
        } catch (AppTargetPackageNotPredictableException) {
            return null;
        }
    }

    /// <inheritdoc />
    public AppPackageReference? FindSectionPackage(IApplicationClient client, IServiceUrlBuilder serviceUrlBuilder,
        string sectionCode, string applicationId, string? preferredPackageUId, int requestTimeout = Timeout.Infinite) {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(serviceUrlBuilder);
        if (string.IsNullOrWhiteSpace(sectionCode)) {
            throw new ArgumentException("Section code is required.", nameof(sectionCode));
        }

        BindingSelectResponse response = SelectQueryHelper.ExecuteSelectQuery<BindingSelectResponse>(
            client,
            serviceUrlBuilder,
            SelectQueryHelper.BuildSelectQuery(
                "SysPackageSchemaData",
                [
                    new SelectQueryHelper.SelectQueryColumnDefinition("Name", "Name"),
                    new SelectQueryHelper.SelectQueryColumnDefinition("SysPackage.UId", "PackageUId"),
                    new SelectQueryHelper.SelectQueryColumnDefinition("SysPackage.Name", "PackageName")
                ],
                [
                    new SelectQueryHelper.SelectQueryFilterDefinition(
                        "Name", SectionEntityBindingPrefix + sectionCode.Trim(), SelectQueryHelper.TextDataValueType)
                ]),
            requestTimeout);
        List<BindingRow> rows = response.Rows
            .Where(row => !string.IsNullOrWhiteSpace(row.PackageUId) && !string.IsNullOrWhiteSpace(row.PackageName))
            .ToList();
        if (rows.Count == 0) {
            return null;
        }

        HashSet<string> appPackageUIds = ReadAppPackageLinks(client, serviceUrlBuilder, applicationId, requestTimeout)
            .Select(link => link.PackageUId)
            .Where(uId => !string.IsNullOrWhiteSpace(uId))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(preferredPackageUId)) {
            appPackageUIds.Add(preferredPackageUId);
        }

        rows = rows.Where(row => appPackageUIds.Contains(row.PackageUId)).ToList();
        if (rows.Count == 0) {
            return null;
        }

        BindingRow chosen = rows.FirstOrDefault(row =>
                string.Equals(row.PackageUId, preferredPackageUId, StringComparison.OrdinalIgnoreCase))
            ?? rows[0];
        return new AppPackageReference(chosen.PackageUId, chosen.PackageName);
    }

    /// <inheritdoc />
    public IReadOnlyList<AppPackageReference> ReadApplicationPackages(IApplicationClient client,
        IServiceUrlBuilder serviceUrlBuilder, string applicationId) {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(serviceUrlBuilder);
        return ReadAppPackageLinks(client, serviceUrlBuilder, applicationId)
            .Where(row => !string.IsNullOrWhiteSpace(row.PackageName))
            .GroupBy(row => row.PackageName!, StringComparer.OrdinalIgnoreCase)
            .Select(group => new AppPackageReference(group.First().PackageUId ?? string.Empty, group.Key))
            .ToList();
    }

    private static bool IsBaseApplication(ISysSettingsManager sysSettingsManager, string applicationId) {
        string baseApplication = sysSettingsManager.GetSysSettingValueByCode(BaseApplicationSettingCode);
        return Guid.TryParse(baseApplication, out Guid baseApplicationId)
            && baseApplicationId != Guid.Empty
            && Guid.TryParse(applicationId, out Guid parsedApplicationId)
            && baseApplicationId == parsedApplicationId;
    }

    private static AppTargetPackagePrediction PredictBaseApplication(IApplicationClient client,
        IServiceUrlBuilder serviceUrlBuilder, ISysSettingsManager sysSettingsManager) {
        string currentPackageUId = sysSettingsManager.GetSysSettingValueByCode(CurrentPackageSettingCode);
        if (!Guid.TryParse(currentPackageUId, out Guid packageUId) || packageUId == Guid.Empty) {
            throw new AppTargetPackageNotPredictableException(
                $"The application is the base application, and the {CurrentPackageSettingCode} system setting does not "
                + "point at a package, so the target package cannot be predicted.");
        }

        // The setting holds a package UId, not a row Id:
        // docs/knowledge/Command/current-package-id-holds-a-package-uid-not-an-id.md
        PackageSelectResponse response = SelectQueryHelper.ExecuteSelectQuery<PackageSelectResponse>(
            client,
            serviceUrlBuilder,
            SelectQueryHelper.BuildSelectQuery(
                "SysPackage",
                [
                    new SelectQueryHelper.SelectQueryColumnDefinition("UId", "UId"),
                    new SelectQueryHelper.SelectQueryColumnDefinition("Name", "Name")
                ],
                [
                    new SelectQueryHelper.SelectQueryFilterDefinition(
                        "UId", packageUId.ToString(), SelectQueryHelper.GuidDataValueType)
                ]));
        PackageRow? row = response.Rows.FirstOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate.Name));
        if (row is null) {
            throw new AppTargetPackageNotPredictableException(
                $"The {CurrentPackageSettingCode} system setting points at package '{packageUId}', which was not found.");
        }

        return new AppTargetPackagePrediction(AppTargetPackageKind.BaseApplicationCurrent,
            row.UId ?? packageUId.ToString(), row.Name, []);
    }

    private static string ReadSystemMaintainer(ISysSettingsManager sysSettingsManager) =>
        sysSettingsManager.GetSysSettingValueByCode(MaintainerSettingCode)?.Trim() ?? string.Empty;

    // Editable = not foreign: SysPackage.Maintainer equals the Maintainer system setting AND InstallType is 0.
    // A blank system Maintainer makes nothing editable rather than matching every blank-maintainer package.
    // Both values are trimmed, unlike the exact rule of PackageEditabilityCheck: app creation has always matched a
    // setting with stray spaces, and the stricter rule is kept to the commands that write package data.
    private static bool IsEditable(AppPackageLinkRow row, string systemMaintainer) =>
        !string.IsNullOrWhiteSpace(systemMaintainer)
        && string.Equals(row.PackageMaintainer?.Trim(), systemMaintainer, StringComparison.Ordinal)
        && row.InstallType == PackageEditabilityCheck.EditableInstallType
        && !string.IsNullOrWhiteSpace(row.PackageUId)
        && !string.IsNullOrWhiteSpace(row.PackageName);

    private static AppTargetPackagePrediction Deterministic(AppTargetPackageKind kind, AppPackageLinkRow row) =>
        new(kind, row.PackageUId, row.PackageName, []);

    private static AppTargetPackagePrediction Ambiguous(IEnumerable<AppPackageLinkRow> rows) =>
        new(AppTargetPackageKind.Ambiguous, null, null,
            rows.Select(row => row.PackageName).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList());

    private static List<AppPackageLinkRow> ReadAppPackageLinks(IApplicationClient client,
        IServiceUrlBuilder serviceUrlBuilder, string applicationId, int requestTimeout = Timeout.Infinite) {
        if (string.IsNullOrWhiteSpace(applicationId)) {
            throw new ArgumentException("Application id is required.", nameof(applicationId));
        }

        AppPackageLinkSelectResponse response = SelectQueryHelper.ExecuteSelectQuery<AppPackageLinkSelectResponse>(
            client,
            serviceUrlBuilder,
            SelectQueryHelper.BuildSelectQuery(
                "SysPackageInInstalledApp",
                [
                    new SelectQueryHelper.SelectQueryColumnDefinition("SysPackage.UId", "PackageUId"),
                    new SelectQueryHelper.SelectQueryColumnDefinition("SysPackage.Name", "PackageName"),
                    new SelectQueryHelper.SelectQueryColumnDefinition("SysPackage.Maintainer", "PackageMaintainer"),
                    new SelectQueryHelper.SelectQueryColumnDefinition("SysPackage.InstallType", "InstallType"),
                    new SelectQueryHelper.SelectQueryColumnDefinition("Primary", "Primary"),
                    new SelectQueryHelper.SelectQueryColumnDefinition("Current", "Current")
                ],
                [
                    new SelectQueryHelper.SelectQueryFilterDefinition(
                        "SysInstalledApp", applicationId.Trim(), SelectQueryHelper.GuidDataValueType)
                ]),
            requestTimeout);
        return response.Rows;
    }

    private sealed class AppPackageLinkSelectResponse : SelectQueryHelper.SelectQueryResponseBaseDto {
        [JsonPropertyName("rows")]
        public List<AppPackageLinkRow> Rows { get; set; } = [];
    }

    private sealed class AppPackageLinkRow {
        [JsonPropertyName("PackageUId")]
        public string? PackageUId { get; set; }

        [JsonPropertyName("PackageName")]
        public string? PackageName { get; set; }

        [JsonPropertyName("PackageMaintainer")]
        public string? PackageMaintainer { get; set; }

        [JsonPropertyName("InstallType")]
        public int? InstallType { get; set; }

        [JsonPropertyName("Primary")]
        public bool Primary { get; set; }

        [JsonPropertyName("Current")]
        public bool Current { get; set; }
    }

    private sealed class PackageSelectResponse : SelectQueryHelper.SelectQueryResponseBaseDto {
        [JsonPropertyName("rows")]
        public List<PackageRow> Rows { get; set; } = [];
    }

    private sealed class PackageRow {
        [JsonPropertyName("UId")]
        public string? UId { get; set; }

        [JsonPropertyName("Name")]
        public string? Name { get; set; }
    }

    private sealed class BindingSelectResponse : SelectQueryHelper.SelectQueryResponseBaseDto {
        [JsonPropertyName("rows")]
        public List<BindingRow> Rows { get; set; } = [];
    }

    private sealed class BindingRow {
        [JsonPropertyName("PackageUId")]
        public string? PackageUId { get; set; }

        [JsonPropertyName("PackageName")]
        public string? PackageName { get; set; }
    }
}
