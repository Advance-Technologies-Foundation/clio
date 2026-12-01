using System;
using System.Collections.Generic;
using System.Linq;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Clio.Command;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Command.McpServer.Tools.ProcessDesigner;
using Clio.Tests.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// ENG-100154: the short form of a named <c>get-tool-contract</c> lookup and the default rule that fits a
/// named lookup's reply inline.
/// </summary>
/// <remarks>
/// The rules are driven directly over synthetic contracts so each one is pinned on its own, and then over
/// the real catalog for the claims that matter to a caller: a sentence carrying a safety marker - in the
/// description or in a field description - is not lost to shortening, a hand-written list of known duties
/// survives independently of the marker pattern, and an explicit <c>detail=full</c> still returns everything.
/// </remarks>
[TestFixture]
[Property("Module", "McpServer")]
public sealed class ToolContractShortFormTests {

	private static readonly Func<string, bool> NothingDestructive = _ => false;
	private static readonly Func<string, bool> EverythingDestructive = _ => true;

	[Test]
	[Category("Unit")]
	[Description("A description within the bound is kept whole; a longer one is cut at the last sentence boundary inside the bound, never mid-sentence.")]
	public void BuildLead_Should_CutAtTheLastSentenceBoundaryInsideTheBound() {
		// Arrange
		string description = "First sentence. Second sentence. Third sentence is longer than the rest.";

		// Act
		string whole = ToolContractShortForm.BuildLead(description, description.Length);
		string cut = ToolContractShortForm.BuildLead(description, 40);

		// Assert
		whole.Should().Be(description, because: "a description that already fits is not touched");
		cut.Should().Be("First sentence. Second sentence.",
			because: "the lead ends on the last sentence that fits, so it never reads as a truncated thought");
	}

	[Test]
	[Category("Unit")]
	[Description("An abbreviation such as e.g. is not taken for a sentence end, the same rule the compact index uses.")]
	public void BuildLead_Should_NotBreakOnAnAbbreviation() {
		// Arrange
		string description = "Reads a value, e.g. a code. Then more text follows here.";

		// Act
		string lead = ToolContractShortForm.BuildLead(description, 30);

		// Assert
		lead.Should().Be("Reads a value, e.g. a code.",
			because: "cutting after 'e.g.' would end the lead mid-example");
	}

	[Test]
	[Category("Unit")]
	[Description("When even the first sentence is longer than the bound, the lead is cut at a word boundary and marked with an ellipsis.")]
	public void BuildLead_Should_CutAtAWordBoundary_WhenTheFirstSentenceIsTooLong() {
		// Arrange
		string description = "One very long first sentence without any break at all until here.";

		// Act
		string lead = ToolContractShortForm.BuildLead(description, 20);

		// Assert
		lead.Should().Be("One very long first…",
			because: "a cut inside a word would be unreadable, and the ellipsis says the sentence goes on");
	}

	[Test]
	[Category("Unit")]
	[Description("The short form keeps what a caller decides at call time with - required list, validators, error codes, preconditions, flows - and leaves out the description tail and the examples, saying so.")]
	public void Shorten_Should_KeepTheCallTimeContract_AndSayWhatItLeftOut() {
		// Arrange
		ToolContractDefinition full = BuildContract("probe-tool", descriptionSentences: 200, examples: 3);

		// Act
		ToolContractDefinition shortForm = ToolContractShortForm.Shorten(full, destructive: true);

		// Assert
		shortForm.Detail.Should().Be(ToolContractShortForm.ShortDetail,
			because: "a short contract must say that it is short, or a caller reads an omission as an absence");
		shortForm.FullContractBytes.Should().Be(ToolContractShortForm.MeasureBytes(full),
			because: "the caller is told what the full form would cost before deciding to ask for it");
		shortForm.InputSchema.Required.Should().Equal(full.InputSchema.Required,
			because: "the required list is what the call has to satisfy");
		shortForm.InputSchema.Validators.Should().BeEquivalentTo(full.InputSchema.Validators,
			because: "validators carry the refusal codes a caller plans around");
		shortForm.ErrorContract.Should().BeEquivalentTo(full.ErrorContract,
			because: "the refusal codes are part of the short form by definition");
		shortForm.Preconditions.Should().Equal(full.Preconditions,
			because: "a precondition is exactly what must not be dropped to save space");
		shortForm.PreferredFlow.Should().BeEquivalentTo(full.PreferredFlow,
			because: "the flow says how to dispatch the tool at all");
		shortForm.Examples.Should().BeNullOrEmpty(because: "examples are the bulk the short form trades away");
		shortForm.Description.Should().Contain("3 examples",
			because: "the description names what was left out");
		shortForm.Description.Should().Contain("detail=full",
			because: "the description says how to get the rest in one call");
		shortForm.Description.Length.Should().BeLessThan(full.Description.Length,
			because: "the description tail is left out");
	}

	[Test]
	[Category("Unit")]
	[Description("A destructive tool whose description opens with a safety warning keeps the longer lead that holds the whole warning block; the same description on a non-destructive tool keeps the ordinary one.")]
	public void Shorten_Should_KeepTheWarningBlock_ForADestructiveToolThatOpensWithIt() {
		// Arrange
		ToolContractDefinition baseline = BuildContract("probe-tool", descriptionSentences: 200, examples: 0);
		ToolContractDefinition full = baseline with {
			Description = "Deletes records. This is irreversible. An absent filter reaches every record and nothing "
				+ "warns you. " + baseline.Description
		};

		// Act
		string destructiveLead = ToolContractShortForm.Shorten(full, destructive: true).Description;
		string otherLead = ToolContractShortForm.Shorten(full, destructive: false).Description;

		// Assert
		destructiveLead.Length.Should().BeGreaterThan(ToolContractShortForm.MaxOrdinaryLeadChars + 200,
			because: "the warning block runs past the ordinary lead, and a destructive tool keeps all of it");
		otherLead.Length.Should().BeLessThan(ToolContractShortForm.MaxOrdinaryLeadChars + 200,
			because: "a non-destructive tool gives up that room so a multi-tool reply can fit");
	}

	[Test]
	[Category("Unit")]
	[Description("A destructive tool whose warning comes LATE keeps only the ordinary lead, with the warning appended as a safety sentence, so the long lead is not spent on reference text.")]
	public void Shorten_Should_KeepTheOrdinaryLead_ForADestructiveToolWhoseWarningComesLate() {
		// Arrange
		ToolContractDefinition baseline = BuildContract("probe-tool", descriptionSentences: 200, examples: 0);
		ToolContractDefinition full = baseline with {
			Description = baseline.Description + " ASK FIRST: never on your own initiative."
		};

		// Act
		string shortForm = ToolContractShortForm.Shorten(full, destructive: true).Description;

		// Assert
		shortForm.Should().Contain("ASK FIRST: never on your own initiative.",
			because: "the late warning is still kept, as a safety sentence");
		shortForm.Length.Should().BeLessThan(ToolContractShortForm.MaxOrdinaryLeadChars + 400,
			because: "the lead before the warning is reference text, and the long lead would spend the reply on it");
	}

	[Test]
	[Category("Unit")]
	[Description("Shortening is idempotent, so a contract already short is never shortened again or re-measured as full.")]
	public void Shorten_Should_BeIdempotent() {
		// Arrange
		ToolContractDefinition once = ToolContractShortForm.Shorten(
			BuildContract("probe-tool", descriptionSentences: 200, examples: 2), destructive: true);

		// Act
		ToolContractDefinition twice = ToolContractShortForm.Shorten(once, destructive: true);

		// Assert
		twice.Should().BeSameAs(once, because: "the short form of a short form is itself");
	}

	[Test]
	[Category("Unit")]
	[Description("The default leaves every contract in full while the reply fits the budget, so a small contract is never touched.")]
	public void Apply_Should_LeaveAReplyThatFits_Untouched() {
		// Arrange
		ToolContractDefinition[] contracts = [BuildContract("small-a", 5, 1), BuildContract("small-b", 5, 1)];

		// Act
		IReadOnlyList<ToolContractDefinition> result =
			ToolContractShortForm.Apply(contracts, detail: null, MeasureFitted, NothingDestructive).Tools;

		// Assert
		result.Should().OnlyContain(contract => contract.Detail == null,
			because: "a reply that fits is returned exactly as before ENG-100154");
		result.Select(contract => contract.Examples.Count).Should().OnlyContain(count => count == 1,
			because: "small contracts keep their examples, which is where examples earn their place");
	}

