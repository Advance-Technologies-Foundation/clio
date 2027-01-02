using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Clio.Command.ProcessModel;

/// <summary>
/// The outcome of <see cref="ProcessBlockKeyCheck"/>: at most one refusal, plus the describe read-back fields the
/// write path ignores.
/// </summary>
/// <param name="Error">The refusal, or <c>null</c> when every key the caller sent is one the server reads.</param>
/// <param name="IgnoredReadBacks">
/// Describe-only fields that were sent back and will be ignored, in one summary line - tolerated, never refused. Not
/// written to the caller: the server names the same fields in its own warning (see <see cref="ProcessBlockKeyCheck"/>).
/// </param>
public sealed record ProcessBlockKeyCheckResult(string Error, IReadOnlyList<string> IgnoredReadBacks) {

	/// <summary>Nothing to say about this payload.</summary>
	public static readonly ProcessBlockKeyCheckResult Clean = new(null, []);

}

/// <summary>
/// Refuses a process element, or one of its configuration blocks, that carries a key the server does not read
/// (ENG-103085).
/// </summary>
/// <remarks>
/// <para>CrtProcessBuilder reads the request through WCF's <c>DataContractJsonSerializer</c>. Before 1.6.6.136 it
/// DROPPED a member its contract does not declare, so a misplaced key never reached a server-side guard: a
/// <c>filter</c> nested inside <c>readData</c> instead of beside it saved green, and every Read data read the first
/// record of the object. From 1.6.6.136 the server refuses an undeclared key and ignores a describe read-back with a
/// warning (ENG-95244). This check still runs first: it answers before anything is sent, with where the key belongs,
/// and it covers a host whose server check reports itself unavailable. Every caller requires the create/modify floor
/// (1.6.6.299 today), which keeps out every older package; the floor compares numbers only, so it keeps out the other package line (1.6.3.x today)
/// only while that line stamps lower numbers - should it ever stamp that floor or above without the ENG-95244 check, a
/// replayed read-back member would be dropped there with no word from either side. It sits beside <see cref="IProcessPageFactsChecker"/>, the other pre-send guard of the same
/// payloads.</para>
/// <para>The key sets mirror the server's request contracts one type per <see cref="KeySet"/> and are held equal
/// to the bundled CrtProcessBuilder by <c>ProcessBlockKeyCheckTests</c>, so a new server member cannot be refused
/// here by a stale list. Fields <c>describe-business-process</c> reports but the write path does not take
/// (<c>sourceSchemaUId</c>, <c>outputs</c>, <c>position</c>, ...) are DERIVED read-backs: a described block fed
/// back keeps building. clio tolerates them and says nothing: the server they reach (every caller requires
/// the create/modify floor, 1.6.6.299 today) ignores them and names them in its own "Read-only fields copied from describe were
/// ignored" warning, which names them and, where it can, the key that changes each. A second warning from clio about
/// the same fields only doubled the noise of a describe -> setElement round trip. The accepted cost: on a host whose
/// server check reports itself unavailable, the server's warning says the request was not checked and may name none of
/// these fields, where clio used to name them.</para>
/// </remarks>
internal static class ProcessBlockKeyCheck {

	private const int MaxReportedKeys = 8;
	private const string Filter = "filter";
	private const string Signal = "signal";
	private const string Timer = "timer";
	private const string Source = "source";
	private const string ElementKey = "element";
	private const string ElementUpdateKey = "elementUpdate";
	private const string ElementNameKey = "elementName";

	/// <summary>One server request contract: the keys it declares and, for object-valued keys, their own sets.</summary>
	internal sealed class KeySet {

		private readonly Dictionary<string, KeySet> _children = new(StringComparer.Ordinal);
		private readonly HashSet<string> _keys;

		/// <param name="contractType">The server request contract the keys mirror.</param>
		/// <param name="label">The caller-facing name of the block.</param>
		/// <param name="describeType">The describe type whose extra members <paramref name="readBack"/> names.</param>
		/// <param name="keys">The contract's keys, space-separated.</param>
		/// <param name="readBack">Describe-only keys tolerated (the server names them), space-separated.</param>
		/// <param name="pointers">Where a commonly misplaced or misspelled key belongs.</param>
		internal KeySet(string contractType, string label, string describeType, string keys, string readBack = null,
				IReadOnlyDictionary<string, string> pointers = null) {
			ContractType = contractType;
			Label = label;
			DescribeType = describeType;
			_keys = new HashSet<string>(Split(keys), StringComparer.Ordinal);
			ReadBack = new HashSet<string>(Split(readBack), StringComparer.Ordinal);
			Pointers = pointers ?? new Dictionary<string, string>(StringComparer.Ordinal);
		}

		private static string[] Split(string keys) =>
			(keys ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);

		/// <summary>The server's contract type these keys mirror.</summary>
		internal string ContractType { get; }

		/// <summary>The caller-facing name of the block, as the contracts spell it.</summary>
		internal string Label { get; }

		/// <summary>The server's describe type whose extra members <see cref="ReadBack"/> names, or <c>null</c>.</summary>
		internal string DescribeType { get; }

		/// <summary>Every key the server's contract declares.</summary>
		internal IReadOnlyCollection<string> Keys => _keys;

		/// <summary>Describe-only, derived keys: ignored by the write path, never refused; the server names them.</summary>
		internal IReadOnlySet<string> ReadBack { get; }

		/// <summary>Where a commonly misplaced or misspelled key belongs, keyed by that key.</summary>
		internal IReadOnlyDictionary<string, string> Pointers { get; }

		/// <summary>The nested key sets, by the key whose value (an object or an array of objects) they describe.</summary>
		internal IReadOnlyDictionary<string, KeySet> Children => _children;

		/// <summary>
		/// Describe-only keys whose value a write takes under another key, each with where: refused when they carry a
		/// value, ignored like a read-back when they are <c>null</c> or <c>[]</c> - the server's own rule
		/// (CrtProcessBuilder <c>ReadBackKeys.WrittenElsewhere</c> and the parameter bindings).
		/// </summary>
		internal IReadOnlyDictionary<string, string> WrittenElsewhere => _writtenElsewhere;

		private readonly Dictionary<string, string> _writtenElsewhere = new(StringComparer.Ordinal);

		/// <summary>
		/// Members the server's contract declares that the payload must not carry, each with the tool argument clio
		/// sets it from: a confirmation is the user's yes, so it travels only in the argument the refusal names, and
		/// a copy written into the payload - in any letter case - is refused with a pointer to that argument.
		/// </summary>
		internal IReadOnlyDictionary<string, string> ArgumentOwned => _argumentOwned;

		private readonly Dictionary<string, string> _argumentOwned = new(StringComparer.OrdinalIgnoreCase);

		/// <summary>Marks <paramref name="key"/> as set by clio from the tool argument <paramref name="argument"/>.</summary>
		internal KeySet OwnedByArgument(string key, string argument) {
			_argumentOwned[key] = argument;
			return this;
		}

		/// <summary>Marks each of <paramref name="keys"/> as written elsewhere, at <paramref name="where"/>.</summary>
		internal KeySet Elsewhere(string keys, string where) {
			foreach (string key in Split(keys)) {
				_writtenElsewhere[key] = where;
			}
			return this;
		}

		internal bool Declares(string key) => _keys.Contains(key);

		/// <summary>Links <paramref name="child"/> under every space-separated key in <paramref name="keys"/>.</summary>
		internal KeySet With(string keys, KeySet child) {
			foreach (string key in Split(keys)) {
				_children[key] = child;
			}
			return this;
		}

		/// <summary>Links <paramref name="child"/> under its own label.</summary>
		internal KeySet With(KeySet child) => With(child.Label, child);

	}

	private const string Performer = "performer";
	private const string Recipient = "recipient";
	private const string RecordId = "recordId";
	private const string Display = "display";
	private const string AnObject = "an object";
	private const string Attachments = "attachments";

	private static readonly IReadOnlyDictionary<string, string> DataBlockPointers = BuildDataBlockPointers();

	private static Dictionary<string, string> BuildDataBlockPointers() {
		Dictionary<string, string> pointers = new(StringComparer.Ordinal);
		foreach (string synonym in "object entity entityName entitySchemaName entitySchema schema schemaName objectName"
				.Split(' ')) {
			pointers[synonym] = $"a data block names its object in '{Source}' (for example \"{Source}\":\"Contact\")";
		}
		return pointers;
	}

	private static Dictionary<string, string> PointerMap(params (string Key, string Text)[] entries) =>
		entries.ToDictionary(entry => entry.Key, entry => entry.Text, StringComparer.Ordinal);

	#region Key sets (mirror the bundled CrtProcessBuilder request contracts)

	// Keys are space-separated and mirror each contract's [DataMember] names; ProcessBlockKeyCheckTests holds them
	// equal to the bundled archive, so the order here is irrelevant and a typo fails the drift test.

	private static readonly KeySet ElementParameterRef = new("FilterElementParameterRef", "elementParameter", null,
		"elementName parameter column");

	private static readonly KeySet FilterCondition = new KeySet("FilterConditionDescriptor", "filter condition", null,
			"column comparison value values displayValue processParameter elementParameter expression macro macroArgument "
			+ "datePart")
		.With(ElementParameterRef);

	private static readonly KeySet FilterGroup = BuildFilterGroup();

