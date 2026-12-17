using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Threading;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Clio.Tests.Command.McpServer;

internal sealed record HostArgumentsProbeArgs(string Name);

// A service the probe tool takes from DI, registered plainly and under a key.
public interface IHostArgumentsProbeService { }

// A tool method that takes one argument of every kind the MCP host supplies, next to the caller's own.
internal sealed class HostArgumentsProbeTool {
	internal const string ServiceKey = "probe";

	/// <summary>The schema properties a caller may send.</summary>
	internal static readonly string[] CallerArguments = ["args"];

	[McpServerTool(Name = "host-arguments-probe")]
	public string Execute(HostArgumentsProbeArgs args,
		global::ModelContextProtocol.Server.McpServer server = null,
		RequestContext<CallToolRequestParams> requestContext = null,
		IProgress<ProgressNotificationValue> progress = null,
		ClaimsPrincipal user = null,
		IHostArgumentsProbeService service = null,
		[FromKeyedServices(ServiceKey)] IHostArgumentsProbeService keyedService = null,
		CancellationToken cancellationToken = default) => args.Name;
}

// Returns new ParameterInfo objects on every GetParameters call: what a method gives two threads that read its
// parameters for the first time at once, since the runtime fills that cache without a lock.
internal sealed class FreshParametersMethod(MethodInfo inner) : MethodInfo {
	public override ParameterInfo[] GetParameters() =>
		[.. inner.GetParameters().Select(parameter => (ParameterInfo)new FreshParameter(parameter, this))];
	public override ICustomAttributeProvider ReturnTypeCustomAttributes => inner.ReturnTypeCustomAttributes;
	public override ParameterInfo ReturnParameter => inner.ReturnParameter;
	public override Type ReturnType => inner.ReturnType;
	public override MethodAttributes Attributes => inner.Attributes;
	public override RuntimeMethodHandle MethodHandle => inner.MethodHandle;
	public override Type DeclaringType => inner.DeclaringType;
	public override Type ReflectedType => inner.ReflectedType;
	public override string Name => inner.Name;
	public override Module Module => inner.Module;
	public override MethodInfo GetBaseDefinition() => inner.GetBaseDefinition();
	public override MethodImplAttributes GetMethodImplementationFlags() => inner.GetMethodImplementationFlags();
	public override object Invoke(object obj, BindingFlags invokeAttr, Binder binder, object[] parameters,
		CultureInfo culture) => inner.Invoke(obj, invokeAttr, binder, parameters, culture);
	public override Delegate CreateDelegate(Type delegateType) => inner.CreateDelegate(delegateType);
	public override Delegate CreateDelegate(Type delegateType, object target) => inner.CreateDelegate(delegateType, target);
	public override object[] GetCustomAttributes(bool inherit) => inner.GetCustomAttributes(inherit);
	public override object[] GetCustomAttributes(Type attributeType, bool inherit) =>
		inner.GetCustomAttributes(attributeType, inherit);
	public override IList<CustomAttributeData> GetCustomAttributesData() => inner.GetCustomAttributesData();
	public override bool IsDefined(Type attributeType, bool inherit) => inner.IsDefined(attributeType, inherit);
}

internal sealed class FreshParameter : ParameterInfo {
	private readonly ParameterInfo _inner;

	public FreshParameter(ParameterInfo inner, MemberInfo member) {
		_inner = inner;
		NameImpl = inner.Name;
		ClassImpl = inner.ParameterType;
		PositionImpl = inner.Position;
		AttrsImpl = inner.Attributes;
		MemberImpl = member;
	}

	public override bool HasDefaultValue => _inner.HasDefaultValue;
	public override object DefaultValue => _inner.DefaultValue;
	public override object RawDefaultValue => _inner.RawDefaultValue;
	public override object[] GetCustomAttributes(bool inherit) => _inner.GetCustomAttributes(inherit);
	public override object[] GetCustomAttributes(Type attributeType, bool inherit) =>
		_inner.GetCustomAttributes(attributeType, inherit);
	public override IList<CustomAttributeData> GetCustomAttributesData() => _inner.GetCustomAttributesData();
	public override bool IsDefined(Type attributeType, bool inherit) => _inner.IsDefined(attributeType, inherit);
}
