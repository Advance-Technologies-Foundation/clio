using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using Clio.Command;
using Clio.Common;
using Clio.Common.Responses;
using Clio.Package.Responses;
using Newtonsoft.Json;

namespace Clio.Package;

/// <inheritdoc cref="IRemotePackageCreator"/>
internal sealed class RemotePackageCreator : IRemotePackageCreator
{

	#region Constants: Private

	/// <summary>
	/// The <c>errorCode</c> of <c>GetPackageProperties</c> for a UId that is not stored. The platform sends the
	/// exception type name; the message next to it is generic, so only the code proves absence.
	/// </summary>
	private const string PackageNotFoundErrorCode = "ItemNotFoundException";

	/// <summary>
	/// Timeout of the check that follows a failed create. The client's default is infinite, and an environment
	/// that has just failed to answer is the likeliest one to stop answering.
	/// </summary>
	private const int OutcomeCheckTimeoutMilliseconds = 30_000;

	#endregion

	#region Fields: Private

	private readonly IApplicationClient _applicationClient;
	private readonly IServiceUrlBuilder _serviceUrlBuilder;
	private readonly IApplicationPackageListProvider _packageListProvider;
	private readonly IPackageDependencyManager _dependencyManager;
	private readonly ISysSettingsManager _sysSettingsManager;
	private readonly IApplicationInfoService _applicationInfoService;
	private readonly EnvironmentSettings _environmentSettings;

	#endregion

	#region Constructors: Public

	public RemotePackageCreator(IApplicationClient applicationClient, IServiceUrlBuilder serviceUrlBuilder,
		IApplicationPackageListProvider packageListProvider, IPackageDependencyManager dependencyManager,
		ISysSettingsManager sysSettingsManager, IApplicationInfoService applicationInfoService,
		EnvironmentSettings environmentSettings) {
		_applicationClient = applicationClient;
		_serviceUrlBuilder = serviceUrlBuilder;
		_packageListProvider = packageListProvider;
		_dependencyManager = dependencyManager;
		_sysSettingsManager = sysSettingsManager;
		_applicationInfoService = applicationInfoService;
		_environmentSettings = environmentSettings;
	}

	#endregion

	#region Methods: Private

	private string ApplyPrefix(string requestedName) {
		string prefix = SysSettingCodes.ReadSchemaNamePrefix(_sysSettingsManager);
		return prefix.Length == 0 || requestedName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
			? requestedName
			: prefix + requestedName;
	}

	private static List<PackageDependencySpec> ResolveDependencies(IReadOnlyCollection<PackageInfo> installed,
		IEnumerable<string> requested) {
		List<string> names = (requested ?? [])
			.Where(name => !string.IsNullOrWhiteSpace(name))
			.Select(name => name.Trim())
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
		List<string> missing = names.Where(name => FindPackage(installed, name) is null).ToList();
		if (missing.Count > 0) {
			throw new InvalidOperationException(
				$"Dependency package(s) not found in the environment: {string.Join(", ", missing)}. "
				+ "Nothing was created.");
		}
		return names.Select(name => new PackageDependencySpec(name)).ToList();
	}

	private static PackageInfo FindPackage(IEnumerable<PackageInfo> packages, string packageName) =>
		packages.FirstOrDefault(package =>
			string.Equals(package.Descriptor.Name, packageName, StringComparison.OrdinalIgnoreCase));

	/// <summary>
	/// Sends the create request. When its outcome is ambiguous, the package is looked up by the UId clio sent.
	/// Returns normally only when the package is stored.
	/// </summary>
	private void CreateStoredPackage(CreatePackageDto package, Guid? applicationId) {
		(ServiceUrlBuilder.KnownRoute route, object body) = applicationId is { } appId
			? (ServiceUrlBuilder.KnownRoute.CreatePackageInApp, new CreatePackageInAppDto(package, appId))
			: (ServiceUrlBuilder.KnownRoute.CreatePackage, (object)package);
		string url = _serviceUrlBuilder.Build(route);
		string requestBody = JsonConvert.SerializeObject(body);
		string responseText;
		try {
			// Non-replayable: an expired-session recovery must not send the create a second time, or the replay
			// is refused as a duplicate and a package that exists would be reported as never created.
			responseText = _applicationClient.ExecuteNonReplayablePostRequest(url, requestBody);
		} catch (Exception exception) when (WasNeverSent(exception)) {
			throw new InvalidOperationException(
				$"Creating package \"{package.Name}\" failed: {exception.Message} "
				+ "The request never reached the environment. Nothing was created.", exception);
		} catch (Exception exception) {
			// Neither a timeout nor a dropped connection stops the environment from finishing the request.
			EnsureStored(package, exception.Message, mayStillBeRunning: true, exception);
			return;
		}
		BaseResponse response = ParseCreateAnswer(responseText);
		if (response is null) {
			bool sessionExpired = ReauthExecutor.IsSessionExpiredResponse(responseText);
			EnsureStored(package, sessionExpired
					? "The Creatio session expired."
					: "The environment's answer does not say whether the package was created.",
				// A gateway that gives up sends its own page while the environment is still working.
				mayStillBeRunning: !sessionExpired, null);
			return;
		}
		if (!response.Success) {
			throw new InvalidOperationException(
				$"The environment refused to create package \"{package.Name}\": "
				+ $"{response.ErrorInfo.Message ?? "no error details returned"}. Nothing was created.");
		}
	}