	private static KeySet BuildFilterGroup() {
		KeySet group = new KeySet("FilterGroupDescriptor", "filter group", null, "logicalOperation conditions groups")
			.With("conditions", FilterCondition);
		return group.With("groups", group);
	}

	private static readonly KeySet RecordFilter = new KeySet("FilterDescriptor", Filter, null,
			"object logicalOperation conditions groups",
			pointers: PointerMap(
				(Source, "a filter names the object it filters in 'object'"),
				("filters", "a filter's conditions go in 'conditions' and nested groups in 'groups'")))
		.With("conditions", FilterCondition)
		.With("groups", FilterGroup);

	private static readonly KeySet SignalBlock = new("ProcessSignalDescriptor", Signal, "DescribeSignalInfo",
		"entity on changedColumns", "entitySchemaUId");

	// The keys that name a custom signal in a 'signal' block, in any letter case: what a caller sends when it asks for a
	// signal start with a name, or puts a wait's or throw's name in the wrong block. CrtProcessBuilder (from 1.6.6.288)
	// answers them by the block's owner: a signalStart whose block names no 'entity' is refused as a custom-signal
	// start, which is not buildable; any other owner gets the ordinary refusal, pointing a wait or throw at its own
	// block. clio checks the block before sending and gives the same answers. The set mirrors the package's
	// RequestKeyHint.CustomSignalNameKeys; BundledProcessBuilderPackageTests pins the two together.
	internal static readonly HashSet<string> CustomSignalStartKeys = new(StringComparer.OrdinalIgnoreCase) {
		"name", Signal, "signalName", "customSignal", "customSignalName", "message", "messageName",
		"waitingRandomSignal", "randomSignal"
	};

	// The package's ProcessElementFactory.NotBuildableKinds, word for word; BundledProcessBuilderPackageTests pins it.
	internal const string NotBuildableKinds = "Inclusive and event-based gateways, custom-signal starts, event "
		+ "sub-processes and boundary or non-interrupting events are not buildable yet: tell the user they can add them "
		+ "in the classic process designer.";

	private const string SignalStartType = "signalstart";

	// The kinds that take a signal or message name in a block of their own, by type token (the package's
	// RequestKeyHint.OwnNameBlocks): a name sent in their 'signal' block is pointed there.
	private static readonly Dictionary<string, (string Block, string What)> OwnNameBlocks = new(StringComparer.Ordinal) {
		["signalwait"] = ("signalWait", "signal name"),
		["signalthrow"] = ("signalThrow", "signal name"),
		["messagewait"] = ("messageWait", "message name"),
		["messagethrow"] = ("messageThrow", "message name"),
		["messagestart"] = ("messageStart", "message name")
	};

	private static string TypeToken(JsonNode type) =>
		(type as JsonValue)?.TryGetValue(out string text) == true ? text.Trim().ToLowerInvariant() : null;

	/// <summary>
	/// Whose <c>signal</c> block the walk is in: an element of a type, or the element a <c>setSignal</c> operation
	/// targets. <see cref="Known"/> is false for a setSignal whose target no earlier addElement or removeElement of the
	/// batch names: its type is in the stored process, which this check does not read, so the server answers that
	/// block's custom signal name itself unless the block names a record, which every owner gets refused for. A target an earlier removeElement removed is known and has no type.
	/// </summary>
	private readonly record struct SignalOwner(string Type, bool ViaSetSignal, bool Known);

	// The Timer start's schedule (ENG-91849). Element-level like 'signal', not a configuration block: it is set on
	// create and addElement and changed by its own setTimer operation, never through setElement. Describe reports the
	// write members in their write shape plus three describe-only members - the cron as stored, the stored kind when
	// the cron does not match it, and the live scheduler state - so a described block replays unchanged. clio checks
	// keys only: the schedule rules (which fields each kind takes, the cron, the zone) are the server's.
	private static readonly KeySet TimerBlock = new KeySet("ProcessTimerDescriptor", Timer, "DescribeTimerInfo",
			"schedule every at fromHour toHour daysOfWeek dayOfMonth weekday workday month cron start end timeZone "
				+ "repeatOnMisfire",
			"storedCron designerKind scheduled",
			PointerMap(
				("cronExpression", "a Quartz cron is 'cron', with \"schedule\": \"cron\""),
				("interval", "a repeat step is 'every', a calendar-aligned cron step rather than an interval")))
		.With(new KeySet("ProcessTimerWeekdayDescriptor", "weekday", null, "position day"));

	private static readonly KeySet ReadDataSort = new("ReadDataSortDescriptor", "sort", null, "column direction");

	private static readonly KeySet ReadDataBlock = new KeySet("ReadDataConfigDescriptor", "readData",
			"DescribeReadDataInfo", "source mode aggregation columns numberOfRecords sort", "sourceSchemaUId outputs",
			DataBlockPointers)
		.With(new KeySet("ReadDataAggregationDescriptor", "aggregation", null, "function column"))
		.With(ReadDataSort);

	private static readonly KeySet ColumnValue = new("ChangeDataValueDescriptor", "values entry", null,
		"column value processParameter sourceElement sourceElementParameter sourceColumn expression selectionColumn");

	private static readonly KeySet ChangeDataBlock = new KeySet("ChangeDataConfigDescriptor", "changeData",
			"DescribeChangeDataInfo", "source values", "sourceSchemaUId", DataBlockPointers)
		.With("values", ColumnValue);

	private static readonly KeySet AddDataBlock = new KeySet("AddDataConfigDescriptor", "addData",
			"DescribeAddDataInfo", "source mode selection values", "sourceSchemaUId selectionSchemaUId", DataBlockPointers)
		.With("values", ColumnValue);

	private static readonly KeySet DeleteDataBlock = new("DeleteDataConfigDescriptor", "deleteData",
		"DescribeDeleteDataInfo", Source, "sourceSchemaUId", DataBlockPointers);

	private static readonly KeySet TaskPerformer = new("UserTaskPerformerDescriptor", Performer,
		"DescribeUserTaskPerformerInfo", "type contact role showPage", "roleDisplay");

	// One entry per attachment row. A described entry carries its stored row (slot), the levels bound and any
	// issues; fed back verbatim (the modify recipe: describe, edit the list, send it back) they are tolerated.
	// Named on its own because email.attachments is the one LIST of this walk whose wrong shape is refused before
	// sending (see Walk.RefusesEntryListShape).
	private static readonly KeySet EmailAttachment = new("SendEmailAttachmentDescriptor", "attachment",
		"DescribeSendEmailAttachment", "processParameter sourceElement sourceElementParameter expression value",
		"slot bindingLevels issues");

	private static readonly KeySet EmailBlock = new KeySet("SendEmailDescriptor", "email", "DescribeSendEmailInfo",
			"messageSource template templateEntity body bodyFormat mode sender subject to cc bcc importance ignoreErrors "
			+ "attachments " + Performer,
			"templateDisplay senderDisplay hasBody")
		.With(new KeySet("SendEmailTemplateEntityDescriptor", "templateEntity", null,
			"processParameter sourceElement sourceElementParameter expression"))
		.With("to cc bcc", new KeySet("SendEmailRecipientDescriptor", Recipient, null,
			"value processParameter expression referenceSchema"))
		.With(Attachments, EmailAttachment)
		.With(TaskPerformer);

	private static readonly KeySet AccessRightsEntry = new KeySet("AccessRightsEntryDescriptor", "access rights entry",
			null, "operations level grantee")
		.With(new KeySet("AccessRightsGranteeDescriptor", "grantee", "DescribeAccessRightsGrantee",
				"type role contact " + Filter, Display)
			.With(RecordFilter));

	private static readonly KeySet AccessRightsBlock = new KeySet("ChangeAccessRightsDescriptor", "accessRights",
			"DescribeAccessRightsInfo", "object considerTimeInFilter add remove",
			"objectSchemaUId addUnreadable removeUnreadable",
			PointerMap((Source, "the accessRights block names its object in 'object'")))
		.With("add remove", AccessRightsEntry);

	private static readonly KeySet ApprovalBlock = new KeySet("ApprovalDescriptor", "approval", "DescribeApprovalInfo",
			"purpose object recordId approver allowDelegation notifyApprover notifyAuthor ignoreEmailErrors",
			"objectUId recordIdDisplay approverEmployeeDisplay approverRoleDisplay approverEmailTemplateDisplay "
			+ "authorEmailTemplateDisplay approvalSchemaUId",
			PointerMap(
				("approverType", "write the approver nested: \"approver\":{\"type\":...}"),
				("approverEmployee", "write the approver nested: \"approver\":{\"type\":\"employee\",\"employee\":...}"),
				("approverRole", "write the approver nested: \"approver\":{\"type\":\"role\",\"role\":...}"),
				("approverEmailTemplate", "write it nested: \"notifyApprover\":{\"emailTemplate\":...}"),
				("authorEmailTemplate", "write it nested: \"notifyAuthor\":{\"emailTemplate\":...}"),
				(Recipient, "write it nested: \"notifyAuthor\":{\"recipient\":{...}}")))
		.With(new KeySet("ApprovalRecordDescriptor", RecordId, null,
			"recordId processParameter sourceElement sourceElementParameter"))
		.With(new KeySet("ApprovalApproverDescriptor", "approver", null, "type employee role"))
		.With(new KeySet("ApprovalNotificationDescriptor", "notifyApprover", null, "emailTemplate"))
		.With(new KeySet("ApprovalAuthorNotificationDescriptor", "notifyAuthor", null, "emailTemplate recipient")
			.With(new KeySet("ApprovalRecipientDescriptor", Recipient, null, "value processParameter")));

