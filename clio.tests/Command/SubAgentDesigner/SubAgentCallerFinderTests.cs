using System;
using System.Collections.Generic;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Clio.Command;
using Clio.Command.SubAgentDesigner;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.SubAgentDesigner;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class SubAgentCallerFinderTests {

	private static readonly Guid SubAgentUId = Guid.Parse("03c740de-de7d-151a-61f7-5d61cb1b258b");
	private static readonly Guid OtherUId = Guid.Parse("11111111-de7d-151a-61f7-5d61cb1b258b");

	private IDataServiceRowReader _client;
	private List<JsonObject> _processes;
	private ISubAgentCallerCache _cache;
	private IPackageEditabilityCheck _editability;
	private SubAgentCallerFinder _sut;
	private Dictionary<Guid, ProcessSubAgentReferences> _savedCache;

	[SetUp]
	public void SetUp() {
		_client = Substitute.For<IDataServiceRowReader>();
		_processes = [];
		_cache = Substitute.For<ISubAgentCallerCache>();
		_editability = Substitute.For<IPackageEditabilityCheck>();
		_editability.ReadSystemMaintainer().Returns("Customer");
		_editability.Evaluate(default, default, default, default).ReturnsForAnyArgs(call =>
			new PackageEditability(call.ArgAt<string>(1) == "Customer", string.Empty));
		_cache.Load().Returns([]);
		_cache.When(cache => cache.Save(Arg.Any<IReadOnlyDictionary<Guid, ProcessSubAgentReferences>>()))
			.Do(call => _savedCache = new(call.Arg<IReadOnlyDictionary<Guid, ProcessSubAgentReferences>>()));
		_client.Select("VwProcessLib", Arg.Any<IReadOnlyList<string>>(), Arg.Any<IReadOnlyDictionary<string, string>>(),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<RowFilterComparison>()).Returns(_ => _processes
			.Select(row => new JsonObject { ["Id"] = row["UId"]!.ToString(), ["Version"] = "2", ["IsActiveVersion"] = "false" })
			.ToList());
		_sut = new SubAgentCallerFinder(_client, _cache, _editability);
	}

	internal static string Metadata(params (string Element, Guid? SubAgent)[] elements) =>
		JsonSerializer.Serialize(new {
			MetaData = new { Schema = new { BK4 = elements.Select(element => new {
				BL1 = "Terrasoft.Core.Process.ProcessSchemaUserTask", A2 = element.Element,
				BL7 = SubAgentCallerFinder.ExecuteIntentTaskUId,
				BP2 = new object[] {
					new { A2 = "Other" },
					element.SubAgent is null
						? new { A2 = "IntentSchemaUId" }
						: (object)new { A2 = "IntentSchemaUId", L8 = new { GS2 = element.SubAgent.ToString() } }
				}
			}).ToArray() } }
		});

	private static JsonObject ProcessRow(Guid id, string name, string checksum, string package = "Custom",
		string maintainer = "Customer") => new() {
		["Id"] = id.ToString(), ["UId"] = Guid.NewGuid().ToString(), ["Name"] = name, ["Caption"] = name,
		["SysPackageName"] = package, ["SysPackageMaintainer"] = maintainer, ["SysPackageInstallType"] = "0",
		["Checksum"] = checksum
	};

	private void GivenProcesses(params JsonObject[] rows) {
		_processes = [.. rows];
		_client.Select("SysSchema", Arg.Is<IReadOnlyList<string>>(columns => !columns.Contains("MetaData")),
			Arg.Any<IReadOnlyDictionary<string, string>>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>(),
			Arg.Any<RowFilterComparison>()).Returns(rows);
	}

	private void GivenMetadata(Guid id, string checksum, string metadata) =>
		_client.Select("SysSchema", Arg.Is<IReadOnlyList<string>>(columns => columns.Contains("MetaData")),
			Arg.Is<IReadOnlyDictionary<string, string>>(filter => filter.ContainsKey("Id") && filter["Id"] == id.ToString()),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<RowFilterComparison>())
			.Returns([new JsonObject { ["Id"] = id.ToString(), ["Checksum"] = checksum, ["MetaData"] = metadata }]);

	[Test]
	[Description("An element is a caller when its task is ExecuteIntentUserTask and its IntentSchemaUId constant is the Sub-agent; one without a constant is a possible caller.")]
	public void ReferencesIn_Should_Read_The_Intent_Constant_Of_Each_Element() {
		// Act
		ProcessSubAgentReferences references = SubAgentCallerFinder.ReferencesIn("c1",
			Metadata(("Ai1", SubAgentUId), ("Ai2", null)));

		// Assert
		references.Unreadable.Should().BeFalse(because: "the metadata is valid JSON");
		references.References.Should().BeEquivalentTo([
			new SubAgentReference("Ai1", SubAgentUId), new SubAgentReference("Ai2", null)
		], because: "each Call Creatio.ai element is read with its Sub-agent constant");
	}

	[TestCase(null, true)]
	[TestCase("{\"a\":1,\"a\":2} d5dd65c4-238a-4541-81b2-0445a1fb3f91", true)]
	[TestCase("{\"text\":\"no element here\"}", false)]
	[Description("Hidden or unparsable metadata that names the element's task fails closed as unreadable; metadata without the task calls nothing.")]
	public void ReferencesIn_Should_Fail_Closed(string metadata, bool unreadable) {
		// Act
		ProcessSubAgentReferences references = SubAgentCallerFinder.ReferencesIn("c1", metadata);

		// Assert
		references.Unreadable.Should().Be(unreadable, because: "only metadata that cannot call the Sub-agent is a non-caller");
		references.References.Should().BeEmpty(because: "no element could be read");
	}

	[Test]
	[Description("A scan holds the environment's scan gate from its first read until the cache is saved, and releases it.")]
	public void FindCallers_Should_Hold_The_Scan_Gate_Around_The_Scan() {
		// Arrange
		var gate = Substitute.For<IDisposable>();
		_cache.AcquireScan().Returns(gate);
		GivenProcesses();

		// Act
		_sut.FindCallers([SubAgentUId]);

		// Assert
		Received.InOrder(() => {
			_cache.AcquireScan();
			_cache.Load();
			_cache.Save(Arg.Any<IReadOnlyDictionary<Guid, ProcessSubAgentReferences>>());
			gate.Dispose();
		});
	}

	[Test]
	[Description("A process cached as unreadable is read again even when its checksum is unchanged, since another user may be able to read it.")]
	public void FindCallers_Should_Read_Again_A_Process_Cached_As_Unreadable() {
		// Arrange
		Guid hidden = Guid.NewGuid();
		_cache.Load().Returns(new Dictionary<Guid, ProcessSubAgentReferences> {
			[hidden] = new("same", true, [])
		});
		GivenProcesses(ProcessRow(hidden, "UsrHidden", "same"));
		GivenMetadata(hidden, "same", Metadata(("Ai1", OtherUId)));

		// Act
		IReadOnlyList<SubAgentCaller> callers = _sut.FindCallers([SubAgentUId]);

		// Assert
		callers.Should().BeEmpty(because: "the process, read now, calls another Sub-agent");
		_savedCache[hidden].Unreadable.Should().BeFalse(because: "the cache keeps what the new read found");
	}

	[Test]
	[Description("Callers are listed with version, active flag and writability; a process whose cached checksum is unchanged is not read again, a changed one is read alone, and the cache is saved.")]
	public void FindCallers_Should_Read_Only_Changed_Processes() {
		// Arrange
		Guid cached = Guid.NewGuid();
		Guid changed = Guid.NewGuid();
		Guid other = Guid.NewGuid();
		_cache.Load().Returns(new Dictionary<Guid, ProcessSubAgentReferences> {
			[cached] = new("same", false, [new SubAgentReference("Ai1", SubAgentUId)]),
			[changed] = new("old", false, []),
			[Guid.NewGuid()] = new("deleted", false, [])
		});
		GivenProcesses(ProcessRow(cached, "UsrCached", "same", "CrtProduct", "Creatio"),
			ProcessRow(changed, "UsrChanged", "new"), ProcessRow(other, "UsrOther", "x"));
		GivenMetadata(changed, "new", Metadata(("Ai2", SubAgentUId)));
		GivenMetadata(other, "x", Metadata(("Ai3", OtherUId)));

		// Act
		IReadOnlyList<SubAgentCaller> callers = _sut.FindCallers([SubAgentUId]);

		// Assert
		callers.Select(caller => caller.Process).Should().BeEquivalentTo(["UsrCached", "UsrChanged"],
			because: "a process calling another Sub-agent is not a caller");
		callers.Single(caller => caller.Process == "UsrCached").Writable.Should().BeFalse(
			because: "a product package is not writable");
		callers.Single(caller => caller.Process == "UsrChanged").Version.Should().Be(2,
			because: "the version comes from VwProcessLib");
		_client.DidNotReceive().Select("SysSchema", Arg.Any<IReadOnlyList<string>>(),
			Arg.Is<IReadOnlyDictionary<string, string>>(filter => filter.ContainsKey("Id") && filter["Id"] == cached.ToString()),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<RowFilterComparison>());
		_savedCache.Keys.Should().BeEquivalentTo([cached, changed, other],
			because: "the cache drops deleted processes and keeps the ones read");
	}

	[Test]
	[Description("When more processes changed than the single-read limit, the paged scan reads them all.")]
	public void FindCallers_Should_Scan_All_Pages_When_Many_Changed() {
		// Arrange
		JsonObject[] rows = Enumerable.Range(0, SubAgentCallerFinder.SingleReadLimit + 1)
			.Select(index => ProcessRow(Guid.NewGuid(), $"UsrP{index}", "c")).ToArray();
		GivenProcesses(rows);
		_client.Select("SysSchema", Arg.Is<IReadOnlyList<string>>(columns => columns.Contains("MetaData")),
			Arg.Is<IReadOnlyDictionary<string, string>>(filter => !filter.ContainsKey("Id")), 50, 0, "Id",
			Arg.Any<RowFilterComparison>())
			.Returns(rows.Select(row => new JsonObject {
				["Id"] = row["Id"]!.ToString(), ["Checksum"] = "c", ["MetaData"] = Metadata(("Ai", SubAgentUId))
			}).ToList());

		// Act
		IReadOnlyList<SubAgentCaller> callers = _sut.FindCallers([SubAgentUId]);

		// Assert
		callers.Should().HaveCount(rows.Length, because: "every scanned process calls the Sub-agent");
		_client.Received(1).Select("SysSchema", Arg.Is<IReadOnlyList<string>>(columns => columns.Contains("MetaData")),
			Arg.Any<IReadOnlyDictionary<string, string>>(), 50, 0, "Id", Arg.Any<RowFilterComparison>());
	}

	[Test]
	[Description("A listed process the metadata read did not return is listed as a possible caller rather than skipped.")]
	public void FindCallers_Should_List_A_Process_The_Read_Did_Not_Return() {
		// Arrange
		Guid missing = Guid.NewGuid();
		GivenProcesses(ProcessRow(missing, "UsrHidden", "c"));

		// Act
		IReadOnlyList<SubAgentCaller> callers = _sut.FindCallers([SubAgentUId]);

		// Assert
		callers.Should().ContainSingle(because: "a process that could not be read may call the Sub-agent");
		callers[0].Elements.Single().Should().Contain("could not be read",
			because: "the answer says why the process is listed");
	}

	[Test]
	[Description("A user who may not read the Maintainer setting still gets the callers, each read as not writable.")]
	public void FindCallers_Should_List_Callers_When_The_Maintainer_Setting_Cannot_Be_Read() {
		// Arrange
		Guid process = Guid.NewGuid();
		GivenProcesses(ProcessRow(process, "UsrCaller", "c"));
		GivenMetadata(process, "c", Metadata(("Ai", SubAgentUId)));
		_editability.ReadSystemMaintainer()
			.Returns(_ => throw new InvalidOperationException("Current user does not have permissions for the \"SysSettingsValue\" object"));

		// Act
		IReadOnlyList<SubAgentCaller> callers = _sut.FindCallers([SubAgentUId]);

		// Assert
		callers.Should().ContainSingle(because: "the scan does not need the Maintainer setting")
			.Which.Writable.Should().BeFalse(because: "a package that cannot be checked is not reported as writable");
	}

	[Test]
	[Description("The cache round-trips through one file per environment, and a corrupt file reads as empty.")]
	public void Cache_Should_Round_Trip_And_Ignore_A_Corrupt_File() {
		// Arrange
		var fileSystem = new MockFileSystem();
		var cache = new SubAgentCallerCache(new EnvironmentSettings { Uri = "https://stand.example/" }, fileSystem);
		Guid id = Guid.NewGuid();

		// Act
		cache.Save(new Dictionary<Guid, ProcessSubAgentReferences> {
			[id] = new("c", false, [new SubAgentReference("Ai", SubAgentUId)])
		});
		Dictionary<Guid, ProcessSubAgentReferences> loaded = cache.Load();
		string file = fileSystem.AllFiles.Single();
		fileSystem.File.WriteAllText(file, "not json");
		Dictionary<Guid, ProcessSubAgentReferences> corrupt = cache.Load();

		// Assert
		loaded[id].References.Single().SubAgentUId.Should().Be(SubAgentUId, because: "the cache keeps what each process calls");
		file.Should().NotContain("stand.example", because: "the environment address is hashed, not written into a file name");
		corrupt.Should().BeEmpty(because: "a corrupt cache only means a full scan");
	}

	[Test]
	[Description("One callers scan of an environment runs at a time: a second scan waits until the first releases the environment's gate, and another environment is not held up.")]
	public void Cache_Should_Hold_One_Scan_Of_An_Environment_At_A_Time() {
		// Arrange
		string uri = $"https://gate-{Guid.NewGuid():N}.example/";
		var fileSystem = new MockFileSystem();
		var first = new SubAgentCallerCache(new EnvironmentSettings { Uri = uri }, fileSystem);
		var second = new SubAgentCallerCache(new EnvironmentSettings { Uri = uri }, fileSystem);
		var other = new SubAgentCallerCache(new EnvironmentSettings { Uri = $"https://gate-{Guid.NewGuid():N}.example/" },
			fileSystem);

		// Act
		IDisposable held = first.AcquireScan();
		var waiting = System.Threading.Tasks.Task.Run(() => second.AcquireScan());
		bool enteredWhileHeld = waiting.Wait(TimeSpan.FromMilliseconds(200));
		using (other.AcquireScan()) {
			// Another environment has its own gate.
		}
		held.Dispose();
		held.Dispose();
		bool enteredAfterRelease = waiting.Wait(TimeSpan.FromSeconds(5));
		waiting.Result.Dispose();

		// Assert
		enteredWhileHeld.Should().BeFalse(because: "the second scan of the same environment waits for the first");
		enteredAfterRelease.Should().BeTrue(because: "releasing the gate lets the waiting scan run, and a second release is harmless");
	}
}
