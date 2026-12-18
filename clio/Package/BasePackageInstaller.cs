namespace Clio.Package
{
	using Clio.Common;
	using Clio.Common.ObjectRights;
	using Clio.Common.Responses;
	using Clio.WebApplication;
	using Newtonsoft.Json;
	using Newtonsoft.Json.Linq;
	using System.IO;
	using System.Text;
	using System.Threading.Tasks;
	using System.Threading;
	using System;
	using System.Linq;
	using System.Collections.Generic;

	public abstract class BasePackageInstaller {

		#region Constants: Private

		private const string InstallWithOptionsUrl = @"/rest/ClioPackageInstallerService/Install";
		private const string UploadUrl = @"/ServiceModel/PackageInstallerService.svc/UploadPackage";
		// CreateBackup also records the installed app the archive upgrades - its record, status and package links -
		// which restore-configuration needs to put that app back: with Creatio's app-descriptor feature on, restoring
		// a backup without them deletes the app's record and links and saves the packages as a new app. It refuses an
		// archive whose packages carry more than one app's descriptor. CreatePackageBackup (Creatio since mid-2022)
		// backs up the packages only, so it is asked only on that refusal and only when the caller allows it.
		private const string PackageBackupUrl = @"/ServiceModel/PackageInstallerService.svc/CreatePackageBackup";
		private const string AppInfoBackupUrl = @"/ServiceModel/PackageInstallerService.svc/CreateBackup";
		// The code CreateBackup answers with, under a 2xx status and success:false, for an archive whose packages
		// carry more than one app's descriptor (core AppInfoFileStorage). Its message is localized, so only the code
		// is read.
		private const string AppInfoRefusalErrorCode = "ValidateException";
		private const string DefLogFileName = "cliolog.txt";
		private const string InvalidGZipArchiveExceptionTypeName = "InvalidGZipArchiveException";
		private readonly IApplicationLogProvider _applicationLogProvider;

		#endregion

		#region Fields: Private

		private readonly EnvironmentSettings _environmentSettings;
		protected readonly IApplicationClientFactory _applicationClientFactory;
		private readonly IPackageArchiver _packageArchiver;
		private readonly ISqlScriptExecutor _scriptExecutor;
		private readonly IServiceUrlBuilder _serviceUrlBuilder;
		private readonly IPackageLockManager _packageLockManager;
		private readonly IDesignNodeSessionGuard _designNodeSessionGuard;
		protected readonly ILogger _logger;
		private readonly IApplication _application;
		private string _reportPath;

		#endregion

		#region Fields: Protected

		protected readonly IFileSystem _fileSystem;

		#endregion

		#region Constructors: Public

		public BasePackageInstaller(IApplicationLogProvider applicationLogProvider, EnvironmentSettings environmentSettings,
			IApplicationClientFactory applicationClientFactory, IApplication application,
			IPackageArchiver packageArchiver, ISqlScriptExecutor scriptExecutor,
			IServiceUrlBuilder serviceUrlBuilder, IFileSystem fileSystem, ILogger logger, IPackageLockManager packageLockManager,
			IDesignNodeSessionGuard designNodeSessionGuard) {
			environmentSettings.CheckArgumentNull(nameof(environmentSettings));
			applicationClientFactory.CheckArgumentNull(nameof(applicationClientFactory));
			application.CheckArgumentNull(nameof(application));
			packageArchiver.CheckArgumentNull(nameof(packageArchiver));
			scriptExecutor.CheckArgumentNull(nameof(scriptExecutor));
			serviceUrlBuilder.CheckArgumentNull(nameof(serviceUrlBuilder));
			fileSystem.CheckArgumentNull(nameof(fileSystem));
			logger.CheckArgumentNull(nameof(logger));
			designNodeSessionGuard.CheckArgumentNull(nameof(designNodeSessionGuard));
			_applicationLogProvider = applicationLogProvider;
			_environmentSettings = environmentSettings;
			_applicationClientFactory = applicationClientFactory;
			_application = application;
			_packageArchiver = packageArchiver;
			_scriptExecutor = scriptExecutor;
			_serviceUrlBuilder = serviceUrlBuilder;
			_fileSystem = fileSystem;
			_logger = logger;
			_packageLockManager = packageLockManager;
			_designNodeSessionGuard = designNodeSessionGuard;
		}

		#endregion

		#region Properties: Protected

		protected abstract string InstallUrl { get; }

		/// <summary>
		/// Gets whether invalid GZip archive failures should be surfaced as a dedicated exception.
		/// </summary>
		protected virtual bool ThrowInvalidGZipArchiveInstallException => false;

		public bool CheckLogsOnSuccessMessage {
			get {
				return GlobalContext.FailOnError;
			}
		}


		#endregion

		#region Methods: Private

		protected string GetCompleteUrl(string url, EnvironmentSettings environmentSettings) =>
			_serviceUrlBuilder.Build(url, environmentSettings);

		private bool DeveloperModeEnabled(EnvironmentSettings environmentSettings) =>
			environmentSettings.DeveloperModeEnabled.HasValue && environmentSettings.DeveloperModeEnabled.Value;

		private IOwnedApplicationClient CreateApplicationClient(EnvironmentSettings environmentSettings) =>
			_applicationClientFactory.CreateOwnedClient(environmentSettings);

		private void UnlockMaintainerPackageInternal(EnvironmentSettings environmentSettings) {
			_packageLockManager.Unlock(Enumerable.Empty<string>());
		}

		private void SaveLogFile(string logText, string reportPath) {
			if (reportPath != null && !string.IsNullOrWhiteSpace(logText)) {
				if (_fileSystem.ExistsFile(reportPath)) {
					_fileSystem.DeleteFile(reportPath);
				} else if (_fileSystem.ExistsDirectory(reportPath)) {
					reportPath = Path.Combine(reportPath, DefLogFileName);
				}
				_fileSystem.WriteAllTextToFile(reportPath, logText, Encoding.UTF8);
			}
		}

		private string UploadPackage(IApplicationClient session, string filePath,
			EnvironmentSettings environmentSettings) {
			_logger.WriteLine("Uploading...");
			FileInfo fileInfo = new FileInfo(filePath);
			string packageName = fileInfo.Name;
			session.UploadFile(GetCompleteUrl(UploadUrl, environmentSettings), filePath);
			_logger.WriteLine("Uploaded");
			return packageName;
		}

		// Creatio reads both bodies with DataContractJsonSerializer, which matches member names case-sensitively
		// and skips a member whose case differs. CreatePackageBackupRequest names its only member
		// "zipPackageName"; a body with "ZipPackageName" leaves it null, and CreatePackageBackup then throws before
		// any backup work, which the service reports as success:false (read from the core source).
		private static string GetPackageBackupRequestData(string zipPackageName) =>
			JsonConvert.SerializeObject(new { zipPackageName });

		// CreateBackup takes InstalledAppInfo, whose [DataMember]s carry no names, so they bind as written here.
		private static string GetAppInfoBackupRequestData(string packageCode, string zipPackageName) =>
			JsonConvert.SerializeObject(new {
				Name = packageCode,
				Code = packageCode,
				ZipPackageName = zipPackageName,
				LastUpdate = 0
			});

		private bool CreateBackupPackage(IApplicationClient session, string packageCode, string filePath,
			EnvironmentSettings environmentSettings, bool allowPackagesOnlyBackup) {
			_logger.WriteLine("Backup process...");
			string zipPackageName = new FileInfo(filePath).Name;
			if (!TryPostBackup(session, AppInfoBackupUrl, GetAppInfoBackupRequestData(packageCode, zipPackageName),
					environmentSettings, out SiteHttpResponse answer)) {
				return false;
			}
			if (!IsAppInfoRefusal(answer, out ErrorInfo refusal)) {
				return AcceptBackupAnswer(answer);
			}
			string refused = $"the environment refused the app-aware backup at {AppInfoBackupUrl}: "
				+ $"{DescribeBackupError(refusal)}. Creatio answers {AppInfoRefusalErrorCode} for more than one kind of "
				+ "validation failure; one is refusing an archive whose packages carry more than one app's descriptor, "
				+ "which it cannot back up at all.";
			if (!allowPackagesOnlyBackup) {
				SiteResponseCapture.RecordRefusal(answer);
				_logger.WriteError($"Package installation failed: {refused} The package was not installed. A backup of "
					+ "the packages only keeps no installed-app records, so restore-configuration cannot put an "
					+ "upgraded app back as it was. Where the command offers them, pass "
					+ "--allow-packages-only-backup true (MCP: allow-packages-only-backup) to install with that backup "
					+ "anyway, or --skip-backup true to install with none.");
				return false;
			}
			_logger.WriteWarning($"The backup is requested from {PackageBackupUrl} instead, because "
				+ $"allow-packages-only-backup is set and {refused} The packages-only backup keeps the packages but "
				+ "not the installed-app records, so restore-configuration cannot put an upgraded app back as it was.");
			return TryPostBackup(session, PackageBackupUrl, GetPackageBackupRequestData(zipPackageName),
					environmentSettings, out answer)
				&& AcceptBackupAnswer(answer);
		}

		private bool TryPostBackup(IApplicationClient session, string url, string requestData,
			EnvironmentSettings environmentSettings, out SiteHttpResponse answer) {
			try {
				answer = SiteCall.Post(session, GetCompleteUrl(url, environmentSettings), requestData);
				return true;
			} catch (Exception exception) {
				// The installation stops here, and this line is the only place that says why: the caller's
				// closing error names what was not installed, not the reason.
				_logger.WriteError("Package installation failed: the backup could not be created: "
					+ exception.GetReadableMessageException());
				answer = null;
				return false;
			}
		}

		// CreateBackup answers success:false with ValidateException (a 2xx status, or none from a client that keeps no
		// status) for an archive whose packages carry more than one app's descriptor, which it cannot back up at all.
		// Creatio gives that code for other validation failures too, and only its localized message tells them apart,
		// so the messages quote Creatio's own reason. Every other refusal is the answer, a 404 included: CreateBackup
		// exists on every Creatio clio supports.
		private static bool IsAppInfoRefusal(SiteHttpResponse answer, out ErrorInfo errorInfo) =>
			ReadBackupVerdict(answer.Body, out errorInfo) == false && !answer.IsKnownFailureStatus && !answer.Redirected
				&& string.Equals(errorInfo?.ErrorCode, AppInfoRefusalErrorCode, StringComparison.Ordinal);

		// Creatio answers a failed backup with success:false - HTTP 200 when the backup threw, 403 without the
		// rights to run it - and the client hands that body back without throwing, so the answer itself decides.
		private bool AcceptBackupAnswer(SiteHttpResponse answer) {
			bool? success = ReadBackupVerdict(answer.Body, out ErrorInfo errorInfo);
			if (success == true && !answer.IsKnownFailureStatus && !answer.Redirected) {
				_logger.WriteLine("Backup completed");
				return true;
			}
			SiteResponseCapture.RecordRefusal(answer);
			// A redirected answer proves nothing, so a success:false in it is not presented as Creatio's reason.
			_logger.WriteError(success == false && !answer.Redirected
				? "Package installation failed: the backup could not be created: " + DescribeBackupError(errorInfo)
				: DescribeUnconfirmedBackup(answer, success));
			return false;
		}

		// The service's verdict: the boolean "success" of a JSON object, or null when the body carries none - an
		// empty body, a page, or JSON without it. clio's BaseResponse cannot tell a missing "success" from false.
		private static bool? ReadBackupVerdict(string body, out ErrorInfo errorInfo) {
			errorInfo = null;
			if (string.IsNullOrWhiteSpace(body)) {
				return null;
			}
			JObject envelope;
			try {
				envelope = JToken.Parse(body) as JObject;
			}
			catch (JsonException) {
				return null;
			}
			if (envelope?.GetValue("success", StringComparison.OrdinalIgnoreCase) is not
				{ Type: JTokenType.Boolean } success) {
				return null;
			}
			if (envelope.GetValue("errorInfo", StringComparison.OrdinalIgnoreCase) is JObject error) {
				errorInfo = new ErrorInfo {
					ErrorCode = ReadText(error, "errorCode"),
					Message = ReadText(error, "message")
				};
			}
			return success.Value<bool>();
		}

		private static string ReadText(JObject owner, string name) =>
			owner.GetValue(name, StringComparison.OrdinalIgnoreCase) is { Type: JTokenType.String } value
				&& !string.IsNullOrWhiteSpace(value.Value<string>())
				? value.Value<string>()
				: null;

		private static string DescribeBackupError(ErrorInfo errorInfo) =>
			(errorInfo?.Message, errorInfo?.ErrorCode) switch {
				({ } message, { } code) => $"{message} [{code}]",
				({ } message, null) => message,
				(null, { } code) => code,
				_ => "the environment answered success:false and gave no reason"
			};

		private static string DescribeUnconfirmedBackup(SiteHttpResponse answer, bool? success) {
			string what = DescribeUnconfirmedAnswer(answer, success);
			return $"Package installation failed: the backup was not confirmed - {what}, so the package was not "
				+ "installed.";
		}

		private static string DescribeUnconfirmedAnswer(SiteHttpResponse answer, bool? success) {
			if (answer.Redirected) {
				// SiteHttpResponse.Redirected: the answer may be to a request the client sent after a redirect.
				return "the environment answered the backup request only after a redirect, which proves nothing "
					+ "about it";
			}
			if (success == true) {
				return $"the environment answered the backup request with HTTP {answer.StatusCode}, although its body "
					+ "reports success";
			}
			if (answer.IsKnownFailureStatus) {
				return $"the environment answered the backup request with HTTP {answer.StatusCode} and no service "
					+ "response";
			}
			string status = answer.StatusCode is int code ? $" (HTTP {code})" : string.Empty;
			return $"the environment's answer to the backup request{status} is not a service response";
		}

		protected virtual string GetInstallLog(IApplicationClient session, EnvironmentSettings environmentSettings) {
			return _applicationLogProvider.GetInstallationLog(session, environmentSettings);
		}

		private string GetLogDiff(string currentLog, string completeLog) {
			currentLog ??= string.Empty;
			return string.IsNullOrWhiteSpace(completeLog)
				? string.Empty
				: ((completeLog.Length > currentLog.Length) ? completeLog.Substring(currentLog.Length) : String.Empty);
		}

		private string ListenForLogs(CancellationToken cancellationToken, IApplicationClient session,
			EnvironmentSettings environmentSettings, string initialLogContent) {
			var currentLogContent = initialLogContent ?? string.Empty;
			while (!cancellationToken.IsCancellationRequested) {
				try {
					var completeLog = GetInstallLog(session, environmentSettings);
					var output = GetLogDiff(currentLogContent, completeLog);
					if (!string.IsNullOrWhiteSpace(output)) {
						_logger.Write(output);
						currentLogContent = completeLog;
						if (!string.IsNullOrWhiteSpace(_reportPath))
							SaveLogFile(currentLogContent, _reportPath);
					}
					cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(3));
				} catch {}
			}
			return currentLogContent;
		}

		/// <summary>
		/// Logs every schema the platform skipped because it was edited on the environment, plus a closing
		/// summary. These are warnings: the installation itself ran, the element was simply left alone.
		/// </summary>
		/// <param name="currentInstallLog">Installation log produced by the current run.</param>
		private void ReportLocallyModifiedSchemas(string currentInstallLog) {
			IReadOnlyList<string> lines = InstallLogAnalyzer.GetLocallyModifiedSchemaLines(currentInstallLog);
			if (lines.Count == 0) {
				return;
			}
			foreach (string line in lines) {
				_logger.WriteWarning(line);
			}
			IReadOnlyList<string> names = InstallLogAnalyzer.GetLocallyModifiedSchemaNames(currentInstallLog);
			string schemaList = names.Count > 0 ? string.Join(", ", names) : "see the messages above";
			_logger.WriteWarning(
				$"{lines.Count} schema(s) skipped because they were modified locally: {schemaList}. " +
				"Resolve the conflict on the environment and mark the elements as unchanged to install them.");
		}

		/// <summary>
		/// Determines whether the log window handed to the classification really is this run's output.
		/// </summary>
		/// <param name="initialInstallLog">Log read from the environment before the installation started.</param>
		/// <param name="completeInstallLog">Log read from the environment after the installation returned.</param>
		/// <returns><c>true</c> when the final log demonstrably extends the initial one.</returns>
		/// <remarks>
		/// <see cref="GetLogDiff"/> is a length subtraction, so it only yields this run's output when the
		/// final log actually starts with the initial one. Two things break that. First,
		/// <see cref="IApplicationLogProvider"/> swallows every failure of the log request and answers with
		/// an empty string, and an empty initial log makes the subtraction return the environment's WHOLE
		/// shared history. Second, the endpoint sometimes hands back an HTML error page ("500 - Internal
		/// Server Error") in place of the log, and that body reaches clio as log content rather than as a
		/// failure - observed repeatedly on Creatio 10.1.725 while measuring GH-1299, including during the
		/// runs that verified this fix. Either shape makes the classification read a completion marker and
		/// a skip line that this run never wrote. Refusing the downgrade then keeps the pre-classification
		/// outcome, which is the safe direction.
		/// </remarks>
		private static bool IsLogWindowOfThisRun(string initialInstallLog, string completeInstallLog) =>
			!string.IsNullOrEmpty(initialInstallLog)
			&& completeInstallLog != null
			&& completeInstallLog.StartsWith(initialInstallLog, StringComparison.Ordinal);

		/// <summary>
		/// Decides whether a failure reported by the installation service is in fact a completed
		/// installation that carries no evidence of anything failing beyond a locally modified schema.
		/// </summary>
		/// <param name="response">Deserialized service response; may be <c>null</c>.</param>
		/// <param name="currentInstallLog">Installation log produced by the current run.</param>
		/// <param name="logWindowIsOfThisRun">
		/// Whether <paramref name="currentInstallLog"/> was proven to be this run's own output; see
		/// <see cref="IsLogWindowOfThisRun"/>. The downgrade is refused when it was not.
		/// </param>
		/// <returns><c>true</c> when the run must be treated as a success with warnings.</returns>
		/// <remarks>
		/// The platform answers <c>success:false</c> with the generic message "Packages installation failed"
		/// for a run that only skipped locally modified schemas, which used to make clio exit non-zero after
		/// an installation that actually finished. The decision itself lives in
		/// <see cref="InstallLogAnalyzer.ShouldTreatAsSuccess"/> so that it is testable without a server; an
		/// invalid archive is excluded here as well, because that failure is reported through the log rather
		/// than through <c>errorInfo</c> and must keep its dedicated exit code.
		/// </remarks>
		private bool TryDowngradeReportedFailure(BaseResponse response, string currentInstallLog,
			bool logWindowIsOfThisRun) {
			if (!logWindowIsOfThisRun) {
				_logger.WriteWarning(
					"The installation log could not be attributed to this run, so the reported failure is "
					+ "kept. Re-run the command to get a usable log.");
				return false;
			}
			if (IsInvalidGZipArchiveFailure(response, currentInstallLog)
				|| !InstallLogAnalyzer.ShouldTreatAsSuccess(response, currentInstallLog, CheckLogsOnSuccessMessage)) {
				return false;
			}
			_logger.WriteWarning(
				"The installation service reported a failure, but the installation finished and the only "
				+ "problem reported in this run's log was a locally modified schema. Treating the "
				+ "installation as successful.");
			return true;
		}

		protected abstract string GetRequestData(string fileName, PackageInstallOptions packageInstallOptions);

		private SiteHttpResponse InstallPackageOnServer(IApplicationClient session, string fileName,
			EnvironmentSettings environmentSettings, PackageInstallOptions packageInstallOptions) {
			string installUrl = packageInstallOptions == null
				? InstallUrl
				: InstallWithOptionsUrl;
			return SiteCall.Post(session, GetCompleteUrl(installUrl, environmentSettings),
				GetRequestData(fileName, packageInstallOptions), Timeout.Infinite);
		}

		// The install answer as an envelope, or null when the service gave no verdict of its own. A body that is not
		// JSON fails the installation: with a failure status the client kept (a gateway or error page) it is read as
		// no verdict and reported as such; with an unknown status the parser's exception leaves as before. Either
		// way it is recorded as the site's answer first.
		private static BaseResponse ReadInstallResponse(SiteHttpResponse answer) {
			try {
				BaseResponse response = JsonConvert.DeserializeObject<BaseResponse>(answer.Body);
				// JSON without the service's success flag under a failure status is a gateway's, not a verdict: read
				// as one, its missing flag would be a refusal the log could even turn into a success.
				if (answer.IsKnownFailureStatus && !DataServiceResponse.StatesSuccess(answer.Body)) {
					SiteResponseCapture.RecordRefusal(answer);
					return null;
				}
				return response;
			}
			catch (JsonException) when (answer.IsKnownFailureStatus) {
				SiteResponseCapture.RecordRefusal(answer);
				return null;
			}
			catch (JsonException) {
				SiteResponseCapture.RecordRefusal(answer);
				throw;
			}
		}

		// The failure line for a failure status that came with no verdict of the service. Only a refusal without
		// processing (the request is sent once) proves the package was not installed. A 5xx is not confirmed
		// either way: a gateway can answer an installation that runs longer than its timeout while Creatio goes on
		// with it. Any other 3xx or 4xx can come from the service itself, so it is not proof either. Even a proven
		// refusal leaves the upload and backup that ran before it, so the call's side effect stays unknown.
		private static string DescribeUnconfirmedInstall(SiteHttpResponse answer) {
			if (answer.IsRefusedWithoutProcessing) {
				return $"Package installation failed: the environment refused the installation request without "
					+ $"processing it (HTTP {answer.StatusCode}), so the package was not installed.";
			}
			return answer.StatusCode >= 500
				? $"Package installation failed: not confirmed - the environment answered the installation request "
					+ $"with HTTP {answer.StatusCode} and no service response, so the installation may have failed or may "
					+ "still be running. Check the environment (its installation log, or list-packages) before installing "
					+ "again."
				: $"Package installation failed: the environment refused the installation request with HTTP "
					+ $"{answer.StatusCode} and no service response, which does not prove nothing was installed. Check "
					+ "the environment (its installation log, or list-packages) before installing again.";
		}

		private static bool ContainsInvalidGZipArchiveException(string value) =>
			!string.IsNullOrWhiteSpace(value)
			&& value.IndexOf(InvalidGZipArchiveExceptionTypeName, StringComparison.OrdinalIgnoreCase) >= 0;

		private static bool IsInvalidGZipArchiveFailure(BaseResponse response, string installLog) =>
			ContainsInvalidGZipArchiveException(response?.ErrorInfo?.ErrorCode)
			|| ContainsInvalidGZipArchiveException(response?.ErrorInfo?.Message)
			|| ContainsInvalidGZipArchiveException(response?.ErrorInfo?.StackTrace)
			|| ContainsInvalidGZipArchiveException(installLog);

		private static string GetInvalidGZipArchiveMessage(BaseResponse response, string installLog) =>
			response?.ErrorInfo?.Message
			?? GetInvalidGZipArchiveLogLine(installLog)
			?? "The package archive is invalid or corrupted.";

		private static string GetInvalidGZipArchiveLogLine(string installLog) {
			if (string.IsNullOrWhiteSpace(installLog)) {
				return null;
			}
			using var reader = new StringReader(installLog);
			string line;
			while ((line = reader.ReadLine()) != null) {
				if (ContainsInvalidGZipArchiveException(line)) {
					return line.Trim();
				}
			}
			return null;
		}

		// The failure line for an installation request that got no answer at all: a timeout, or a connection that broke
		// after the request may have gone out. The log is only a hint here: everyone who installs on the environment
		// writes to it, so even a finished installation in it does not prove that this one finished.
		private static string DescribeUnansweredInstall(Exception failure, string initialInstallLog,
			string completeInstallLog) {
			string hint = string.Empty;
			if (IsLogWindowOfThisRun(initialInstallLog, completeInstallLog)) {
				hint = InstallLogAnalyzer.IsInstallationCompleted(completeInstallLog.Substring(initialInstallLog.Length))
					? " Its installation log shows that an installation finished after this one started, which is not "
						+ "proof: everyone who installs on the environment writes to that log."
					: " Its installation log does not show the end of an installation yet.";
			}
			return "Package installation failed: not confirmed - the environment did not answer the installation request "
				+ $"({ObjectRightsSupport.DisplayFailure(failure)}), so the installation may have failed or may still be "
				+ $"running.{hint} Check the environment (its installation log, or list-packages) before installing again.";
		}

		// The answer of the installation request, or the failure that left it without one. Any other failure leaves as
		// before.
		private (SiteHttpResponse Answer, Exception Unanswered) SendInstallRequest(IApplicationClient session,
			string fileName, EnvironmentSettings environmentSettings, PackageInstallOptions packageInstallOptions) {
			try {
				return (InstallPackageOnServer(session, fileName, environmentSettings, packageInstallOptions), null);
			}
			catch (Exception exception) when (ObjectRightsSupport.LeavesOutcomeUnknown(exception)
				&& !WasNeverSent(exception)) {
				return (null, exception);
			}
		}

		// A failure while the connection was being made - the host did not resolve, the connection or its TLS
		// handshake failed, the proxy refused the tunnel - so the request never reached the environment. The
		// transport marks these with HttpRequestError; the socket errors cover a fault raised without it.
		private static bool WasNeverSent(Exception exception) {
			for (Exception current = exception; current is not null; current = current.InnerException) {
				if (current is AggregateException aggregate) {
					return aggregate.Flatten().InnerExceptions.All(WasNeverSent);
				}
				if (current is System.Net.Http.HttpRequestException {
						HttpRequestError: System.Net.Http.HttpRequestError.NameResolutionError
							or System.Net.Http.HttpRequestError.ConnectionError
							or System.Net.Http.HttpRequestError.SecureConnectionError
							or System.Net.Http.HttpRequestError.ProxyTunnelError
					}
					|| current is System.Net.Sockets.SocketException {
						SocketErrorCode: System.Net.Sockets.SocketError.ConnectionRefused
							or System.Net.Sockets.SocketError.HostNotFound
							or System.Net.Sockets.SocketError.TryAgain
							or System.Net.Sockets.SocketError.NetworkUnreachable
							or System.Net.Sockets.SocketError.HostUnreachable
					}) {
					return true;
				}
			}
			return false;
		}

		private (bool Success, string Log, bool Answered) InstallPackageOnServerWithLogListener(
			IApplicationClient session, string fileName, EnvironmentSettings environmentSettings,
			PackageInstallOptions packageInstallOptions) {
			_logger.WriteLine($"Install {fileName} ...");
			_logger.WriteLine("Installation log:");
			var initialInstallLog = GetInstallLog(session, environmentSettings) ?? string.Empty;
			using var cancellationTokenSource = new CancellationTokenSource();
			var log = initialInstallLog;
			var task = Task.Factory.StartNew(
				() => log = ListenForLogs(cancellationTokenSource.Token, session, environmentSettings,
					initialInstallLog));
			SiteHttpResponse answer;
			Exception unanswered;
			try {
				(answer, unanswered) =
					SendInstallRequest(session, fileName, environmentSettings, packageInstallOptions);
			}
			finally {
				cancellationTokenSource.Cancel();
				task.GetAwaiter().GetResult();
			}
			BaseResponse response = unanswered is null ? ReadInstallResponse(answer) : null;
			var completeInstallLog = GetInstallLog(session, environmentSettings) ?? string.Empty;
			if (string.IsNullOrWhiteSpace(completeInstallLog)) {
				_logger.WriteWarning(
					"The installation log could not be read after the installation, so its last lines may be missing here.");
			}
			// What the report file keeps: the last log that was read, when the final read gave none.
			string reportedLog = string.IsNullOrWhiteSpace(completeInstallLog) ? log : completeInstallLog;
			var currentInstallLog = GetLogDiff(initialInstallLog, completeInstallLog);
			if (unanswered is not null) {
				_logger.Write(GetLogDiff(log, completeInstallLog));
				ReportLocallyModifiedSchemas(currentInstallLog);
				_logger.WriteError(DescribeUnansweredInstall(unanswered, initialInstallLog, completeInstallLog));
				return (false, reportedLog, false);
			}
			bool successLog = true;
			if (CheckLogsOnSuccessMessage) {
				successLog = InstallLogAnalyzer.IsSuccessMessagePresent(completeInstallLog);
			}
			_logger.Write(GetLogDiff(log, completeInstallLog));
			// A non-2xx status the client kept is a failure even with an empty body, which alone reads as success. With
			// no verdict of the service (an empty body or a page), the log is not used to turn it into a success: the
			// log window is bounded by time, not by this run, so it cannot prove this installation finished.
			bool noServiceVerdict = response == null && answer.IsKnownFailureStatus;
			bool answerAccepted = (response == null || response.Success) && !answer.IsKnownFailureStatus;
			var success = answerAccepted && successLog;
			if (!success && (response is { Success: false } || answer.IsKnownFailureStatus)) {
				// Only when the site's own answer failed the installation, not when the log check alone did.
				// Recorded before the invalid-archive throw below; a failure the log then downgrades to success is
				// never reported, because only a failed call carries site-response.
				SiteResponseCapture.RecordRefusal(answer);
			}
			ReportLocallyModifiedSchemas(currentInstallLog);
			if (ThrowInvalidGZipArchiveInstallException && !success
				&& IsInvalidGZipArchiveFailure(response, currentInstallLog)) {
				SaveLogFile(reportedLog, _reportPath);
				throw new InvalidGZipArchiveInstallException(
					GetInvalidGZipArchiveMessage(response, currentInstallLog));
			}
			if (!success && !noServiceVerdict) {
				success = TryDowngradeReportedFailure(response, currentInstallLog,
					IsLogWindowOfThisRun(initialInstallLog, completeInstallLog));
			}
			if (!success) {
				_logger.WriteError(noServiceVerdict
					? DescribeUnconfirmedInstall(answer)
					: "Package installation failed: "
						+ InstallLogAnalyzer.DescribeFailure(response, currentInstallLog, successLog));
			}
			// A gateway's 5xx without a verdict can come while the installation still runs, like no answer at all.
			return (success, reportedLog, !(noServiceVerdict && answer.StatusCode >= 500));
		}

		// One session carries every request of the installation. Installation state (uploaded archive, temp
		// files, log) is kept per node, and on a web farm only a session holding StickySession is routed to the
		// design node - so the guard obtains the cookie before the first upload chunk, and upload, backup,
		// install, log reads and restart all reuse that session instead of logging in again on a common node.
		private (bool, string) InstallPackedPackage(string filePath, EnvironmentSettings environmentSettings,
			PackageInstallOptions packageInstallOptions, bool createBackup, bool allowPackagesOnlyBackup) {
			using IOwnedApplicationClient session = CreateApplicationClient(environmentSettings);
			_designNodeSessionGuard.Prepare(session, environmentSettings);
			string packageName = UploadPackage(session, filePath, environmentSettings);
			string packageCode = packageName.Split('.')[0];
			_logger.WriteInfo($"{environmentSettings.Uri}");
			if (createBackup
					&& !CreateBackupPackage(session, packageCode, filePath, environmentSettings, allowPackagesOnlyBackup)) {
				return (false,
					"The backup before the installation was not confirmed, so the package was not installed.");
			}
			if (!createBackup) {
				_logger.WriteInfo("Package backup skipped.");
			}
			(bool success, string logText, bool answered) =
				InstallPackageOnServerWithLogListener(session, packageName, environmentSettings,
					packageInstallOptions);
			if (!answered) {
				// The installation may still be running, so this installation sends nothing more to the environment.
				return (false, logText);
			}
			if (DeveloperModeEnabled(environmentSettings)) {
				UnlockMaintainerPackageInternal(environmentSettings);
			}
			if (success && (DeveloperModeEnabled(environmentSettings) || environmentSettings.IsNetCore)) {
				try {
					_application.Restart(session, environmentSettings);
				} catch (Exception ex) {
					_logger.WriteLine($"Error while restarting application: {ex.Message}");
				}
				// A restart whose answer was lost (a connection reset by the stopping node) still happened, so the
				// wait runs either way. Outside a web farm it returns at once; on a farm whose design node never
				// stopped it ends with the confirmation after the shutdown window.
				try {
					_designNodeSessionGuard.WaitForRestartedDesignNode(session, environmentSettings);
				} catch (Exception ex) {
					_logger.WriteWarning(
						$"Could not wait for the design node of the web farm after the restart: {ex.Message}");
				}
			}
			return (success, logText);
		}

		private (bool, string) InstallPackageFromFolder(string packageFolderPath,
			EnvironmentSettings environmentSettings, PackageInstallOptions packageInstallOptions, bool createBackup,
			bool allowPackagesOnlyBackup) {
			var packedFilePath = $"{packageFolderPath}.gz";
			_packageArchiver.Pack(packageFolderPath, packedFilePath, false, true);
			bool success = false;
			string logText;
			try {
				(success, logText) = InstallPackedPackage(packedFilePath, environmentSettings, packageInstallOptions,
					createBackup, allowPackagesOnlyBackup);
			} finally {
				_fileSystem.DeleteFile(packedFilePath);
			}
			return (success, logText);
		}

		private (bool, string) InstallPackage(string packagePackedFileOrFolderPath,
			EnvironmentSettings environmentSettings, PackageInstallOptions packageInstallOptions, bool createBackup,
			bool allowPackagesOnlyBackup) {
			bool success = false;
			string logText = null;
			if (_fileSystem.ExistsFile(packagePackedFileOrFolderPath)) {
				(success, logText) =
					InstallPackedPackage(packagePackedFileOrFolderPath, environmentSettings, packageInstallOptions,
						createBackup, allowPackagesOnlyBackup);
			} else if (_fileSystem.ExistsDirectory(packagePackedFileOrFolderPath)) {
				(success, logText) = InstallPackageFromFolder(packageFolderPath: packagePackedFileOrFolderPath,
					environmentSettings, packageInstallOptions, createBackup, allowPackagesOnlyBackup);
			} else {
				_logger.WriteLine($"Specified package not found by path {packagePackedFileOrFolderPath}");
			}
			return (success, logText);
		}

		#endregion

		#region Methods: Protected

		protected bool InternalInstall(string packagePath, EnvironmentSettings environmentSettings = null,
			PackageInstallOptions packageInstallOptions = null, string reportPath = null, bool createBackup = true,
			bool allowPackagesOnlyBackup = false) {
			environmentSettings ??= _environmentSettings;
			packagePath = _fileSystem.GetCurrentDirectoryIfEmpty(packagePath);
			_reportPath = reportPath;
			(bool success, string logText) = InstallPackage(packagePath, environmentSettings, packageInstallOptions,
				createBackup, allowPackagesOnlyBackup);
			SaveLogFile(logText, reportPath);
			return success;
		}

		#endregion

	}
}