	private static readonly KeySet FormulaBlock = new KeySet("FormulaTaskDescriptor", "formula", "DescribeFormulaInfo",
			"body target resultProcessParameter elementName elementParameter entityColumnUId")
		.With(new KeySet("FormulaTargetDescriptor", "target", null,
			"resultProcessParameter elementName elementParameter entityColumnUId unresolved"));

	private static readonly KeySet OpenEditPageBlock = new KeySet("OpenEditPageConfigDescriptor", "openEditPage",
			"DescribeOpenEditPageInfo",
			"page pageSchemaUId recordType editMode defaultValues recordId recommendation hint performer logActivity "
			+ "resultsByColumn completion",
			"object pageTypeUId",
			PointerMap(("completionMode", "write it nested: \"completion\":{\"mode\":...}")))
		.With("defaultValues", ColumnValue)
		.With(new KeySet("OpenEditPageRecordDescriptor", RecordId, null,
			"value processParameter sourceElement sourceElementParameter sourceColumn expression"))
		.With(new KeySet("OpenEditPagePerformerDescriptor", Performer, "DescribeOpenEditPagePerformerInfo",
			"type contact role showPage", "roleDisplay"))
		.With(new KeySet("LogActivityDescriptor", "logActivity", "DescribeOpenEditPageLogActivityInfo",
				"enabled startIn duration remindIn showInCalendar priority", "priorityId")
			.With("startIn duration remindIn", new KeySet("ActivityIntervalDescriptor", "interval",
				"DescribeActivityIntervalInfo", "value expression unit", "period")))
		.With(new KeySet("OpenEditPageResultsByColumnDescriptor", "resultsByColumn",
			"DescribeOpenEditPageResultsByColumnInfo", "enabled column", "columnUId"))
		.With(new KeySet("OpenEditPageCompletionDescriptor", "completion", null, "mode"));

	private static readonly KeySet PreconfiguredPageBlock = new KeySet("PreconfiguredPageDescriptor",
			"preconfiguredPage", "DescribePreconfiguredPageInfo", "page performer buttons dataSources recommendation",
			"pageUiType connectedObject connectedObjectRecord inSync shadowedPageParameters")
		.With(new KeySet("PreconfiguredPagePerformerDescriptor", Performer, "DescribePreconfiguredPagePerformer",
			"type contact role showPage"))
		.With("buttons", new KeySet("PreconfiguredPageButtonDescriptor", "button", "DescribePreconfiguredPageButton",
			"name caption event validate"))
		.With("dataSources", new KeySet("PreconfiguredPageDataSourceDescriptor", "dataSource",
			"DescribePreconfiguredPageDataSource", "name entitySchemaName", "parameter"));

	private static readonly KeySet SubProcessBlock = new KeySet("SubProcessDescriptor", "subProcess",
			"DescribeSubProcessInfo", "processName processUId resync multiInstanceOptions",
			"processCaption multiInstance inSync",
			PointerMap(("process", "name the called process in 'processName' (or 'processUId')")))
		.With(new KeySet("MultiInstanceOptionsDescriptor", "multiInstanceOptions", "DescribeMultiInstanceOptions",
			"enabled executionMode ignoreErrors",
			"inputCollection outputCollection completedIterationsCount terminatedIterationsCount totalIterationsCount "
			+ "calleeInSync"));

	private static readonly KeySet ScriptTaskBlock = new("ScriptTaskDescriptor", "scriptTask", "DescribeScriptTaskInfo",
		"body forInterpretedProcess");

	// One value-source vocabulary for every value the block takes; describe adds the designer's 'display' to each.
	private static readonly KeySet FileProcessingValueSource = new("FileProcessingValueSourceDescriptor",
		"value source", "DescribeFileProcessingValueSource",
		"value processParameter sourceElement sourceElementParameter sourceColumn expression", Display);

	private static readonly KeySet FileProcessingBlock = new KeySet("FileProcessingDescriptor", "fileProcessing",
			"DescribeFileProcessingInfo", "source action attachments report files saveTo",
			"actionStored bindingLevels outputs issues")
		.With(new KeySet("FileProcessingAttachmentsDescriptor", Attachments, "DescribeFileProcessingAttachmentsInfo",
				"object recordId numberOfRecords sort storage fileObject linkColumn")
			.With(RecordId, FileProcessingValueSource)
			.With(ReadDataSort))
		.With(new KeySet("FileProcessingReportDescriptor", "report", "DescribeFileProcessingReportInfo",
				"printable recordId separateReports fileNameSuffix fileNameSuffixColumn object type",
				"caption convertToPdf")
			.With($"{RecordId} fileNameSuffix", FileProcessingValueSource))
		// 'files' is described in the shared value-source shape, so only its 'display' is a read-back. Describe DOES
		// report a 'sourceColumn' there - FileProcessingBlockDescriber decodes a Files binding to a column of a record -
		// but the write contract has no such member: dropped, the binding would name the record, not its column, so it
		// stays refused, and the pointer tells the resubmitting caller how to keep the stored binding.
		.With(new KeySet("FileProcessingFilesDescriptor", "files", "DescribeFileProcessingValueSource",
			"processParameter sourceElement sourceElementParameter expression value", Display,
			PointerMap(("sourceColumn", "describe reports 'files' this way when Files is bound to a column of a "
				+ "record, a binding the 'files' group cannot write; on setElement leave 'files' out to keep the "
				+ "stored binding, or bind another source"))))
		.With(new KeySet("FileProcessingSaveToDescriptor", "saveTo", "DescribeFileProcessingSaveToInfo",
				"object recordId linkColumn storage fileObject")
			.With(RecordId, FileProcessingValueSource));

	// The Call web service block. Describe reports every write member in its write shape ('service' is the name string
	// on both sides, the raw UId sits in the describe-only 'serviceUId'), so a described block replays unchanged and its
	// five describe-only members are tolerated, never refused - except a fractional 'timeoutSeconds', which the
	// server cannot read (RefuseFractionalTimeout).
	private static readonly KeySet WebServiceBlock = new KeySet("WebServiceDescriptor", "webService", "DescribeWebServiceInfo",
		"service method timeoutSeconds ignoreErrors", "serviceUId serviceResolved methodResolved issues parameters");

	// The Send chat message block (ENG-96034). 'from' and 'to' take the shared value-source vocabulary of the
	// fileProcessing block; 'columnValues' entries are changeData values entries, named here for the block they sit in.
	// Describe reports every write member in its write shape, so a described block replays unchanged and its three
	// describe-only members are tolerated, never refused.
	private static readonly KeySet ChatMessageBlock = new KeySet("SendChatMessageDescriptor", "chatMessage",
			"DescribeSendChatMessageInfo", "from to messageSource template message ignoreErrors columnValues",
			"templateName outputs issues",
			PointerMap(
				("body", "the chat text is 'message' (plain text; a formula goes through mappings on Message)"),
				("channel", "the channel the message is sent from is 'from'"),
				("contact", "the contact the message is sent to is 'to'")))
		.With("from to", FileProcessingValueSource)
		.With("columnValues", new KeySet(ColumnValue.ContractType, "columnValues entry", null,
			string.Join(" ", ColumnValue.Keys)));

	// One entry per files slot of the Call Creatio.ai block (ENG-108506): the Send email attachment's source vocabulary
	// on the write side, and the same describe type, so a described entry - its stored slot, the levels bound and any
	// issues - is tolerated when fed back. A LIST on the server's contract, refused in the wrong shape like
	// email.attachments (see Walk.RefusesEntryListShape).
	private static readonly KeySet CreatioAiFile = new("CallCreatioAiFileDescriptor", "files entry",
		"DescribeSendEmailAttachment", "processParameter sourceElement sourceElementParameter expression value",
		"slot bindingLevels issues");

	// The Call Creatio.ai block (ENG-108506). Describe reports 'agent' (the code) and 'agentUId' in their write shape and
	// 'files' in the write vocabulary, so a described block replays unchanged; the Sub-agent's caption, type, mode and
	// status, what it declares and the drift against it are describe-only and tolerated, never refused.
	private static readonly KeySet CreatioAiBlock = new KeySet("CallCreatioAiDescriptor", "creatioAi",
			"DescribeCallCreatioAiInfo", "agent agentUId files resync",
			"agentCaption agentType agentMode agentStatus found selectable inputs outputs results inSync drift foreign",
			PointerMap(
				("skill", "name the Sub-agent in 'agent' (its code or caption) or 'agentUId'"),
				("intent", "name the Sub-agent in 'agent' (its code or caption) or 'agentUId'"),
				(Attachments, "the files handed to the Sub-agent are 'files'")))
		.With("files", CreatioAiFile);

	// The five intermediate event blocks (ENG-92722), one per element kind, the same shape on create, addElement,
	// setElement and describe. The catch timer's wait is ONE source in seconds: value + unit, processParameter,
	// sourceElement + sourceElementParameter, or expression; an empty block is a timer with no wait of its own, which
	// the server reads back and accepts (1.6.6.278), so it is left for the server to judge.
	private static readonly KeySet TimerWaitBlock = new("TimerWaitDescriptor", "timerWait", "DescribeTimerWaitInfo",
		"value unit processParameter sourceElement sourceElementParameter expression",
		pointers: PointerMap(
			("seconds", "a wait is 'value' with 'unit' (seconds|minutes|hours|days|weeks)"),
			("duration", "a wait is 'value' with 'unit' (seconds|minutes|hours|days|weeks)"),
			("startOffset", "a wait is 'value' with 'unit'; the element's StartOffset parameter is written from it")));

