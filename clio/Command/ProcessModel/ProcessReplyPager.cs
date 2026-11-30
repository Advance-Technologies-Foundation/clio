using System;
using System.Collections.Generic;
using Clio.Command.McpServer;

namespace Clio.Command.ProcessModel;

/// <summary>
/// ENG-108230: cuts a <c>describe-business-process</c> reply that is over the inline line into consecutive parts,
/// each of which - with the marker message that travels in front of it - fits
/// <see cref="ProcessDigest.AutoSummaryThresholdBytes"/> as the tool reply the agent reads.
/// </summary>
/// <remarks>
/// <para>
/// The parts are SLICES of the exact reply text, not smaller documents: appended in order they are the reply,
/// character for character. That is the one shape that also pages a single element larger than a part (a long
/// script task), that makes "nothing was lost" a string equality, and that cannot be mistaken for the whole
/// graph - a slice does not parse.
/// </para>
/// <para>
/// A part ends where an array item ends - an element, a flow, a parameter, a value of a nested list - when such a
/// boundary lies within <see cref="MaxBoundarySlackChars"/> of the last character that fits, and at that character
/// otherwise: a hard cut, which never splits a surrogate pair. The slack is small because a caller appends the
/// slices before it parses anything, so a tidy cut buys it little, while every byte a part leaves unused can cost
/// one more call: the 34 KB graph of a measured CAADT run is two parts this way and was three when a part ended on
/// the last whole element that fit.
/// </para>
/// </remarks>
internal static class ProcessReplyPager {

	/// <summary>
	/// The most characters a part gives up to end on an array item boundary. Small on purpose: every character a part
	/// leaves unused can cost one more call, and a caller appends the slices before it parses anything.
	/// </summary>
	internal const int MaxBoundarySlackChars = 128;

	/// <summary>The first part count the marker is reserved for; widened while the reply needs more parts.</summary>
	private const int InitialWidestPartCount = 9;

	/// <summary>
	/// Cuts <paramref name="text"/> into the parts that page it.
	/// </summary>
	/// <param name="text">The whole reply text.</param>
	/// <param name="marker">
	/// The marker message of part <c>part</c> of <c>parts</c>. It must not get longer when either number gets
	/// smaller at the same digit count: the parts are sized against the widest marker the count can need.
	/// </param>
	/// <param name="reservedBytes">
	/// Bytes of the inline line that messages written beside the reply take - the argument-alias warnings a tool
	/// adds - so the reply and they together stay within it.
	/// </param>
	/// <returns>One part - <paramref name="text"/> itself - when it fits unmarked; otherwise two or more.</returns>
	internal static IReadOnlyList<string> Paginate(string text, Func<int, int, string> marker, int reservedBytes = 0) {
		if (FitsUnmarked(text, reservedBytes)) {
			return [text];
		}
		List<int> boundaries = ArrayItemBoundaries(text);
		int widest = InitialWidestPartCount;
		while (true) {
			string last = marker(widest, widest);
			string inner = marker(widest - 1, widest);
			string reserved = McpResultSize.OfCommandReply(last, string.Empty)
				>= McpResultSize.OfCommandReply(inner, string.Empty) ? last : inner;
			List<string> parts = Cut(text, reserved, boundaries, reservedBytes);
			if (parts.Count <= widest) {
				return parts;
			}
			widest = (widest * 10) + 9;
		}
	}

	/// <summary>Whether <paramref name="text"/> fits the inline line as a reply of its own, with no marker.</summary>
	internal static bool FitsUnmarked(string text, int reservedBytes = 0) =>
		text.Length <= ProcessDigest.AutoSummaryThresholdBytes - reservedBytes
		&& McpResultSize.OfCommandReply(text) <= ProcessDigest.AutoSummaryThresholdBytes - reservedBytes;

	private static List<string> Cut(string text, string reservedMarker, List<int> boundaries, int reservedBytes) {
		List<string> parts = [];
		int start = 0;
		int boundaryIndex = 0;
		while (start < text.Length) {
			int end = LongestFit(text, start, reservedMarker, reservedBytes);
			if (end < text.Length) {
				while (boundaryIndex < boundaries.Count && boundaries[boundaryIndex] <= start) {
					boundaryIndex++;
				}
				end = PreferItemBoundary(boundaries, boundaryIndex, start, end);
			}
			parts.Add(text[start..end]);
			start = end;
		}
		return parts;
	}

	// The largest end such that text[start..end] fits beside the marker; at least one character (two for a
	// surrogate pair), so a marker that left no room could not stall the cut.
	private static int LongestFit(string text, int start, string reservedMarker, int reservedBytes) {
		bool Fits(int end) => McpResultSize.OfCommandReply(reservedMarker, text[start..end])
			<= ProcessDigest.AutoSummaryThresholdBytes - reservedBytes;
		// A reply is never shorter in bytes than the text it carries in characters.
		int high = Math.Min(text.Length, start + ProcessDigest.AutoSummaryThresholdBytes);
		if (Fits(high)) {
			return high;
		}
		int low = start;
		while (high - low > 1) {
			int middle = low + ((high - low) / 2);
			if (Fits(middle)) {
				low = middle;
			} else {
				high = middle;
			}
		}
		int end = Math.Max(low, start + 1);
		if (end < text.Length && char.IsHighSurrogate(text[end - 1])) {
			end = end - 1 > start ? end - 1 : end + 1;
		}
		return end;
	}

	// The latest item boundary within MaxBoundarySlackChars of the end of what fits; the end itself when there is none.
	private static int PreferItemBoundary(List<int> boundaries, int from, int start, int end) {
		int latest = -1;
		for (int index = from; index < boundaries.Count && boundaries[index] <= end; index++) {
			latest = index;
		}
		return latest >= 0 && boundaries[latest] > start && end - boundaries[latest] <= MaxBoundarySlackChars
			? boundaries[latest]
			: end;
	}

	// Every position right after a comma that separates two items of a JSON array. Text that is not JSON yields
	// whatever its brackets suggest, which only moves where a part ends.
	private static List<int> ArrayItemBoundaries(string text) {
		List<int> boundaries = [];
		Stack<bool> inArray = new();
		bool inString = false;
		for (int index = 0; index < text.Length; index++) {
			char current = text[index];
			if (inString) {
				if (current == '\\') {
					index++;
				} else if (current == '"') {
					inString = false;
				}
				continue;
			}
			switch (current) {
				case '"':
					inString = true;
					break;
				case '[':
					inArray.Push(true);
					break;
				case '{':
					inArray.Push(false);
					break;
				case ']' or '}' when inArray.Count > 0:
					inArray.Pop();
					break;
				case ',' when inArray.Count > 0 && inArray.Peek():
					boundaries.Add(index + 1);
					break;
			}
		}
		return boundaries;
	}
}
