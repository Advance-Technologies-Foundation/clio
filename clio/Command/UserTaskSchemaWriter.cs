using System;
using Clio.Common;
using Newtonsoft.Json.Linq;

namespace Clio.Command;

/// <summary>
/// Writes process user task schemas through the platform's user task designer service.
/// </summary>
/// <remarks>
/// It works on the JSON the service returned instead of a typed copy. A field that is not sent back is reset:
/// without <c>parentSchemaUId</c> the platform treats every parameter as new and its direction is lost.
/// </remarks>
public interface IUserTaskSchemaWriter {

	/// <summary>Creates a user task and, when a body is given, stores its code.</summary>
	/// <param name="packageUId">Package that will own the task.</param>
	/// <param name="applyValues">Fills the new schema with the requested values.</param>
	/// <param name="body">C# body, or <see langword="null"/> for a task without code.</param>
	/// <param name="requestTimeout">Timeout of each request in milliseconds.</param>
	/// <returns>The schema as it was sent with the first save.</returns>
	/// <remarks>
	/// Code needs a second save: the first save of a user task drops the body and answers success. The stored
	/// body is read back and compared.
	/// </remarks>
	/// <exception cref="InvalidOperationException">
	/// The task was not created, or it exists without its code; the message tells which.
	/// </exception>
	JObject Create(Guid packageUId, Action<JObject> applyValues, string body, int requestTimeout);

	/// <summary>Loads a user task.</summary>
	/// <param name="schemaUId">Schema UId.</param>
	/// <param name="taskName">Schema name for messages.</param>
	/// <param name="requestTimeout">Request timeout in milliseconds.</param>
	/// <returns>The whole schema JSON.</returns>
	/// <exception cref="InvalidOperationException">The service did not return the schema.</exception>
	JObject Load(string schemaUId, string taskName, int requestTimeout);

	/// <summary>Saves a loaded user task. The request is sent once.</summary>
	/// <param name="schema">The changed schema JSON.</param>
	/// <param name="requestTimeout">Request timeout in milliseconds.</param>
	/// <exception cref="InvalidOperationException">The save was refused, or its outcome is unknown.</exception>
	void Save(JObject schema, int requestTimeout);
}

/// <inheritdoc />
public sealed class UserTaskSchemaWriter(IApplicationClient applicationClient, IServiceUrlBuilder serviceUrlBuilder)
	: IUserTaskSchemaWriter {

	private const string BodyKey = "body";

	private static readonly SchemaDesignerKind Kind = SchemaDesignerKind.UserTask;

	/// <inheritdoc />
	public JObject Create(Guid packageUId, Action<JObject> applyValues, string body, int requestTimeout) {
		(JObject schema, string error) = SchemaDesignerHelper.CreateNewSchema(applicationClient, serviceUrlBuilder,
			packageUId.ToString(), Kind, requestTimeout);
		if (error is not null) {
			throw new InvalidOperationException(error);
		}
		if (!Guid.TryParse(schema["uId"]?.ToString(), out _)) {
			throw new InvalidOperationException("The environment returned a new user task without a valid UId. Nothing was saved.");
		}
		applyValues(schema);
		Save(schema, requestTimeout);
		if (body is not null) {
			StoreBody(schema["uId"]?.ToString(), schema["name"]?.ToString(), body, requestTimeout);
		}
		return schema;
	}

	/// <inheritdoc />
	public JObject Load(string schemaUId, string taskName, int requestTimeout) {
		(JObject schema, string error) = SchemaDesignerHelper.LoadSchema(applicationClient, serviceUrlBuilder,
			schemaUId, Kind, taskName, requestTimeout: requestTimeout);
		return error is null ? schema : throw new InvalidOperationException(error);
	}

	/// <inheritdoc />
	public void Save(JObject schema, int requestTimeout) {
		string error = SchemaDesignerHelper.SaveSchema(applicationClient, serviceUrlBuilder, schema, Kind,
			out bool outcomeUnknown, requestTimeout);
		if (error is not null) {
			throw new InvalidOperationException(SchemaDesignerHelper.DescribeSaveFailure(error, outcomeUnknown));
		}
	}

	private void StoreBody(string schemaUId, string taskName, string body, int requestTimeout) {
		string problem;
		try {
			JObject schema = Load(schemaUId, taskName, requestTimeout);
			schema[BodyKey] = body;
			Save(schema, requestTimeout);
			string stored = Load(schemaUId, taskName, requestTimeout)[BodyKey]?.ToString();
			if (string.Equals(Normalize(stored), Normalize(body), StringComparison.Ordinal)) {
				return;
			}
			problem = "the environment accepted the code, but returns another body.";
		} catch (Exception exception) when (exception is not OutOfMemoryException) {
			// The first save has created the task, so every failure from here on, a refused sign-in included, has to say so.
			problem = exception.Message;
		}
		throw new UserTaskCodeNotConfirmedException(
			$"The user task '{taskName}' was created, but its code is not confirmed: {problem} Treat it as a task that "
			+ "exists without its code: do not create it again, read it with get-schema and store the code with "
			+ "update-schema.");
	}

	private static string Normalize(string body) =>
		(body ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd();
}

/// <summary>The task exists on the environment, but its code is not confirmed.</summary>
/// <param name="message">What happened and how to finish.</param>
public sealed class UserTaskCodeNotConfirmedException(string message) : InvalidOperationException(message);
