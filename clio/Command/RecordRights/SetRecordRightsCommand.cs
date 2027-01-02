using System;
using Clio.Common;
using Clio.Common.RecordRights;
using CommandLine;

namespace Clio.Command.RecordRights;

[Verb("set-record-rights", HelpText = "Grant or revoke a record-level access right on a single Creatio record (destructive)")]
public class SetRecordRightsOptions : RemoteCommandOptions {

	[Option("entity", Required = true, HelpText = "Entity schema name of the target record (use with --record-id)")]
	public string Entity { get; set; }

	[Option("record-id", Required = true, HelpText = "Primary column value (record id) of the target record (use with --entity)")]
	public string RecordId { get; set; }

	[Option("grantee", Required = true, HelpText = "Grantee SysAdminUnit GUID")]
	public string Grantee { get; set; }

	[Option("operation", Required = true, HelpText = "Operation to grant or revoke: read | edit | delete")]
	public string Operation { get; set; }

	[Option("level", Required = false, Default = "granted", HelpText = "Right level for a grant: granted (default) | delegated")]
	public string Level { get; set; }

	[Option("revoke", Required = false, HelpText = "Revoke (remove) the right instead of granting it")]
	public bool Revoke { get; set; }

	[Option("confirm", Required = false, HelpText = "Confirm the destructive apply without a prompt (required in non-interactive runs)")]
	public bool Confirm { get; set; }
}

public class SetRecordRightsCommand : Command<SetRecordRightsOptions> {

	private readonly ICreatioRightsClient _rightsClient;
	private readonly ILineInteractiveConsole _console;
	private readonly ILogger _logger;

	public SetRecordRightsCommand(ICreatioRightsClient rightsClient, ILineInteractiveConsole console, ILogger logger) {
		_rightsClient = rightsClient;
		_console = console;
		_logger = logger;
	}

	public override int Execute(SetRecordRightsOptions options) {
		CreatioRequestOptions requestOptions = new() {
			TimeOut = options.TimeOut, MaxAttempts = options.MaxAttempts, RetryDelay = options.RetryDelay
		};

		int operation;
		// Level is only used for a grant, so it is parsed only in the grant branch below.
		int level = RecordRightsConverter.LevelGranted;
		try {
			operation = RecordRightsConverter.ParseOperation(options.Operation);
			if (!options.Revoke) {
				level = RecordRightsConverter.ParseLevel(options.Level);
			}
		}
		catch (ArgumentException ex) {
			_logger.WriteError($"Error: {ex.Message}");
			return 1;
		}

		if (!Guid.TryParse(options.Grantee, out _)) {
			_logger.WriteError("Error: --grantee must be a SysAdminUnit GUID.");
			return 1;
		}

		// The server ignores SysAdminUnitType/displayValue/Id-for-new; sent as Guid.Empty to avoid
		// null->Guid deserialization issues; the ApplyChanges response is not live-verified.
		RecordRightRow row = options.Revoke
			? new RecordRightRow {
				Id = Guid.NewGuid().ToString(),
				Operation = operation,
				RightLevel = -1,
				SysAdminUnit = new SysAdminUnitRef { Value = options.Grantee },
				SysAdminUnitType = Guid.Empty.ToString(),
				Position = -1,
				IsNew = false,
				IsDeleted = true
			}
			: new RecordRightRow {
				Id = Guid.NewGuid().ToString(),
				Operation = operation,
				RightLevel = level,
				SysAdminUnit = new SysAdminUnitRef { Value = options.Grantee },
				SysAdminUnitType = Guid.Empty.ToString(),
				Position = -1,
				IsNew = true,
				IsDeleted = false
			};

		string change = options.Revoke
			? $"Revoke '{RecordRightsConverter.OperationToName(operation)}' for {options.Grantee} on {options.Entity} '{options.RecordId}'."
			: $"Grant '{RecordRightsConverter.OperationToName(operation)}' at '{RecordRightsConverter.LevelToName(level)}' for {options.Grantee} on {options.Entity} '{options.RecordId}'.";

		switch (DestructiveConfirmation.Confirm(options.Confirm, _console, _logger, new ConfirmRequest(
					"set-record-rights", "apply a record-rights change", change, [], "Record-rights change cancelled.",
					HasPreview: false))) {
			case ConfirmDecision.Cancelled:
				return 0;
			case ConfirmDecision.Refused:
				return 1;
		}

		try {
			_rightsClient.ApplyChanges(
				new ApplyChangesRecordRef { EntitySchemaName = options.Entity, PrimaryColumnValue = options.RecordId },
				new[] { row }, requestOptions);
			_logger.WriteInfo(options.Revoke
				? $"Revoked '{RecordRightsConverter.OperationToName(operation)}' for {options.Grantee} on {options.Entity} '{options.RecordId}'."
				: $"Granted '{RecordRightsConverter.OperationToName(operation)}' at '{RecordRightsConverter.LevelToName(level)}' for {options.Grantee} on {options.Entity} '{options.RecordId}'.");
			return 0;
		}
		catch (Exception ex) {
			_logger.WriteError($"Error: {ex.Message}");
			return 1;
		}
	}
}
