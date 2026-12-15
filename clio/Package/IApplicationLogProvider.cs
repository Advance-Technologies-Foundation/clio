using Clio.Common;
using System;

namespace Clio.Package
{
	/// <summary>Reads the package installation log of a Creatio environment.</summary>
	public interface IApplicationLogProvider {

		/// <summary>Reads the installation log through the session of the running installation.</summary>
		/// <param name="applicationClient">
		/// The client of the installation. The log is kept per node, so on a web farm only the session that
		/// installs the package reads the log of the node that runs the installation.
		/// </param>
		/// <param name="environmentSettings">The environment the package is installed into.</param>
		/// <returns>The log content, or an empty string when the log could not be read: the request failed, or it was
		/// answered with an error status, an HTML page or a sign-in response instead of the log.</returns>
		string GetInstallationLog(IApplicationClient applicationClient, EnvironmentSettings environmentSettings);
	}

	public class ApplicationLogProvider: IApplicationLogProvider
	{
		private const string InstallLogUrl = @"/ServiceModel/PackageInstallerService.svc/GetLogFile";

		protected string GetCompleteUrl(string url, EnvironmentSettings environmentSettings) =>
	_serviceUrlBuilder.Build(url, environmentSettings);

		public ApplicationLogProvider(IServiceUrlBuilder serviceUrlBuilder)
        {
			_serviceUrlBuilder = serviceUrlBuilder;
		}

		private IServiceUrlBuilder _serviceUrlBuilder;

		public string GetInstallationLog(IApplicationClient applicationClient,
			EnvironmentSettings environmentSettings) {
			try {
				SiteHttpResponse answer = SiteCall.Get(applicationClient, GetCompleteUrl(InstallLogUrl, environmentSettings));
				return !answer.IsKnownFailureStatus && IsLog(answer.Body) ? answer.Body : string.Empty;
			} catch (Exception) { }
			return String.Empty;
		}

		// The string client returns the body for any HTTP status, so a page of the site or of a gateway arrives like a
		// log. Read as one, its length would be taken for log already shown and that much of the real log would be
		// skipped. The status rules out any error answer; the body checks cover a client that cannot keep it.
		private static bool IsLog(string answer) =>
			!TextUtilities.LooksLikeMarkup(answer) && !ReauthExecutor.IsSessionExpiredResponse(answer);
	}
}
