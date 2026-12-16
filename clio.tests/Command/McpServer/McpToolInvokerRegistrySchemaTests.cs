using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using Clio.Command.McpServer.Tools;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Category("Unit")]
public sealed class McpToolInvokerRegistrySchemaTests {

	[Test]
	[Description("The arguments the MCP host supplies stay out of a tool's input schema even when reflection hands out new ParameterInfo objects, as it does when two threads read a method's parameters for the first time together.")]
	public void ToolOptions_ShouldKeepHostSuppliedParametersOutOfTheSchema_WhenParameterInfoIsNotReused() {
		// Arrange
		MethodInfo execute = typeof(ProgressReportingTool).GetMethod(nameof(ProgressReportingTool.Execute))!;
		MethodInfo freshParameters = new FreshParametersMethod(execute);
		McpServerToolCreateOptions options = McpToolInvokerRegistry.CreateToolOptions(
			Substitute.For<IServiceProvider>(), JsonSerializerOptions.Default);

		// Act
		McpServerTool tool = McpServerTool.Create(freshParameters, new ProgressReportingTool(), options);

		// Assert
		tool.ProtocolTool.InputSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name)
			.Should().Equal(["args"], because: "McpServer and RequestContext come from the host, never from the caller");
	}

	public sealed record ProgressArgs(string Name);

	public sealed class ProgressReportingTool {
		[McpServerTool(Name = "progress-reporting-probe")]
		public string Execute(ProgressArgs args,
			global::ModelContextProtocol.Server.McpServer server = null,
			RequestContext<CallToolRequestParams> requestContext = null,
			CancellationToken cancellationToken = default) => args.Name;
	}

	// Returns new ParameterInfo objects on every GetParameters call: what a method gives two threads that read its
	// parameters for the first time at once, since the runtime fills that cache without a lock.
	private sealed class FreshParametersMethod(MethodInfo inner) : MethodInfo {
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

	private sealed class FreshParameter : ParameterInfo {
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
}