	// The record waited on by a record-mode catch signal: the value-source vocabulary of fileProcessing's recordId.
	// Its own instance (same server contract) so that only this path is refused in the wrong shape, not every
	// fileProcessing value source.
	private static readonly KeySet SignalWaitRecordId = new("FileProcessingValueSourceDescriptor", RecordId,
		"DescribeFileProcessingValueSource",
		"value processParameter sourceElement sourceElementParameter sourceColumn expression", Display);

	// The catch signal, in ONE of two modes: custom ('name') or record ('entity', 'on', 'changedColumns' - the
	// signalStart vocabulary - and the required 'recordId'). The record wait's filter is the element-level 'filter'
	// (create) or setFilter (modify); describe reports the object's schema UId besides.
	private static readonly KeySet SignalWaitBlock = new KeySet("SignalWaitDescriptor", "signalWait",
			"DescribeSignalWaitInfo", "name entity on changedColumns recordId", "entitySchemaUId",
			PointerMap(
				(Signal, "a custom signal's name is 'name'"),
				("message", "a custom signal's name is 'name'"),
				(Filter, "a record wait's filter is the element-level 'filter' (create) or setFilter (modify)")))
		.With(SignalWaitRecordId);

	// A throw signal, a catch message, a throw message and a message start (ENG-92720) carry a name only.
	private static readonly KeySet SignalThrowBlock = NameOnlyBlock("signalThrow");
	private static readonly KeySet MessageWaitBlock = NameOnlyBlock("messageWait");
	private static readonly KeySet MessageThrowBlock = NameOnlyBlock("messageThrow");
	private static readonly KeySet MessageStartBlock = NameOnlyBlock("messageStart");

	private static KeySet NameOnlyBlock(string label) => new("IntermediateEventNameDescriptor", label,
		"DescribeIntermediateEventNameInfo", "name",
		pointers: PointerMap(
			(Signal, $"the {label} name is 'name'"),
			("message", $"the {label} name is 'name'")));

	private const string ParameterMapping = "bind it with a mapping whose targetProcessParameter names this parameter "
		+ "(mappings on a build, addMapping on a modify)";

	private const string ItemMapping = "bind it with a mapping whose targetProcessParameter is the dotted "
		+ "'Parameter.Item' path (mappings on a build, addMapping on a modify)";

	private static readonly KeySet ParameterItem = BuildParameterItem();

	private static KeySet BuildParameterItem() {
		KeySet item = new KeySet("ProcessParameterItemDescriptor", "itemProperties", "DescribeProcessParameter",
				"name type direction caption description referenceSchema itemProperties value source typeFromElement "
				+ "typeFromElementParameter",
				"uid isResult isOutput isRequired valueDisplay valueCulture mergeFrom tag")
			.Elsewhere("sourceElement sourceElementParameter sourceColumn", ItemMapping);
		return item.With("itemProperties", item);
	}

	private static readonly KeySet Parameter = new KeySet("ProcessParameterDescriptor", "parameters",
			"DescribeProcessParameter",
			"name type direction caption description referenceSchema typeFromElement typeFromElementParameter value "
			+ "itemProperties mergeFrom",
			"uid isResult isOutput isRequired source valueDisplay valueCulture tag")
		.Elsewhere("sourceElement sourceElementParameter sourceColumn", ParameterMapping)
		.With("itemProperties", ParameterItem);

	private static readonly KeySet Flow = new("ProcessFlowDescriptor", "flows", "DescribeProcessFlow",
		"source target kind condition label results", "name branchesOnActivityResult resultsActivity geometry");

	private static readonly KeySet Mapping = new("ProcessMappingDescriptor", "mappings", null,
		"elementName elementParameter targetProcessParameter sourceElement sourceElementParameter sourceColumn "
		+ "processParameter expression value");

	private static readonly KeySet Using = new("ProcessUsingDescriptor", "usings", "DescribeProcessUsing",
		"namespace alias", "ignored");

	/// <summary>
	/// The create descriptor itself (<c>BuildProcessRequest</c>) and its flows, parameters, mappings and usings.
	/// <c>elements</c> is declared here and walked element by element (<see cref="Element"/>), so each refusal names
	/// its element.
	/// </summary>
	internal static readonly KeySet Request = new KeySet("BuildProcessRequest", "descriptor",
			"DescribeProcessResponse",
			"name caption packageName elements flows parameters mappings usings methods isTracing",
			"success schemaUId compiledMethods legacyMethodCount tracing errorMessage")
		.OwnedByArgument(ProcessWriteConsent.SignalThrowMember, "confirm-signal-throw")
		.With(Flow)
		.With(Parameter)
		.With(Mapping)
		.With(Using);

	// The levels outside elements[] name a near-miss the way the server does ("did you mean 'label'?"): before these
	// were checked here, the server's refusal named it, and the caller should not lose that hint. Declared after
	// Request: static fields initialize in text order.
	private static readonly KeySet[] DescriptorLevelSets = [Request, Flow, Parameter, ParameterItem, Mapping, Using];

	/// <summary>
	/// The element's configuration blocks, each linked under its own label into both the create element and the
	/// <c>setElement</c> update; the drift test catches a block the server gained on either side only.
	/// </summary>
	private static readonly KeySet[] Blocks = [
		ReadDataBlock, ChangeDataBlock, AddDataBlock, DeleteDataBlock, EmailBlock, TaskPerformer, AccessRightsBlock,
		ApprovalBlock, FormulaBlock, OpenEditPageBlock, PreconfiguredPageBlock, SubProcessBlock, ScriptTaskBlock,
		FileProcessingBlock, WebServiceBlock, ChatMessageBlock, CreatioAiBlock, TimerWaitBlock, SignalWaitBlock,
		SignalThrowBlock, MessageWaitBlock, MessageThrowBlock, MessageStartBlock
	];

	// The intermediate event blocks and the message start's block are each ONE object on the server's contract (Q21),
	// and so is signalWait.recordId.
	private static readonly KeySet[] EventBlockObjects = [
		TimerWaitBlock, SignalWaitBlock, SignalWaitRecordId, SignalThrowBlock, MessageWaitBlock, MessageThrowBlock,
		MessageStartBlock
	];

	private static readonly string BlockKeys = string.Join(" ", Blocks.Select(block => block.Label));

	/// <summary>An element of a create descriptor's <c>elements[]</c>, or of an <c>addElement</c> operation.</summary>
	internal static readonly KeySet Element = WithBlocks(new KeySet("ProcessElementDescriptor", ElementKey,
			"DescribeProcessElement",
			$"name type userTaskName caption {Signal} {Timer} lane useBackgroundMode {Filter} {BlockKeys}",
			"uid buildType managerItemUId position size filterDecodedCompletely deprecated writesConnectionsAtRuntime "
			+ "eventSubProcess",
			PointerMap(
				("parameters", "an element's inputs are bound through the descriptor's top-level 'mappings' "
					+ "(modify-business-process: an addMapping operation)"),
				("connections", "\"Connected to\" links are set after the build with a modify-business-process "
					+ "setConnections operation"),
				("filters", "the element's record filter is the single element-level 'filter' block")))
		.With(SignalBlock)
		.With(TimerBlock)
		.With(RecordFilter));

	/// <summary>The <c>elementUpdate</c> of a <c>setElement</c> operation.</summary>
	internal static readonly KeySet ElementUpdate = WithBlocks(new KeySet("ProcessElementUpdateDescriptor",
		ElementUpdateKey, null, $"caption useBackgroundMode {BlockKeys}",
		pointers: PointerMap(
			(Filter, "a record filter is changed by its own operation: {\"op\":\"setFilter\",\"elementName\":...,"
				+ "\"filter\":{...}}"),
			(Signal, "a start signal is changed by its own operation: {\"op\":\"setSignal\",\"elementName\":...,"
				+ "\"signal\":{...}}; a signal WAIT is changed by sending its 'signalWait' block here"),
			(Timer, "a timer start's schedule is changed by its own operation: {\"op\":\"setTimer\",\"elementName\":...,"
				+ "\"timer\":{...}}; a timer WAIT is changed by sending its 'timerWait' block here"))));

	private static KeySet WithBlocks(KeySet element) {
		foreach (KeySet block in Blocks) {
			element.With(block);
		}
		return element;
	}

	/// <summary>Every key set this check walks, for the drift test.</summary>
	internal static IReadOnlyList<KeySet> All {
		get {
			List<KeySet> found = [];
			Collect(Request, found);
			Collect(Element, found);
			Collect(ElementUpdate, found);
			return found;
		}
	}

	private static void Collect(KeySet set, List<KeySet> found) {
		if (found.Contains(set)) {
			return;
		}
		found.Add(set);
		foreach (KeySet child in set.Children.Values) {
			Collect(child, found);
		}
	}

	#endregion