	/// <returns>The answer, or <see langword="null"/> when it states neither success nor an error.</returns>
	private static BaseResponse ParseCreateAnswer(string responseText) {
		try {
			BaseResponse response = JsonConvert.DeserializeObject<BaseResponse>(responseText ?? string.Empty);
			return response is { Success: false, ErrorInfo: null } ? null : response;
		} catch (JsonException) {
			return null;
		}
	}

	/// <summary>
	/// Returns when the package is stored; otherwise throws the refusal or the unknown outcome.
	/// </summary>
	/// <param name="package">Package the create request carried.</param>
	/// <param name="failure">What went wrong with the create request.</param>
	/// <param name="mayStillBeRunning">
	/// Whether the environment may still be handling the request, so not finding the package proves nothing.
	/// </param>
	/// <param name="cause">Failure of the create request, or <see langword="null"/> when it was answered.</param>
	private void EnsureStored(CreatePackageDto package, string failure, bool mayStillBeRunning, Exception cause) {
		bool? stored = IsStored(package.UId);
		if (stored == true) {
			return;
		}
		string message = $"Creating package \"{package.Name}\" failed: {failure} ";
		if (stored == false && !mayStillBeRunning) {
			throw new InvalidOperationException(
				message + "The environment answered that the package does not exist. Nothing was created.", cause);
		}
		message += stored == false
			? "The package is not in the environment yet, but the environment may still be creating it. "
			: $"Whether package UId {package.UId} exists could not be checked afterwards. ";
		throw new PackageCreationOutcomeUnknownException(
			message + $"Check list-packages for \"{package.Name}\" before creating it again.", cause);
	}

	/// <returns>
	/// <see langword="true"/> when the package is found, <see langword="false"/> only when the environment
	/// answered that it does not exist, and <see langword="null"/> for every other answer or failure.
	/// </returns>
	private bool? IsStored(Guid packageUId) {
		try {
			PackagePropertiesResponse response =
				RequestPackageProperties(packageUId, OutcomeCheckTimeoutMilliseconds);
			if (response is { Success: true, Package: not null }) {
				return true;
			}
			return response is { Success: false, ErrorInfo.ErrorCode: PackageNotFoundErrorCode } ? false : null;
		} catch (Exception) {
			return null;
		}
	}

