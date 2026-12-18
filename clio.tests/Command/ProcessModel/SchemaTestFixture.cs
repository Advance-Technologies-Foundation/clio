using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DataBindingValueConverter = Clio.Command.DataBindingValueConverter;
using Clio.Command.ProcessModel;
using Clio.Common;
using ErrorOr;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.ProcessModel;

[TestFixture]
[Property("Module", "ProcessModel")]
[Category("Unit")]
[Category("ProcessSchemaParser")]

public class SchemaTestFixture{
	private readonly ILogger _logger = Substitute.For<ILogger>();
	private readonly List<string> _warnings = [];
	
	[SetUp]
	public void Setup() {
		_logger.When(f=> f.WriteWarning(Arg.Any<string>()))
			.Do(info => {
				
				info.ArgAt<string>(0).Should().NotBeNullOrWhiteSpace();
				string capturedWarningMessage  = info[0]?.ToString() ?? string.Empty;
				_warnings.Add(!string.IsNullOrWhiteSpace(capturedWarningMessage)
					? capturedWarningMessage
					: "Added empty message");
			});
	}
	
	private static Func<string, string> GetExampleFilePath => filename => Path.Join("Examples", "ProcessSchema", filename);

	[TestCase(30, "5ca35f10-a101-4c67-a96a-383da6afacfc")]
	[TestCase(43, "79bccffa-8c8b-4863-b376-a69d2244182b")]
	[Description("Distinguishes runtime LongText and RichText identities while preserving text content.")]
	public void FromRuntimeValueType_ShouldMapText_WhenRuntimeReportsSupportedCode(int runtimeType, string expectedUId) {
		// Arrange
		const string html = "<p>Call &amp; follow up</p>";
		DataBindingValueConverter converter = new(Substitute.For<IFileSystem>());
		// Act
		Guid type = DataValueTypeMap.FromRuntimeValueType(runtimeType);
		object value = converter.ConvertValue(System.Text.Json.Nodes.JsonValue.Create(html), type, "Body", allowEmptyString: false);
		// Assert
		type.Should().Be(Guid.Parse(expectedUId), because: "LongText and RichText have distinct native descriptor identities");
		value.Should().Be(html, because: "step instructions and email HTML must survive binding generation verbatim");
	}

	[Test]
	[Description("Maps Creatio runtime dataValueType 18 to the native Color data type and keeps its native CLR type, so process signatures and codegen stay System.Drawing.Color.")]
	public void FromRuntimeValueType_Should_Map_Color_To_NativeColorDataType() {
		// Arrange
		const int colorRuntimeDataValueType = 18;

		// Act
		Guid dataValueTypeUId = DataValueTypeMap.FromRuntimeValueType(colorRuntimeDataValueType);

		// Assert
		dataValueTypeUId.Should().Be(Guid.Parse("dafb71f9-ee9f-4e0b-a4d7-37aa15987155"),
			because: "Creatio Color columns use the native Color data-value-type UId");
		DataValueTypeMap.Resolve(dataValueTypeUId).Should().Be(typeof(System.Drawing.Color),
			because: "the trunk defines ColorDataValueType.ValueType as System.Drawing.Color; mapping the "
				+ "UId to string here would emit Color process parameters as System.String, because this "
				+ "same map drives process-model and signature generation");
		DataValueTypeMap.IsColor(dataValueTypeUId).Should().BeTrue(
			because: "the hex-string wire format is asked for separately, by the data-binding path only");
	}

	[Test]
	[Description("A Color column is not string-like, so it cannot be admitted into a localization row - the trunk marks Color non-localizable.")]
	public void IsStringLike_Should_Reject_Color_So_It_Stays_Out_Of_Localization_Rows() {
		// Arrange
		Guid colorUId = DataValueTypeMap.FromRuntimeValueType(18);
		Guid shortTextUId = DataValueTypeMap.FromRuntimeValueType(1);
		DataBindingValueConverter converter = new(Substitute.For<IFileSystem>());

		// Assert
		converter.IsStringLike(colorUId).Should().BeFalse(
			because: "ColorDataValueType.IsLocalizableText is false in the trunk, and a Color column in a "
				+ "localization row would ship a per-culture hex value that the platform never reads");
		converter.IsStringLike(shortTextUId).Should().BeTrue(
			because: "a real text column must still be localizable, so the guard is not simply off");
	}

