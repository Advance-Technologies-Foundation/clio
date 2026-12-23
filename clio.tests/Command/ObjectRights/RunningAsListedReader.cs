using System.Collections.Generic;
using Clio.Common;
using Clio.Common.EntitySchema;
using Clio.Common.ObjectRights;
using NSubstitute;

namespace Clio.Tests.Command.ObjectRights;

/// <summary>
/// Passes every read on to the test's rights reader, and pairs it with a runtime schema reader that by default answers
/// the switches of the object read last: an object that runs with what the rights service lists. A test about an object
/// that runs with other switches sets the answer of <see cref="RuntimeReader"/> itself.
/// </summary>
internal sealed class RunningAsListedReader : IObjectRightsReader {

	private readonly IObjectRightsReader _rights;
	private ObjectRightsInfo _last;

	internal RunningAsListedReader(IObjectRightsReader rights) {
		_rights = rights;
		RuntimeReader = Substitute.For<IRuntimeEntitySchemaReader>();
		RuntimeReader.GetByName(default, default).ReturnsForAnyArgs(_ => ObjectRightsBinderStub.Running(
			_last?.AdministratedByOperations, _last?.AdministratedByColumns ?? false, _last?.AdministratedByRecords));
	}

	internal IRuntimeEntitySchemaReader RuntimeReader { get; }

	public ObjectRightsInfo GetObjectRights(string schemaName, CreatioRequestOptions requestOptions) =>
		_last = _rights.GetObjectRights(schemaName, requestOptions);

	public IReadOnlyList<ObjectTitleMatch> FindObjectsByTitle(string title, CreatioRequestOptions requestOptions) =>
		_rights.FindObjectsByTitle(title, requestOptions);
}