	/// <summary>
	/// Checks every element of a create descriptor (<c>elements[]</c>), or every element-configuring operation of a
	/// modify operations array (<c>addElement</c>, <c>setElement</c>, <c>setFilter</c>, <c>setSignal</c>,
	/// <c>setTimer</c>).
	/// </summary>
	/// <param name="payload">A create descriptor object or a modify operations array.</param>
	internal static ProcessBlockKeyCheckResult Check(JsonNode payload) {
		Walk walk = new();
		// JsonNode.Parse accepts a repeated key and throws only when the object is first read, so every read of a
		// caller object sits behind a catch that turns the repeat into a refusal instead of a stack trace.
		if (payload is JsonObject descriptor) {
			VisitDescriptor(walk, descriptor);
		} else if (payload is JsonArray operations) {
			for (int index = 0; index < operations.Count; index++) {
				if (operations[index] is JsonObject operation) {
					int position = index;
					walk.Guard($"operations[{index}]", () => VisitOperation(walk, operation, position));
				}
			}
		}
		return walk.Result();
	}

	private const string DescriptorWhere = "the descriptor";

	// The create descriptor's own keys (top level, flows, parameters, mappings, usings), then each element.
	private static void VisitDescriptor(Walk walk, JsonObject descriptor) {
		if (!walk.Guard(DescriptorWhere,
				() => walk.Visit(descriptor, Request, DescriptorWhere, "", Placement.Nested))) {
			return;
		}
		JsonArray elements = null;
		if (!walk.Guard(DescriptorWhere, () => elements = descriptor["elements"] as JsonArray)) {
			return;
		}
		for (int index = 0; index < (elements?.Count ?? 0); index++) {
			if (elements[index] is JsonObject element) {
				string where = $"elements[{index}]";
				walk.Guard(where, () => {
					walk.Owner = new SignalOwner(TypeToken(element["type"]), false, true);
					walk.Visit(element, Element, ElementLabel(element["name"], where), "", Placement.Element);
				});
			}
		}
	}

	/// <summary>
	/// Runs <see cref="Check"/> on a payload about to be sent: throws the refusal, so nothing is posted. The ignored
	/// read-back fields are not written: the server reports them itself.
	/// </summary>
	/// <param name="payload">A create descriptor object or a modify operations array.</param>
	/// <exception cref="InvalidOperationException">
	/// The payload carries a key the server does not read: a current package refuses or ignores it, an older one drops it.
	/// </exception>
	internal static void Enforce(JsonNode payload) {
		ProcessBlockKeyCheckResult result = Check(payload);
		if (!string.IsNullOrWhiteSpace(result.Error)) {
			throw new InvalidOperationException(result.Error);
		}
	}

	private static void VisitOperation(Walk walk, JsonObject operation, int index) {
		// Trimmed, as the server matches it.
		string op = (operation["op"] as JsonValue)?.TryGetValue(out string token) == true ? token.Trim() : null;
		string target = ElementLabel(operation[ElementNameKey], null);
		string where = $"operations[{index}] ({op}{(target is null ? "" : " " + target)})";
		RefuseMisplacedElementName(walk, operation, op, where);
		if (IsOp(op, "removeElement")) {
			ForgetRemovedElement(walk, operation);
		}
		if (IsOp(op, "addElement") && operation[ElementKey] is JsonObject element) {
			VisitAddedElement(walk, element, index);
		} else if (IsOp(op, "setElement") && operation[ElementUpdateKey] is JsonObject update) {
			walk.Visit(update, ElementUpdate, where, ElementUpdateKey + ".", Placement.Update);
		} else if (IsOp(op, "setFilter") && operation[Filter] is JsonObject filter) {
			walk.Visit(filter, RecordFilter, where, Filter + ".", Placement.Nested);
		} else if (IsOp(op, "setSignal") && operation[Signal] is JsonObject signal) {
			walk.Owner = SetSignalOwner(walk, operation);
			walk.Visit(signal, SignalBlock, where, Signal + ".", Placement.Nested);
		} else if (IsOp(op, "setTimer") && !walk.RefusesTimerShape(operation[Timer], where, Timer)
			&& operation[Timer] is JsonObject timer) {
			walk.Visit(timer, TimerBlock, where, Timer + ".", Placement.Nested);
		}
	}

	private static bool IsOp(string op, string name) => string.Equals(op, name, StringComparison.OrdinalIgnoreCase);

	// 'element' is the addElement OBJECT on the server for every op. A name there is not dropped like an unknown
	// key: WCF fails to read the WHOLE request and answers an error string, which used to reach the caller only
	// as "could not read the response" - agents guessed 'element' for setElement and blamed the server.
	private static void RefuseMisplacedElementName(Walk walk, JsonObject operation, string op, string where) {
		if (operation[ElementKey] is not JsonValue misplacedName) {
			return;
		}
		string value = misplacedName.ToJsonString(ReadableJson);
		string remedy = IsOp(op, "addElement")
			? $"Send the new element itself there, as an object with its 'name' and 'type' (\"{ElementKey}\": "
				+ $"{{\"name\": {value}, \"type\": ...}})."
			: $"Name an existing element with '{ElementNameKey}' (\"{ElementNameKey}\": {value}).";
		walk.RefuseShape($"{where}: '{ElementKey}' takes the element OBJECT that addElement adds, so a name there "
			+ $"makes the server fail the whole request. {remedy}");
	}

	// Gone for the rest of the batch: a later setSignal on it gets the ordinary refusal, as on the server.
	private static void ForgetRemovedElement(Walk walk, JsonObject operation) {
		if ((operation[ElementNameKey] as JsonValue)?.TryGetValue(out string removed) == true
			&& !string.IsNullOrWhiteSpace(removed)) {
			walk.AddedElementTypes[removed.Trim()] = null;
		}
	}

	private static void VisitAddedElement(Walk walk, JsonObject element, int index) {
		string type = TypeToken(element["type"]);
		if (element["name"] is JsonValue added && added.TryGetValue(out string addedName)
				&& !string.IsNullOrWhiteSpace(addedName)) {
			walk.AddedElementTypes[addedName.Trim()] = type;
		}
		walk.Owner = new SignalOwner(type, false, true);
		walk.Visit(element, Element,
			$"operations[{index}] (addElement {ElementLabel(element["name"], "element")})", ElementKey + ".",
			Placement.Element);
	}

	// A blank target names no element at all, so its owner is known to be no signal start, as on the server.
	private static SignalOwner SetSignalOwner(Walk walk, JsonObject operation) {
		string targetName = (operation[ElementNameKey] as JsonValue)?.TryGetValue(out string name) == true
			? name.Trim()
			: null;
		if (string.IsNullOrEmpty(targetName)) {
			return new SignalOwner(null, true, true);
		}
		return walk.AddedElementTypes.TryGetValue(targetName, out string type)
			? new SignalOwner(type, true, true)
			: new SignalOwner(null, true, false);
	}

	// The misplaced value is printed with the MCP result encoder: the default one escapes for HTML, so a non-ASCII
	// name or an apostrophe would read as \uXXXX in the very key the caller copies back.
	private static readonly JsonSerializerOptions ReadableJson = new() {
		Encoder = Clio.Command.McpServer.McpResultJsonEncoder.Instance
	};

	private static string ElementLabel(JsonNode name, string fallback) =>
		(name as JsonValue)?.TryGetValue(out string text) == true && !string.IsNullOrWhiteSpace(text)
			? $"'{text}'"
			: fallback;

	/// <summary>Where the walk's root object sits, which decides where a misplaced element-level key belongs.</summary>
	private enum Placement {

		/// <summary>A create element or an addElement element: element-level keys go on the element itself.</summary>
		Element,

		/// <summary>A setElement update: filter, signal and timer have their own operations.</summary>
		Update,

		/// <summary>A setFilter / setSignal / setTimer payload: no element level to point at.</summary>
		Nested

	}

	private sealed class Walk {

		// A misspelling, not a different word: two edits at most, on a key long enough for that to mean something.
		private static string ClosestKey(string key, KeySet set) {
			if (key.Length < 4) {
				return null;
			}
			return set.Keys
				.Select(known => (Known: known, Distance: Clio.Command.McpServer.Tools.McpToolArgumentSupport
					.LevenshteinDistance(key, known)))
				.Where(scored => scored.Distance <= 2)
				.OrderBy(scored => scored.Distance)
				.ThenBy(scored => scored.Known, StringComparer.Ordinal)
				.Select(scored => scored.Known)
				.FirstOrDefault();
		}

		private readonly List<string> _refusals = [];
		private readonly List<string> _shapeRefusals = [];

		/// <summary>The owner of the next <c>signal</c> block visited (<see cref="SignalOwner"/>).</summary>
		internal SignalOwner Owner { get; set; }

		/// <summary>
		/// The type tokens of the elements the batch's addElement operations add so far, by trimmed name; an element an
		/// earlier removeElement removed maps to <c>null</c>.
		/// </summary>
		internal Dictionary<string, string> AddedElementTypes { get; } = new(StringComparer.OrdinalIgnoreCase);
		private readonly List<string> _readBacks = [];

		/// <summary>Records an operation the server cannot read at all, as opposed to a key it would drop.</summary>
		internal void RefuseShape(string sentence) => _shapeRefusals.Add(sentence);

		internal void Visit(JsonObject node, KeySet set, string where, string prefix, Placement placement) {
			Visit(node, set, where, prefix, placement, depth: 0);
		}