	[TestCase("ProcessSchemaResponse0.json")]
	[TestCase("ProcessSchemaResponse1.json")]
	public async Task Should_Parse_ProcessSchemaResponse(string fileName) {

		// Arrange
		string exampleFilePath = GetExampleFilePath(fileName);
		string jsonPayload = await File.ReadAllTextAsync(exampleFilePath);

		// Act
		ErrorOr<ProcessSchemaResponse> actualOrError = ProcessSchemaResponse.FromJson(jsonPayload, _logger);

		// Assert
		_warnings.Should().BeEmpty("do not expect any warnings during parsing in happy path");
		actualOrError.IsError.Should().BeFalse();
		ProcessSchemaResponse actual = actualOrError.Value;
		const string becauseMessage = "the response should find correct value for {0} from provided sample file {1}";
		actual.Success.Should().BeTrue(becauseMessage, nameof(actual.Success), exampleFilePath);
		actual.MaxEntitySchemaNameLength.Should().Be(0, becauseMessage, nameof(actual.MaxEntitySchemaNameLength), exampleFilePath);
		actual.Schema.Should().NotBeNull(becauseMessage, nameof(actual.Schema), exampleFilePath);
	}
	
	
	[TestCase("ProcessSchemaResponse1.json")]
	public async Task Should_Parse_Schema(string fileName) {

		// Arrange
		string exampleFilePath = GetExampleFilePath(fileName);
		string jsonPayload = await File.ReadAllTextAsync(exampleFilePath);

		// Act
		ErrorOr<ProcessSchemaResponse> actualOrError = ProcessSchemaResponse.FromJson(jsonPayload, _logger);

		// Assert
		actualOrError.IsError.Should().BeFalse();
		ProcessSchemaResponse actual = actualOrError.Value;
		const string becauseMessage = "the response should find correct value for {0} from provided sample file {1}";
		
		actual.Schema.Should().NotBeNull(becauseMessage, nameof(actual.Schema), exampleFilePath);
		Clio.Command.ProcessModel.Schema schema = actual.Schema;

		schema.ParentSchemaUId.Should().Be(Guid.Parse("bb4d6607-026b-4b27-b640-8f5c77c1e89d"), becauseMessage, nameof(schema.ParentSchemaUId), exampleFilePath);
		schema.UId.Should().Be(Guid.Parse("f6ce72a1-6262-4c0e-aaf4-481be87f78bf"), becauseMessage, nameof(schema.UId), exampleFilePath);
		schema.RealUId.Should().Be(Guid.Parse("f6ce72a1-6262-4c0e-aaf4-481be87f78bf"), becauseMessage, nameof(schema.RealUId), exampleFilePath);
		schema.PackageUId.Should().Be(Guid.Parse("eddbda06-7f08-4f7a-ae0c-2ebe26cc6a1b"), becauseMessage, nameof(schema.RealUId), exampleFilePath);
		schema.Name.Should().Be("labProcess_WorkatoContactUpdated", becauseMessage, nameof(schema.ParentSchemaUId), exampleFilePath);
		schema.ExtendParent.Should().BeFalse(becauseMessage, nameof(schema.ParentSchemaUId), exampleFilePath);
		schema.Description.Should().HaveCount(0, becauseMessage, nameof(schema.Description), exampleFilePath);
		schema.LazyProperties.Should().HaveCount(0, becauseMessage, nameof(schema.LazyProperties), exampleFilePath);
		schema.LoadedLazyProperties.Should().HaveCount(0, becauseMessage, nameof(schema.LoadedLazyProperties), exampleFilePath);
		schema.Caption.Should().HaveCount(28, becauseMessage, nameof(schema.Caption), exampleFilePath);
		
		schema.Caption.Should().ContainKey("en-US", becauseMessage, "the caption should contain key 'en-US'");
		schema.Caption.Should().ContainKey("ru-RU", becauseMessage, "the caption should contain key 'ru-RU'");
		schema.Caption.Should().ContainKey("id-ID", becauseMessage, "the caption should contain key 'id-ID'");
		schema.Caption.Should().ContainKey("zh-TW", becauseMessage, "the caption should contain key 'zh-TW'");
		schema.Caption.Should().ContainKey("lv-LV", becauseMessage, "the caption should contain key 'lv-LV'");
		schema.Caption.Should().ContainKey("tr-TR", becauseMessage, "the caption should contain key 'tr-TR'");
		schema.Caption.Should().ContainKey("cs-CZ", becauseMessage, "the caption should contain key 'cs-CZ'");
		schema.Caption.Should().ContainKey("de-DE", becauseMessage, "the caption should contain key 'de-DE'");
		schema.Caption.Should().ContainKey("es-ES", becauseMessage, "the caption should contain key 'es-ES'");
		schema.Caption.Should().ContainKey("fr-FR", becauseMessage, "the caption should contain key 'fr-FR'");
		schema.Caption.Should().ContainKey("it-IT", becauseMessage, "the caption should contain key 'it-IT'");
		schema.Caption.Should().ContainKey("nl-NL", becauseMessage, "the caption should contain key 'nl-NL'");
		schema.Caption.Should().ContainKey("pt-BR", becauseMessage, "the caption should contain key 'pt-BR'");
		schema.Caption.Should().ContainKey("uk-UA", becauseMessage, "the caption should contain key 'uk-UA'");
		schema.Caption.Should().ContainKey("he-IL", becauseMessage, "the caption should contain key 'he-IL'");
		schema.Caption.Should().ContainKey("ar-SA", becauseMessage, "the caption should contain key 'ar-SA'");
		schema.Caption.Should().ContainKey("ro-RO", becauseMessage, "the caption should contain key 'ro-RO'");
		schema.Caption.Should().ContainKey("pl-PL", becauseMessage, "the caption should contain key 'pl-PL'");
		schema.Caption.Should().ContainKey("sv-SE", becauseMessage, "the caption should contain key 'sv-SE'");
		schema.Caption.Should().ContainKey("ko-KR", becauseMessage, "the caption should contain key 'ko-KR'");
		schema.Caption.Should().ContainKey("sq-AL", becauseMessage, "the caption should contain key 'sq-AL'");
		schema.Caption.Should().ContainKey("pt-PT", becauseMessage, "the caption should contain key 'pt-PT'");
		schema.Caption.Should().ContainKey("vi-VN", becauseMessage, "the caption should contain key 'vi-VN'");
		schema.Caption.Should().ContainKey("th-TH", becauseMessage, "the caption should contain key 'th-TH'");
		schema.Caption.Should().ContainKey("ja-JP", becauseMessage, "the caption should contain key 'ja-JP'");
		schema.Caption.Should().ContainKey("hu-HU", becauseMessage, "the caption should contain key 'hu-HU'");
		schema.Caption.Should().ContainKey("hr-HR", becauseMessage, "the caption should contain key 'hr-HR'");
		schema.Caption.Should().ContainKey("bg-BG", becauseMessage, "the caption should contain key 'bg-BG'");

		const string captionBecauseMessage = "Caption should have correct value {0} for culture:{1}";
		const string captionValue = "Workato - On Contact Updated";
		List<string> cultures = ["en-US", "ru-RU", "id-ID", "zh-TW", "lv-LV", "tr-TR", "cs-CZ", "de-DE", "es-ES", "fr-FR",
			"it-IT", "nl-NL", "pt-BR", "uk-UA", "he-IL", "ar-SA", "ro-RO", "pl-PL", "sv-SE", "ko-KR", "sq-AL", "pt-PT",
			"vi-VN", "th-TH", "ja-JP", "hu-HU", "hr-HR", "bg-BG"];
		cultures.ForEach(culture => {
			schema.Caption?[culture].Should().Be(captionValue, captionBecauseMessage, captionValue, culture);
		});
	}
	
	
	[TestCase("ProcessSchemaResponse1.json")]
	public async Task Should_Parse_SchemaResources(string fileName) {

		// Arrange
		string exampleFilePath = GetExampleFilePath(fileName);
		string jsonPayload = await File.ReadAllTextAsync(exampleFilePath);

		// Act
		ErrorOr<ProcessSchemaResponse> actualOrError = ProcessSchemaResponse.FromJson(jsonPayload, _logger);

		// Assert
		actualOrError.IsError.Should().BeFalse();
		ProcessSchemaResponse actual = actualOrError.Value;
		const string becauseMessage = "the response should find correct value for {0} from provided sample file {1}";
		
		actual.Schema.Should().NotBeNull(becauseMessage, nameof(actual.Schema), exampleFilePath);
		Clio.Command.ProcessModel.Schema schema = actual.Schema;

		schema.Resources.Caption.Should().NotBeNullOrEmpty();
		schema.Resources.Caption.Should().HaveCount(28, becauseMessage, nameof(schema.Resources.Caption), exampleFilePath);
		
		schema.Resources.Caption.Should().ContainKey("en-US", becauseMessage, "the caption should contain key 'en-US'");
		schema.Resources.Caption.Should().ContainKey("ru-RU", becauseMessage, "the caption should contain key 'ru-RU'");
		schema.Resources.Caption.Should().ContainKey("id-ID", becauseMessage, "the caption should contain key 'id-ID'");
		schema.Resources.Caption.Should().ContainKey("zh-TW", becauseMessage, "the caption should contain key 'zh-TW'");
		schema.Resources.Caption.Should().ContainKey("lv-LV", becauseMessage, "the caption should contain key 'lv-LV'");
		schema.Resources.Caption.Should().ContainKey("tr-TR", becauseMessage, "the caption should contain key 'tr-TR'");
		schema.Resources.Caption.Should().ContainKey("cs-CZ", becauseMessage, "the caption should contain key 'cs-CZ'");
		schema.Resources.Caption.Should().ContainKey("de-DE", becauseMessage, "the caption should contain key 'de-DE'");
		schema.Resources.Caption.Should().ContainKey("es-ES", becauseMessage, "the caption should contain key 'es-ES'");
		schema.Resources.Caption.Should().ContainKey("fr-FR", becauseMessage, "the caption should contain key 'fr-FR'");
		schema.Resources.Caption.Should().ContainKey("it-IT", becauseMessage, "the caption should contain key 'it-IT'");
		schema.Resources.Caption.Should().ContainKey("nl-NL", becauseMessage, "the caption should contain key 'nl-NL'");
		schema.Resources.Caption.Should().ContainKey("pt-BR", becauseMessage, "the caption should contain key 'pt-BR'");
		schema.Resources.Caption.Should().ContainKey("uk-UA", becauseMessage, "the caption should contain key 'uk-UA'");
		schema.Resources.Caption.Should().ContainKey("he-IL", becauseMessage, "the caption should contain key 'he-IL'");
		schema.Resources.Caption.Should().ContainKey("ar-SA", becauseMessage, "the caption should contain key 'ar-SA'");
		schema.Resources.Caption.Should().ContainKey("ro-RO", becauseMessage, "the caption should contain key 'ro-RO'");
		schema.Resources.Caption.Should().ContainKey("pl-PL", becauseMessage, "the caption should contain key 'pl-PL'");
		schema.Resources.Caption.Should().ContainKey("sv-SE", becauseMessage, "the caption should contain key 'sv-SE'");
		schema.Resources.Caption.Should().ContainKey("ko-KR", becauseMessage, "the caption should contain key 'ko-KR'");
		schema.Resources.Caption.Should().ContainKey("sq-AL", becauseMessage, "the caption should contain key 'sq-AL'");
		schema.Resources.Caption.Should().ContainKey("pt-PT", becauseMessage, "the caption should contain key 'pt-PT'");
		schema.Resources.Caption.Should().ContainKey("vi-VN", becauseMessage, "the caption should contain key 'vi-VN'");
		schema.Resources.Caption.Should().ContainKey("th-TH", becauseMessage, "the caption should contain key 'th-TH'");
		schema.Resources.Caption.Should().ContainKey("ja-JP", becauseMessage, "the caption should contain key 'ja-JP'");
		schema.Resources.Caption.Should().ContainKey("hu-HU", becauseMessage, "the caption should contain key 'hu-HU'");
		schema.Resources.Caption.Should().ContainKey("hr-HR", becauseMessage, "the caption should contain key 'hr-HR'");
		schema.Resources.Caption.Should().ContainKey("bg-BG", becauseMessage, "the caption should contain key 'bg-BG'");

		const string captionBecauseMessage = "Caption should have correct value {0} for culture:{1}";
		const string captionValue = "Workato - On Contact Updated";
		List<string> cultures = ["en-US", "ru-RU", "id-ID", "zh-TW", "lv-LV", "tr-TR", "cs-CZ", "de-DE", "es-ES", "fr-FR",
			"it-IT", "nl-NL", "pt-BR", "uk-UA", "he-IL", "ar-SA", "ro-RO", "pl-PL", "sv-SE", "ko-KR", "sq-AL", "pt-PT",
			"vi-VN", "th-TH", "ja-JP", "hu-HU", "hr-HR", "bg-BG"];
		cultures.ForEach(culture => {
			schema.Resources.Caption?[culture].Should().Be(captionValue, captionBecauseMessage, captionValue, culture);
		});
	}

