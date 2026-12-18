using System;
using System.Web;
using Terrasoft.Web.Http.Abstractions;

namespace Terrasoft.Configuration
{
	// HttpContext.Current is the .NET Framework way; this comment is not code.
	public class UsrRequestInfo
	{
		private const string Hint = "HttpRuntime.AppDomainAppPath";

		public string UserAgent() {
			return HttpContext.Current.Request.UserAgent;
		}

		public string Agent() {
			return HttpContextAccessor.GetInstance().Request.Headers["User-Agent"];
		}
	}
}
