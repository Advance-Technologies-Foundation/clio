using System;
using System.Collections.Concurrent;

namespace Clio.Command.McpServer.Tools;

/// <summary>
/// Whether an OData entity's key is a GUID, remembered for each entity collection for the life of the process.
/// </summary>
/// <remarks>
/// odata-create sends its own Id with a row that has none only when the entity's key is a GUID, and the only source of
/// the key type is the service-root <c>$metadata</c>, a multi-megabyte document. Remembering the answer keeps that read
/// to the first batch of each entity instead of every batch. A key type does not change for the life of an entity, so
/// a read answer is never evicted. A read that failed is remembered for <see cref="ODataKeyTypeCache.UnreadableRetryAfter"/>
/// only, so a site whose <c>$metadata</c> is slow or refused does not cost every batch another read, and a passing
/// failure does not turn clio's own Id off for good.
/// </remarks>
public interface IODataKeyTypeCache {

	/// <summary>Whether the key of the entity behind <paramref name="collectionUrl"/> is known to be a GUID.</summary>
	/// <param name="collectionUrl">The entity's collection URL, which names both the service and the entity.</param>
	/// <returns>
	/// The remembered answer; <see langword="false"/> while a failed read is remembered; <see langword="null"/> when the
	/// key type should be read.
	/// </returns>
	bool? IsGuidKey(string collectionUrl);

	/// <summary>Remembers what <c>$metadata</c> declared for the key of the entity behind <paramref name="collectionUrl"/>.</summary>
	/// <param name="collectionUrl">The entity's collection URL, which names both the service and the entity.</param>
	/// <param name="isGuidKey">Whether the key is declared <c>Edm.Guid</c>.</param>
	void Remember(string collectionUrl, bool isGuidKey);

	/// <summary>Remembers, for a while, that the key type of the entity behind <paramref name="collectionUrl"/> could not be read.</summary>
	/// <param name="collectionUrl">The entity's collection URL, which names both the service and the entity.</param>
	void RememberUnreadable(string collectionUrl);
}

/// <inheritdoc />
/// <param name="time">The clock for a failed read's wait; the system clock when not given.</param>
public sealed class ODataKeyTypeCache(TimeProvider? time = null) : IODataKeyTypeCache {

	/// <summary>How long a failed key-type read stands before the next batch reads <c>$metadata</c> again.</summary>
	public static readonly TimeSpan UnreadableRetryAfter = TimeSpan.FromMinutes(5);

	private readonly TimeProvider _time = time ?? TimeProvider.System;
	private readonly ConcurrentDictionary<string, bool> _guidKeys = new(StringComparer.Ordinal);
	private readonly ConcurrentDictionary<string, long> _unreadableSince = new(StringComparer.Ordinal);

	/// <inheritdoc />
	public bool? IsGuidKey(string collectionUrl) {
		if (_guidKeys.TryGetValue(collectionUrl, out bool isGuidKey)) {
			return isGuidKey;
		}
		if (!_unreadableSince.TryGetValue(collectionUrl, out long failedAt)) {
			return null;
		}
		if (_time.GetElapsedTime(failedAt) < UnreadableRetryAfter) {
			return false;
		}
		_unreadableSince.TryRemove(new(collectionUrl, failedAt));
		return null;
	}

	/// <inheritdoc />
	public void Remember(string collectionUrl, bool isGuidKey) {
		_guidKeys[collectionUrl] = isGuidKey;
		_unreadableSince.TryRemove(collectionUrl, out _);
	}

	/// <inheritdoc />
	public void RememberUnreadable(string collectionUrl) => _unreadableSince[collectionUrl] = _time.GetTimestamp();
}