	[TestCase("ProcessSchemaResponse2.json")]
	public async Task Should_Parse_SchemaMetadata(string fileName) {

		// Arrange
		string exampleFilePath = GetExampleFilePath(fileName);
		string jsonPayload = await File.ReadAllTextAsync(exampleFilePath);

		// Act
		ErrorOr<ProcessSchemaResponse> actualOrError = ProcessSchemaResponse.FromJson(jsonPayload, _logger);
		
		//Assert
		_warnings.Should().BeEmpty("do not expect any warnings during parsing in happy path");
		actualOrError.IsError.Should().BeFalse();
		ProcessSchemaResponse actual = actualOrError.Value;
		const string becauseMessage = "the response should find correct value for {0} from provided sample file {1}";
		
		actual.Schema.Metadata.Should().NotBeNull();
		actual.Schema.MetaDataSchema.Should().NotBeNull();
		MetaDataSchema metadata = actual.Schema.MetaDataSchema;
		metadata.CreatedInVersion.Should().Be(Version.Parse("8.3.0.3074"), becauseMessage, nameof(metadata.CreatedInVersion), exampleFilePath);
		metadata.ManagerName.Should().Be("ProcessSchemaManager", becauseMessage, nameof(metadata.ManagerName), exampleFilePath);
		metadata.PackageUId.Should().Be(Guid.Parse("eddbda06-7f08-4f7a-ae0c-2ebe26cc6a1b"), becauseMessage, nameof(metadata.ManagerName), exampleFilePath);
		
		metadata.Parameters.Should().HaveCount(9, becauseMessage, nameof(actual.Schema.MetaDataSchema.Parameters), exampleFilePath);
		const string dirMessage = "Parameter:{0}, is expected to have direction:{1}"; 
		metadata.Parameters?.ForEach(p=> {
			p.Direction.Should().Be(ProcessParameterDirection.Input, dirMessage, p.Name, ProcessParameterDirection.Input);
		});

		const string dataValueTypeResolvedBecauseMessage = "Parameter:{0} should be of type {1}, in SampleFile:{2}";
		
		string pName = "Contact";
		metadata.Parameters!
			.FirstOrDefault(p => p.Name == pName)?
			.DataValueTypeResolved
			.Should()
			.Be<Guid>(dataValueTypeResolvedBecauseMessage, pName, nameof(Guid), exampleFilePath);
		
		
		pName = "AbsenceId";
		metadata.Parameters!
			.FirstOrDefault(p => p.Name == pName)?
			.DataValueTypeResolved
			.Should()
			.Be<int>(dataValueTypeResolvedBecauseMessage, pName, nameof(Int32), exampleFilePath);
		
		
		pName = "Request";
		metadata.Parameters!
			.FirstOrDefault(p => p.Name == pName)?
			.DataValueTypeResolved
			.Should()
			.Be<Guid>(dataValueTypeResolvedBecauseMessage, pName, nameof(Guid), exampleFilePath);
		
		pName = "DateFrom";
		metadata.Parameters!
			.FirstOrDefault(p => p.Name == pName)?
			.DataValueTypeResolved
			.Should()
			.Be<DateTime>(dataValueTypeResolvedBecauseMessage, pName, nameof(DateTime), exampleFilePath);
		
		pName = "DateTill";
		metadata.Parameters!
			.FirstOrDefault(p => p.Name == pName)?
			.DataValueTypeResolved
			.Should()
			.Be<DateTime>(dataValueTypeResolvedBecauseMessage, pName, nameof(DateTime), exampleFilePath);
		
		
		pName = "Hours";
		metadata.Parameters!
			.FirstOrDefault(p => p.Name == pName)?
			.DataValueTypeResolved
			.Should()
			.Be<int>(dataValueTypeResolvedBecauseMessage, pName, nameof(Int32), exampleFilePath);
		
		
		pName = "LeaveReason";
		metadata.Parameters!
			.FirstOrDefault(p => p.Name == pName)?
			.DataValueTypeResolved
			.Should()
			.Be<string>(dataValueTypeResolvedBecauseMessage, pName, nameof(String), exampleFilePath);
		
		pName = "OccasionalLeaveReason";
		metadata.Parameters!
			.FirstOrDefault(p => p.Name == pName)?
			.DataValueTypeResolved
			.Should()
			.Be<string>(dataValueTypeResolvedBecauseMessage, pName, nameof(String), exampleFilePath);
		
		pName = "WorkDays";
		metadata.Parameters!
			.FirstOrDefault(p => p.Name == pName)?
			.DataValueTypeResolved
			.Should()
			.Be<float>(dataValueTypeResolvedBecauseMessage, pName, "Float", exampleFilePath);
	}

