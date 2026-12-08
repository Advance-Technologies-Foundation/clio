using System;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// odata-create's key-type cache: a read answer stands for the life of the process, a failed read only for
/// <see cref="ODataKeyTypeCache.UnreadableRetryAfter"/>.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class ODataKeyTypeCacheTests {

	private const string AccountUrl = "http://creatio/0/odata/Account";
	private const string OtherSiteAccountUrl = "http://other/0/odata/Account";

	[Test]
	[Description("A key type nobody read yet is unknown, so the caller reads it")]
	public void IsGuidKey_ShouldBeUnknown_WhenNothingWasRemembered() {
		// Arrange
		ODataKeyTypeCache cache = new(new SteppedClock());

		// Act
		bool? isGuidKey = cache.IsGuidKey(AccountUrl);

		// Assert
		isGuidKey.Should().BeNull(because: "nothing was read for the entity yet");
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("A key type read from $metadata stands for the life of the process, and only for the collection it was read for")]
	public void IsGuidKey_ShouldGiveTheRememberedAnswer_ForThatCollectionOnly(bool isGuid) {
		// Arrange
		SteppedClock clock = new();
		ODataKeyTypeCache cache = new(clock);

		// Act
		cache.Remember(AccountUrl, isGuid);
		clock.Advance(TimeSpan.FromDays(1));

		// Assert
		cache.IsGuidKey(AccountUrl).Should().Be(isGuid, because: "a key type does not change for the life of an entity");
		cache.IsGuidKey(OtherSiteAccountUrl).Should().BeNull(because: "another site's entity of the same name was never read");
	}

	[Test]
	[Description("A failed read counts as no GUID key until the wait passes, and as unknown after it, so the next batch reads again")]
	public void IsGuidKey_ShouldHoldAFailedReadForTheWaitOnly() {
		// Arrange
		SteppedClock clock = new();
		ODataKeyTypeCache cache = new(clock);
		cache.RememberUnreadable(AccountUrl);

		// Act
		clock.Advance(ODataKeyTypeCache.UnreadableRetryAfter - TimeSpan.FromSeconds(1));
		bool? withinTheWait = cache.IsGuidKey(AccountUrl);
		clock.Advance(TimeSpan.FromSeconds(1));
		bool? afterTheWait = cache.IsGuidKey(AccountUrl);

		// Assert
		withinTheWait.Should().BeFalse(because: "a batch in the wait sends its rows as written instead of reading again");
		afterTheWait.Should().BeNull(because: "a passing failure must not turn clio's own Id off for good");
	}

	[Test]
	[Description("A key type read after a failure replaces the failure")]
	public void IsGuidKey_ShouldGiveTheReadAnswer_WhenAReadSucceedsAfterAFailure() {
		// Arrange
		ODataKeyTypeCache cache = new(new SteppedClock());
		cache.RememberUnreadable(AccountUrl);

		// Act
		cache.Remember(AccountUrl, true);

		// Assert
		cache.IsGuidKey(AccountUrl).Should().BeTrue(because: "the read answer is what the site declared");
	}

	/// <summary>A clock that moves only when a test moves it.</summary>
	private sealed class SteppedClock : TimeProvider {
		private long _ticks;

		public override long TimestampFrequency => TimeSpan.TicksPerSecond;

		public override long GetTimestamp() => _ticks;

		internal void Advance(TimeSpan by) => _ticks += by.Ticks;
	}
}
