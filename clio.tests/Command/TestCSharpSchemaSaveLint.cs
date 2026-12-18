using Clio.Command;
using Clio.Common;
using NSubstitute;

namespace Clio.Tests.Command;

/// <summary>A real <see cref="CSharpSchemaSaveLint"/> against a stubbed environment (ENG-108584).</summary>
internal static class TestCSharpSchemaSaveLint {

	/// <summary>A save lint whose environment at <paramref name="uri"/> answers <c>SchemaNamePrefix</c> with
	/// <paramref name="prefix"/>.</summary>
	public static CSharpSchemaSaveLint WithPrefix(string uri, string prefix = "Usr") {
		ISysSettingsManager sysSettings = Substitute.For<ISysSettingsManager>();
		sysSettings.GetSysSettingValueByCode(SysSettingCodes.SchemaNamePrefix).Returns(prefix);
		return new CSharpSchemaSaveLint(new EnvironmentSettings {Uri = uri}, _ => sysSettings);
	}
}