	[Test]
	[Description("Returns null when TimeZoneOffset is missing, instead of resolving against a fallback zone (sonar csharpsquid:S2583 simplification must not change this behavior).")]
	public void FlowElement_TimeZoneInfo_Should_Be_Null_When_TimeZoneOffset_Is_Missing() {
		// Arrange
		FlowElement flowElement = new() { TimeZoneOffset = null };

		// Act
		TimeZoneInfo? result = flowElement.TimeZoneInfo;

		// Assert
		result.Should().BeNull(
			because: "a missing TimeZoneOffset must resolve to no timezone rather than a hardcoded fallback");
	}

	[Test]
	[Description("Resolves the exact TimeZoneOffset value when present, confirming the removed '?? \"UTC\"' fallback was genuinely dead code (sonar csharpsquid:S2583).")]
	public void FlowElement_TimeZoneInfo_Should_Resolve_The_Exact_Offset_When_Present() {
		// Arrange
		FlowElement flowElement = new() { TimeZoneOffset = "UTC" };

		// Act
		TimeZoneInfo? result = flowElement.TimeZoneInfo;

		// Assert
		result.Should().NotBeNull(because: "a present TimeZoneOffset must resolve to a real TimeZoneInfo");
		result!.Id.Should().Be("UTC", because: "the exact configured offset must be resolved, not a fallback");
	}

