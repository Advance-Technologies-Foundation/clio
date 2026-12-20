using System;

namespace Clio.Command.BusinessRules;

/// <summary>
/// The add-on save was sent and failed: the transport broke, or the designer service answered with a failure. Either
/// way the site may have kept the change, so the rules sent in it are unverified, unlike a rule that failed before the
/// save and is known not to be on the site (APD-21125). The message is the cause's own message, unchanged.
/// </summary>
internal sealed class BusinessRuleSaveNotConfirmedException(Exception cause)
	: InvalidOperationException(cause.Message, cause);