		// depth: 0 for the walk's root, 1 for a block directly under it - the only level at which a key the
		// element declares is "misplaced into the block" rather than some nested object's own field.
		private void Visit(JsonObject node, KeySet set, string where, string prefix, Placement placement,
				int depth) {
			if (!TryReadMembers(node, out List<KeyValuePair<string, JsonNode>> members)) {
				// JsonNode.Parse accepts a repeated key and only throws when the object is first enumerated. One of
				// the two values would reach the server and the other would be lost as silently as an unknown key.
				_refusals.Add($"{where}: {(prefix.Length == 0 ? "the object" : $"'{prefix.TrimEnd('.')}'")} "
					+ "repeats a key, which leaves the value the server reads ambiguous. Send each key once.");
				return;
			}
			// One custom-signal sentence per block: it is long, and a second key asks the same question.
			bool customSignalRefused = false;
			foreach ((string key, JsonNode value) in members) {
				if (set == FilterCondition) {
					RefuseFilterValueShape(key, value, where, prefix + key);
				}
				if (set.Declares(key)) {
					VisitChild(key, value, set, where, prefix, placement, depth);
				} else if (set.WrittenElsewhere.TryGetValue(key, out string elsewhere)) {
					if (value is null || value is JsonArray { Count: 0 }) {
						_readBacks.Add($"{where}: {prefix}{key}");
					} else {
						_refusals.Add($"{where}: '{prefix}{key}' is a field describe reports that a write does not take "
							+ $"here - {elsewhere}.");
					}
				} else if (set.ReadBack.Contains(key)) {
					_readBacks.Add($"{where}: {prefix}{key}");
				} else if (set == SignalBlock && CustomSignalStartKeys.Contains(key)) {
					RefuseCustomSignalName(members, key, where, prefix, depth, placement, ref customSignalRefused);
				} else {
					_refusals.Add($"{where}: '{prefix}{key}' is not a key of {Describe(set, depth)}"
						+ $"{Pointer(key, set, depth, placement)}. Accepted {set.Label} keys: "
						+ $"{string.Join(", ", set.Keys)}.");
				}
			}
		}

		private static string CustomSignalStartRefusal(string where, string path) =>
			$"{where}: '{path}' names a custom signal, which asks for a custom-signal start - a process that starts when a "
			+ "signal of that name is thrown. A signal start's 'signal' block takes only a record signal ('entity', 'on', "
			+ "'changedColumns'). " + NotBuildableKinds + " To wait for a custom signal inside a process, use a signalWait "
			+ "element with a 'signalWait' block ('name').";

		private static string OwnBlockPointer(SignalOwner owner) {
			if (owner.Type is null || !OwnNameBlocks.TryGetValue(owner.Type, out (string Block, string What) own)) {
				return null;
			}
			// clio knows a setSignal target's type only when the same batch adds it, so its pointer is the package's
			// "this batch adds" one; a stored target is the server's to answer.
			return owner.ViaSetSignal
				? $" - 'setSignal' reconfigures a signalStart only: this batch adds the {own.Block} itself, so put its "
					+ $"{own.What} in that addElement's '{own.Block}' block ('name')"
				: $" - a {own.Block} element takes its {own.What} in its own '{own.Block}' block ('name'), not in 'signal'";
		}

		// A custom signal name in a 'signal' block, answered by the block's owner as CrtProcessBuilder answers it.
		private void RefuseCustomSignalName(List<KeyValuePair<string, JsonNode>> members, string key, string where,
				string prefix, int depth, Placement placement, ref bool customSignalRefused) {
			JsonNode entity = members.FirstOrDefault(member => member.Key == "entity").Value;
			bool namesNoEntity = (entity as JsonValue)?.TryGetValue(out string entityName) != true
				|| string.IsNullOrWhiteSpace(entityName);
			if (!Owner.Known && namesNoEntity) {
				// Only a block that names no record can ask for a custom-signal start, and only the stored element's type
				// tells whether it does: the server's to answer. A block that names a record is refused for every owner.
				return;
			}
			if (Owner.Known && Owner.Type == SignalStartType && namesNoEntity) {
				if (!customSignalRefused) {
					RefuseShape(CustomSignalStartRefusal(where, prefix + key));
					customSignalRefused = true;
				}
				return;
			}
			_refusals.Add($"{where}: '{prefix}{key}' is not a key of {Describe(SignalBlock, depth)}"
				+ $"{OwnBlockPointer(Owner) ?? Pointer(key, SignalBlock, depth, placement)}. Accepted "
				+ $"{SignalBlock.Label} keys: {string.Join(", ", SignalBlock.Keys)}.");
		}

		/// <summary>Runs <paramref name="read"/>; a repeated key it trips over becomes a refusal for <paramref name="where"/>.</summary>
		internal bool Guard(string where, Action read) {
			try {
				read();
				return true;
			} catch (ArgumentException) {
				_refusals.Add($"{where}: the object repeats a key, which leaves the value the server reads "
					+ "ambiguous. Send each key once.");
				return false;
			}
		}

		private static bool TryReadMembers(JsonObject node, out List<KeyValuePair<string, JsonNode>> members) {
			try {
				members = [.. node];
				return true;
			} catch (ArgumentException) {
				members = null;
				return false;
			}
		}

		// The block-specific shape checks that run before the generic walk: true when the block's value was refused
		// and the walk must not descend into it.
		private bool RefusesBlockShape(KeySet child, JsonNode value, string where, string path) {
			if (child == EmailAttachment) {
				return RefusesEntryListShape(value, where, path, Attachments, "attachment");
			}
			if (child == CreatioAiFile) {
				return RefusesEntryListShape(value, where, path, "files", "files slot");
			}
			if (child == TimerBlock) {
				return RefusesTimerShape(value, where, path);
			}
			if (EventBlockObjects.Contains(child)) {
				return RefusesEventBlockShape(child, value, where, path);
			}
			if (child == WebServiceBlock && value is JsonObject webService) {
				RefuseFractionalTimeout(webService, where, path);
			} else if (child == ChatMessageBlock && value is JsonObject chatMessage) {
				RefuseChatValueSourceShape(chatMessage, where, path);
			}
			return false;
		}

		private void VisitChild(string key, JsonNode value, KeySet set, string where, string prefix,
				Placement placement, int depth) {
			if (!set.Children.TryGetValue(key, out KeySet child)) {
				return;
			}
			if (RefusesBlockShape(child, value, where, prefix + key)) {
				return;
			}
			if (value is JsonObject nested) {
				Visit(nested, child, where, $"{prefix}{key}.", placement, depth + 1);
				return;
			}
			if (value is JsonArray items) {
				for (int index = 0; index < items.Count; index++) {
					if (items[index] is JsonObject item) {
						Visit(item, child, where, $"{prefix}{key}[{index}].", placement, depth + 1);
					}
				}
			}
		}

		// chatMessage.from and chatMessage.to are ONE value-source object each on the server's contract. A list - the
		// shape an agent reaches for to message several contacts - is bound by the server as an unknown 'item' key of
		// that object, which the package refuses (with its own one-contact hint for 'to'); a bare string the serializer
		// cannot read at all, and the whole request fails. This check refuses both before anything is sent, names the
		// path, and covers 'from' as well (owner decision Q4: an array is refused with a hint).
		private void RefuseChatValueSourceShape(JsonObject chatMessage, string where, string blockPath) {
			foreach (string member in new[] { "from", "to" }) {
				JsonNode value;
				try {
					if (!chatMessage.TryGetPropertyValue(member, out value) || value is null or JsonObject) {
						continue;
					}
				} catch (ArgumentException) {
					// A repeated key: the walk of the block reports it with its path.
					return;
				}
				string path = $"{blockPath}.{member}";
				string example = $"\"{member}\": {{\"processParameter\": \"...\"}}";
				RefuseShape(value is JsonArray
					? member == "to"
						? $"{where}: '{path}' is a list, but it takes ONE value-source object: a Send chat message element sends to "
							+ $"ONE contact. Send one value source, for example {example}; to message several contacts, add "
							+ "one element per contact or run the element in a multi-instance sub-process over the list."
						: $"{where}: '{path}' is a list, but it takes ONE value-source object: a Send chat message element sends from "
							+ $"ONE channel. Send one value source, for example {example}."
					: $"{where}: '{path}' is {Echo(value)}, which the server cannot read: it takes "
						+ $"ONE value-source object, for example \"{member}\": {{\"value\": {Echo(value)}}}.");
			}
		}