	[TestCase(0, "23018567-a13c-4320-8687-fd6f9e3699bd", TestName = "0 Guid")]
	[TestCase(1, "8b3f29bb-ea14-4ce5-a5c5-293a929b6ba2", TestName = "1 Text")]
	[TestCase(4, "6b6b74e2-820d-490e-a017-2b73d4ccf2b0", TestName = "4 Integer")]
	[TestCase(5, "57ee4c31-5ec4-45fa-b95d-3a2868aa89a8", TestName = "5 Float")]
	[TestCase(6, "969093e2-2b4e-463b-883a-3d3b8c61f0cd", TestName = "6 Money")]
	[TestCase(7, "d21e9ef4-c064-4012-b286-fa1a8171da44", TestName = "7 DateTime")]
	[TestCase(8, "603d4960-a1a2-45e9-b232-206a54421b01", TestName = "8 Date")]
	[TestCase(9, "04cc757b-8f06-482c-8a1a-0c0e171d2410", TestName = "9 Time")]
	[TestCase(10, "b295071f-7ea9-4e62-8d1a-919bf3732ff2", TestName = "10 Lookup")]
	[TestCase(12, "90b65bf8-0ffc-4141-8779-2420877af907", TestName = "12 Boolean")]
	[TestCase(13, "b7342b7a-5dde-40de-aa7c-24d2a57b3202", TestName = "13 Binary (map default for Blob)")]
	[TestCase(14, "fa6e6e49-b996-475e-a77e-73904e4c5a88", TestName = "14 ImageContent")]
	[TestCase(16, "b039feb0-ee7c-4884-8aa6-d6d45d84316f", TestName = "16 ImageReference")]
	[TestCase(18, "dafb71f9-ee9f-4e0b-a4d7-37aa15987155", TestName = "18 Color")]
	[TestCase(27, "325a73b8-0f47-44a0-8412-7606f78003ac", TestName = "27 ShortText")]
	[TestCase(28, "ddb3a1ee-07e8-4d62-b7a9-d0e618b00fbd", TestName = "28 MediumText")]
	[TestCase(29, "c0f04627-4620-4bc0-84e5-9419dc8516b1", TestName = "29 MaxSizeText")]
	[TestCase(30, "5ca35f10-a101-4c67-a96a-383da6afacfc", TestName = "30 LongText")]
	[TestCase(31, "07ba84ce-0bf7-44b4-9f2c-7b15032eb98c", TestName = "31 Float1")]
	[TestCase(32, "5cc8060d-6d10-4773-89fc-8c12d6f659a6", TestName = "32 Float2")]
	[TestCase(33, "3f62414e-6c25-4182-bcef-a73c9e396f31", TestName = "33 Float3")]
	[TestCase(34, "ff22e049-4d16-46ee-a529-92d8808932dc", TestName = "34 Float4")]
	[TestCase(40, "a4aaf398-3531-4a0d-9d75-a587f5b5b59e", TestName = "40 Float8")]
	[TestCase(42, "26cba63c-daf1-4f36-b2ea-73c0d675d90c", TestName = "42 PhoneText")]
	[TestCase(43, "79bccffa-8c8b-4863-b376-a69d2244182b", TestName = "43 RichText")]
	[TestCase(44, "26cba64c-daf1-4f36-b2ea-73c0d695d90c", TestName = "44 WebText")]
	[TestCase(45, "66cba64c-daf1-4f36-b8ea-73c0d695d90c", TestName = "45 EmailText")]
	[TestCase(47, "60532cfd-8645-4a54-be81-bef507aa2339", TestName = "47 Float0")]
	[TestCase(48, "6cc9cbe3-a486-4ed3-bea6-5c96f36d77ff", TestName = "48 Money0")]
	[TestCase(49, "8842ed44-069a-4fae-b1a2-ee17384689eb", TestName = "49 Money1")]
	[TestCase(50, "85ff33ce-d57d-4197-9e9b-c2dcb1cfc35e", TestName = "50 Money3")]
	[Description("Maps every supported runtime dataValueType code to the data-value-type identifier the platform's DataValueType enum gives it.")]
	public void FromRuntimeValueType_Should_Follow_The_Platform_Enum_For_Every_Supported_Code(int runtimeType,
		string expectedUId) {
		// Act
		Guid dataValueTypeUId = DataValueTypeMap.FromRuntimeValueType(runtimeType);

		// Assert
		dataValueTypeUId.Should().Be(Guid.Parse(expectedUId),
			because: $"runtime code {runtimeType} is that type in Terrasoft.Core.Entities.Filters.DataValueType");
	}

