using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace Clio.Command.EntitySchemaDesigner;

/// <summary>
/// Cross-call cache of resolved profile cultures, keyed by the site and the user.
/// </summary>
/// <remarks>
/// Registered as a singleton so a resolved culture survives across MCP tool calls within one
/// server process (the per-environment resolver instances built by
/// <see cref="ICurrentUserCultureResolverFactory"/> all share this store). The caller builds the key from the
/// site and the credentials, because two users of one site can have different cultures.
/// </remarks>
public interface ICurrentUserCultureCache
{
	/// <summary>
	/// Returns a cached, non-expired resolution for the key, if present.
	/// </summary>
	/// <param name="key">The key of the site and the user.</param>
	/// <param name="resolution">The cached resolution when the method returns <c>true</c>.</param>
	/// <returns><c>true</c> on a live cache hit; otherwise <c>false</c>.</returns>
	bool TryGet(string key, [MaybeNullWhen(false)] out CultureResolution resolution);

	/// <summary>
	/// Stores a resolution for the key with the configured TTL.
	/// </summary>
	void Set(string key, CultureResolution resolution);
}

/// <summary>
/// Default <see cref="ICurrentUserCultureCache"/>: a <see cref="ConcurrentDictionary{TKey,TValue}"/>
/// with a <see cref="TimeProvider"/>-driven TTL (5 minutes, aligned with
/// the platform-version resolver precedent). Profile culture changes at login/profile time, not
/// within a session, so probing more often than once per TTL is pure overhead.
/// </summary>
public sealed class CurrentUserCultureCache : ICurrentUserCultureCache
{
	internal static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);

	private readonly TimeProvider _timeProvider;
	private readonly ConcurrentDictionary<string, CacheEntry> _cache;

	/// <summary>Initializes the cache with the supplied time provider.</summary>
	public CurrentUserCultureCache(TimeProvider timeProvider)
	{
		_timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
		_cache = new ConcurrentDictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);
	}

	/// <inheritdoc />
	public bool TryGet(string key, [MaybeNullWhen(false)] out CultureResolution resolution)
	{
		resolution = null;
		if (string.IsNullOrWhiteSpace(key))
		{
			return false;
		}

		if (_cache.TryGetValue(key, out CacheEntry? entry) && entry.ExpiresAt > _timeProvider.GetUtcNow())
		{
			resolution = entry.Resolution;
			return true;
		}

		return false;
	}

	/// <inheritdoc />
	public void Set(string key, CultureResolution resolution)
	{
		ArgumentNullException.ThrowIfNull(resolution);
		if (string.IsNullOrWhiteSpace(key))
		{
			return;
		}

		DateTimeOffset now = _timeProvider.GetUtcNow();
		// A renewed token is another key, so a server that runs for long would otherwise keep an entry per token.
		foreach (KeyValuePair<string, CacheEntry> expired in _cache.Where(entry => entry.Value.ExpiresAt <= now))
		{
			_cache.TryRemove(expired);
		}
		_cache[key] = new CacheEntry(resolution, now + CacheTtl);
	}

	private sealed record CacheEntry(CultureResolution Resolution, DateTimeOffset ExpiresAt);
}