		// The timer block (ENG-91849) is ONE object on the server's contract, 'weekday' one nested object of two string
		// members ('position', 'day'), 'daysOfWeek' a list of strings, 'every', 'fromHour', 'toHour' and 'month' Int32
		// members (a quoted number reads too), 'repeatOnMisfire' a Boolean? member, 'dayOfMonth' a string member the host
		// also reads from any scalar, and 'schedule', 'at', 'cron', 'start', 'end', 'timeZone' and 'workday' string
		// members. None of the wrong shapes refused here is a key the contract
		// drops: the serializer fails to read the WHOLE request, which reaches the caller only as "could not read the
		// request" - and the member names invite them ("weekday": "wed", "daysOfWeek": "mon", "at": ["08:00", "17:00"]).
		// The one exception is a daysOfWeek entry that is not a string: the serializer reads it (2 as "2", null as null)
		// and the server refuses it by its own day-name rule, so clio refuses it only to answer without a round trip. A
		// null member reads as absent and is left alone; the schedule rules themselves (which members each kind takes,
		// ranges) stay the server's. Returns whether the value is not an object at all, so there is nothing to walk.
		internal bool RefusesTimerShape(JsonNode value, string where, string path) {
			if (value is null) {
				return false;
			}
			if (value is not JsonObject timer) {
				RefuseShape($"{where}: '{path}' is {Echo(value)}, which the server cannot read: it takes ONE timer object, "
					+ "for example \"timer\": {\"schedule\": \"day\", \"at\": \"08:00\"}.");
				return true;
			}
			List<KeyValuePair<string, JsonNode>> members;
			try {
				members = [.. timer];
			} catch (ArgumentException) {
				return false; // a repeated key, which the walk refuses with its path
			}
			foreach ((string key, JsonNode member) in members) {
				if (member is null) {
					continue;
				}
				string memberPath = $"{path}.{key}";
				switch (key) {
					case "weekday" when member is not JsonObject:
						RefuseShape($"{where}: '{memberPath}' is {Echo(member)}, which the server cannot read: it takes ONE "
							+ "object, for example \"weekday\": {\"position\": \"third\", \"day\": \"wed\"}.");
						break;
					case "weekday":
						RefuseWeekdayMembers((JsonObject)member, where, memberPath);
						break;
					case "repeatOnMisfire" when !ReadsAsBoolean(member):
						RefuseShape($"{where}: '{memberPath}' is {Echo(member)}, which the server cannot read: it takes true or "
							+ "false.");
						break;
					case "daysOfWeek" when member is not JsonArray:
						RefuseShape($"{where}: '{memberPath}' is {Echo(member)}, which the server cannot read: it takes a "
							+ "LIST of day names, for example \"daysOfWeek\": [\"mon\", \"fri\"].");
						break;
					case "daysOfWeek" when ((JsonArray)member).Any(day => day is not JsonValue text
						|| text.GetValueKind() != JsonValueKind.String):
						RefuseShape($"{where}: every entry of '{memberPath}' is one day name as a string (\"sun\" ... "
							+ "\"sat\"); the server refuses any other entry as an unknown day name.");
						break;
					case "schedule" or "at" or "cron" or "start" or "end" or "timeZone" or "workday"
						when member is JsonArray or JsonObject:
						RefuseShape($"{where}: '{memberPath}' is {Echo(member)}, which the server cannot read: it takes "
							+ $"ONE string, not {(member is JsonArray ? "a list" : AnObject)}.");
						break;
					case "every" or "fromHour" or "toHour" or "month" when !ReadsAsInt32(member):
						RefuseShape($"{where}: '{memberPath}' is {Echo(member)}, which the server cannot read: it takes a "
							+ "whole number.");
						break;
					case "dayOfMonth" when member is JsonArray or JsonObject:
						RefuseShape($"{where}: '{memberPath}' is {Echo(member)}, which the server cannot read: it takes a "
							+ "day number (1..31) or \"last\".");
						break;
					case "dayOfMonth" when !ReadsAsInt32(member) && ((JsonValue)member).GetValueKind() != JsonValueKind.String:
						// The host reads any scalar into this string member and then refuses it by its own day rule; refused
						// here only to answer without the round trip.
						RefuseShape($"{where}: '{memberPath}' is {Echo(member)}: it takes a day number (1..31) or \"last\", "
							+ "and the server refuses anything else.");
						break;
				}
			}
			return false;
		}

		// The intermediate event blocks (ENG-92722), the messageStart block and signalWait.recordId are each ONE object
		// on the server's contract,
		// 'timerWait.value' an Int32? member, 'signalWait.changedColumns' a list of strings and every other member a
		// string. A bare value there ("timerWait": 120, "recordId": "<guid>", "signalThrow": "Done") is not a key the
		// contract drops: the serializer fails to read the WHOLE request, which reached the caller as an unreadable
		// reply or an UNKNOWN create - so it is refused before sending, naming the path and the keys the object takes
		// (decision Q21; ENG-106935's generic check keeps block-specific messages). A null reads as absent and is left
		// alone. Returns whether the value is not an object at all, so there is nothing to walk.
		private bool RefusesEventBlockShape(KeySet block, JsonNode value, string where, string path) {
			if (value is null) {
				return false;
			}
			if (value is not JsonObject node) {
				RefuseShape($"{where}: '{path}' is {Echo(value)}, which the server cannot read: it takes ONE object "
					+ $"with the keys {string.Join(", ", block.Keys.OrderBy(key => key, StringComparer.Ordinal))}, for "
					+ $"example {EventBlockShapeExample(block)}.");
				return true;
			}
			if (!TryReadMembers(node, out List<KeyValuePair<string, JsonNode>> members)) {
				return false; // a repeated key, which the walk refuses with its path
			}
			foreach ((string key, JsonNode member) in members) {
				// A member with a key set of its own (signalWait.recordId) is an object, checked when the walk reaches it.
				if (member is null || !block.Declares(key) || block.Children.ContainsKey(key)) {
					continue;
				}
				RefuseEventBlockMember(block, key, member, where, $"{path}.{key}");
			}
			return false;
		}

		// The example an event block's shape refusal shows; the throws, messageWait and messageStart share the name-only
		// form.
		private static string EventBlockShapeExample(KeySet block) {
			if (block == TimerWaitBlock) {
				return "\"timerWait\": {\"value\": 2, \"unit\": \"minutes\"}";
			}
			if (block == SignalWaitBlock) {
				return "\"signalWait\": {\"name\": \"UsrSyncFinished\"} (custom) or {\"entity\": ..., \"on\": "
					+ "\"modified\", \"recordId\": {\"processParameter\": ...}} (record)";
			}
			if (block == SignalWaitRecordId) {
				return "\"recordId\": {\"processParameter\": \"AccountId\"}; a fixed record id is "
					+ "{\"value\": \"<record id>\"}";
			}
			return $"\"{block.Label}\": {{\"name\": \"...\"}}";
		}

		// One declared scalar member of an event block: timerWait.value is an Int32,
		// signalWait.changedColumns a list of strings, and every other member one string.
		private void RefuseEventBlockMember(KeySet block, string key, JsonNode member, string where,
				string memberPath) {
			if (block == TimerWaitBlock && key == "value") {
				if (!ReadsAsInt32(member)) {
					RefuseShape($"{where}: '{memberPath}' is {Echo(member)}, which the server cannot read: it takes a "
						+ "whole number, with the unit in 'unit', for example \"value\": 2, \"unit\": \"minutes\".");
				}
				return;
			}
			if (block == SignalWaitBlock && key == "changedColumns") {
				if (member is not JsonArray columns) {
					RefuseShape($"{where}: '{memberPath}' is {Echo(member)}, which the server cannot read: it takes a "
						+ "LIST of column names, for example \"changedColumns\": [\"Name\"].");
				} else if (columns.Any(column => column is JsonObject or JsonArray)) {
					RefuseShape($"{where}: every entry of '{memberPath}' is one column name as a string; a nested "
						+ "object or list there makes the server fail the whole request.");
				}
				return;
			}
			string container = member switch {
				JsonArray => "a list",
				JsonObject => AnObject,
				_ => null
			};
			if (container != null) {
				RefuseShape($"{where}: '{memberPath}' is {Echo(member)}, which the server cannot read: it takes ONE "
					+ $"string, not {container}.");
			}
		}

		// What the server's Int32 members read (DataContractJsonSerializer, measured on net472 and net8.0): a JSON number,
		// or a JSON string holding one, whose value is whole and fits Int32 - 7, 7.0, 1e1, "5", " 5", "5.0" and "1e1" all
		// read. A fraction (1.5, also 1e-1), a value beyond Int32, a boolean, or any other string ("abc") fails the whole
		// request. One rule for both forms.
		private static bool ReadsAsInt32(JsonNode value) {
			if (value is not JsonValue scalar) {
				return false;
			}
			string text = scalar.GetValueKind() switch {
				JsonValueKind.Number => scalar.ToJsonString(),
				JsonValueKind.String => scalar.GetValue<string>().Trim(),
				_ => null
			};
			return text != null && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture,
					out decimal parsed)
				&& parsed == decimal.Truncate(parsed) && parsed >= int.MinValue && parsed <= int.MaxValue;
		}

		// What the server's Boolean? member reads (measured as above): true, false, a JSON number, and the strings "true"
		// and "false" in lower case. "yes", "True", a list or an object fail the whole request.
		private static bool ReadsAsBoolean(JsonNode value) {
			if (value is not JsonValue scalar) {
				return false;
			}
			return scalar.GetValueKind() switch {
				JsonValueKind.True or JsonValueKind.False or JsonValueKind.Number => true,
				JsonValueKind.String => scalar.GetValue<string>() is "true" or "false",
				_ => false
			};
		}

		// The two members of a 'weekday' object are strings; a list or an object in either fails the whole request.
		private void RefuseWeekdayMembers(JsonObject weekday, string where, string path) {
			List<KeyValuePair<string, JsonNode>> members;
			try {
				members = [.. weekday];
			} catch (ArgumentException) {
				return; // a repeated key, which the walk refuses with its path
			}
			foreach ((string key, JsonNode member) in members) {
				if (key is "position" or "day" && member is JsonArray or JsonObject) {
					RefuseShape($"{where}: '{path}.{key}' is {Echo(member)}, which the server cannot read: it takes ONE "
						+ $"string, not {(member is JsonArray ? "a list" : AnObject)}.");
				}
			}
		}

		// A caller's value echoed into a refusal, cut so a large one does not swamp the message.
		private static string Echo(JsonNode value) {
			string text = value.ToJsonString(ReadableJson);
			return text.Length <= 200 ? text : text[..200] + "...";
		}