	[TestCase(23, "HashText", "a hash is never shipped")]
	[TestCase(24, "SecureText", "a secret value is never shipped")]
	[TestCase(39, "CompositeObjectList", "not a stored column value")]
	[Description("Refuses HashText, SecureText and CompositeObjectList with a reason that names the type.")]
	public void FromRuntimeValueType_Should_Refuse_A_Named_Type_With_Its_Reason(int runtimeType, string typeName,
		string reason) {
		// Act
		Action act = () => DataValueTypeMap.FromRuntimeValueType(runtimeType);

		// Assert
		act.Should().Throw<InvalidOperationException>(
				because: "a binding never carries this type")
			.Which.Message.Should().Contain(typeName, because: "the caller must see which type was refused")
			.And.Contain(reason, because: "the caller must see why it was refused");
	}

	[TestCase(2)]
	[TestCase(3)]
	[TestCase(11)]
	[TestCase(15)]
	[TestCase(17)]
	[TestCase(19)]
	[TestCase(20)]
	[TestCase(21)]
	[TestCase(22)]
	[TestCase(25)]
	[TestCase(26)]
	[TestCase(35)]
	[TestCase(36)]
	[TestCase(37)]
	[TestCase(38)]
	[TestCase(41)]
	[TestCase(46)]
	[TestCase(51)]
	[TestCase(-1)]
	[Description("Refuses every runtime dataValueType code the platform enum does not define as a bindable column type.")]
	public void FromRuntimeValueType_Should_Refuse_Every_Unsupported_Code(int runtimeType) {
		// Act
		Action act = () => DataValueTypeMap.FromRuntimeValueType(runtimeType);

		// Assert
		act.Should().Throw<InvalidOperationException>(
				because: "an unsupported code must not be guessed into a wrong type")
			.Which.Message.Should().Contain($"'{runtimeType}'", because: "the caller must see which code was refused");
	}

