using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Clio.Command.SubAgentDesigner;
using Clio.Common;

namespace Clio.Command.ProcessPageUsages;

/// <summary>
/// Finds the business processes and cases whose steps open a page or work with an object. The platform keeps no index of
/// it, so the metadata of every process and case version is read through DataService; nothing is written.
/// </summary>
public interface IProcessPageUsageFinder {
	/// <summary>Searches the processes and cases of the environment.</summary>
	/// <param name="request">What to look for, where to continue and when to stop.</param>
	/// <returns>
	/// The usages with what was not searched: a schema that cannot be read is named, never skipped, and a scan that
	/// stopped early says where to continue.
	/// </returns>
	/// <exception cref="ArgumentException">
	/// Nothing to look for, an unknown page, object or element type, or a <c>continue-from</c> that names no schema.
	/// </exception>
	/// <exception cref="InvalidOperationException">The platform refused a read the search cannot do without.</exception>
	ProcessPageUsageResult Find(ProcessPageUsageRequest request);
}

/// <inheritdoc cref="IProcessPageUsageFinder"/>
public sealed class ProcessPageUsageFinder(
	IDataServiceRowReader reader,
	IPackageEditabilityCheck editability,
	TimeProvider time) : IProcessPageUsageFinder {

	internal const string ProcessKind = "process";
	internal const string CaseKind = "case";
	internal const string CaseManagerName = "DcmSchemaManager";
	internal const string PageManagerName = "ClientUnitSchemaManager";
	internal const string ObjectManagerName = "EntitySchemaManager";

	internal const string ExactMatch = "exact";
	internal const string PossibleMatch = "possible";
	internal const string ActiveVersion = "active";
	internal const string InactiveVersion = "inactive";
	internal const string Unknown = "unknown";
	internal const string ClassicPage = "classic";
	internal const string FreedomPage = "freedom";

	/// <summary>
	/// With a size limit on the reply, the scan ends once this many steps matched: more of them would not fit, and
	/// reading further schemas would only be repeated by the next call.
	/// </summary>
	internal const int StepsPerSizedReply = 60;

	/// <summary>
	/// What the reads after the scan (names, page types, versions, maintainer) may take on top of the time budget.
	/// </summary>
	internal static readonly TimeSpan LookupReserve = TimeSpan.FromSeconds(8);

	/// <summary>What the search never covers, said with every reply.</summary>
	internal const string NotSearched = "Only Open edit page, Pre-configured page, Auto-generated page, User question and "
		+ "Verification action steps are searched. A page opened by a script, a formula, an email template or a custom "
		+ "user task is not found.";

	/// <summary>Said with every page filter: the objects given with it can belong to other pages.</summary>
	internal const string OpenEditPageNeedsObject = "An Open edit page step matches page-names by the page stored in the "
		+ "step, but at run time the page settings of its object decide which page opens. For each record page, "
		+ "give its object in object-names too.";

	/// <summary>Said when the Activity object is sought.</summary>
	internal const string ActivitySteps = "Perform task, Send email and Call steps open the pages of the Activity object as "
		+ "well. They are not listed here.";

	/// <summary>Said when only the versions that can start now were read.</summary>
	internal const string ActiveOnly = "Only the active versions of the processes and cases that are switched on were read. "
		+ "Not searched: inactive versions, although a process started earlier goes on with the version it started with, and "
		+ "everything that is switched off.";

	/// <summary>
	/// How many schemas are read with their metadata at once when the scan has a time limit. A page that does not fit into
	/// the limit is lost and the next call reads it again, so on a slow site a large page would stop the search for good.
	/// </summary>
	internal const int TimedPageSize = 10;

	private const string ActivityObject = "Activity";
	private const string SchemaTypeProperty = "SchemaType";
	private const string FreedomSchemaType = "AngularSchema";

	/// <summary>The <c>ClientUnitSchemaType</c> values of Classic UI modules; a mobile or untyped schema is neither.</summary>
	private static readonly HashSet<string> ClassicSchemaTypes = new(StringComparer.OrdinalIgnoreCase) {
		"Module", "EditViewModelSchema", "ModuleViewModelSchema", "DetailViewModelSchema", "GridDetailViewModelSchema",
		"EditControlsDetailViewModelSchema", "GridEditDetailViewModelSchema"
	};

	private static readonly (string Kind, string ManagerName, string VersionView, string EnabledColumn)[] Sources = [
		(ProcessKind, ProcessMetadataScan.ProcessManagerName, "VwProcessLib", "Enabled"),
		(CaseKind, CaseManagerName, "VwSysDcmLib", "IsActive")
	];

	private static readonly string[] ScanColumns = [
		"Id", "UId", "Name", "Caption", "SysPackage.Name", "SysPackage.Maintainer", "SysPackage.InstallType",
		ProcessMetadataScan.MetaDataColumn
	];

	/// <inheritdoc />
	public ProcessPageUsageResult Find(ProcessPageUsageRequest request) {
		ArgumentNullException.ThrowIfNull(request);
		RequestDeadline scanDeadline = request.Budget is { } budget ? new RequestDeadline(budget, time) : null;
		RequestDeadline callDeadline = request.Budget is { } scanning
			? new RequestDeadline(scanning + LookupReserve, time)
			: null;
		Criteria criteria;
		List<ListedSchema> listed;
		int start;
		ScanState scan;
		try {
			criteria = ReadCriteria(request, scanDeadline);
			listed = ListSchemas(scanDeadline);
			start = StartOf(request.ContinueFrom, listed);
			scan = Scan(request, criteria, listed, start, scanDeadline);
		} catch (Exception exception) when (exception is not (ArgumentException or OutOfMemoryException)
			&& scanDeadline is { IsSpent: true }) {
			throw TooSlow(scanDeadline, exception);
		}
		// A version active-only skips was never asked for its metadata, so it does not show that the user may read it.
		int skipped = scan.Skipped.Count(position => position <= scan.LastPosition);
		if (start == 0 && scan.Unreadable.Count == scan.LastPosition + 1 - skipped
			&& (scan.Unreadable.Count > 0 || skipped == 0)) {
			throw new InvalidOperationException($"The metadata of none of the {scan.Unreadable.Count} processes and cases "
				+ "could be read, so nothing is known about them. Run the search as a user who may read the MetaData column "
				+ "of SysSchema.");
		}
		List<string> notices = request.ActiveOnly ? [NotSearched, ActiveOnly] : [NotSearched];
		if (scan.Failure is not null) {
			notices.Add($"The scan ended early because the site did not return the next schemas: {scan.Failure}");
		}
		Lookups lookups = ReadLookups(scan.Found, notices, callDeadline);
		List<Finding> findings = [
			.. scan.Found.Select(found => new Finding(found.Position, View(found, lookups), null)),
			.. scan.Unreadable.Select(entry => new Finding(entry.Position, null, entry.Schema))
		];
		findings = [.. findings.OrderBy(finding => finding.Position)];
		var report = new Report(listed, start, criteria, notices, request.ActiveOnly);
		ProcessPageUsageResult whole = report.UpTo(findings, scan.LastPosition);
		return request.Fits is null || findings.Count == 0 || request.Fits(whole)
			? whole
			: Cut(report, findings, request.Fits);
	}

	/// <summary>
	/// The longest reply that fits and ends at a schema with a finding, so the next call starts right after it and nothing
	/// is left out. The first such schema is kept whatever its size: a reply without it would never get past it.
	/// </summary>
	private static ProcessPageUsageResult Cut(Report report, List<Finding> findings,
		Func<ProcessPageUsageResult, bool> fits) {
		int[] ends = [.. findings.Select(finding => finding.Position).Distinct()];
		int low = 0;
		int high = ends.Length - 1;
		while (low < high) {
			int middle = low + (high - low + 1) / 2;
			if (fits(report.UpTo(findings, ends[middle]))) {
				low = middle;
			} else {
				high = middle - 1;
			}
		}
		return report.UpTo(findings, ends[low]);
	}

	private Criteria ReadCriteria(ProcessPageUsageRequest request, RequestDeadline deadline) {
		List<string> pages = Names(request.PageNames, "page-names");
		List<string> objects = Names(request.ObjectNames, "object-names");
		List<string> types = Names(request.ElementTypes, "element-types");
		if (pages.Count == 0 && objects.Count == 0 && types.Count == 0) {
			throw new ArgumentException("Nothing to search for: give page-names, object-names or element-types.");
		}
		List<string> unknownTypes = types
			.Where(name => !ProcessPageStepType.All.Any(type => SameName(type.Name, name))).ToList();
		if (unknownTypes.Count > 0) {
			throw new ArgumentException($"Unknown element-types: {Quoted(unknownTypes)}. Valid: {ProcessPageStepType.Names}.");
		}
		// A misspelled name must not read as "nothing opens it", so it is refused before the scan.
		(HashSet<Guid> pageUIds, List<string> unknownPages) = Resolve(pages, PageManagerName, deadline);
		(HashSet<Guid> objectUIds, List<string> unknownObjects) = Resolve(objects, ObjectManagerName, deadline);
		List<string> refusals = [];
		if (unknownPages.Count > 0) {
			refusals.Add($"Unknown page-names: {Quoted(unknownPages)}. No client schema has such a name.");
		}
		if (unknownObjects.Count > 0) {
			refusals.Add($"Unknown object-names: {Quoted(unknownObjects)}. No object has such a name.");
		}
		if (refusals.Count > 0) {
			throw new ArgumentException($"{string.Join(" ", refusals)} Names are schema codes, not captions. "
				+ "Nothing was searched.");
		}
		return new Criteria(new HashSet<string>(pages, StringComparer.OrdinalIgnoreCase), pageUIds,
			new HashSet<string>(objects, StringComparer.OrdinalIgnoreCase), objectUIds,
			new HashSet<string>(types, StringComparer.OrdinalIgnoreCase));
	}

	private static List<string> Names(IReadOnlyList<string> values, string argument) {
		if (values is not null && values.Any(string.IsNullOrWhiteSpace)) {
			throw new ArgumentException($"{argument} has an empty name.");
		}
		return (values ?? []).Select(value => value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
	}

	/// <summary>
	/// The UIds of every layer of the schemas: a replacing schema has its own UId under the same name, and a step may
	/// store either.
	/// </summary>
	private (HashSet<Guid> UIds, List<string> Unknown) Resolve(List<string> names, string managerName,
		RequestDeadline deadline) {
		var uIds = new HashSet<Guid>();
		var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (JsonObject row in SelectIn("SysSchema", ["UId", "Name"], "Name", names, deadline,
			("ManagerName", managerName))) {
			uIds.Add(DataServiceRow.Id(row, "UId"));
			found.Add(DataServiceRow.Text(row, "Name") ?? string.Empty);
		}
		return (uIds, names.Where(name => !found.Contains(name)).ToList());
	}

	/// <summary>
	/// Every process and case in the order the scan reads them. The scan checks the rows it got against this list, so a
	/// schema that a shifted page left out is reported instead of lost.
	/// </summary>
	private List<ListedSchema> ListSchemas(RequestDeadline deadline) {
		var listed = new List<ListedSchema>();
		foreach ((string kind, string managerName, _, _) in Sources) {
			IReadOnlyList<JsonObject> rows = reader.Select("SysSchema", ["Id", "UId", "Name"],
				new Dictionary<string, string> { ["ManagerName"] = managerName }, orderColumn: "Id",
				options: new RowReadOptions(Deadline: deadline));
			if (rows.Count == 0 && kind == ProcessKind) {
				// Every site has processes, so an empty answer is a refused read.
				throw new InvalidOperationException("The platform returned no business process at all, which means the "
					+ "user may not read them. Nothing was searched.");
			}
			listed.AddRange(rows.Select(row => new ListedSchema(DataServiceRow.Id(row, "Id"),
				DataServiceRow.Id(row, "UId"), DataServiceRow.Text(row, "Name"), kind)));
		}
		return listed;
	}

	private static int StartOf(string continueFrom, List<ListedSchema> listed) {
		if (string.IsNullOrWhiteSpace(continueFrom)) {
			return 0;
		}
		int last = Guid.TryParse(continueFrom.Trim(), out Guid id) ? listed.FindIndex(schema => schema.Id == id) : -1;
		return last < 0
			? throw new ArgumentException($"continue-from '{continueFrom}' is not a value this search returned, or its "
				+ "schema was deleted since. Start again without continue-from.")
			: last + 1;
	}

	private ScanState Scan(ProcessPageUsageRequest request, Criteria criteria, List<ListedSchema> listed, int start,
		RequestDeadline deadline) {
		var scan = new ScanState { Start = start, LastPosition = listed.Count - 1 };
		var clock = new PageClock(time, deadline);
		int firstOfKind = 0;
		foreach ((string kind, string managerName, string versionView, string enabledColumn) in Sources) {
			int count = listed.Count(schema => schema.Kind == kind);
			int offset = Math.Max(0, start - firstOfKind);
			if (offset < count) {
				bool stopped = ScanKind(request, criteria, listed, scan, clock,
					new KindRange(kind, managerName, versionView, enabledColumn, firstOfKind, firstOfKind + offset,
						firstOfKind + count - 1), deadline);
				if (stopped) {
					return scan;
				}
			}
			firstOfKind += count;
		}
		return scan;
	}

	/// <summary>Scans one schema manager; true when it stopped early, with the last position covered in the state.</summary>
	private bool ScanKind(ProcessPageUsageRequest request, Criteria criteria, List<ListedSchema> listed, ScanState scan,
		PageClock clock, KindRange range, RequestDeadline deadline) {
		Dictionary<Guid, int> positions = Enumerable.Range(range.First, range.Last - range.First + 1)
			.ToDictionary(i => listed[i].Id);
		var seen = new HashSet<Guid>();
		bool ShouldStop() => clock.IsUp() || (request.Fits is not null && scan.StepCount >= StepsPerSizedReply);
		int position = range.First - 1;
		int pageSize = deadline is null ? ProcessMetadataScan.PageSize : TimedPageSize;
		bool stopped = false;
		void Take(JsonObject row) {
			Guid id = DataServiceRow.Id(row, "Id");
			// A schema added after the listing shifts the pages: it is not in the list, and a row before it can come
			// twice or belong to the part an earlier call covered.
			if (positions.TryGetValue(id, out int listedAt) && seen.Add(id)) {
				position = Math.Max(position, listedAt);
				Match(row, range.Kind, listedAt, criteria, scan);
			}
		}
		try {
			if (request.ActiveOnly) {
				for (int first = range.First; first <= range.Last && !stopped; first += ProcessMetadataScan.PageSize) {
					int end = Math.Min(first + ProcessMetadataScan.PageSize - 1, range.Last);
					List<int> startable = ReadStartable(listed, first, end, range, i => {
						seen.Add(listed[i].Id);
						scan.Skipped.Add(i);
					}, deadline);
					int from = 0;
					do {
						SelectIn("SysSchema", ScanColumns, "Id",
							[.. startable.Skip(from).Take(pageSize).Select(i => listed[i].Id.ToString())], deadline).ForEach(Take);
						from += pageSize;
						// Everything before the next schema to read is covered.
						position = from < startable.Count ? startable[from] - 1 : end;
						stopped = position < range.Last && ShouldStop();
					} while (from < startable.Count && !stopped);
				}
			} else {
				ProcessMetadataScan.Scan<FoundSchema>(reader, ScanColumns, row => {
					Take(row);
					return [];
				}, range.ManagerName, range.First - range.ManagerStart, () => stopped = ShouldStop(), deadline, pageSize);
			}
		} catch (Exception exception) when (exception is not OutOfMemoryException && position >= scan.Start) {
			// What was read is worth more than the error: the reply ends here, and the next call repeats the failed page.
			scan.Failure = exception.Message;
			stopped = true;
		}
		int last = stopped ? position : range.Last;
		scan.Unreadable.AddRange(Enumerable.Range(range.First, last - range.First + 1)
			.Where(i => !seen.Contains(listed[i].Id))
			.Select(i => (i, new UnreadableProcessSchema(range.Kind, listed[i].Name, listed[i].UId,
				"the site listed it but did not return it: it was deleted during the search, or it moved between pages"))));
		// The scan does not ask after the last page of a manager, and the next manager may still have pages.
		stopped = stopped || (last < listed.Count - 1 && ShouldStop());
		if (stopped) {
			scan.LastPosition = last;
		}
		return stopped;
	}

	/// <summary>
	/// The positions of the schemas that can start now. The metadata is by far the largest read, so the versions are asked
	/// first and the metadata of the others is not read at all.
	/// </summary>
	private List<int> ReadStartable(List<ListedSchema> listed, int first, int last, KindRange range, Action<int> skip,
		RequestDeadline deadline) {
		List<ListedSchema> page = listed.GetRange(first, last - first + 1);
		HashSet<Guid> cannotStart = [.. ReadVersions(range.VersionView, range.EnabledColumn,
				page.Select(schema => schema.UId.ToString()).ToList(), deadline)
			.Where(version => version.Active == false || version.Enabled == false).Select(version => version.UId)];
		ILookup<bool, int> positions = Enumerable.Range(first, page.Count).ToLookup(i => cannotStart.Contains(listed[i].UId));
		foreach (int position in positions[true]) {
			skip(position);
		}
		return [.. positions[false]];
	}

	private IEnumerable<(Guid UId, int? Number, bool? Active, bool? Enabled)> ReadVersions(string view,
		string enabledColumn, IReadOnlyList<string> uIds, RequestDeadline deadline) =>
		SelectIn(view, ["UId", "Version", "IsActiveVersion", enabledColumn], "UId", uIds, deadline)
			.Select(row => (DataServiceRow.Id(row, "UId"), DataServiceRow.Int(row, "Version"),
				DataServiceRow.Bool(row, "IsActiveVersion"), DataServiceRow.Bool(row, enabledColumn)));

	private static InvalidOperationException TooSlow(RequestDeadline deadline, Exception cause) =>
		new($"The site is too slow: not even the first {TimedPageSize} schemas could be read within "
			+ $"{deadline.Budget.TotalSeconds:0} s, so nothing was searched. Do not repeat the call at once: wait until the "
			+ "site is less busy, or run `clio find-process-page-usages` from the command line without max-seconds: there "
			+ "the search has no time limit.", cause);

	private static void Match(JsonObject row, string kind, int position, Criteria criteria, ScanState scan) {
		if (!ProcessPageStepReader.TryRead(DataServiceRow.Text(row, ProcessMetadataScan.MetaDataColumn),
			out IReadOnlyList<StoredPageStep> steps)) {
			scan.Unreadable.Add((position, new UnreadableProcessSchema(kind, DataServiceRow.Text(row, "Name"),
				DataServiceRow.Id(row, "UId"), "its metadata is empty or cannot be parsed")));
			return;
		}
		List<(StoredPageStep, string)> matched = steps
			.Select(step => (Step: step, Match: criteria.MatchOf(step)))
			.Where(found => found.Match is not null).ToList();
		if (matched.Count > 0) {
			// The metadata is not kept: a site can have thousands of schemas.
			row.Remove(ProcessMetadataScan.MetaDataColumn);
			scan.Found.Add(new FoundSchema(position, kind, row, matched));
			scan.StepCount += matched.Count;
		}
	}

	/// <summary>
	/// Reads what the found steps refer to. A refused read costs its fact, never the usages: the fact is then unknown and a
	/// notice says so.
	/// </summary>
	private Lookups ReadLookups(List<FoundSchema> found, List<string> notices, RequestDeadline deadline) {
		var lookups = new Lookups();
		if (found.Count == 0) {
			return lookups;
		}
		List<StoredPageStep> steps = found.SelectMany(schema => schema.Steps.Select(step => step.Step)).ToList();
		List<string> pages = UIds(steps.Select(step => step.Page));
		List<string> objects = UIds(steps.Select(step => step.Object));
		Read(notices, "The names of the pages and objects could not be read, so the steps carry their UIds only", () => {
			foreach (JsonObject row in SelectIn("SysSchema", ["UId", "Name"], "UId", [.. pages.Union(objects)], deadline)) {
				lookups.SchemaNames[DataServiceRow.Id(row, "UId")] = DataServiceRow.Text(row, "Name");
			}
		});
		Read(notices, "The page types could not be read, so page-ui-type is unknown", () => {
			foreach (JsonObject row in SelectIn("SysSchemaProperty", ["SysSchema.UId", "Value"], "SysSchema.UId", pages,
				deadline, ("Name", SchemaTypeProperty))) {
				lookups.PageTypes[DataServiceRow.Id(row, "SysSchema.UId")] = UiTypeOf(DataServiceRow.Text(row, "Value"));
			}
		});
		foreach ((string kind, _, string view, string enabledColumn) in Sources) {
			List<string> uIds = found.Where(schema => schema.Kind == kind).Select(schema => schema.UId.ToString()).ToList();
			Read(notices, $"{view} could not be read, so active-version is unknown and enabled is null", () => {
				foreach ((Guid uId, int? number, bool? active, bool? enabled) in ReadVersions(view, enabledColumn, uIds,
					deadline)) {
					lookups.Versions[uId] = (number, active, enabled);
				}
			});
		}
		(lookups.SystemMaintainer, lookups.MaintainerFailure) = editability.TryReadSystemMaintainer(
			deadline is null ? null : new CreatioRequestOptions { MaxAttempts = 1, Deadline = deadline });
		if (lookups.MaintainerFailure is not null) {
			notices.Add($"writable is null: {lookups.MaintainerFailure}.");
		}
		return lookups;
	}

	private static void Read(List<string> notices, string consequence, Action read) {
		try {
			read();
		} catch (Exception exception) when (exception is not OutOfMemoryException) {
			// The scan behind this read can have taken minutes, so no failure here may lose its result.
			notices.Add($"{consequence} ({exception.Message.TrimEnd('.')}).");
		}
	}

	private static List<string> UIds(IEnumerable<StepReference> references) =>
		references.Where(reference => reference.UId is not null).Select(reference => reference.UId.Value.ToString())
			.Distinct().ToList();

	private ProcessPageUsage View(FoundSchema schema, Lookups lookups) {
		string package = DataServiceRow.Text(schema.Row, "SysPackage.Name");
		// Column rights can hide the install type; the check would then answer "not editable" for want of it.
		bool? writable = lookups.MaintainerFailure is null
			&& DataServiceRow.Int(schema.Row, "SysPackage.InstallType") is { } installType
				? editability.Evaluate(package, DataServiceRow.Text(schema.Row, "SysPackage.Maintainer"), installType,
					lookups.SystemMaintainer).IsEditable
				: null;
		// The stored IsActiveVersion property can stay true on several versions, so only the platform's view answers.
		lookups.Versions.TryGetValue(schema.UId, out (int? Number, bool? Active, bool? Enabled) version);
		return new ProcessPageUsage(schema.Kind, DataServiceRow.Text(schema.Row, "Name"),
			DataServiceRow.Text(schema.Row, "Caption"), schema.UId, version.Number,
			version.Active switch { true => ActiveVersion, false => InactiveVersion, null => Unknown }, version.Enabled,
			package, writable,
			schema.Steps.Select(found => View(found.Step, found.Match, lookups)).ToList());
	}

	private static ProcessPageStep View(StoredPageStep step, string match, Lookups lookups) =>
		new(step.Name, step.UId, step.Type.Name, step.Container, step.ContainerName, match,
			step.Type.FixedPage ?? lookups.NameOf(step.Page.UId), step.Page.UId,
			step.Type.FixedPage is null ? lookups.PageTypeOf(step.Page.UId) : ClassicPage,
			lookups.NameOf(step.Object.UId), step.Object.UId, step.RecordTypeUId, step.HasResultBranches);

	private static string UiTypeOf(string schemaType) {
		if (string.Equals(schemaType, FreedomSchemaType, StringComparison.OrdinalIgnoreCase)) {
			return FreedomPage;
		}
		return ClassicSchemaTypes.Contains(schemaType ?? string.Empty) ? ClassicPage : Unknown;
	}

	/// <summary>Reads the rows whose column has one of the values, a bounded number of values per query.</summary>
	private List<JsonObject> SelectIn(string entity, string[] columns, string column, IReadOnlyList<string> values,
		RequestDeadline deadline, (string Column, string Value)? also = null) {
		var rows = new List<JsonObject>();
		foreach (string[] chunk in values.Chunk(ClassicEntitySchemaQuery.InFilterChunkSize)) {
			var filters = new JsonObject {
				["values"] = new JsonObject {
					["filterType"] = 4, ["comparisonType"] = 3, ["isEnabled"] = true,
					["leftExpression"] = Column(column),
					["rightExpressions"] = new JsonArray([.. chunk.Select(value => Parameter(column, value))])
				}
			};
			if (also is { } equal) {
				filters["also"] = new JsonObject {
					["filterType"] = 1, ["comparisonType"] = 3, ["isEnabled"] = true,
					["leftExpression"] = Column(equal.Column),
					["rightExpression"] = Parameter(equal.Column, equal.Value)
				};
			}
			var items = new JsonObject();
			foreach (string path in columns) {
				items[DataServiceRow.ColumnAlias(path)] = new JsonObject { ["expression"] = Column(path) };
			}
			rows.AddRange(reader.Query(new JsonObject {
				["rootSchemaName"] = entity, ["operationType"] = 0, ["allColumns"] = false, ["rowCount"] = -1,
				["columns"] = new JsonObject { ["items"] = items },
				["filters"] = new JsonObject {
					["filterType"] = 6, ["logicalOperation"] = 0, ["isEnabled"] = true, ["items"] = filters
				}
			}, entity, deadline));
		}
		return rows;
	}

	private static JsonObject Column(string path) => new() { ["expressionType"] = 0, ["columnPath"] = path };

	private static JsonNode Parameter(string column, string value) => new JsonObject {
		["expressionType"] = 2,
		["parameter"] = new JsonObject {
			["dataValueType"] = DataServiceRowReader.IsGuidColumn(column) ? 0 : 1, ["value"] = value
		}
	};

	private static bool SameName(string left, string right) =>
		string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

	private static string Quoted(IEnumerable<string> names) => string.Join(", ", names.Select(name => $"'{name}'"));

	private sealed record ListedSchema(Guid Id, Guid UId, string Name, string Kind);

	private sealed record KindRange(string Kind, string ManagerName, string VersionView, string EnabledColumn,
		int ManagerStart, int First, int Last);

	private sealed record FoundSchema(int Position, string Kind, JsonObject Row,
		IReadOnlyList<(StoredPageStep Step, string Match)> Steps) {
		internal Guid UId { get; } = DataServiceRow.Id(Row, "UId");
	}

	private sealed record Finding(int Position, ProcessPageUsage Usage, UnreadableProcessSchema Unreadable);

	private sealed class ScanState {
		internal List<FoundSchema> Found { get; } = [];
		internal List<(int Position, UnreadableProcessSchema Schema)> Unreadable { get; } = [];

		/// <summary>The positions active-only passed over; the last ones can lie after <see cref="LastPosition"/>.</summary>
		internal List<int> Skipped { get; } = [];
		internal int StepCount { get; set; }
		internal int Start { get; init; }

		/// <summary>Why the scan ended before its limits, if it did.</summary>
		internal string Failure { get; set; }
		internal int LastPosition { get; set; }
	}

	private sealed class Lookups {
		internal Dictionary<Guid, string> SchemaNames { get; } = [];
		internal Dictionary<Guid, string> PageTypes { get; } = [];
		internal Dictionary<Guid, (int? Version, bool? Active, bool? Enabled)> Versions { get; } = [];
		internal string SystemMaintainer { get; set; }
		internal string MaintainerFailure { get; set; }

		internal string NameOf(Guid? uId) => uId is null ? null : SchemaNames.GetValueOrDefault(uId.Value);

		internal string PageTypeOf(Guid? uId) => uId is null ? Unknown : PageTypes.GetValueOrDefault(uId.Value, Unknown);
	}

	/// <summary>Whether the time is up, or the next page, if as slow as the slowest one so far, would run over it.</summary>
	private sealed class PageClock(TimeProvider time, RequestDeadline deadline) {
		private long _pageStarted = time.GetTimestamp();
		private TimeSpan _slowest;

		internal bool IsUp() {
			long now = time.GetTimestamp();
			TimeSpan page = time.GetElapsedTime(_pageStarted, now);
			_pageStarted = now;
			_slowest = page > _slowest ? page : _slowest;
			return deadline is not null && deadline.Remaining <= _slowest;
		}
	}

	private sealed record Criteria(HashSet<string> Pages, HashSet<Guid> PageUIds, HashSet<string> Objects,
		HashSet<Guid> ObjectUIds, HashSet<string> Types) {

		/// <summary>How the step matches, or <see langword="null"/> when it does not.</summary>
		internal string MatchOf(StoredPageStep step) {
			if (!Accepts(step.Type)) {
				return null;
			}
			if (Pages.Count == 0 && Objects.Count == 0) {
				return step.Page.IsDynamic || step.Object.IsDynamic ? PossibleMatch : ExactMatch;
			}
			if (IsSought(step)) {
				return ExactMatch;
			}
			return (Pages.Count > 0 && step.Page.IsDynamic) || (Objects.Count > 0 && step.Object.IsDynamic)
				? PossibleMatch
				: null;
		}

		/// <summary>Whether the step stores, or always opens, a page or object sought.</summary>
		private bool IsSought(StoredPageStep step) =>
			(step.Type.FixedPage is not null && Pages.Contains(step.Type.FixedPage))
			|| (step.Page.UId is { } page && PageUIds.Contains(page))
			|| (step.Object.UId is { } entity && ObjectUIds.Contains(entity));

		internal bool Accepts(ProcessPageStepType type) => Types.Count == 0 || Types.Contains(type.Name);
	}

	/// <summary>Builds the reply for the schemas up to a position, so a shorter reply says exactly what it covers.</summary>
	private sealed class Report(List<ListedSchema> listed, int start, Criteria criteria, List<string> notices,
		bool activeOnly) {

		private readonly string _searched = activeOnly
			? "active version of a process or case that is switched on"
			: "process and case";

		internal ProcessPageUsageResult UpTo(List<Finding> findings, int last) {
			List<ProcessPageUsage> usages = findings.Where(finding => finding.Position <= last && finding.Usage is not null)
				.Select(finding => finding.Usage).ToList();
			List<UnreadableProcessSchema> unreadable = findings
				.Where(finding => finding.Position <= last && finding.Unreadable is not null)
				.Select(finding => finding.Unreadable).ToList();
			bool complete = last >= listed.Count - 1;
			return new ProcessPageUsageResult(true,
				Summary: Summarize(usages.Count, unreadable.Count, complete),
				Complete: complete,
				ContinueFrom: complete ? null : listed[last].Id.ToString(),
				SchemasSearched: last - start + 1,
				SchemasTotal: listed.Count,
				StepTotals: Totals(usages),
				Usages: usages,
				UnreadableCount: unreadable.Count,
				UnreadableSchemas: unreadable,
				Notices: Notices(usages));
		}

		private static List<ProcessPageStepTotal> Totals(List<ProcessPageUsage> usages) =>
			usages.SelectMany(usage => usage.Steps.Select(step => (step.PageUiType, usage.ActiveVersion, usage.UId)))
				.GroupBy(step => (step.PageUiType, step.ActiveVersion))
				.OrderBy(group => group.Key.PageUiType, StringComparer.Ordinal)
				.ThenBy(group => group.Key.ActiveVersion, StringComparer.Ordinal)
				.Select(group => new ProcessPageStepTotal(group.Key.PageUiType, group.Key.ActiveVersion, group.Count(),
					group.Select(step => step.UId).Distinct().Count()))
				.ToList();

		/// <summary>
		/// One statement about the search as a whole. It says that nothing was found only when every schema was read in
		/// this one call; otherwise it says what is still unknown first.
		/// </summary>
		private string Summarize(int usages, int unreadable, bool complete) {
			var gaps = new List<string>();
			if (!complete) {
				gaps.Add("the scan is not complete: call again with continue-from and the same arguments");
			}
			if (start > 0) {
				gaps.Add("this reply covers only the schemas after continue-from: join it with the earlier replies");
			}
			if (unreadable > 0) {
				gaps.Add($"{unreadable} schema(s) could not be read and may have such a step: see unreadable-schemas");
			}
			string found = usages > 0
				? $"{usages} process or case version(s) with a matching step."
				: "No matching step in the schemas read by this call.";
			if (gaps.Count > 0) {
				return $"{found} This does not cover every {_searched}: {string.Join("; ", gaps)}.";
			}
			// Rows that record rights on SysSchema hide are not listed either, so the search cannot count them.
			return usages > 0
				? $"{found} Every {_searched} the user can see was read."
				: $"No matching step in any {(activeOnly ? _searched : "process or case")} the user can see.";
		}

		private List<string> Notices(List<ProcessPageUsage> usages) {
			List<string> all = [.. notices];
			if (criteria.Pages.Count > 0 && criteria.Accepts(ProcessPageStepType.OpenEditPage)) {
				all.Add(OpenEditPageNeedsObject);
			}
			if (criteria.Objects.Contains(ActivityObject)) {
				all.Add(ActivitySteps);
			}
			if (usages.Any(usage => usage.ActiveVersion == Unknown)) {
				all.Add("active-version is unknown for a schema that the version list of the site has no row for. Do not treat "
					+ "it as inactive.");
			}
			if (listed.All(schema => schema.Kind != CaseKind)) {
				all.Add("The site returned no case at all, so only processes were searched.");
			}
			return all;
		}
	}
}