		// A filter condition's 'value' is ONE string on the server's contract and 'values' a LIST of strings
		// (ENG-105557). A list or an object in 'value', and anything but a list of scalars in 'values', is not a key
		// the contract drops: the serializer fails to read the WHOLE request, which reached the caller only as
		// "BuildProcess returned a response clio could not read" - the form agents reach for first when a column
		// should match one of several records. Numbers and booleans in 'value' read fine and are left alone.
		private void RefuseFilterValueShape(string key, JsonNode value, string where, string path) {
			if (key == "value" && value is JsonArray) {
				RefuseShape($"{where}: '{path}' is a list, which the server cannot read. Several records of ONE lookup "
					+ "column are one condition: send them as \"values\": [...] with 'equal' (any of them) or 'notEqual' "
					+ "(none of them); one record is \"value\": \"...\".");
				return;
			}
			if (key == "value" && value is JsonObject) {
				RefuseShape($"{where}: '{path}' is an object, which the server cannot read. Send the constant as a "
					+ "string - for a lookup, the record id or its display name.");
				return;
			}
			if (key != "values" || value is null) {
				return;
			}
			if (value is not JsonArray entries) {
				RefuseShape($"{where}: '{path}' takes a LIST of records, so {(value is JsonObject ? AnObject : value.ToJsonString(ReadableJson))} "
					+ "there makes the server fail the whole request. Send \"values\": [\"<record>\", \"<record>\"].");
				return;
			}
			if (entries.Any(entry => entry is JsonObject or JsonArray)) {
				RefuseShape($"{where}: every entry of '{path}' is one record as a string (its id or display name); a "
					+ "nested object or list there makes the server fail the whole request.");
			}
		}

		// email.attachments and creatioAi.files are LISTS on the server's contract. A single object there, or an entry
		// that is not an object, is not a key the contract drops: the serializer fails to read the WHOLE request, which
		// reached the caller only as an unreadable reply. A null list or a null entry reads fine (the package refuses an
		// entry with no source in its own words), so neither is refused here. Returns whether the value is not a list
		// at all, so there is nothing to walk.
		private bool RefusesEntryListShape(JsonNode value, string where, string path, string member, string entry) {
			const string entryShape = "{\"processParameter\": ...}, {\"sourceElement\": ..., "
				+ "\"sourceElementParameter\": ...} or {\"expression\": ...}";
			string? sent = value switch {
				JsonObject => "a single object",
				JsonValue scalar => scalar.ToJsonString(ReadableJson),
				_ => null
			};
			if (sent is not null) {
				RefuseShape($"{where}: '{path}' takes a LIST of {entry} entries, so {sent} there makes the server "
					+ $"fail the whole request. Send an array, one object per {entry}: \"{member}\": [{entryShape}].");
				return true;
			}
			if (value is not JsonArray items) {
				return false;
			}
			List<int> wrong = [.. Enumerable.Range(0, items.Count).Where(index => items[index] is JsonValue or JsonArray)];
			if (wrong.Count == 0) {
				return false;
			}
			string entries = string.Join(", ", wrong.Take(MaxReportedKeys).Select(index => $"'{path}[{index}]'"))
				+ (wrong.Count > MaxReportedKeys ? $" (and {wrong.Count - MaxReportedKeys} more)" : string.Empty);
			RefuseShape($"{where}: {entries} {(wrong.Count == 1 ? "is not an object" : "are not objects")}, so the "
				+ $"server fails the whole request. Each {entry} entry is an object naming one source: "
				+ $"{entryShape}.");
			// The object entries are still walked: a key the contract drops is reported in the same refusal.
			return false;
		}

		// webService.timeoutSeconds is an Int32 on the server's write contract, while describe reports a timeout
		// stored in milliseconds as fractional seconds (1500 ms reads back as 1.5) and a whole one as e.g. 7.0, which
		// the server reads fine - so the VALUE is judged, not the spelling. A fraction or a value outside Int32 is not
		// dropped: the serializer fails to read the WHOLE request, in a reply that does not name the member. Only a
		// JSON number is judged here, and one too large for decimal (1e30) counts as beyond Int32; any other shape, and a
		// whole value above the server's own maximum (2147483 seconds, whose milliseconds still fit), is left to the
		// server's refusal, which names that bound - the one owner of it.
		private void RefuseFractionalTimeout(JsonObject webService, string where, string path) {
			JsonNode? timeout = null;
			try {
				if (!webService.TryGetPropertyValue("timeoutSeconds", out timeout)) {
					return;
				}
			} catch (ArgumentException) {
				return; // a repeated key, which the walk refuses on its own
			}
			if (timeout is not JsonValue number || number.GetValueKind() != JsonValueKind.Number) {
				return;
			}
			string text = number.ToJsonString();
			bool parsed = decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal value);
			if (parsed && value == decimal.Truncate(value) && value >= int.MinValue && value <= int.MaxValue) {
				return;
			}
			string problem = !parsed || value == decimal.Truncate(value)
				? "beyond what the server can read"
				: "a fraction, and the server takes whole seconds";
			RefuseShape($"{where}: '{path}.timeoutSeconds' is {text}, {problem}, so the server fails the whole request. "
				+ "On setElement leave timeoutSeconds out to keep the stored timeout (describe reports a timeout stored in "
				+ "milliseconds as a fraction); otherwise send whole seconds (0 clears the timeout; the server refuses more "
				+ "than 2147483).");
		}

		private static string Describe(KeySet set, int depth) {
			if (depth == 0 && set == Element) {
				return "the element";
			}
			if (depth == 0 && set == Request) {
				return DescriptorWhere;
			}
			return $"the '{set.Label}' block";
		}

		private static string Pointer(string key, KeySet set, int depth, Placement placement) {
			if (set.Pointers.TryGetValue(key, out string pointer)) {
				return " - " + pointer;
			}
			if (set.ArgumentOwned.TryGetValue(key, out string argument)) {
				return $" - the user's yes goes in the '{argument}' argument, never in the payload";
			}
			string sameKey = set.Keys.FirstOrDefault(known => string.Equals(known, key,
				StringComparison.OrdinalIgnoreCase));
			if (sameKey is not null) {
				return $" - keys are case-sensitive: write '{sameKey}'";
			}
			if (DescriptorLevelSets.Contains(set) && ClosestKey(key, set) is { } meant) {
				return $" - did you mean '{meant}'?";
			}
			if (depth == 0 && set == ElementUpdate && Element.Declares(key)) {
				return $" - '{key}' is set when the element is added; setElement does not change it (elementUpdate "
					+ "carries caption, useBackgroundMode and the configuration blocks only)";
			}
			// Only a configuration block's own level: the element's filter, signal and timer are not "a block" a key can
			// be misplaced into (filter.filter must not be told to use the element-level filter it is already in).
			if (depth != 1 || !Element.Declares(key) || !Blocks.Contains(set)) {
				return string.Empty;
			}
			return placement switch {
				Placement.Element when key == Filter =>
					" - the record filter is the ELEMENT-level 'filter' block, a sibling of the configuration block: "
					+ "{\"name\":...,\"type\":...,\"readData\":{\"source\":...},\"filter\":{\"object\":...,"
					+ "\"conditions\":[...]}}",
				Placement.Element => $" - '{key}' is an element-level key: move it out of the block onto the element",
				Placement.Update when ElementUpdate.Pointers.TryGetValue(key, out string update) => " - " + update,
				Placement.Update when ElementUpdate.Declares(key) =>
					$" - '{key}' is a key of elementUpdate itself: move it out of the block",
				_ => string.Empty
			};
		}

		internal ProcessBlockKeyCheckResult Result() {
			if (_refusals.Count == 0 && _shapeRefusals.Count == 0 && _readBacks.Count == 0) {
				return ProcessBlockKeyCheckResult.Clean;
			}
			string error = null;
			if (_refusals.Count > 0) {
				IEnumerable<string> shown = _refusals.Take(MaxReportedKeys);
				string more = _refusals.Count > MaxReportedKeys
					? $" (and {_refusals.Count - MaxReportedKeys} more)"
					: string.Empty;
				error = "Nothing was sent: these keys are not part of the request the server reads - a current "
					+ "CrtProcessBuilder refuses or ignores them, an older one drops them without a word and saves a "
					+ "process that ignores them. " + string.Join(" ", shown) + more;
			}
			if (_shapeRefusals.Count > 0) {
				string moreShapes = _shapeRefusals.Count > MaxReportedKeys
					? $" (and {_shapeRefusals.Count - MaxReportedKeys} more)"
					: string.Empty;
				string shapes = string.Join(" ", _shapeRefusals.Take(MaxReportedKeys)) + moreShapes;
				error = error is null ? "Nothing was sent: " + shapes : error + " Also: " + shapes;
			}
			IReadOnlyList<string> readBacks = [];
			if (_readBacks.Count > 0) {
				string moreReadBacks = _readBacks.Count > MaxReportedKeys
					? $" (and {_readBacks.Count - MaxReportedKeys} more)"
					: string.Empty;
				readBacks = [
					"Ignored describe-business-process read-back fields (derived on read, never written): "
					+ string.Join("; ", _readBacks.Take(MaxReportedKeys)) + moreReadBacks + "."
				];
			}
			return new ProcessBlockKeyCheckResult(error, readBacks);
		}

	}

}
