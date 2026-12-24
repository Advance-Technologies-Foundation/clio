using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Clio.Package;

namespace Clio.Common.EntitySchema;

/// <summary>
/// Which failures of an optional schema read the caller may swallow and go on without its answer.
/// </summary>
internal static class BestEffortReadFailure
{
	/// <summary>
	/// Whether <paramref name="exception"/> is a transport, timeout or payload failure. The string
	/// <c>ExecutePostRequest</c> surfaces transport failures and timeouts wrapped in <see cref="AggregateException"/>,
	/// so the wrapper is unpacked; an expired session anywhere inside it never counts, so the caller still fails.
	/// </summary>
	internal static bool Is(Exception exception) {
		if (exception is AggregateException aggregate) {
			IReadOnlyCollection<Exception> inner = aggregate.Flatten().InnerExceptions;
			return inner.Count > 0 && inner.All(Is);
		}
		return exception is not SessionExpiredServiceResponseException
			and (InvalidOperationException
				or HttpRequestException
				or TaskCanceledException
				or JsonException
				or Newtonsoft.Json.JsonException);
	}
}