	[TestCase("60532cfd-8645-4a54-be81-bef507aa2339", TestName = "Float0")]
	[TestCase("6cc9cbe3-a486-4ed3-bea6-5c96f36d77ff", TestName = "Money0")]
	[TestCase("8842ed44-069a-4fae-b1a2-ee17384689eb", TestName = "Money1")]
	[TestCase("85ff33ce-d57d-4197-9e9b-c2dcb1cfc35e", TestName = "Money3")]
	[Description("Resolves Float0, Money0, Money1 and Money3 to plain decimal, and the binding converter converts their values.")]
	public void Resolve_Should_Map_The_Precision_Variants_To_Decimal(string dataValueTypeUId) {
		// Arrange
		Guid typeUId = Guid.Parse(dataValueTypeUId);
		DataBindingValueConverter converter = new(Substitute.For<IFileSystem>());

		// Act
		Type clrType = DataValueTypeMap.Resolve(typeUId);
		object? value = converter.ConvertValue(System.Text.Json.Nodes.JsonValue.Create(12.5m), typeUId, "Amount",
			allowEmptyString: false);

		// Assert
		clrType.Should().Be(typeof(decimal),
			because: "the converter matches typeof(decimal) exactly, so a precision variant resolved to object was "
				+ "written as text");
		value.Should().Be(12.5m, because: "the value of a precision variant is converted as a number");
	}

