using System;
using System.Linq;
using Clio.Common;
using Clio.Common.EntitySchema;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Common;

[TestFixture]
public sealed class RuntimeEntitySchemaReaderTests {
	[TestCase("\"administratedByOperations\": true,", true, null, null)]
	[TestCase("\"administratedByColumns\": true,", null, true, null)]
	[TestCase("\"administratedByRecords\": true,", null, null, true)]
	[TestCase("\"administratedByOperations\": false, \"administratedByColumns\": false, \"administratedByRecords\": false,",
		false, false, false)]
	[Category("Unit")]
	[Description("Reads each permission switch from its own field, and reports a switch the answer lacks as unknown, not as off.")]
	public void GetByName_ShouldTellAMissingSwitchFromOneThatIsOff(string switches, bool? operations, bool? columns,
		bool? records) {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		applicationClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(),
				Arg.Any<int>())
			.Returns("{ \"success\": true, \"schema\": { " + switches
				+ " \"uId\": \"11111111-1111-1111-1111-111111111111\", \"name\": \"Contact\" } }");
		RuntimeEntitySchemaReader reader = new(applicationClient, Substitute.For<IServiceUrlBuilder>());

		// Act
		RuntimeEntitySchemaResult result = reader.GetByName("Contact");

		// Assert
		(result.AdministratedByOperations, result.AdministratedByColumns, result.AdministratedByRecords).Should()
			.Be((operations, columns, records), because: "a missing switch read as off could be saved as off");
	}

	[TestCase(false)]
	[TestCase(true)]
	[Category("Unit")]
	[Description("Reads a runtime schema by name, preserves the full column set, and resolves the primary display column name from the explicit schema field when it is provided.")]
	public void GetByName_Should_Parse_Rich_Runtime_Schema_Response(bool bounded) {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.RuntimeEntitySchemaRequest)
			.Returns("https://sandbox/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest");
		applicationClient.ExecutePostRequest(
				"https://sandbox/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest",
				Arg.Any<string>(),
				Arg.Any<int>(),
				Arg.Any<int>(),
				Arg.Any<int>())
			.Returns("""
				{
				  "success": true,
				  "schema": {
				    "uId": "11111111-1111-1111-1111-111111111111",
				    "name": "Contact",
				    "primaryColumnUId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
				    "primaryDisplayColumnName": "Name",
				    "primaryDisplayColumnUId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
				    "columns": {
				      "Items": {
				        "1": {
				          "uId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
				          "name": "Name",
				          "caption": { "en-US": "Full name" },
				          "description": { "en-US": "Primary display name" },
					          "dataValueType": 1,
					          "isRequired": true,
					          "isInherited": false,
					          "isIndexed": true,
					          "isValueCloneable": true,
					          "isMultilineText": true,
					          "isAccentInsensitive": true,
					          "isValueMasked": true,
					          "isFormatValidated": true,
					          "useSeconds": true,
					          "usageType": 2,
					          "defValue": {
					            "valueSourceType": 1,
					            "value": "Default name",
					            "valueSource": null,
					            "sequencePrefix": null,
					            "sequenceNumberOfChars": 0
					          }
				        },
				        "2": {
				          "uId": "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb",
				          "name": "CreatedOn",
				          "caption": { "en-US": "Created on" },
				          "description": {},
				          "dataValueType": 7,
				          "isRequired": false,
				          "isInherited": true
				        }
				      }
				    }
				  }
				}
				""");
		RuntimeEntitySchemaReader reader = new(applicationClient, serviceUrlBuilder);

		// Act
		RuntimeEntitySchemaResult result = bounded ? reader.GetByName("Contact", 10000) : reader.GetByName("Contact");

		// Assert
		applicationClient.ReceivedCalls().Single().GetArguments()[2].Should().Be(bounded ? 10000 : -1,
			because: "bounded discovery must pass its HTTP deadline while existing callers retain their defaults");
		result.Name.Should().Be("Contact", because: "the reader should preserve the runtime schema name");
		result.PrimaryColumnUId.Should().Be(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"),
			because: "the reader should expose the schema primary column UId");
		result.PrimaryDisplayColumnName.Should().Be("Name",
			because: "the reader should preserve the explicit primary display column name");
		result.Columns.Should().HaveCount(2, because: "the shared reader must preserve the full column set without filtering inherited columns");
		result.Columns.Single(column => column.Name == "CreatedOn").IsInherited.Should().BeTrue(
			because: "the reader should leave inherited-column filtering to its consumers");
		result.Columns.Single(column => column.Name == "Name").Caption.Should().Be("Full name",
			because: "the reader should resolve localized captions into a consumable string value");
		result.Columns.Single(column => column.Name == "Name").Description.Should().Be("Primary display name",
			because: "the reader should resolve localized descriptions into a consumable string value");
		RuntimeEntitySchemaColumnResult nameColumn = result.Columns.Single(column => column.Name == "Name");
		nameColumn.IsIndexed.Should().BeTrue(because: "the runtime indexed flag must remain available to column readers");
		nameColumn.IsValueCloneable.Should().BeTrue(because: "runtime column flags must not be truncated by the shared reader");
		nameColumn.IsMultilineText.Should().BeTrue(because: "runtime text metadata must be preserved");
		nameColumn.IsMasked.Should().BeTrue(because: "either runtime masking flag must project as masked");
		nameColumn.UsageType.Should().Be(2, because: "runtime usage type must remain available to rich column inspection");
		nameColumn.DefaultValue.Should().NotBeNull(because: "runtime default metadata must be retained");
		nameColumn.DefaultValue!.Value.GetString().Should().Be("Default name",
			because: "runtime scalar defaults must reach the shared result without string re-parsing");
	}

	[Test]
	[Category("Unit")]
	[Description("Resolves the primary display column name from the primaryDisplayColumnUId when the runtime schema omits the explicit name field.")]
	public void GetByName_Should_Fallback_To_PrimaryDisplayColumnUId() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.RuntimeEntitySchemaRequest)
			.Returns("https://sandbox/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest");
		applicationClient.ExecutePostRequest(
				"https://sandbox/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest",
				Arg.Any<string>(),
				Arg.Any<int>(),
				Arg.Any<int>(),
				Arg.Any<int>())
			.Returns("""
				{
				  "success": true,
				  "schema": {
				    "uId": "11111111-1111-1111-1111-111111111111",
				    "name": "Account",
				    "primaryColumnUId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
				    "primaryDisplayColumnUId": "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb",
				    "columns": {
				      "Items": {
				        "1": {
				          "uId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
				          "name": "Id",
				          "dataValueType": 0,
				          "isRequired": true,
				          "isInherited": false
				        },
				        "2": {
				          "uId": "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb",
				          "name": "Name",
				          "dataValueType": 1,
				          "isRequired": true,
				          "isInherited": false
				        }
				      }
				    }
				  }
				}
				""");
		RuntimeEntitySchemaReader reader = new(applicationClient, serviceUrlBuilder);

		// Act
		RuntimeEntitySchemaResult result = reader.GetByName("Account");

		// Assert
		result.PrimaryDisplayColumnName.Should().Be("Name",
			because: "the reader should recover the primary display column name from the referenced column when the explicit field is missing");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-90714: reports the color column from an explicit primaryColorColumnName.")]
	public void GetByName_Should_Read_PrimaryColorColumnName() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.RuntimeEntitySchemaRequest)
			.Returns("https://sandbox/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest");
		applicationClient.ExecutePostRequest(
				"https://sandbox/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest",
				Arg.Any<string>(),
				Arg.Any<int>(),
				Arg.Any<int>(),
				Arg.Any<int>())
			.Returns("""
				{
				  "success": true,
				  "schema": {
				    "uId": "11111111-1111-1111-1111-111111111111",
				    "name": "ContactType",
				    "primaryColumnUId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
				    "primaryColorColumnName": "Color",
				    "columns": {
				      "Items": {
				        "1": {
				          "uId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
				          "name": "Id",
				          "dataValueType": 0,
				          "isRequired": true,
				          "isInherited": false
				        },
				        "2": {
				          "uId": "cccccccc-cccc-cccc-cccc-cccccccccccc",
				          "name": "Color",
				          "dataValueType": 18,
				          "isRequired": false,
				          "isInherited": false
				        }
				      }
				    }
				  }
				}
				""");
		RuntimeEntitySchemaReader reader = new(applicationClient, serviceUrlBuilder);

		// Act
		RuntimeEntitySchemaResult result = reader.GetByName("ContactType");

		// Assert
		result.PrimaryColorColumnName.Should().Be("Color",
			because: "the explicit runtime color column name is reported as is");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-90714: resolves the color column name from primaryColorColumnUId when the explicit name is absent.")]
	public void GetByName_Should_Fallback_To_PrimaryColorColumnUId() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.RuntimeEntitySchemaRequest)
			.Returns("https://sandbox/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest");
		applicationClient.ExecutePostRequest(
				"https://sandbox/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest",
				Arg.Any<string>(),
				Arg.Any<int>(),
				Arg.Any<int>(),
				Arg.Any<int>())
			.Returns("""
				{
				  "success": true,
				  "schema": {
				    "uId": "11111111-1111-1111-1111-111111111111",
				    "name": "ContactType",
				    "primaryColumnUId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
				    "primaryColorColumnUId": "cccccccc-cccc-cccc-cccc-cccccccccccc",
				    "columns": {
				      "Items": {
				        "1": {
				          "uId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
				          "name": "Id",
				          "dataValueType": 0,
				          "isRequired": true,
				          "isInherited": false
				        },
				        "2": {
				          "uId": "cccccccc-cccc-cccc-cccc-cccccccccccc",
				          "name": "Color",
				          "dataValueType": 18,
				          "isRequired": false,
				          "isInherited": false
				        }
				      }
				    }
				  }
				}
				""");
		RuntimeEntitySchemaReader reader = new(applicationClient, serviceUrlBuilder);

		// Act
		RuntimeEntitySchemaResult result = reader.GetByName("ContactType");

		// Assert
		result.PrimaryColorColumnName.Should().Be("Color",
			because: "the referenced runtime column names the color column, mirroring the primary-display fallback");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-90714: a schema whose runtime payload names no color column reports null, never a guessed Color-typed column.")]
	public void GetByName_Should_Report_No_PrimaryColorColumn_When_Payload_Has_None() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.RuntimeEntitySchemaRequest)
			.Returns("https://sandbox/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest");
		applicationClient.ExecutePostRequest(
				"https://sandbox/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest",
				Arg.Any<string>(),
				Arg.Any<int>(),
				Arg.Any<int>(),
				Arg.Any<int>())
			.Returns("""
				{
				  "success": true,
				  "schema": {
				    "uId": "11111111-1111-1111-1111-111111111111",
				    "name": "ContactType",
				    "primaryColumnUId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
				    "columns": {
				      "Items": {
				        "1": {
				          "uId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
				          "name": "Id",
				          "dataValueType": 0,
				          "isRequired": true,
				          "isInherited": false
				        },
				        "2": {
				          "uId": "cccccccc-cccc-cccc-cccc-cccccccccccc",
				          "name": "Color",
				          "dataValueType": 18,
				          "isRequired": false,
				          "isInherited": false
				        }
				      }
				    }
				  }
				}
				""");
		RuntimeEntitySchemaReader reader = new(applicationClient, serviceUrlBuilder);

		// Act
		RuntimeEntitySchemaResult result = reader.GetByName("ContactType");

		// Assert
		result.PrimaryColorColumnName.Should().Be(null,
			because: "a Color-typed column alone does not make it the color column; only the schema reference does");
	}

	[Test]
	[Category("Unit")]
	[Description("ENG-90714: an all-zero primaryDisplayColumnUId or primaryColorColumnUId means no reference, even when a runtime column carries an empty UId.")]
	public void GetByName_Should_Treat_Empty_Column_UIds_As_No_Reference() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.RuntimeEntitySchemaRequest)
			.Returns("https://sandbox/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest");
		applicationClient.ExecutePostRequest(
				"https://sandbox/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest",
				Arg.Any<string>(),
				Arg.Any<int>(),
				Arg.Any<int>(),
				Arg.Any<int>())
			.Returns("""
				{
				  "success": true,
				  "schema": {
				    "uId": "11111111-1111-1111-1111-111111111111",
				    "name": "ContactType",
				    "primaryColumnUId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
				    "primaryDisplayColumnUId": "00000000-0000-0000-0000-000000000000",
				    "primaryColorColumnUId": "00000000-0000-0000-0000-000000000000",
				    "columns": {
				      "Items": {
				        "1": {
				          "uId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
				          "name": "Id",
				          "dataValueType": 0,
				          "isRequired": true,
				          "isInherited": false
				        },
				        "2": {
				          "uId": "00000000-0000-0000-0000-000000000000",
				          "name": "Color",
				          "dataValueType": 18,
				          "isRequired": false,
				          "isInherited": false
				        }
				      }
				    }
				  }
				}
				""");
		RuntimeEntitySchemaReader reader = new(applicationClient, serviceUrlBuilder);

		// Act
		RuntimeEntitySchemaResult result = reader.GetByName("ContactType");

		// Assert
		result.PrimaryDisplayColumnName.Should().BeNull(
			because: "an all-zero primaryDisplayColumnUId is no reference and must not match a column whose UId is empty");
		result.PrimaryColorColumnName.Should().BeNull(
			because: "an all-zero primaryColorColumnUId is no reference and must not match a column whose UId is empty");
	}

	[Test]
	[Category("Unit")]
	[Description("Treats empty localized objects as missing values instead of throwing, because Creatio often returns {} for caption or description.")]
	public void GetByName_Should_Tolerate_Empty_Localized_Objects() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.RuntimeEntitySchemaRequest)
			.Returns("https://sandbox/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest");
		applicationClient.ExecutePostRequest(
				"https://sandbox/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest",
				Arg.Any<string>(),
				Arg.Any<int>(),
				Arg.Any<int>(),
				Arg.Any<int>())
			.Returns("""
				{
				  "success": true,
				  "schema": {
				    "uId": "11111111-1111-1111-1111-111111111111",
				    "name": "Contact",
				    "primaryColumnUId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
				    "columns": {
				      "Items": {
				        "1": {
				          "uId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
				          "name": "Name",
				          "caption": {},
				          "description": {},
				          "dataValueType": 1,
				          "isRequired": true,
				          "isInherited": false
				        }
				      }
				    }
				  }
				}
				""");
		RuntimeEntitySchemaReader reader = new(applicationClient, serviceUrlBuilder);

		// Act
		RuntimeEntitySchemaResult result = reader.GetByName("Contact");

		// Assert
		result.Columns.Should().ContainSingle(because: "an empty localized object should not break runtime schema parsing");
		result.Columns[0].Caption.Should().BeNull(because: "empty localized caption objects should map to null");
		result.Columns[0].Description.Should().BeNull(because: "empty localized description objects should map to null");
	}

	[TestCase("uk-UA", "Контакт", "Ім'я")]
	[TestCase("UK-ua", "Контакт", "Ім'я")]
	[TestCase("de-DE", "Contact", "Nombre")]
	[TestCase("pl-PL", "Contact", "Nombre")]
	[TestCase(null, "Contact", "Nombre")]
	[Category("Unit")]
	[Description("Takes each title in the requested culture, then in en-US, then in any culture that has one.")]
	public void GetByName_ShouldPreferRequestedCulture_WhenCultureIsGiven(
		string cultureName, string expectedTitle, string expectedColumnTitle) {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.RuntimeEntitySchemaRequest)
			.Returns("https://sandbox/runtime");
		applicationClient.ExecutePostRequest("https://sandbox/runtime",
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""
				{
				  "success": true,
				  "schema": {
				    "uId": "11111111-1111-1111-1111-111111111111",
				    "name": "Contact",
				    "caption": { "en-US": "Contact", "uk-UA": "Контакт", "pl-PL": "" },
				    "columns": {
				      "Items": {
				        "1": {
				          "uId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
				          "name": "Name",
				          "caption": { "pl-PL": "", "en-US": " ", "es-ES": "Nombre", "uk-UA": "Ім'я" },
				          "dataValueType": 1
				        }
				      }
				    }
				  }
				}
				""");
		RuntimeEntitySchemaReader reader = new(applicationClient, serviceUrlBuilder);

		// Act
		RuntimeEntitySchemaResult result = reader.GetByName("Contact", 10000, cultureName);

		// Assert
		result.Caption.Should().Be(expectedTitle,
			because: "the requested culture wins and en-US is the fallback");
		result.Columns.Single().Caption.Should().Be(expectedColumnTitle,
			because: "a title in some language is more useful than none when en-US is missing too");
	}

	private const string QaObjectPayload = """
		{
		  "success": true,
		  "schema": {
		    "uId": "22222222-2222-2222-2222-222222222222",
		    "name": "UsrQa110362",
		    "parentUId": "1bab9dcf-17d5-49f8-9536-8e0064f1dce0",
		    "extendParent": EXTEND_PARENT,
		    "caption": { "en-US": "QA untranslated", "uk-UA": "OWN_UK_TITLE" },
		    "description": { "en-US": "QA hint", "uk-UA": "Опис базового об'єкта" },
		    "columns": { "Items": {} }
		  }
		}
		""";

	private const string BaseEntityPayload = """
		{
		  "success": true,
		  "schema": {
		    "uId": "1bab9dcf-17d5-49f8-9536-8e0064f1dce0",
		    "name": "BaseEntity",
		    "caption": { "en-US": "Base object", "uk-UA": "Базовий об'єкт" },
		    "description": { "en-US": "Base object hint", "uk-UA": "Опис базового об'єкта" },
		    "columns": { "Items": {} }
		  }
		}
		""";

	private static (RuntimeEntitySchemaReader Reader, IApplicationClient Client) CreateQaObjectReader(
		string ownUkrainianTitle, bool extendParent = false, Exception parentFailure = null,
		bool hasEnglishTitle = true) {
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.RuntimeEntitySchemaRequest)
			.Returns("https://sandbox/runtime");
		applicationClient.ExecutePostRequest("https://sandbox/runtime",
				Arg.Is<string>(body => body.Contains("UsrQa110362")), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(QaObjectPayload
				.Replace("EXTEND_PARENT", extendParent ? "true" : "false")
				.Replace("OWN_UK_TITLE", ownUkrainianTitle)
				.Replace("\"en-US\": \"QA untranslated\", ", hasEnglishTitle ? "\"en-US\": \"QA untranslated\", " : ""));
		if (parentFailure is not null) {
			applicationClient.ExecutePostRequest("https://sandbox/runtime",
					Arg.Is<string>(body => body.Contains("1bab9dcf-17d5-49f8-9536-8e0064f1dce0")),
					Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
				.Returns(_ => throw parentFailure);
		} else {
			applicationClient.ExecutePostRequest("https://sandbox/runtime",
					Arg.Is<string>(body => body.Contains("1bab9dcf-17d5-49f8-9536-8e0064f1dce0")),
					Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
				.Returns(BaseEntityPayload);
		}
		return (new RuntimeEntitySchemaReader(applicationClient, serviceUrlBuilder), applicationClient);
	}

	[Test]
	[Category("Unit")]
	[Description("An object with an English title only keeps that title for a Ukrainian user, although the site stores the parent's Ukrainian title under it.")]
	public void GetByName_ShouldSkipTitleCopiedFromParent_WhenObjectIsNotTranslated() {
		// Arrange
		(RuntimeEntitySchemaReader reader, _) = CreateQaObjectReader("Базовий об'єкт");

		// Act
		RuntimeEntitySchemaResult result = reader.GetByName("UsrQa110362", 10000, "uk-UA");

		// Assert
		result.Caption.Should().Be("QA untranslated",
			because: "a Ukrainian title equal to the parent's belongs to the parent, so the object's own English title wins");
		result.Description.Should().Be("QA hint",
			because: "the description follows the same rule as the title");
	}

	[Test]
	[Category("Unit")]
	[Description("An object translated into the user's language keeps its translation.")]
	public void GetByName_ShouldKeepOwnTranslation_WhenItDiffersFromParent() {
		// Arrange
		(RuntimeEntitySchemaReader reader, _) = CreateQaObjectReader("Тестовий об'єкт");

		// Act
		RuntimeEntitySchemaResult result = reader.GetByName("UsrQa110362", 10000, "uk-UA");

		// Assert
		result.Caption.Should().Be("Тестовий об'єкт", because: "the object's own translation is the user's title");
	}

	[Test]
	[Category("Unit")]
	[Description("A schema that replaces its parent is the same object, so the parent's title is its own and no parent read is made.")]
	public void GetByName_ShouldKeepParentTitle_WhenSchemaReplacesParent() {
		// Arrange
		(RuntimeEntitySchemaReader reader, IApplicationClient client) = CreateQaObjectReader("Базовий об'єкт", extendParent: true);

		// Act
		RuntimeEntitySchemaResult result = reader.GetByName("UsrQa110362", 10000, "uk-UA");

		// Assert
		result.Caption.Should().Be("Базовий об'єкт", because: "a replacing schema shares its parent's title");
		client.Received(1).ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[TestCase("en-US")]
	[TestCase(null)]
	[Category("Unit")]
	[Description("An English read never needs the parent: the English title is the object's own.")]
	public void GetByName_ShouldNotReadParent_WhenCultureIsEnglish(string cultureName) {
		// Arrange
		(RuntimeEntitySchemaReader reader, IApplicationClient client) = CreateQaObjectReader("Базовий об'єкт");

		// Act
		RuntimeEntitySchemaResult result = reader.GetByName("UsrQa110362", 10000, cultureName);

		// Assert
		result.Caption.Should().Be("QA untranslated", because: "en-US is read first");
		client.Received(1).ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("A caller that uses only column titles makes no parent read.")]
	public void GetByName_ShouldNotReadParent_WhenCopiedTitlesAreNotResolved() {
		// Arrange
		(RuntimeEntitySchemaReader reader, IApplicationClient client) = CreateQaObjectReader("Базовий об'єкт");

		// Act
		RuntimeEntitySchemaResult result = reader.GetByName("UsrQa110362", 10000, "uk-UA", resolveCopiedTitles: false);

		// Assert
		result.Caption.Should().Be("Базовий об'єкт", because: "the stored title is returned as read");
		client.Received(1).ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Category("Unit")]
	[Description("A failed parent read leaves the titles as read and does not fail the schema read.")]
	public void GetByName_ShouldKeepTitles_WhenParentReadFails() {
		// Arrange
		(RuntimeEntitySchemaReader reader, _) = CreateQaObjectReader("Базовий об'єкт",
			parentFailure: new InvalidOperationException("site unavailable"));

		// Act
		RuntimeEntitySchemaResult result = reader.GetByName("UsrQa110362", 10000, "uk-UA");

		// Assert
		result.Name.Should().Be("UsrQa110362", because: "the parent read only refines the titles");
		result.Caption.Should().Be("Базовий об'єкт", because: "without the parent nothing proves the title was copied");
	}

	private static System.Collections.Generic.IEnumerable<TestCaseData> ExpiredSessionFailures() {
		yield return new TestCaseData(new Clio.Package.SessionExpiredServiceResponseException("Session expired."))
			.SetArgDisplayNames("direct");
		yield return new TestCaseData(new AggregateException(
				new Clio.Package.SessionExpiredServiceResponseException("Session expired.")))
			.SetArgDisplayNames("wrapped");
	}

	[TestCaseSource(nameof(ExpiredSessionFailures))]
	[Category("Unit")]
	[Description("An expired session during the parent read fails the schema read instead of being taken for a missing parent.")]
	public void GetByName_ShouldThrow_WhenSessionExpiresDuringParentRead(Exception failure) {
		// Arrange
		(RuntimeEntitySchemaReader reader, _) = CreateQaObjectReader("Базовий об'єкт", parentFailure: failure);

		// Act
		Action act = () => reader.GetByName("UsrQa110362", 10000, "uk-UA");

		// Assert
		act.Should().Throw<Clio.Package.SessionExpiredServiceResponseException>(
			because: "the caller must sign in again, not get titles that only look complete");
	}

	[Test]
	[Category("Unit")]
	[Description("An object with no English title of its own keeps its title in the user's language: there is no better one to fall back to.")]
	public void GetByName_ShouldKeepTitle_WhenObjectHasNoEnglishTitle() {
		// Arrange
		(RuntimeEntitySchemaReader reader, _) = CreateQaObjectReader("Базовий об'єкт", hasEnglishTitle: false);

		// Act
		RuntimeEntitySchemaResult result = reader.GetByName("UsrQa110362", 10000, "uk-UA");

		// Assert
		result.Caption.Should().Be("Базовий об'єкт", because: "the title in the user's language is the only one stored");
		result.Description.Should().Be("QA hint", because: "the description has an English value of its own, so its copy is skipped");
	}

	[Test]
	[Category("Unit")]
	[Description("Reads the titles a schema stores in every culture by its UId.")]
	public void TryGetTitlesByUId_ShouldReturnStoredTitles() {
		// Arrange
		(RuntimeEntitySchemaReader reader, IApplicationClient client) = CreateQaObjectReader("unused");

		// Act
		RuntimeEntitySchemaTitles titles = reader.TryGetTitlesByUId(Guid.Parse("1bab9dcf-17d5-49f8-9536-8e0064f1dce0"), 10000);

		// Assert
		titles.Caption.Should().Contain("uk-UA", "Базовий об'єкт").And.Contain("en-US", "Base object");
		titles.Description.Should().Contain("en-US", "Base object hint");
		client.Received(1).ExecutePostRequest("https://sandbox/runtime",
			Arg.Is<string>(body => body.Contains("\"uId\":\"1bab9dcf-17d5-49f8-9536-8e0064f1dce0\"")),
			10000, 1, 1);
	}

	[TestCase("""{"success":false,"errorInfo":{"errorCode":"ItemNotFoundException","message":"not found"}}""",
		typeof(RuntimeEntitySchemaNotFoundException))]
	[TestCase("""{"success":true}""", typeof(RuntimeEntitySchemaNotFoundException))]
	[TestCase("""{"success":false,"errorInfo":{"errorCode":"SecurityException","message":"refused"}}""",
		typeof(InvalidOperationException))]
	[TestCase("""{"success":false,"errorInfo":{"message":"failed"}}""", typeof(InvalidOperationException))]
	[Category("Unit")]
	[Description("An object the site does not hold gets an exception of its own, so a caller can wait for it; any other refusal keeps the general one.")]
	public void GetByName_ShouldTellAMissingObjectFromARefusal(string response, Type expected) {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		applicationClient.ExecutePostRequest(default, default, default, default, default)
			.ReturnsForAnyArgs(response);
		RuntimeEntitySchemaReader reader = new(applicationClient, Substitute.For<IServiceUrlBuilder>());

		// Act
		Action act = () => reader.GetByName("UsrVehicle");

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "no schema came back")
			.Which.Should().BeOfType(expected, because: "only a missing object can appear by waiting");
	}

	[Test]
	[Category("Unit")]
	[Description("Fails clearly when Creatio does not return a successful runtime schema payload for the requested schema name.")]
	public void GetByName_Should_Fail_When_Runtime_Schema_Is_Missing() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.RuntimeEntitySchemaRequest)
			.Returns("https://sandbox/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest");
		applicationClient.ExecutePostRequest(
				"https://sandbox/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest",
				Arg.Any<string>(),
				Arg.Any<int>(),
				Arg.Any<int>(),
				Arg.Any<int>())
			.Returns("""{"success":false,"errorInfo":{"message":"Schema not found"}}""");
		RuntimeEntitySchemaReader reader = new(applicationClient, serviceUrlBuilder);

		// Act
		Action act = () => reader.GetByName("MissingSchema");

		// Assert
		act.Should().Throw<InvalidOperationException>(
				because: "missing runtime schemas should fail with the server-side error message instead of returning a partial object")
			.WithMessage("*Schema not found*");
	}

	[Test]
	[Category("Unit")]
	[Description("Serializes the schema-name request body through JsonSerializer so quotes and backslashes cannot break the RuntimeEntitySchemaRequest payload.")]
	public void GetByName_Should_Serialize_Request_Body_Safely() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.RuntimeEntitySchemaRequest)
			.Returns("https://sandbox/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest");
		applicationClient.ExecutePostRequest(
				"https://sandbox/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest",
				Arg.Any<string>(),
				Arg.Any<int>(),
				Arg.Any<int>(),
				Arg.Any<int>())
			.Returns("""
				{
				  "success": true,
				  "schema": {
				    "uId": "11111111-1111-1111-1111-111111111111",
				    "name": "Contact\\\"Quoted",
				    "primaryColumnUId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
				    "columns": {
				      "Items": {
				        "1": {
				          "uId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
				          "name": "Name",
				          "dataValueType": 1,
				          "isRequired": true,
				          "isInherited": false
				        }
				      }
				    }
				  }
				}
				""");
		RuntimeEntitySchemaReader reader = new(applicationClient, serviceUrlBuilder);

		// Act
		RuntimeEntitySchemaResult result = reader.GetByName("Contact\\\"Quoted");

		// Assert
		result.Name.Should().Be("Contact\\\"Quoted",
			because: "the runtime schema response should still deserialize when the request body contains escaped quotes");
		applicationClient.Received(1).ExecutePostRequest(
			"https://sandbox/0/DataService/json/SyncReply/RuntimeEntitySchemaRequest",
			Arg.Is<string>(body => body == "{\"Name\":\"Contact\\\\\\\"Quoted\"}"),
			Arg.Any<int>(),
			Arg.Any<int>(),
			Arg.Any<int>());
	}
}
