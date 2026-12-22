using System;
using Clio.Command.ObjectRights;
using Clio.Common.EntitySchema;
using NSubstitute;

namespace Clio.Tests.Command.ObjectRights;

/// <summary>
/// A package binder for the set-object-rights tests that are not about the binding: every object resolves to an
/// editable package that also holds its schema, and every binding write succeeds.
/// </summary>
internal static class ObjectRightsBinderStub {

	internal const string PackageName = "UsrApp";

	internal static ObjectRightsBindingTarget Target(string schemaName = "UsrFoo") =>
		new(PackageName, Guid.Parse("5a1c4f3e-0000-4000-8000-000000000001"),
			ObjectRightsPackageBinder.BindingNameOf(schemaName), [PackageName]);

	/// <summary>A write lease that is always granted, for the tests that are not about it.</summary>
	internal static Clio.Common.ObjectRights.IAdministratedObjectWriteLease Lease() {
		Clio.Common.ObjectRights.IAdministratedObjectWriteLease lease =
			Substitute.For<Clio.Common.ObjectRights.IAdministratedObjectWriteLease>();
		lease.Acquire(default).ReturnsForAnyArgs(_ => Substitute.For<IDisposable>());
		return lease;
	}

	/// <summary>
	/// A runtime schema reader whose every read answers the same permission switches, for the tests that are not about
	/// them.
	/// </summary>
	internal static IRuntimeEntitySchemaReader RunningObject() {
		IRuntimeEntitySchemaReader reader = Substitute.For<IRuntimeEntitySchemaReader>();
		reader.GetByName(default, default).ReturnsForAnyArgs(Running(operations: true, columns: false, records: false));
		return reader;
	}

	/// <summary>The site's answer for an object that runs with these permission switches; null for one it leaves out.</summary>
	internal static RuntimeEntitySchemaResult Running(bool? operations, bool? columns, bool? records) =>
		new(Guid.Parse("5a1c4f3e-0000-4000-8000-000000000002"), "UsrFoo", Guid.Empty, null, null, [],
			AdministratedByOperations: operations, AdministratedByColumns: columns, AdministratedByRecords: records);

	/// <summary>A switch store whose every write finds the value already stored, for the tests that are not about it.</summary>
	internal static IOperationPermissionsSwitchStore SwitchStore() {
		IOperationPermissionsSwitchStore store = Substitute.For<IOperationPermissionsSwitchStore>();
		store.Write(default, default, default, default, default, default).ReturnsForAnyArgs(
			new OperationPermissionsSwitchResult(OperationPermissionsSwitchStatus.AlreadyStored));
		return store;
	}

	/// <summary>A finder that answers these roles as carried by no package; none by default.</summary>
	internal static IUnboundRoleFinder UnboundRoles(params UnboundRole[] roles) {
		IUnboundRoleFinder finder = Substitute.For<IUnboundRoleFinder>();
		finder.Find(default, default).ReturnsForAnyArgs(new UnboundRolesResult(roles));
		return finder;
	}

	/// <summary>
	/// A finder that answers every role as carried on the check before the write and these roles as carried by no
	/// package on the check after a failed binding.
	/// </summary>
	internal static IUnboundRoleFinder UnboundOnlyAtTheBinding(params UnboundRole[] roles) {
		IUnboundRoleFinder finder = Substitute.For<IUnboundRoleFinder>();
		finder.Find(default, default).ReturnsForAnyArgs(new UnboundRolesResult([]), new UnboundRolesResult(roles));
		return finder;
	}

	internal static IObjectRightsPackageBinder Binding() {
		IObjectRightsPackageBinder binder = Substitute.For<IObjectRightsPackageBinder>();
		binder.ResolveTarget(default, default, default, default).ReturnsForAnyArgs(call => Target((string)call[0]));
		binder.Bind(default, default, default).ReturnsForAnyArgs(new ObjectRightsBindingResult(
			ObjectRightsBindingStatus.Written, 1));
		return binder;
	}
}
