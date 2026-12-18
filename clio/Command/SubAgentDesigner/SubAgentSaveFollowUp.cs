using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

using Clio.Common;
using static Clio.Command.SubAgentDesigner.SubAgentDesignSchema;

namespace Clio.Command.SubAgentDesigner;

/// <summary>
/// The steps that follow a Sub-agent save. The save is done by then, so none of them fails the answer: a step that
/// fails adds a notice, never an error that would make the caller repeat the save.
/// </summary>
public interface ISubAgentSaveFollowUp {
	/// <summary>
	/// Adds the notices the saved status calls for: the Call Creatio.ai element's Sub-agent list is read once, to say
	/// when the save broke it or left an Active Sub-agent out; an In development one is checked against
	/// <c>CanDevelopAISkills</c>: without that right the caller cannot select it in the Call Creatio.ai element, and where
	/// the environment lacks the operation nobody can; a process that calls it still runs it, unless it runs with the
	/// permissions of a user without the right.
	/// </summary>
	/// <param name="status">The status the Sub-agent was saved with; a status that cannot be read adds nothing.</param>
	/// <param name="uId">The saved Sub-agent.</param>
	/// <param name="notices">Where the notices are added.</param>
	void AddNotices(SubAgentStatus status, Guid uId, List<string> notices);

	/// <summary>
	/// Reads the saved Sub-agent back. A read right after a save can fail while another writer saves the same
	/// Sub-agent, so it is retried; when it still fails the answer is the saved schema, with a notice.
	/// </summary>
	/// <param name="uId">The saved Sub-agent.</param>
	/// <param name="cultures">The cultures to read the captions in.</param>
	/// <param name="culture">The culture of the captions shown.</param>
	/// <param name="saved">The schema that was sent.</param>
	/// <param name="notices">Where a failed read-back is reported.</param>
	/// <returns>The Sub-agent as it reads back, or as it was sent.</returns>
	SubAgentView ReadBack(Guid uId, IReadOnlyList<string> cultures, string culture, JsonObject saved,
		List<string> notices);
}

/// <inheritdoc cref="ISubAgentSaveFollowUp"/>
public sealed class SubAgentSaveFollowUp(
	ISubAgentDesignerClient client,
	IDataServiceRowReader reader,
	ICreatioRightsClient rights,
	IRetryDelay retryDelay) : ISubAgentSaveFollowUp {

	internal const int ReadAttempts = 3;

	internal const string DevelopOperation = "CanDevelopAISkills";

	/// <summary>What an In development Sub-agent does in a process that already calls it.</summary>
	private const string RunsAnyway = "A process that already calls it still runs it, unless the process runs with "
		+ $"the permissions of a user who lacks {DevelopOperation}: that call ends InactiveIntent.";

	/// <summary>The wait between read-back attempts; a read right after a save can fail while another writer saves.</summary>
	internal static readonly TimeSpan ReadRetryDelay = TimeSpan.FromSeconds(3);

	/// <inheritdoc />
	public void AddNotices(SubAgentStatus status, Guid uId, List<string> notices) {
		Safely(notices, "the Call Creatio.ai element's Sub-agent list could not be checked",
			() => AddListNotices(status, uId, notices));
		Safely(notices, $"the {DevelopOperation} check could not run", () => AddDevelopNotice(status, notices));
	}

	/// <inheritdoc />
	public SubAgentView ReadBack(Guid uId, IReadOnlyList<string> cultures, string culture, JsonObject saved,
		List<string> notices) {
		string lastError = null;
		for (int attempt = 1; attempt <= ReadAttempts; attempt++) {
			try {
				return ViewOf(client.GetSchema(uId, cultures), culture);
			} catch (Exception exception) {
				// No cancellation token here: an OperationCanceledException is an HTTP timeout, a failure like any other.
				lastError = Message(exception);
				if (attempt < ReadAttempts) {
					retryDelay.Wait(ReadRetryDelay);
				}
			}
		}
		notices.Add($"The save succeeded, but reading the Sub-agent back failed ({lastError}); the answer shows what "
			+ "was sent.");
		return ViewOf(saved, culture);
	}

	/// <summary>Reads the element's Sub-agent list once and says when the save broke it or left the Sub-agent out.</summary>
	private void AddListNotices(SubAgentStatus status, Guid uId, List<string> notices) {
		if (status is not { IsListed: true }) {
			return;
		}
		SubAgentListAnswer list = client.GetActiveApiSchemas();
		if (!list.Success) {
			notices.Add("The Call Creatio.ai element's Sub-agent list now fails for every user"
				+ (list.Error is null ? "." : $": {list.Error}.")
				+ " Two Active or In development Sub-agents probably share a caption; change one of them.");
		} else if (status == SubAgentStatus.Active && !list.UIds.Contains(uId)) {
			notices.Add("The Sub-agent is saved but the Call Creatio.ai element's Sub-agent list does not show it yet; "
				+ "on a web farm another node can lag behind.");
		}
	}

	/// <summary>
	/// Checks the caller's right first: it answers for every user, while the operation list it falls back to, to tell
	/// a missing operation from a missing grant, is readable by administrators only.
	/// </summary>
	private void AddDevelopNotice(SubAgentStatus status, List<string> notices) {
		if (status != SubAgentStatus.InDevelopment) {
			return;
		}
		bool granted;
		try {
			granted = rights.GetCanExecuteOperation(DevelopOperation, new CreatioRequestOptions());
		} catch (InvalidOperationException) {
			// The rights service answers a refusal, and an operation it does not know, with a non-JSON page.
			granted = false;
		}
		if (granted) {
			return;
		}
		switch (DevelopOperationExists()) {
			case false:
				notices.Add($"Saved In development, but this environment has no {DevelopOperation} operation: nobody can "
					+ "select it in the Call Creatio.ai element until an administrator adds "
					+ $"`{DevelopOperation}` and grants it, or the Sub-agent is made Active. {RunsAnyway}");
				break;
			case true:
				notices.Add($"Saved In development, but you do not have {DevelopOperation}: only users who have it can "
					+ "select an In development Sub-agent in the Call Creatio.ai element. An administrator can grant it, or "
					+ $"make the Sub-agent Active. {RunsAnyway}");
				break;
			default:
				notices.Add($"Saved In development, but you do not have {DevelopOperation}: only users who have it can "
					+ "select an In development Sub-agent in the Call Creatio.ai element. An administrator can grant it, or "
					+ "add it where the environment has no such operation, or make the Sub-agent Active. "
					+ RunsAnyway);
				break;
		}
	}

	/// <summary>Whether the environment has the operation; <see langword="null"/> when the user may not read the list.</summary>
	private bool? DevelopOperationExists() {
		try {
			return reader.Select("SysAdminOperation", ["Id"],
				new Dictionary<string, string> { ["Code"] = DevelopOperation }).Count > 0;
		} catch (Exception exception) when (exception is not OutOfMemoryException) {
			// No cancellation token here: an OperationCanceledException is an HTTP timeout, a failure like any other.
			return null;
		}
	}

	private static void Safely(List<string> notices, string what, Action step) {
		try {
			step();
		} catch (Exception exception) {
			// No cancellation token here: an OperationCanceledException is an HTTP timeout, a failure like any other.
			notices.Add($"The Sub-agent is saved, but {what}: {Message(exception)}");
		}
	}
}