	[TestCase("b7342b7a-5dde-40de-aa7c-24d2a57b3202", TestName = "Binary")]
	[TestCase("ba40cfc5-f554-4c26-8f57-1bb29cf43c4e", TestName = "File")]
	[Description("Keeps Binary and File out of process typing and localization: Resolve stays object and IsStringLike is false, while IsBinary marks them for the binding branch.")]
	public void Binary_Types_Should_Keep_Resolve_Unchanged_And_Not_Be_String_Like(string dataValueTypeUId) {
		// Arrange
		Guid typeUId = Guid.Parse(dataValueTypeUId);
		DataBindingValueConverter converter = new(Substitute.For<IFileSystem>());

		// Act
		Type clrType = DataValueTypeMap.Resolve(typeUId);

		// Assert
		clrType.Should().Be(typeof(object),
			because: "process codegen, get-process-signature and run-process read the same map and must not change");
		converter.IsStringLike(typeUId).Should().BeFalse(
			because: "a binary value never joins a localization row");
		DataValueTypeMap.IsBinary(typeUId).Should().BeTrue(
			because: "the binding path gives binary values their own base64 branch");
	}

	[TestCase("b7342b7a-5dde-40de-aa7c-24d2a57b3202", TestName = "Binary")]
	[TestCase("ba40cfc5-f554-4c26-8f57-1bb29cf43c4e", TestName = "File")]
	[Description("Writes a base64 binary value given with no workspace as it is, and refuses a value that is not base64.")]
	public void ConvertValue_Should_Keep_Base64_For_A_Binary_Column_And_Refuse_Other_Text(string dataValueTypeUId) {
		// Arrange
		Guid typeUId = Guid.Parse(dataValueTypeUId);
		DataBindingValueConverter converter = new(Substitute.For<IFileSystem>());
		string base64 = Convert.ToBase64String([1, 2, 3, 4]);

		// Act
		object? value = converter.ConvertValue(System.Text.Json.Nodes.JsonValue.Create(base64), typeUId, "File",
			allowEmptyString: false);
		Action notBase64 = () => converter.ConvertValue(System.Text.Json.Nodes.JsonValue.Create("not base64!"), typeUId,
			"File", allowEmptyString: false);

		// Assert
		value.Should().Be(base64, because: "a binding stores a binary value as a base64 string");
		notBase64.Should().Throw<Exception>(because: "text that is not base64 cannot be a binary value")
			.Which.Message.Should().Contain("File", because: "the refused column is named");
	}
}
