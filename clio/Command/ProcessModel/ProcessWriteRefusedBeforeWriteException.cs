using System;

namespace Clio.Command.ProcessModel;

/// <summary>
/// A process write the server refused before saving anything, with an errorCode its contract gives only to such a
/// refusal; see <see cref="ProcessWriteConsent.IsRefusedBeforeWrite"/>. Thrown where the write path turns the
/// server's answer into its failure, so the path can record the answer as one that applied nothing.
/// </summary>
/// <remarks>
/// A subtype rather than a flag, because the write path's outer <c>catch (InvalidOperationException)</c> records
/// every other failure as unknown and would overwrite a record made before it. Internal: only that path throws and
/// catches it, and callers see an <see cref="InvalidOperationException"/>.
/// </remarks>
internal sealed class ProcessWriteRefusedBeforeWriteException : InvalidOperationException {

	/// <summary>Creates the exception with the message the caller reads.</summary>
	/// <param name="message">The server's refusal, as the write path reports it.</param>
	internal ProcessWriteRefusedBeforeWriteException(string message) : base(message) { }

}