	[Test]
	[Category("Unit")]
	[Description("When the reply does not fit, the LARGEST contract is shortened first and the smaller one is left in full once the reply fits.")]
	public void Apply_Should_ShortenTheLargestContractFirst_UntilTheReplyFits() {
		// Arrange
		ToolContractDefinition large = BuildContract("large", descriptionSentences: 900, examples: 5);
		ToolContractDefinition small = BuildContract("small", descriptionSentences: 5, examples: 1);

		// Act
		IReadOnlyList<ToolContractDefinition> result =
			ToolContractShortForm.Apply([small, large], detail: null, MeasureFitted, NothingDestructive).Tools;

		// Assert
		result.Select(contract => contract.Name).Should().Equal(["small", "large"],
			because: "fitting never reorders or drops a requested contract");
		result.Single(contract => contract.Name == "large").Detail.Should().Be(ToolContractShortForm.ShortDetail,
			because: "the largest contract is the one that costs the reply its inline delivery");
		result.Single(contract => contract.Name == "small").Detail.Should().BeNull(
			because: "once the reply fits, nothing else is shortened");
		MeasureReply(result).Should().BeLessThanOrEqualTo(ToolContractShortForm.InlineReplyBudgetBytes,
			because: "the reply fits after fitting");
	}

	[Test]
	[Category("Unit")]
	[Description("detail=full returns every named contract complete while the reply fits the inline budget, and detail=short returns every one short however small.")]
	public void Apply_Should_HonourAnExplicitDetail_WhenTheReplyFits() {
		// Arrange
		ToolContractDefinition medium = BuildContract("medium", descriptionSentences: 60, examples: 3);
		ToolContractDefinition small = BuildContract("small", descriptionSentences: 5, examples: 1);

		// Act
		ToolContractShortForm.FittedContracts full =
			ToolContractShortForm.Apply([medium, small], "FULL", MeasureFitted, EverythingDestructive);
		ToolContractShortForm.FittedContracts allShort =
			ToolContractShortForm.Apply([medium, small], "short", MeasureFitted, EverythingDestructive);

		// Assert
		full.Tools.Should().Equal([medium, small],
			because: "an explicit full request whose reply fits is returned exactly as resolved");
		full.Notice.Should().BeNull(because: "nothing was held back, so there is nothing to explain");
		allShort.Tools.Should().OnlyContain(contract => contract.Detail == ToolContractShortForm.ShortDetail,
			because: "an explicit short request shortens every contract, fitting or not");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-108230: detail=full over the inline budget is fitted like the default - the largest contract short, the small one still complete - and the notice names the short one and how to read it complete, so nothing is cut silently.")]
	public void Apply_Should_FitAnExplicitFull_WhenTheReplyIsOverTheBudget() {
		// Arrange
		ToolContractDefinition large = BuildContract("large", descriptionSentences: 900, examples: 5);
		ToolContractDefinition small = BuildContract("small", descriptionSentences: 5, examples: 1);

		// Act
		ToolContractShortForm.FittedContracts result =
			ToolContractShortForm.Apply([large, small], ToolContractShortForm.FullDetail, MeasureFitted, EverythingDestructive);

		// Assert
		MeasureFitted(result).Should().BeLessThanOrEqualTo(ToolContractShortForm.InlineReplyBudgetBytes,
			because: "no detail may push a reply past the size Copilot CLI writes to a file instead of passing inline");
		result.Tools.Select(contract => contract.Name).Should().Equal(["large", "small"],
			because: "both contracts fit once the large one is short, so neither is left out");
		result.Tools[0].Detail.Should().Be(ToolContractShortForm.ShortDetail,
			because: "the largest contract is the one that costs the reply its inline delivery");
		result.Tools[1].Detail.Should().BeNull(because: "a contract that fits beside the others stays complete");
		result.Notice.Should().Contain("large came back short").And.Contain("a tool alone with detail=full")
			.And.Contain("part 1/N").And.Contain("part=2..N", because: "the notice names what was held back and how to read it complete");
		result.Tools[0].Description.Should().MatchRegex(@"detail=full part=1\.\.\d+ has all",
			because: "a contract too large even alone names the pages that carry all of it, not a detail=full call "
				+ "that would only return the short form again");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-108230: when even every contract short does not fit, the contracts that do not fit are left out and named in omitted and the notice, never dropped silently, the returned and the omitted ones keep the request order, and the reply fits.")]
	public void Apply_Should_OmitWhatDoesNotFit_AndNameIt_WhenEvenAllShortDoNotFit() {
		// Arrange
		ToolContractDefinition[] contracts = [.. Enumerable.Range(1, 40)
			.Select(index => BuildContract($"tool-{index:00}", descriptionSentences: 40, examples: 3))];
		string[] names = [.. contracts.Select(contract => contract.Name)];

		// Act
		ToolContractShortForm.FittedContracts result =
			ToolContractShortForm.Apply(contracts, detail: null, MeasureFitted, NothingDestructive);

		// Assert
		MeasureFitted(result).Should().BeLessThanOrEqualTo(ToolContractShortForm.InlineReplyBudgetBytes,
			because: "the reply must fit whatever was asked for");
		result.Omitted.Should().NotBeNullOrEmpty(because: "forty contracts do not fit one reply even short");
		result.Tools.Select(contract => contract.Name).Concat(result.Omitted!).Should().BeEquivalentTo(names,
			because: "every name is either returned or listed as omitted");
		result.Tools.Select(contract => contract.Name).Should().Equal(
			names.Where(name => result.Tools.Any(contract => contract.Name == name)),
			because: "the returned contracts keep the request order");
		result.Omitted.Should().Equal(names.Where(name => result.Omitted!.Contains(name)),
			because: "the omitted names keep the request order");
		result.Notice.Should().Contain(result.Omitted![0],
			because: "an omitted contract is named with how to get it");
	}

	[TestCase(null)]
	[TestCase(ToolContractShortForm.FullDetail)]
	[TestCase(ToolContractShortForm.ShortDetail)]
	[Category("Unit")]
	[Description("ENG-108230, the packing bug of CAADT build 16385358: a contract too large to fit beside the others, requested SECOND, is the one left out - the contracts after it are still returned. Dropping from the end returned one contract of seven in 8 KB of an 18 KB reply.")]
	public void Apply_Should_KeepPackingPastAContractThatDoesNotFit(string? detail) {
		// Arrange
		ToolContractDefinition[] contracts = [
			BuildContract("first", descriptionSentences: 60, examples: 2),
			BuildWideContract("wide", inputFields: 170),
			.. Enumerable.Range(1, 5).Select(index => BuildContract($"later-{index}", descriptionSentences: 30, examples: 1))
		];

		// Act
		ToolContractShortForm.FittedContracts result =
			ToolContractShortForm.Apply(contracts, detail, MeasureFitted, NothingDestructive);
		ToolContractDefinition wideShort = ToolContractShortForm.Shorten(contracts[1], destructive: false);

		// Assert
		MeasureReply([wideShort]).Should().BeLessThanOrEqualTo(ToolContractShortForm.InlineReplyBudgetBytes,
			because: "anti-vacuity: the wide contract fits alone in its short form, as every catalog contract does");
		MeasureReply([ToolContractShortForm.Shorten(contracts[0], destructive: false), wideShort]).Should()
			.BeGreaterThan(ToolContractShortForm.InlineReplyBudgetBytes,
				because: "anti-vacuity: it does not fit beside the first contract even with both short");
		MeasureFitted(result).Should().BeLessThanOrEqualTo(ToolContractShortForm.InlineReplyBudgetBytes,
			because: "the reply must fit whatever was asked for");
		result.Omitted.Should().Equal(["wide"],
			because: "only the contract that does not fit is left out; the five requested after it fit and are returned");
		result.Tools.Select(contract => contract.Name).Should().Equal(
			["first", "later-1", "later-2", "later-3", "later-4", "later-5"],
			because: "packing skips the contract that does not fit and continues, in request order");
		result.Notice.Should().Contain("Omitted to stay inline: wide",
			because: "the omitted contract is named with how to get it");
	}

	[TestCase(null)]
	[TestCase(ToolContractShortForm.FullDetail)]
	[Category("Unit")]
	[Description("ENG-108230: a fitted reply uses its budget. No contract comes back short whose full form fits beside the others as returned, and no contract is omitted whose short form fits beside them - measured exactly, for request sizes from 2 to 40 contracts of mixed sizes.")]
	public void Apply_Should_NeverShortenOrOmitAContractThatFits(string? detail) {
		// Arrange
		List<string> wasted = [];
		int degraded = 0;

		// Act
		for (int count = 2; count <= 40; count++) {
			ToolContractDefinition[] contracts = [.. Enumerable.Range(1, count).Select(index => index % 5 == 2
				? BuildWideContract($"tool-{index:00}", inputFields: 40 + (index * 7))
				: BuildContract($"tool-{index:00}", descriptionSentences: 4 + (index * 11 % 90), examples: index % 4))];
			ToolContractShortForm.FittedContracts result =
				ToolContractShortForm.Apply(contracts, detail, MeasureFitted, NothingDestructive);
			if (MeasureFitted(result) > ToolContractShortForm.InlineReplyBudgetBytes) {
				wasted.Add($"{count} contracts: the reply is {MeasureFitted(result)} bytes");
			}
			for (int index = 0; index < result.Tools.Count; index++) {
				ToolContractDefinition returned = result.Tools[index];
				if (returned.Detail != ToolContractShortForm.ShortDetail) {
					continue;
				}
				degraded++;
				ToolContractDefinition whole = contracts.Single(contract => contract.Name == returned.Name) with {
					ErrorContract = returned.ErrorContract
				};
				ToolContractDefinition[] withWhole = [.. result.Tools];
				withWhole[index] = whole;
				if (MeasureFitted(result with { Tools = withWhole }) <= ToolContractShortForm.InlineReplyBudgetBytes) {
					wasted.Add($"{count} contracts: {returned.Name} is short though its full form fits");
				}
			}
			foreach (string omitted in result.Omitted ?? []) {
				degraded++;
				// Asked for again beside what was returned, the other omitted names still counted in the reply: a contract
				// that had room comes back, one that had none is omitted again.
				ToolContractDefinition[] retry = [.. contracts.Where(contract =>
					contract.Name == omitted || result.Tools.Any(kept => kept.Name == contract.Name))];
				string[] others = [.. result.Omitted!.Where(name => name != omitted)];
				int MeasureBesideTheOthers(ToolContractShortForm.FittedContracts fitted) {
					string[] left = [.. others, .. fitted.Omitted ?? []];
					string[] shortNames = detail == ToolContractShortForm.FullDetail
						? [.. fitted.Tools.Where(tool => tool.Detail == ToolContractShortForm.ShortDetail).Select(tool => tool.Name)]
						: [];
					return MeasureFitted(fitted with {
						Omitted = left, Notice = ToolContractShortForm.BuildReplyNotice(shortNames, left)
					});
				}
				ToolContractShortForm.FittedContracts again =
					ToolContractShortForm.Apply(retry, detail, MeasureBesideTheOthers, NothingDestructive);
				if (again.Omitted is null) {
					wasted.Add($"{count} contracts: {omitted} is omitted though it fits beside the returned ones");
				}
			}
		}

		// Assert
		degraded.Should().BeGreaterThan(20,
			because: "anti-vacuity: the requests must exercise both short forms and omissions");
		wasted.Should().BeEmpty(because: "every byte of the inline reply a request can use carries a contract: a "
			+ "short form or an omission is only for what does not fit");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-108230: a contract too large for one reply is paged - every page fits, carries part k/N, and the pages together are the contract: its description, fields and examples in order, with the unsplit members on page 1.")]
	public void Paginate_Should_SplitAContractIntoPagesThatFitAndReassembleIt() {
		// Arrange
		ToolContractDefinition large = BuildContract("large", descriptionSentences: 900, examples: 30);
		ToolContractDefinition small = BuildContract("small", descriptionSentences: 5, examples: 1);

		// Act
		IReadOnlyList<ToolContractDefinition> pages = ToolContractShortForm.Paginate(large);
		IReadOnlyList<ToolContractDefinition> single = ToolContractShortForm.Paginate(small);

		// Assert
		pages.Count.Should().BeGreaterThan(1, because: "a 60 000-character contract does not fit one reply");
		pages.Count.Should().Be(ToolContractShortForm.CountParts(large),
			because: "the short form's note names the same page count the pages have");
		pages.Select(page => ToolContractShortForm.MeasureAlone(page)).Should()
			.OnlyContain(bytes => bytes <= ToolContractShortForm.InlineReplyBudgetBytes,
				because: "each page is one inline reply");
		pages.Select(page => page.Part).Should().Equal(
			Enumerable.Range(1, pages.Count).Select(index => $"{index}/{pages.Count}"),
			because: "every page says which of how many it is");
		string.Concat(pages.Select(page => page.Description)).Should().Be(large.Description,
			because: "the descriptions of the pages concatenated are the description, nothing rewritten or lost");
		pages.SelectMany(page => page.Examples).Should().Equal(large.Examples,
			because: "every example is on exactly one page, in order");
		pages[0].ErrorContract.Should().Be(large.ErrorContract, because: "page 1 carries the members that are not split");
		pages[0].Preconditions.Should().Equal(large.Preconditions!, because: "page 1 carries the members that are not split");
		single.Should().Equal([small],
			because: "a contract that fits one reply has one page: itself, unmarked");
	}

	[Test]
	[Category("Unit")]
	[Description("A reply over the budget carries identical error codes once: a later contract with the same codes names the first in same-as and carries none itself, while a reply that fits is never touched.")]
	public void Fit_Should_CarryRepeatedErrorCodesOnce_OnlyWhenTheReplyIsOverBudget() {
		// Arrange
		ToolContractDefinition first = BuildContract("first", descriptionSentences: 900, examples: 5);
		ToolContractDefinition second = BuildContract("second", descriptionSentences: 900, examples: 5);

		// Act
		IReadOnlyList<ToolContractDefinition> over =
			ToolContractShortForm.Fit([first, second], _ => int.MaxValue, NothingDestructive);
		IReadOnlyList<ToolContractDefinition> fits = ToolContractShortForm.Fit([first, second], _ => 0, NothingDestructive);

		// Assert
		over[0].ErrorContract.Should().BeEquivalentTo(first.ErrorContract,
			because: "the first contract with a set of error codes keeps them, so the reply carries them once");
		over[1].ErrorContract.SameAs.Should().Be("first",
			because: "a repeated set is replaced by the name of the contract in the same reply that carries it");
		over[1].ErrorContract.Codes.Should().BeEmpty(
			because: "the point of sharing is that the reply does not carry the same codes twice");
		fits.Should().Equal([first, second],
			because: "a reply that already fits is returned exactly as resolved, error codes included");
	}

	[Test]
	[Category("Unit")]
	[Description("When the reply cannot fit, a contract whose short form would be no smaller stays complete and unmarked instead of growing and being labelled short.")]
	public void Fit_Should_KeepAContractFull_WhenItsShortFormIsNoSmaller() {
		// Arrange
		ToolContractDefinition large = BuildContract("large", descriptionSentences: 900, examples: 5);
		ToolContractDefinition tiny = BuildContract("tiny", descriptionSentences: 1, examples: 0);

		// Act
		IReadOnlyList<ToolContractDefinition> result =
			ToolContractShortForm.Fit([large, tiny], _ => int.MaxValue, NothingDestructive);

		// Assert
		result.Single(contract => contract.Name == "large").Detail.Should().Be(ToolContractShortForm.ShortDetail,
			because: "a contract with text to cut is still shortened while the reply is over the budget");
		ToolContractDefinition kept = result.Single(contract => contract.Name == "tiny");
		kept.Detail.Should().BeNull(
			because: "shortening a contract with nothing to cut only adds the short-form markers, and a short label "
				+ "on a complete contract invites a needless detail=full call");
		kept.Description.Should().Be(tiny.Description,
			because: "the complete contract is kept as resolved - only its repeated error codes are shared");
	}

	[Test]
	[Category("Unit")]
	[Description("A field description that opens with a label such as \"Optional, default true.\" keeps the label AND the start of the sentence after it, even when that sentence is longer than the field bound.")]
	public void Shorten_Should_KeepTheFieldSentenceAfterADefaultLabel() {
		// Arrange
		const string label = "Optional, default true. ";
		string sentence = "Applies only with verify=true: false leaves the operation list out of the read-back page and "
			+ string.Join(" ", Enumerable.Repeat("puts the per-type operation counts in its place", 6)) + ".";
		ToolContractDefinition baseline = BuildContract("probe-tool", descriptionSentences: 200, examples: 0);
		ToolContractDefinition full = baseline with {
			InputSchema = baseline.InputSchema with {
				Properties = [new ToolContractField("include-operations", "boolean", label + sentence + " More text.")]
			}
		};

		// Act
		string trimmed = ToolContractShortForm.Shorten(full, destructive: false).InputSchema.Properties.Single().Description;

		// Assert
		trimmed.Should().StartWith(label + "Applies only with verify=true",
			because: "a field cut to its label says nothing about what the field does");
		trimmed.Length.Should().BeLessThanOrEqualTo(ToolContractShortForm.MaxFieldDescriptionChars + 1,
			because: "the label counts toward the field bound, so keeping it does not grow the short form");
	}

	[Test]
	[Category("Unit")]
	[Description("A safety sentence stated deep in the description survives shortening for ANY tool, destructive or not, while the reference text around it is left out.")]
	public void Shorten_Should_KeepASafetySentenceBeyondTheLead_ForAnyTool() {
		// Arrange
		ToolContractDefinition full = BuildContract("probe-tool", descriptionSentences: 200, examples: 0) with {
			Description = BuildContract("probe-tool", 200, 0).Description
				+ " Before deleting a record you MUST count the matches, name the object and get an explicit yes."
				+ " Trailing reference text follows."
				+ " ASK FIRST: do not call this on your own initiative after a build."
				+ " More trailing reference text."
		};

		// Act
		string destructive = ToolContractShortForm.Shorten(full, destructive: true).Description;
		string other = ToolContractShortForm.Shorten(full, destructive: false).Description;

		// Assert
		foreach (string description in new[] { destructive, other }) {
			description.Should().Contain(
				"Before deleting a record you MUST count the matches, name the object and get an explicit yes.",
				because: "a confirmation duty is kept wherever the description states it, or the short form hands "
					+ "the caller a capability without the duty that goes with it");
			description.Should().Contain("ASK FIRST: do not call this on your own initiative after a build.",
				because: "an ask-first rule is a safety duty too, and a non-destructive tool can carry one "
					+ "(set-active-business-process-version is not destructive and is ask-first)");
			description.Should().NotContain("Trailing reference text",
				because: "only the safety sentences are kept, not the reference text between them");
		}
	}

	[Test]
	[Category("Unit")]
	[Description("A safety sentence longer than the per-sentence cap is cut to a window around its marker, so a marker inside a run-on reference paragraph cannot pull the whole paragraph into the short form.")]
	public void SafetySentences_Should_CutARunOnSentence_AroundItsMarker() {
		// Arrange
		string filler = string.Join(" ", Enumerable.Repeat("word", 400));
		string text = filler + " this step is irreversible " + filler + ".";

		// Act
		IReadOnlyList<string> sentences = ToolContractShortForm.SafetySentences(text, 0);

		// Assert
		sentences.Should().ContainSingle(because: "the text is one sentence with one marker");
		sentences[0].Should().Contain("this step is irreversible",
			because: "the window is centred on the marker");
		sentences[0].Length.Should().BeLessThanOrEqualTo(ToolContractShortForm.MaxSafetySentenceChars + 2,
			because: "the cap plus the two ellipses bounds what one run-on sentence can cost");
	}

	[Test]
	[Category("Unit")]
	[Description("A field description that states a safety duty is kept whole; any other is cut to its first sentence, and a leading 'Optional.' label does not count as that sentence.")]
	public void Shorten_Should_KeepASafetyFieldWhole_AndSkipALabelWhenCuttingAnOrdinaryOne() {
		// Arrange
		ToolContractDefinition baseline = BuildContract("probe-tool", descriptionSentences: 200, examples: 0);
		ToolContractDefinition full = baseline with {
			InputSchema = baseline.InputSchema with {
				Properties = [
					new ToolContractField("force", "boolean",
						"Optional. Overwrites remote changes. Set true ONLY after the user explicitly confirms overwriting changes made outside this session."),
					new ToolContractField("page-name", "string",
						"Optional. The page to read. Everything after this sentence is reference text.")
				]
			}
		};

		// Act
		ToolContractDefinition shortForm = ToolContractShortForm.Shorten(full, destructive: false);

		// Assert
		shortForm.InputSchema.Properties.Single(field => field.Name == "force").Description.Should().Be(
			full.InputSchema.Properties.Single(field => field.Name == "force").Description,
			because: "the confirmation duty of a flag lives in the field description, and cutting it to "
				+ "'Optional.' would hand the caller the flag without the duty");
		shortForm.InputSchema.Properties.Single(field => field.Name == "page-name").Description.Should().Be(
			"Optional. The page to read.",
			because: "a label is not a description; the first real sentence is kept after it");
	}

	[Test]
	[Category("Unit")]
	[Description("Over the real catalog at detail=short, every sentence the safety pattern matches in a tool's full description is in its short description, and every field description carrying one is kept whole. This pins the MECHANISM - nothing downstream of the walker drops a matched sentence - and by construction cannot see a duty worded outside the pattern; ShortLookup_Should_KeepTheReviewedDuty is the independent oracle for that.")]
	public void ShortLookup_Should_KeepEverySafetySentence_OfEveryTool() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();
		string[] names = (tool.GetToolContracts(new ToolContractGetArgs(Detail: ToolContractCatalog.IndexEntriesDetail)).Index ?? []).Select(entry => entry.Name).ToArray();

		// Act
		List<string> lost = [];
		int checkedSentences = 0;
		int checkedFields = 0;
		foreach (string name in names) {
			ToolContractDefinition full = tool.GetToolContracts(
				new ToolContractGetArgs([name], ToolContractShortForm.FullDetail)).Tools!.Single();
			ToolContractDefinition shortForm = tool.GetToolContracts(
				new ToolContractGetArgs([name], ToolContractShortForm.ShortDetail)).Tools!.Single();
			foreach (string sentence in ToolContractShortForm.SafetySentences(full.Description ?? string.Empty, 0)) {
				checkedSentences++;
				if (!shortForm.Description.Contains(sentence.Trim('…'), StringComparison.Ordinal)) {
					lost.Add($"{name}: \"{sentence[..Math.Min(80, sentence.Length)]}\"");
				}
			}
			IEnumerable<(ToolContractField Full, ToolContractField Short)> fields =
				(full.InputSchema?.Properties ?? []).Zip(shortForm.InputSchema?.Properties ?? [])
				.Concat((full.OutputContract?.Fields ?? []).Zip(shortForm.OutputContract?.Fields ?? []));
			foreach ((ToolContractField fullField, ToolContractField shortField) in fields
				         .Where(pair => ToolContractShortForm.SafetyDuty.IsMatch(pair.Full.Description ?? string.Empty)
					         || ToolContractShortForm.FieldDuty.IsMatch(pair.Full.Description ?? string.Empty))) {
				checkedFields++;
				if (shortField.Description != fullField.Description) {
					lost.Add($"{name}.{fullField.Name}: field description cut");
				}
			}
		}

		// Assert
		checkedSentences.Should().BeGreaterThan(20,
			because: "anti-vacuity: the catalog words many safety duties, and a pattern that matched none "
				+ "would pass this test while protecting nothing");
		checkedFields.Should().BeGreaterThan(0,
			because: "anti-vacuity: flags such as update-page's force carry their duty in the field description");
		lost.Should().BeEmpty(because: "a short form must not drop a safety sentence its full form states");
	}

	[TestCase("set-active-business-process-version", "ASK FIRST")]
	[TestCase("set-active-business-process-version", "on your own initiative")]
	[TestCase("modify-business-process-as-new-version", "Never chain the two")]
	[TestCase("modify-business-process-as-new-version", "permanent")]
	[TestCase("create-business-process", "get an explicit yes")]
	[TestCase("modify-business-process", "get an explicit yes")]
	[TestCase("update-page", "never retry on a warning")]
	[TestCase("update-page", "ONLY after the user explicitly confirms")]
	[TestCase("get-page", "never point it at")]
	[TestCase("set-logo", "warn the user first")]
	[TestCase("get-telemetry-consent", "ASK THE DEVELOPER")]
	[TestCase("deploy-identity", "Never echo the generated client secret")]
	[TestCase("manage-user", "Never supply the password")]
	[TestCase("odata-create", "must not be blindly re-sent")]
	[TestCase("send-telemetry", "never customer data")]
	[TestCase("delete-app-section", "irreversible")]
	[Category("Unit")]
	[Description("Over the real catalog at detail=short, each duty a review found a short form dropping is still in the short contract - description or field. An oracle independent of SafetyDuty: the list is written by hand, so a wording the pattern misses fails here instead of passing the pattern-driven test.")]
	public void ShortLookup_Should_KeepTheReviewedDuty(string toolName, string duty) {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractDefinition full = tool.GetToolContracts(
			new ToolContractGetArgs([toolName], ToolContractShortForm.FullDetail)).Tools!.Single();
		ToolContractDefinition shortForm = tool.GetToolContracts(
			new ToolContractGetArgs([toolName], ToolContractShortForm.ShortDetail)).Tools!.Single();

		// Assert
		AllText(full).Should().Contain(duty, because: "anti-vacuity: the full contract states the duty");
		AllText(shortForm).Should().Contain(duty,
			because: "an earlier short form dropped this duty; the short form must hand it to the caller");
	}

	// The description and every input and output field description of a contract, which is where a
	// duty can be written.
	private static string AllText(ToolContractDefinition contract) =>
		string.Join("\n", new[] { contract.Description ?? string.Empty }
			.Concat((contract.InputSchema?.Properties ?? []).Select(field => field.Description ?? string.Empty))
			.Concat((contract.OutputContract?.Fields ?? []).Select(field => field.Description ?? string.Empty)));

	[TestCase("create-business-process")]
	[TestCase("modify-business-process")]
	[Category("Unit")]
	[Description("Over the real catalog, the default single lookup of a destructive process tool is short AND still carries its access-rights confirmation duty, the warning its description leads with.")]
	public void DefaultLookup_Should_KeepTheSafetyLead_OfADestructiveProcessTool(string toolName) {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractDefinition contract = tool.GetToolContracts(new ToolContractGetArgs([toolName])).Tools!.Single();

		// Assert
		contract.Detail.Should().Be(ToolContractShortForm.ShortDetail,
			because: $"{toolName}'s full contract is several times the inline budget, so the default read is short");
		int also = contract.Description.IndexOf(" Also: ", StringComparison.Ordinal);
		string lead = also < 0 ? contract.Description : contract.Description[..also];
		lead.Should().Contain("BEFORE CALLING with an accessRights block",
			because: "the confirmation duty is the warning the description LEADS with, so it must be in the lead "
				+ "and not merely recovered later as a matched sentence");
		contract.Description.Should().Contain("get an explicit yes",
			because: "the warning must survive to its instruction, not just its heading");
	}

	[Test]
	[Category("Unit")]
	[Description("A cut object input field gets its value from the first contract example back as one compact JSON line, so a caller reading only the short contract learns the field's shape.")]
	public void Shorten_Should_AppendTheContractExample_ToACutObjectInputField() {
		// Arrange
		ToolContractDefinition full = WithInputField(
			new ToolContractField("filters", "object", "Structured filter. All conditions join with AND; any join with OR."),
			new Dictionary<string, object?> {
				["filters"] = new Dictionary<string, object?> {
					["all"] = new[] { new Dictionary<string, object?> { ["field"] = "Name", ["op"] = "eq", ["value"] = "x" } }
				}
			});

		// Act
		string trimmed = FieldDescription(ToolContractShortForm.Shorten(full, destructive: false), "filters");

		// Assert
		trimmed.Should().Be("Structured filter. Example: {\"all\":[{\"field\":\"Name\",\"op\":\"eq\",\"value\":\"x\"}]}",
			because: "the first sentence names the field and the example shows its shape in the fewest bytes");
	}

	[Test]
	[Category("Unit")]
	[Description("A cut array input field takes the Example sentence of its own description, read as one JSON value.")]
	public void Shorten_Should_UseTheFieldsOwnExampleSentence_WhenNoContractExampleCarriesTheField() {
		// Arrange
		ToolContractDefinition full = WithInputField(
			new ToolContractField("select", "array", "Fields to return. Include every field the filter uses. Example: [\"Id\",\"Name\"]."),
			new Dictionary<string, object?> { ["environment-name"] = "dev" });

		// Act
		string trimmed = FieldDescription(ToolContractShortForm.Shorten(full, destructive: false), "select");

		// Assert
		trimmed.Should().Be("Fields to return. Example: [\"Id\",\"Name\"]",
			because: "the field's own documented example is the first source of its shape, read as one JSON value");
	}

	[Test]
	[Category("Unit")]
	[Description("The field's own Example wins over a contract example: it was written for the field, while a contract example is written for a call scenario and its order is incidental.")]
	public void Shorten_Should_PreferTheFieldsOwnExample_OverAContractExample() {
		// Arrange
		ToolContractDefinition full = WithInputField(
			new ToolContractField("filters", "object",
				"Structured filter. Use Account/Id for a lookup. Example: { \"all\": [{ \"field\": \"Account/Id\", \"op\": \"eq\", \"value\": \"1\" }] }."),
			new Dictionary<string, object?> {
				["filters"] = new Dictionary<string, object?> {
					["all"] = new[] { new Dictionary<string, object?> { ["field"] = "Name", ["op"] = "eq", ["value"] = "x" } }
				}
			});

		// Act
		string trimmed = FieldDescription(ToolContractShortForm.Shorten(full, destructive: false), "filters");

		// Assert
		trimmed.Should().Be("Structured filter. Example: {\"all\":[{\"field\":\"Account/Id\",\"op\":\"eq\",\"value\":\"1\"}]}",
			because: "the example written for the field teaches what it was written to teach, whatever order the call examples are in");
	}

	[Test]
	[Category("Unit")]
	[Description("A field whose own Example is over the bound falls back to the first contract example that fits.")]
	public void Shorten_Should_UseAContractExample_WhenTheFieldsOwnExampleIsTooLong() {
		// Arrange
		string longValue = new('v', ToolContractShortForm.MaxFieldExampleChars);
		ToolContractDefinition full = WithInputField(
			new ToolContractField("filters", "object", $"Structured filter. Example: {{ \"all\": [{{ \"field\": \"{longValue}\" }}] }}."),
			new Dictionary<string, object?> {
				["filters"] = new Dictionary<string, object?> {
					["all"] = new[] { new Dictionary<string, object?> { ["field"] = "Name", ["op"] = "eq", ["value"] = "x" } }
				}
			});

		// Act
		string trimmed = FieldDescription(ToolContractShortForm.Shorten(full, destructive: false), "filters");

		// Assert
		trimmed.Should().Be("Structured filter. Example: {\"all\":[{\"field\":\"Name\",\"op\":\"eq\",\"value\":\"x\"}]}",
			because: "an own example over the bound is left out rather than cut, and a contract example that fits is next");
	}

	[Test]
	[Category("Unit")]
	[Description("The description's own example is read as one JSON value, so a period inside a string value does not cut it and the prose after it is not carried along.")]
	public void Shorten_Should_ReadTheDescriptionExampleAsOneJsonValue_WhenAStringValueHoldsAPeriod() {
		// Arrange
		ToolContractDefinition full = WithInputField(
			new ToolContractField("data", "object",
				"Fields to change. Example: { \"Name\": \"Acme Inc. Ltd\" } Exactly one of data or rows-file is required."),
			new Dictionary<string, object?> { ["environment-name"] = "dev" });

		// Act
		string trimmed = FieldDescription(ToolContractShortForm.Shorten(full, destructive: false), "data");

		// Assert
		trimmed.Should().Be("Fields to change. Example: {\"Name\":\"Acme Inc. Ltd\"}",
			because: "a cut example is a wrong one, and the sentence after the example is not part of it");
	}

	[Test]
	[Category("Unit")]
	[Description("A first contract example whose value is over the bound is skipped for the next example that carries the field.")]
	public void Shorten_Should_UseTheNextContractExample_WhenTheFirstIsTooLong() {
		// Arrange
		ToolContractDefinition full = WithInputField(
			new ToolContractField("rows", "array", "Rows to insert. Each row is one record."),
			new Dictionary<string, object?> {
				["rows"] = new[] { new Dictionary<string, object?> { ["Name"] = new string('n', ToolContractShortForm.MaxFieldExampleChars) } }
			});
		full = full with {
			Examples = [.. full.Examples, new ToolContractExample("short", new Dictionary<string, object?> {
				["rows"] = new[] { new Dictionary<string, object?> { ["Name"] = "Jane" } }
			})]
		};

		// Act
		string trimmed = FieldDescription(ToolContractShortForm.Shorten(full, destructive: false), "rows");

		// Assert
		trimmed.Should().Be("Rows to insert. Example: [{\"Name\":\"Jane\"}]",
			because: "an example over the bound is left out, and the next one that fits is used instead");
	}

	[Test]
	[Category("Unit")]
	[Description("No example is appended to a scalar field, to an example longer than the bound, or to a field the short form keeps whole.")]
	public void Shorten_Should_NotAppendAnExample_WhenTheFieldIsScalarTheExampleIsTooLongOrNothingWasCut() {
		// Arrange
		string longValue = new('v', ToolContractShortForm.MaxFieldExampleChars);
		ToolContractDefinition baseline = BuildContract("probe-tool", descriptionSentences: 200, examples: 0);
		ToolContractDefinition full = baseline with {
			InputSchema = baseline.InputSchema with {
				Properties = [
					new ToolContractField("top", "number", "Page size. Between one and a hundred."),
					new ToolContractField("payload", "object", "Payload to send. It is long and has more sentences."),
					new ToolContractField("rows", "array", "Rows to insert.")
				]
			},
			Examples = [
				new ToolContractExample("probe", new Dictionary<string, object?> {
					["top"] = 5,
					["payload"] = new Dictionary<string, object?> { ["value"] = longValue },
					["rows"] = new[] { new Dictionary<string, object?> { ["Name"] = "x" } }
				})
			]
		};

		// Act
		ToolContractDefinition shortForm = ToolContractShortForm.Shorten(full, destructive: false);

		// Assert
		FieldDescription(shortForm, "top").Should().Be("Page size.",
			because: "a scalar field's type already says what its value looks like");
		FieldDescription(shortForm, "payload").Should().Be("Payload to send.",
			because: "a cut example is a wrong one, so an example over the bound is left out");
		FieldDescription(shortForm, "rows").Should().Be("Rows to insert.",
			because: "a field the short form keeps whole lost nothing an example would stand in for");
	}

	[Test]
	[Category("Unit")]
	[Description("Over the real catalog at detail=short, odata-read's filters field carries the structured-filter shape through its example - the call an agent got wrong when the short form said only 'Structured filter.'.")]
	public void ShortLookup_Should_ShowTheFiltersShape_OfODataRead() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractDefinition shortForm = tool.GetToolContracts(
			new ToolContractGetArgs([ODataReadTool.ToolName], ToolContractShortForm.ShortDetail)).Tools!.Single();

		// Assert
		string filters = FieldDescription(shortForm, "filters");
		filters.Should().Contain("op?: eq|ne|gt|ge|lt|le|contains|startswith|endswith (default eq)",
			because: "the short contract keeps the first sentence, and it names every operator the filter accepts");
		filters.Should().Contain("{all?: [c], any?: [c]}",
			because: "both groups may be sent together, which an either-or notation would hide");
		filters.Should().Contain("groups with AND",
			because: "a caller building A AND (B OR C) must learn from the short form that one filter object does it");
		filters.Should().Contain("Example: {\"all\":[{\"field\":\"Account/Id\",\"op\":\"eq\",\"value\":\"8ecab4a1-0ca3-4515-9399-efe0a19390bd\"}]}",
			because: "the field's own example shows the all/any group of {field, op, value} conditions and the Account/Id path for a lookup");
	}

	[Test]
	[Category("Unit")]
	[Description("A tool whose short form carries a call shape gets no field example: the shape block already describes every nested field, and the seven process contracts that carry it are where the inline budget is nearly spent.")]
	public void Shorten_Should_NotAppendAnExample_ForAToolWithACallShape() {
		// Arrange
		ToolContractDefinition full = WithInputField(
			new ToolContractField("operations", "array", "Operations to apply in order. Each one is an object with op."),
			new Dictionary<string, object?> {
				["operations"] = new[] { new Dictionary<string, object?> { ["op"] = "setTracing", ["enabled"] = true } }
			}) with { Name = ModifyBusinessProcessTool.ModifyBusinessProcessToolName };

		// Act
		string trimmed = FieldDescription(ToolContractShortForm.Shorten(full, destructive: false), "operations");

		// Assert
		trimmed.Should().Be("Operations to apply in order.",
			because: "the call shape, not a field example, is what describes a process write tool's nested fields");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-108230: over the real catalog, detail=full of create-business-process alone - a contract larger than one inline reply - returns part 1/N of the FULL contract directly, never its short form, with a notice spelling the next call; the parts join into the complete contract, whose size is the full-contract-bytes the default short form advertises.")]
	public void FullLookup_Should_ReturnPartOneOfTheCompleteContract_NotItsShortForm() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();

		// Act
		ToolContractGetResponse fullReply = tool.GetToolContracts(
			new ToolContractGetArgs(["create-business-process"], ToolContractShortForm.FullDetail));
		ToolContractGetResponse partOne = tool.GetToolContracts(
			new ToolContractGetArgs(["create-business-process"], ToolContractShortForm.FullDetail, 1));
		ToolContractDefinition first = fullReply.Tools!.Single();
		ToolContractDefinition shortForm = tool.GetToolContracts(
			new ToolContractGetArgs(["create-business-process"])).Tools!.Single();
		ToolContractDefinition full = tool.ReadComplete("create-business-process");
		int parts = int.Parse(first.Part!.Split('/')[1], System.Globalization.CultureInfo.InvariantCulture);
		ToolContractGetResponse lastReply = tool.GetToolContracts(
			new ToolContractGetArgs(["create-business-process"], ToolContractShortForm.FullDetail, parts));

		// Assert
		ToolContractShortForm.MeasureBytes(fullReply).Should().BeLessThanOrEqualTo(
			ToolContractShortForm.InlineReplyBudgetBytes,
			because: "detail=full is held to the inline budget too, so Copilot CLI never writes it to a file");
		first.Detail.Should().BeNull(
			because: "an explicit detail=full of one tool is never answered with the short form: an agent in CAADT build "
				+ "16385358 built a process from that short form without noticing");
		first.Part.Should().StartWith("1/", because: "a contract too large for one reply arrives as its first part");
		parts.Should().BeGreaterThan(1, because: "anti-vacuity: the full contract is larger than one reply");
		JsonSerializer.Serialize(fullReply).Should().Be(JsonSerializer.Serialize(partOne),
			because: "detail=full alone and detail=full part=1 are the same reply");
		fullReply.Notice.Should().Be(
			$"Part 1/{parts} of the create-business-process contract, complete only with every part. Next call: "
			+ "get-tool-contract tool-names=[create-business-process] detail=full part=2.",
			because: "the reply spells the exact call that returns the next part");
		lastReply.Notice.Should().Be($"Part {parts}/{parts} of the create-business-process contract: the last part.",
			because: "the last part says there is nothing more to read");
		shortForm.Detail.Should().Be(ToolContractShortForm.ShortDetail,
			because: "the default lookup of the same tool is still its short form");
		shortForm.Description.Should().MatchRegex($@"detail=full part=1\.\.{parts} has all",
			because: "the short form names the parts that carry the whole contract");
		full.Detail.Should().BeNull(because: "the joined parts are the full contract, with no short-form marker");
		full.FullContractBytes.Should().BeNull(because: "a full contract carries no size note either");
		full.Description.Length.Should().BeGreaterThan(shortForm.Description.Length * 5,
			because: "the full description is the one the short form stands in for");
		ToolContractShortForm.MeasureBytes(full).Should().Be(shortForm.FullContractBytes,
			because: "the size the short form advertises is the size of the contract its parts carry");
	}

	[TestCase(1)]
	[TestCase(12)]
	[TestCase(400)]
	[Category("Unit")]
	[Description("ENG-108230 review: ONE resolved tool with detail=full next to names that do not resolve (a typo beside create-business-process) is still answered with part 1/N of the full contract, never its short form, within the inline budget. The not-found entries ride along when they fit; otherwise the unresolved names move into the notice; and when even the names do not fit the notice says only that some were not found.")]
	public void FullLookup_Should_StillReturnPartOne_WhenOtherRequestedNamesDoNotResolve(int unresolvedCount) {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();
		string[] unresolved = [.. Enumerable.Range(1, unresolvedCount).Select(index => $"create-busines-proces-typo-{index}")];
		ToolContractGetResponse alone = tool.GetToolContracts(
			new ToolContractGetArgs(["create-business-process"], ToolContractShortForm.FullDetail));

		// Act
		ToolContractGetResponse reply = tool.GetToolContracts(new ToolContractGetArgs(
			["create-business-process", .. unresolved], ToolContractShortForm.FullDetail));
		ToolContractDefinition contract = reply.Tools!.Single();
		string partNotice = alone.Notice!;

		// Assert
		reply.Success.Should().BeTrue(because: "one requested name resolved");
		contract.Detail.Should().BeNull(
			because: "one tool asked for with detail=full is never answered short, a typo beside it included");
		contract.Part.Should().Be(alone.Tools!.Single().Part,
			because: "the page is the same part 1/N the tool returns alone, so part=2 continues it");
		JsonSerializer.Serialize(contract).Should().Be(JsonSerializer.Serialize(alone.Tools!.Single()),
			because: "the unresolved names change the notice, never the page");
		ToolContractShortForm.MeasureBytes(reply).Should().BeLessThanOrEqualTo(ToolContractShortForm.InlineReplyBudgetBytes,
			because: "the reply stays inline whatever was requested beside the tool");
		reply.Notice.Should().StartWith(partNotice, because: "the call that returns the next part is still spelled");
		if (reply.NotFound is not null) {
			reply.NotFound.Select(miss => miss.Name).Should().Equal(unresolved,
				because: "not-found entries that fit beside the page come back whole, with their suggestions");
			reply.Notice.Should().Be(partNotice, because: "nothing had to move into the notice");
		} else if (reply.Notice!.Contains("Not found, ask again by the right name:", StringComparison.Ordinal)) {
			reply.Notice.Should().Be($"{partNotice} Not found, ask again by the right name: {string.Join(", ", unresolved)}.",
				because: "names that do not fit as entries are all named in the notice");
		} else {
			reply.Notice.Should().Be(partNotice + ToolContractShortForm.UnresolvedNamesNote,
				because: "names that do not fit even as a list are still reported, never dropped silently");
		}
		(unresolvedCount != 400 || reply.Notice!.EndsWith(ToolContractShortForm.UnresolvedNamesNote, StringComparison.Ordinal))
			.Should().BeTrue(because: "anti-vacuity: four hundred names cannot fit beside a full page, so the last tier is exercised");
		(unresolvedCount != 12 || reply.NotFound is null).Should().BeTrue(
			because: "anti-vacuity: twelve not-found entries with suggestions do not fit beside a full page");
	}

	[Test]
	[Category("Unit")]
	[Description("The modify-business-process call shape names exactly the op tokens the bundled CrtProcessBuilder accepts, read from the server's own vocabulary rather than from a second hand-written list, so a new operation without a shape - or a shape for a renamed one - fails here (ENG-102797).")]
	public void ModifyCallShape_Should_NameExactlyTheOperationsTheBundledServerAccepts() {
		// Arrange
		string archive = BundledProcessBuilderSource.ReadAsText();

		// Act
		IReadOnlyList<string> accepted = BundledProcessBuilderSource.ModifyOperationTokens(archive);
		string[] shaped = [.. ToolContractShortForm.ModifyOperationShape.Select(LeadingWireName)];

		// Assert
		accepted.Should().Contain("setTimer",
			because: "anti-vacuity: the server vocabulary was read, and it carries the newest operation");
		shaped.Should().BeEquivalentTo(accepted,
			because: "the short contract is how an agent learns the operations without a 33 KB detail=full read; "
				+ "every accepted op must be shaped and every shaped op must be accepted");
		accepted.Should().NotContain("removeMapping",
			because: "the shape tells the caller there is no removeMapping, which stays true only while the server "
				+ "has none");
		ToolContractShortForm.CallShapes[ModifyBusinessProcessTool.ModifyBusinessProcessToolName]
			.Should().Contain("there is no removeMapping",
				because: "agents reach for removeMapping; the shape must say re-mapping overwrites instead");
	}

	[Test]
	[Category("Unit")]
	[Description("The fields inside the modify-business-process operation braces, with the op key the shape states once for all, are exactly the members of the bundled CrtProcessBuilder's operation descriptor, so a renamed or new operation field fails here as an unshaped op token does (ENG-102797).")]
	public void ModifyCallShape_Should_NameExactlyTheOperationFieldsTheBundledServerDeclares() {
		// Arrange
		string archive = BundledProcessBuilderSource.ReadAsText();

		// Act
		IReadOnlyList<string> members = BundledProcessBuilderSource.DataMemberNames(archive, "ProcessOperationDescriptor");
		string[] shaped = [
			"op", .. WireNames(ToolContractShortForm.ModifyOperationShape.Select(OperationFields)).Distinct()
		];

		// Assert
		members.Should().Contain("timer",
			because: "anti-vacuity: the operation descriptor was read, and it carries the newest operation's field");
		shaped.Should().BeEquivalentTo(members,
			because: "an operation field missing from the shape is one an agent can only find in detail=full, and a "
				+ "shaped field the server lacks is one it ignores or refuses");
	}

	[TestCase("BuildProcessRequest", "isTracing")]
	[TestCase("ProcessElementDescriptor", "timer")]
	[TestCase("ProcessFlowDescriptor", "results")]
	[TestCase("ProcessParameterDescriptor", "mergeFrom")]
	[TestCase("ProcessMappingDescriptor", "sourceColumn")]
	[Category("Unit")]
	[Description("Each create-business-process call shape list - descriptor, element fields with blocks, flow, parameter, mapping - names exactly the members of its contract type in the bundled CrtProcessBuilder, so a new descriptor field or element block without a shape fails here (ENG-102797).")]
	public void CreateCallShape_Should_NameExactlyTheMembersOfTheBundledServerContract(string contractType,
		string newestMember) {
		// Arrange
		string archive = BundledProcessBuilderSource.ReadAsText();

		// Act
		IReadOnlyList<string> members = BundledProcessBuilderSource.DataMemberNames(archive, contractType);
		string[] shaped = [.. WireNames(CreateShapeOf(contractType))];

		// Assert
		members.Should().Contain(newestMember,
			because: $"anti-vacuity: {contractType} was read, and it carries its newest member");
		shaped.Should().BeEquivalentTo(members,
			because: "a field missing from the shape is one an agent can only find in detail=full, and a shaped field "
				+ "the server lacks is one it refuses");
	}

	[TestCase(CreateBusinessProcessTool.CreateBusinessProcessToolName, typeof(CreateBusinessProcessArgs))]
	[TestCase(ModifyBusinessProcessTool.ModifyBusinessProcessToolName, typeof(ModifyBusinessProcessArgs))]
	[Category("Unit")]
	[Description("The args a process write tool's call shape names are wire names of its args record, and every required one is named, so a renamed or newly required argument fails here (ENG-102797).")]
	public void CallShapeArgs_Should_NameRealArgumentsAndEveryRequiredOne(string toolName, Type argsType) {
		// Arrange
		(string Name, bool Required)[] arguments = [
			.. argsType.GetProperties()
				.Select(property => (Attribute: property.GetCustomAttribute<JsonPropertyNameAttribute>(), property))
				.Where(pair => pair.Attribute is not null)
				.Select(pair => (pair.Attribute!.Name, pair.property.GetCustomAttribute<RequiredAttribute>() is not null))
		];
		IReadOnlyList<string> shape = toolName == CreateBusinessProcessTool.CreateBusinessProcessToolName
			? ToolContractShortForm.CreateArgsShape
			: ToolContractShortForm.ModifyArgsShape;

		// Act
		string[] shaped = [.. shape.SelectMany(entry => ArgumentName.Matches(entry).Select(match => match.Value))];

		// Assert
		arguments.Should().Contain(argument => argument.Required,
			because: "anti-vacuity: the args record was read, and the tool has required arguments");
		shaped.Should().BeSubsetOf(arguments.Select(argument => argument.Name),
			because: "an argument the shape names but the tool does not bind is refused as unknown");
		shaped.Should().Contain(arguments.Where(argument => argument.Required).Select(argument => argument.Name),
			because: "a required argument missing from the shape is the call that fails first");
		ToolContractShortForm.CallShapes[toolName].Should().StartWith($"SHAPE: args {{{string.Join(", ", shape)}}}",
			because: "the list checked here must be the one the shape prints");
	}

	[TestCase(CreateBusinessProcessTool.CreateBusinessProcessToolName)]
	[TestCase(ModifyBusinessProcessTool.ModifyBusinessProcessToolName)]
	[Category("Unit")]
	[Description("Over the real catalog, the default single lookup of a process write tool is short and carries its call shape whole, once (ENG-102797).")]
	public void DefaultLookup_Should_CarryTheCallShapeWhole_OfAProcessWriteTool(string toolName) {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();
		string shape = ToolContractShortForm.CallShapes[toolName];

		// Act
		ToolContractDefinition contract = tool.GetToolContracts(new ToolContractGetArgs([toolName])).Tools!.Single();

		// Assert
		contract.Detail.Should().Be(ToolContractShortForm.ShortDetail,
			because: "anti-vacuity: the shape rides on the short form, so the lookup must have been shortened");
		contract.Description.Should().Contain(shape,
			because: "the short form must hand the caller the descriptor or operations shape it builds the call from");
		contract.Description.IndexOf(shape, StringComparison.Ordinal)
			.Should().Be(contract.Description.LastIndexOf(shape, StringComparison.Ordinal),
				because: "the shape is appended once, however the contract reached its short form");
	}

	[Test]
	[Category("Unit")]
	[Description("Over the real catalog, create-business-process says the sentence the process-data-source-filters guide quotes as its gate for values in both of its forms: the full description, and the default short lookup through the filter gloss of its call shape. An agent that never asks for detail=full otherwise builds several lookup records of one column as separate conditions (ENG-105557).")]
	public void Lookup_Should_SayTheValuesGateSentence_InBothFormsOfCreateBusinessProcess() {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();
		const string toolName = CreateBusinessProcessTool.CreateBusinessProcessToolName;

		// Act
		ToolContractDefinition defaultContract =
			tool.GetToolContracts(new ToolContractGetArgs([toolName])).Tools!.Single();
		// detail=full of this contract arrives in parts (ENG-108230); read complete, the way an agent reads it.
		ToolContractDefinition fullContract = tool.ReadComplete(toolName);

		// Assert
		defaultContract.Detail.Should().Be(ToolContractShortForm.ShortDetail,
			because: "anti-vacuity: the default lookup is the short form agents read, so it must have been shortened");
		defaultContract.Description.Should().Contain(ValuesGateSentence,
			because: "the guide's gate quotes this sentence word for word, and the default lookup is what agents read");
		fullContract.Description.Should().Contain(ValuesGateSentence,
			because: "the gate accepts either form of the contract, so the full form must say the same words");
	}

	// The process-data-source-filters guide (clio-knowledge) uses `values` only when the create-business-process
	// contract says this sentence, quoted word for word. Reworded in the call shape, it costs every agent a
	// detail=full read before a multi-value filter; reworded in the full description too, it sends them to the
	// or-group fallback. Nothing fails but this test and its e2e twin in ToolContractGetToolE2ETests.
	private const string ValuesGateSentence = "any of several lookup records is ONE condition with values";

	[TestCase(7)]
	[TestCase(12)]
	[Category("Unit")]
	[Description("Over the real catalog, a default lookup of seven or twelve process tools - the bundle sizes agents request - returns create- and modify-business-process short and each carries its call shape whole: fitting shortens a contract once and never cuts what it kept; what does not fit even short is named in omitted (ENG-108230). Which of the OTHER contracts come back short is pinned by ToolContractPayloadBudgetTests (ENG-102797).")]
	public void DefaultBundleLookup_Should_KeepBothCallShapesWhole(int bundleSize) {
		// Arrange
		ToolContractGetTool tool = BuildToolWithRegistry();
		string[] processTools = [.. ProcessToolBundle.Take(bundleSize)];

		// Act
		ToolContractGetResponse reply = tool.GetToolContracts(new ToolContractGetArgs(processTools));

		// Assert
		reply.Tools!.Select(contract => contract.Name).Concat(reply.Omitted ?? []).Should().BeEquivalentTo(processTools,
			because: "fitting shortens contracts and, when even short they do not all fit, names the ones left out in "
				+ "omitted - it never drops one silently (ENG-108230)");
		reply.Tools!.Select(contract => contract.Name).Should().Equal(
			processTools.Where(name => reply.Tools!.Any(contract => contract.Name == name)),
			because: "the returned contracts keep the request order");
		ToolContractShortForm.MeasureBytes(reply).Should().BeLessThanOrEqualTo(ToolContractShortForm.InlineReplyBudgetBytes,
			because: "a bundle of any size stays one inline reply");
		foreach (string toolName in ToolContractShortForm.CallShapes.Keys) {
			ToolContractDefinition contract = reply.Tools!.Single(candidate => candidate.Name == toolName);
			contract.Detail.Should().Be(ToolContractShortForm.ShortDetail,
				because: $"anti-vacuity: {toolName} is the largest contract of the bundle, so it is shortened first");
			contract.Description.Should().Contain(ToolContractShortForm.CallShapes[toolName],
				because: "a bundle is how agents read these contracts before a build, and a cut shape is a guess");
		}
	}

	// The seven contracts the CAADT transcripts requested in one call, then five more process tools for a twelve.
	private static readonly string[] ProcessToolBundle = [
		CreateBusinessProcessTool.CreateBusinessProcessToolName, ModifyBusinessProcessTool.ModifyBusinessProcessToolName,
		"describe-business-process", "validate-process-graph", "list-user-tasks",
		"modify-business-process-as-new-version", "set-active-business-process-version", "get-process-signature",
		"run-process", "get-target-package", "compile-creatio", "get-process-page-facts"
	];

	// The wire name an operation entry starts with: "addFlow {source, ..." names addFlow.
	private static string LeadingWireName(string shapeEntry) => LeadingWireNamePattern.Match(shapeEntry).Value;

	// The fields an operation entry puts in braces, leaving the prose after them out: "addMapping {mapping}
	// (there is no removeMapping: ...)" holds the field mapping and no field named removeMapping.
	private static string OperationFields(string shapeEntry) =>
		shapeEntry[(shapeEntry.IndexOf('{') + 1)..shapeEntry.IndexOf('}')];

	// Every wire name in a list of shape entries. Outside parentheses an entry holds wire names and punctuation
	// only ("parameters[]?", "condition? | results?", "sourceElement+sourceElementParameter+sourceColumn?"); a
	// parenthesis glosses, as in "signal (signalStart)" or "kind? (sequence|conditional|default)".
	private static IEnumerable<string> WireNames(IEnumerable<string> shapeEntries) =>
		shapeEntries.SelectMany(entry => Word.Matches(Gloss.Replace(entry, string.Empty)).Select(match => match.Value));

	private static IEnumerable<string> CreateShapeOf(string contractType) => contractType switch {
		"BuildProcessRequest" => ToolContractShortForm.CreateDescriptorShape,
		"ProcessElementDescriptor" =>
			ToolContractShortForm.CreateElementShape.Concat(ToolContractShortForm.CreateElementBlockShape),
		"ProcessFlowDescriptor" => ToolContractShortForm.CreateFlowShape,
		"ProcessParameterDescriptor" => ToolContractShortForm.CreateParameterShape,
		"ProcessMappingDescriptor" =>
			ToolContractShortForm.CreateMappingTargetShape.Concat(ToolContractShortForm.CreateMappingSourceShape),
		_ => throw new ArgumentOutOfRangeException(nameof(contractType), contractType, "No call shape list.")
	};

	private static readonly Regex LeadingWireNamePattern = new(@"^[A-Za-z]+", RegexOptions.CultureInvariant);

	private static readonly Regex Gloss = new(@"\([^)]*\)", RegexOptions.CultureInvariant);

	private static readonly Regex Word = new(@"[A-Za-z]+", RegexOptions.CultureInvariant);

	private static readonly Regex ArgumentName = new(@"[a-z]+(?:-[a-z]+)*", RegexOptions.CultureInvariant);

	private static int MeasureReply(IReadOnlyList<ToolContractDefinition> contracts) =>
		ToolContractShortForm.MeasureBytes(new ToolContractGetResponse(true, Tools: contracts));

	private static int MeasureFitted(ToolContractShortForm.FittedContracts fitted) =>
		ToolContractShortForm.MeasureBytes(new ToolContractGetResponse(true, Tools: fitted.Tools,
			Omitted: fitted.Omitted, Notice: fitted.Notice));

	// A contract that is mostly input schema, which the short form keeps: its short form is large too.
	private static ToolContractDefinition BuildWideContract(string name, int inputFields) {
		ToolContractDefinition contract = BuildContract(name, descriptionSentences: 5, examples: 1);
		return contract with {
			InputSchema = contract.InputSchema with {
				Properties = [.. Enumerable.Range(1, inputFields).Select(index => new ToolContractField(
					$"field-number-{index}", "string", $"What probe field number {index} carries. More words follow."))]
			}
		};
	}

	private static ToolContractDefinition BuildContract(string name, int descriptionSentences, int examples) {
		string description = string.Join(" ", Enumerable.Range(1, descriptionSentences)
			.Select(index => $"Sentence number {index} explains one more rule of this probe tool."));
		return new ToolContractDefinition(
			name,
			description,
			new ToolInputSchemaContract(
				["environment-name"],
				[new ToolContractField("environment-name", "string", "Registered environment. Second sentence here.")],
				Validators: [new ToolContractValidator("probe-rule", "probe-refused", Field: "environment-name")]),
			new ToolOutputContract("envelope", "success", ["success == false"],
				[new ToolContractField("success", "boolean", "Whether it worked. More words follow.")]),
			new ToolErrorContract([new ToolErrorCodeContract("probe-refused", "The probe refused the call.")]),
			[],
			[],
			Enumerable.Range(1, examples)
				.Select(index => new ToolContractExample(
					$"Example {index} " + new string('x', 400),
					new Dictionary<string, object?> { ["environment-name"] = "dev" }))
				.ToArray(),
			new ToolFlowHint([name], "Call it directly."),
			[],
			[],
			Preconditions: ["The environment must be registered."]);
	}

	private static ToolContractDefinition WithInputField(ToolContractField field, IReadOnlyDictionary<string, object?> exampleArguments) {
		ToolContractDefinition baseline = BuildContract("probe-tool", descriptionSentences: 200, examples: 0);
		return baseline with {
			InputSchema = baseline.InputSchema with { Properties = [field] },
			Examples = [new ToolContractExample("probe", exampleArguments)]
		};
	}

	private static string FieldDescription(ToolContractDefinition contract, string fieldName) =>
		contract.InputSchema.Properties.Single(field => field.Name == fieldName).Description;

	private static ToolContractGetTool BuildToolWithRegistry() {
		IFeatureToggleService featureToggle = Substitute.For<IFeatureToggleService>();
		featureToggle.IsEnabled(Arg.Any<Type>()).Returns(true);
		McpToolInvokerRegistry registry = new(
			Substitute.For<IServiceProvider>(),
			typeof(SchemaSyncTool).Assembly,
			featureToggle,
			JsonSerializerOptions.Default);
		return new ToolContractGetTool(registry);
	}
}