	private PackagePropertiesResponse RequestPackageProperties(Guid packageUId,
		int requestTimeout = Timeout.Infinite) =>
		_applicationClient.ExecutePostRequest<PackagePropertiesResponse>(
			_serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetPackageProperties),
			JsonConvert.SerializeObject(packageUId), requestTimeout);

	/// <summary>
	/// Whether the failure proves that the request was never sent: the connection was refused or the host name
	/// was not resolved. A failure it does not recognize only costs one lookup of the package.
	/// </summary>
	/// <remarks>
	/// A <see cref="WebException"/> status counts only without an inner exception: creatio.client reports every
	/// <see cref="HttpRequestException"/> of its sign-in step as <see cref="WebExceptionStatus.ConnectFailure"/>.
	/// <see cref="SocketError.TryAgain"/> comes only from name resolution. <see cref="SocketError.NoData"/> is left out:
	/// on Unix .NET also maps the socket error <c>ENODATA</c> to it, so it can follow a request that was sent.
	/// </remarks>
	private static bool WasNeverSent(Exception exception) => exception switch {
		null => false,
		AggregateException { InnerExceptions.Count: > 0 } aggregate => aggregate.InnerExceptions.All(WasNeverSent),
		SocketException socket => socket.SocketErrorCode
			is SocketError.ConnectionRefused or SocketError.HostNotFound or SocketError.TryAgain,
		HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } => true,
		WebException { InnerException: null } web => web.Status
			is WebExceptionStatus.ConnectFailure or WebExceptionStatus.NameResolutionFailure,
		_ => WasNeverSent(exception.InnerException)
	};

	private WorkspacePackageDto ReadBack(Guid packageUId) {
		PackagePropertiesResponse response = RequestPackageProperties(packageUId);
		if (!response.Success || response.Package is null) {
			throw new InvalidOperationException(response.ErrorInfo?.Message ?? "GetPackageProperties returned no package.");
		}
		return response.Package;
	}

	private static string ReadString(WorkspacePackageDto package, string key) =>
		package.AdditionalData is not null && package.AdditionalData.TryGetValue(key, out var token)
			? token?.ToString()
			: null;

	private static int? ReadInt(WorkspacePackageDto package, string key) =>
		int.TryParse(ReadString(package, key), out int value) ? value : null;

	#endregion

	#region Methods: Public

	/// <inheritdoc />
	public RemotePackageCreateResult Create(RemotePackageCreateRequest request) {
		ArgumentNullException.ThrowIfNull(request);
		request.PackageName.CheckArgumentNullOrWhiteSpace(nameof(request.PackageName));
		string packageName = ApplyPrefix(request.PackageName.Trim());

		List<PackageInfo> installed = _packageListProvider.GetPackages("{}").ToList();
		if (FindPackage(installed, packageName) is { } existing) {
			throw new InvalidOperationException(
				$"Package \"{existing.Descriptor.Name}\" already exists in the environment. Nothing was created.");
		}
		List<PackageDependencySpec> dependencies = ResolveDependencies(installed, request.Dependencies);
		Guid? applicationId = string.IsNullOrWhiteSpace(request.ApplicationCode)
			? null
			: Guid.Parse(_applicationInfoService.FindApplicationId(_environmentSettings, request.ApplicationCode.Trim()).Id);

		Guid packageUId = Guid.NewGuid();
		CreateStoredPackage(new CreatePackageDto(Guid.NewGuid(), packageUId, packageName,
			request.Description ?? string.Empty), applicationId);

		string incompleteReason = null;
		if (dependencies.Count > 0) {
			try {
				_dependencyManager.AddDependencies(packageName, dependencies);
			} catch (Exception exception) {
				incompleteReason = $"Package \"{packageName}\" was created, but its dependencies were not applied: "
					+ $"{exception.Message} Add them with add-package-dependency.";
			}
		}
		try {
			WorkspacePackageDto stored = ReadBack(packageUId);
			return new RemotePackageCreateResult(packageUId, stored.Name ?? packageName,
				ReadString(stored, "maintainer"), ReadString(stored, "description"),
				(stored.DependsOnPackages ?? []).Select(dependency => dependency.Name).ToList(),
				ReadInt(stored, "installType"), request.ApplicationCode, incompleteReason, ReadInt(stored, "type"));
		} catch (Exception exception) {
			return new RemotePackageCreateResult(packageUId, packageName, null, null, null, null,
				request.ApplicationCode,
				incompleteReason ?? $"Package \"{packageName}\" was created, but reading it back failed: {exception.Message}");
		}
	}

	#endregion

	#region Class: CreatePackageDto

	/// <summary>
	/// Body of <c>PackageService.svc/CreatePackage</c>: the fields the platform stores on creation, with the
	/// values the Configuration section sends for a new general package.
	/// </summary>
	private sealed record CreatePackageDto(
		[property: JsonProperty("id")] Guid Id,
		[property: JsonProperty("uId")] Guid UId,
		[property: JsonProperty("name")] string Name,
		[property: JsonProperty("description")] string Description) {

		[JsonProperty("type")]
		public int Type => 0;

		[JsonProperty("installBehavior")]
		public int InstallBehavior => 0;

		[JsonProperty("isChanged")]
		public bool IsChanged => true;

		[JsonProperty("position")]
		public int Position => 0;
	}

	#endregion

	#region Class: CreatePackageInAppDto

	/// <summary>
	/// Body of <c>ApplicationPackagesService.svc/CreatePackageInApp</c>.
	/// </summary>
	private sealed record CreatePackageInAppDto(
		[property: JsonProperty("package")] CreatePackageDto Package,
		[property: JsonProperty("appId")] Guid AppId);

	#endregion

}
