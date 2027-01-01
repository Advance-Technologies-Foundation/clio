using System;
using System.Collections.Generic;

namespace Clio.Tests.Command.McpServer;

/// <summary>What a tool has to do with a request that brings its own credentials.</summary>
internal enum PassthroughReach {

	/// <summary>It acts on the site the request's credentials belong to.</summary>
	RequestSite,

	/// <summary>It refuses the request with the uniform error and contacts nobody.</summary>
	Refusal,

	/// <summary>It answers from this process or from disk and contacts nobody.</summary>
	NoSite,

	/// <summary>It takes no site, and running it in a unit test would change the machine.</summary>
	NotCalled
}

/// <summary>One row of <see cref="PassthroughSiteReachCatalog"/>.</summary>
/// <param name="Reach">What the tool has to do.</param>
/// <param name="Arguments">
/// The arguments of the call as JSON, without an environment; <see langword="null"/> for a tool that is not called.
/// </param>
/// <param name="Reason">Why the tool contacts nobody, for the rows that need one.</param>
internal sealed record PassthroughReachCase(PassthroughReach Reach, string Arguments, string Reason = null) {

	/// <summary>
	/// Whether the tool answers a request that names an environment besides its credentials with the uniform refusal.
	/// <c>build-theme</c> does not: it builds against the newest template and says so in a warning. It contacts
	/// nobody then either.
	/// </summary>
	public bool RefusesName { get; init; } = true;

	/// <summary>
	/// Whether the work of the tool is a file of the clio host: a host that shares its files serves it, any other refuses.
	/// </summary>
	public bool WorksOnHostFile { get; init; }
}

/// <summary>
/// Every MCP tool with what it has to do under credential passthrough, and the arguments that take it far enough
/// to show it. <see cref="PassthroughSiteReachTests"/> calls each of them.
/// </summary>
/// <remarks>
/// A new tool needs a row here. Give it arguments that pass its own validation: a call refused for its arguments
/// contacts nobody and proves nothing. <see cref="FolderToken"/> stands for a scratch folder that holds a workspace
/// and a few sample files, <see cref="TemporaryToken"/> for the temporary folder of clio's file system.
/// </remarks>
internal static class PassthroughSiteReachCatalog {

	/// <summary>Stands for the scratch folder in the arguments of a row.</summary>
	internal const string FolderToken = "$DIR";

	/// <summary>Stands for the temporary folder of clio's file system in the arguments of a row.</summary>
	internal const string TemporaryToken = "$TEMP";

	/// <summary>One row per tool, by tool name.</summary>
	internal static readonly IReadOnlyDictionary<string, PassthroughReachCase> Rows =
		new Dictionary<string, PassthroughReachCase>(StringComparer.Ordinal) {
			["add-custom-logging"] = Refusal("""{"package-name":"UsrProbe"}"""),
			["add-item-model"] = RequestSite("""{"namespace":"UsrProbe","folder":"$DIR/models"}"""),
			["add-package"] = RequestSite("""{"name":"UsrOther","as-app":true,"workspace-path":"$DIR/workspace"}"""),
			["add-package-dependency"] = RequestSite("""{"package-name":"UsrProbe","dependencies":[{"name":"CrtBase"}]}"""),
			["apply-default-record-rights"] = RequestSite("""{"entity-schema-name":"UsrProbe"}"""),
			["bind-printable"] = RequestSite("""{"package-name":"UsrProbe","entity-name":"Contact"}"""),
			["build-theme"] = RequestSite("""{"primary":"#004fd6","caption":"UsrProbe"}""") with { RefusesName = false },
			["check-auth-code-flow"] = RequestSite("""{}"""),
			["check-operation-rights"] = RequestSite("""{"codes":["CanManageSolution"]}"""),
			["check-theming-access"] = RequestSite("""{}"""),
			["clear-browser-session"] = NoSite("""{}""", "Deletes the saved browser session of the site from disk."),
			["clear-redis-db-by-credentials"] = Refusal("""{"url":"UsrProbe","userName":"UsrProbe","password":"UsrProbe"}"""),
			["clear-redis-db-by-environment"] = RequestSite("""{}"""),
			["clear-themes-cache"] = RequestSite("""{}"""),
			["compile-creatio"] = RequestSite("""{}"""),
			["compile-status"] = RequestSite("""{}"""),
			["create-app"] = RequestSite("""{"name":"UsrProbe","code":"UsrProbe"}"""),
			["create-app-section"] = RequestSite("""{"application-code":"UsrProbe","caption":"UsrProbe"}"""),
			["create-business-process"] = RequestSite("""{"descriptor":{"name":"UsrProbe","caption":"UsrProbe","packageName":"UsrProbe","elements":[{"name":"start","type":"startEvent"},{"name":"end","type":"endEvent"}],"flows":[{"source":"start","target":"end"}]}}"""),
			["create-client-unit-schema"] = RequestSite("""{"schema-name":"UsrProbe","package-name":"UsrProbe"}"""),
			["create-data-binding"] = RequestSite("""{"package-name":"UsrProbe","schema-name":"Contact","workspace-path":"$DIR/workspace","values":"{\"Name\":\"A\"}"}"""),
			["create-data-binding-db"] = RequestSite("""{"package-name":"UsrProbe","schema-name":"Contact"}"""),
			["create-dynamic-case"] = RequestSite("""{"package-name":"UsrProbe","entity-schema-name":"Contact","stage-column-name":"Type","stages":[{"value":"A"}]}"""),
			["create-entity-business-rules"] = RequestSite("""{"package-name":"UsrProbe","entity-schema-name":"Contact","rules":[{"caption":"UsrProbe","condition":{"logicalOperation":"AND","conditions":[{"leftExpression":{"type":"AttributeValue","path":"Name"},"comparisonType":"is-filled-in"}]},"actions":[{"type":"make-required","items":["Name"]}]}]}"""),
			["create-entity-schema"] = RequestSite("""{"package-name":"UsrProbe","schema-name":"UsrProbe","title-localizations":{"en-US":"UsrProbe"}}"""),
			["create-lookup"] = RequestSite("""{"package-name":"UsrProbe","schema-name":"UsrProbe","title-localizations":{}}"""),
			["create-oauth-technical-user"] = RequestSite("""{}"""),
			["create-package"] = RequestSite("""{"package-name":"UsrNew"}"""),
			["create-page"] = RequestSite("""{"schema-name":"UsrProbe","template":"UsrProbe","package-name":"UsrProbe"}"""),
			["create-page-business-rules"] = RequestSite("""{"package-name":"UsrProbe","page-schema-name":"UsrProbe","rules":[{"caption":"UsrProbe","condition":{"logicalOperation":"AND","conditions":[{"leftExpression":{"type":"AttributeValue","path":"Name"},"comparisonType":"is-filled-in"}]},"actions":[{"type":"show-element","items":["Name"]}]}]}"""),
			["create-related-page-addon"] = RequestSite("""{"entity-schema-name":"UsrProbe","package-name":"UsrProbe","pages":[{"page-schema-name":"UsrProbe","is-default":true}]}"""),
			["create-schema"] = RequestSite("""{"schema-name":"UsrProbe","package-name":"UsrProbe"}"""),
			["create-server-to-server-oauth-app"] = RequestSite("""{}"""),
			["create-sql-schema"] = RequestSite("""{"schema-name":"UsrProbe","package-name":"UsrProbe"}"""),
			["create-sub-agent"] = RequestSite("""{"package-name":"UsrProbe","code":"UsrProbe","caption":"UsrProbe","prompt":"UsrProbe","description":"UsrProbe"}"""),
			["create-sys-setting"] = RequestSite("""{"code":"UsrProbe","name":"UsrProbe","value-type-name":"Text"}"""),
			["create-theme"] = RequestSite("""{"caption":"UsrProbe","primary":"#004fd6","package-name":"UsrProbe"}"""),
			["create-user-task"] = RequestSite("""{"code":"UsrProbe","package-name":"UsrProbe","title":"UsrProbe"}"""),
			["create-user-task-page"] = NoSite("""{"workspace-path":"$DIR/workspace","package-name":"UsrProbe","user-task-uid":"11111111-1111-1111-1111-111111111111","page-name":"UsrProbe","caption":"UsrProbe"}""", "Writes a page into a local workspace."),
			["dataforge-context"] = RequestSite("""{"candidate-terms":["contact"]}"""),
			["dataforge-find-lookups"] = RequestSite("""{"query":"contact"}"""),
			["dataforge-find-tables"] = RequestSite("""{"query":"contact"}"""),
			["dataforge-get-relations"] = RequestSite("""{"source-table":"Contact","target-table":"Account"}"""),
			["dataforge-get-table-columns"] = RequestSite("""{"table-name":"Contact"}"""),
			["dataforge-initialize"] = RequestSite("""{}"""),
			["dataforge-status"] = RequestSite("""{}"""),
			["dataforge-update"] = RequestSite("""{}"""),
			["delete-app"] = RequestSite("""{"app-name":"UsrProbe"}"""),
			["delete-app-section"] = RequestSite("""{"application-code":"UsrProbe","section-code":"UsrProbe"}"""),
			["delete-data-binding-db"] = RequestSite("""{"package-name":"UsrProbe","binding-name":"UsrProbe"}"""),
			["delete-entity-business-rules"] = RequestSite("""{"package-name":"UsrProbe","entity-schema-name":"UsrProbe","rule-names":["UsrProbe"]}"""),
			["delete-page-business-rules"] = RequestSite("""{"package-name":"UsrProbe","page-schema-name":"UsrProbe","rule-names":["UsrProbe"]}"""),
			["delete-pkg-remote"] = RequestSite("""{"package-name":"UsrProbe"}"""),
			["delete-schema"] = RequestSite("""{"schema-name":"UsrProbe","workspace-path":"$DIR/workspace","remote":true}"""),
			["delete-sys-setting"] = RequestSite("""{"code":"UsrProbe"}"""),
			["delete-theme"] = RequestSite("""{"id":"11111111-1111-1111-1111-111111111111"}"""),
			["deploy-identity"] = Refusal("""{}"""),
			["describe-business-process"] = RequestSite("""{"process-name":"UsrProbe"}"""),
			["describe-dynamic-case"] = RequestSite("""{"case-name":"UsrProbe"}"""),
			["describe-environment"] = RequestSite("""{}"""),
			["describe-web-service"] = RequestSite("""{"code":"UsrProbe"}"""),
			["download-configuration-by-environment"] = RequestSite("""{"workspace-path":"$DIR/workspace"}"""),
			["download-package"] = HostFile("""{"package-names":["UsrProbe"],"destination-folder":"$DIR","file-name":"UsrProbe.zip"}"""),
			["download-printable-template"] = HostFile("""{"printable-id":"11111111-1111-1111-1111-111111111111","file-name":"$DIR/template.docx"}"""),
			["download-sys-setting-file"] = HostFile("""{"code":"UsrProbe","file-name":"$DIR/setting.bin"}"""),
			["enroll-sequence-participants"] = RequestSite("""{"sequence-id":"11111111-1111-1111-1111-111111111111","contact-ids":["11111111-1111-1111-1111-111111111111"]}"""),
			["execute-dataservice-batch"] = RequestSite("""{"operations":[{"operation":"insert","schema-name":"Contact","record-id":"11111111-1111-1111-1111-111111111111","values":{"Name":{"data-value-type":1,"value":"A"}}}]}"""),
			["execute-esq"] = RequestSite("""{"query":{"rootSchemaName":"Contact","columns":{"items":{"Id":{"expression":{"columnPath":"Id"}}}}}}"""),
			["execute-esq-to-file"] = RequestSite("""{"query":{"rootSchemaName":"Contact","columns":{"items":{"Id":{"expression":{"columnPath":"Id"}}}}},"output-file":"$TEMP/esq.json"}"""),
			["execute-sql-script"] = RequestSite("""{"script":"SELECT 1"}"""),
			["export-component-registry"] = RequestSite("""{}"""),
			["export-schema"] = RequestSite("""{"schema-name":"UsrProbe"}"""),
			["find-app"] = RequestSite("""{}"""),
			["find-entity-schema"] = RequestSite("""{"schema-name":"Contact"}"""),
			["find-process-page-usages"] = RequestSite("""{"page-names":["UsrProbe"]}"""),
			["finish-hotfix"] = RequestSite("""{"package-name":"UsrProbe"}"""),
			["generate-printable"] = HostFile("""{"printable-id":"11111111-1111-1111-1111-111111111111","record-id":"11111111-1111-1111-1111-111111111111","file-name":"$DIR/printable.docx"}"""),
			["generate-process-model"] = RequestSite("""{"code":"UsrProbe"}"""),
			["generate-source-code"] = RequestSite("""{"modified":true,"required":true,"background":true}"""),
			["get-app-info"] = RequestSite("""{"code":"UsrProbe"}"""),
			["get-browser-session"] = RequestSite("""{}"""),
			["get-classic-list-columns"] = RequestSite("""{"schema-name":"UsrProbe"}"""),
			["get-classic-page-sources"] = RequestSite("""{"schema-name":"UsrProbe"}"""),
			["get-client-unit-schema"] = RequestSite("""{"schema-name":"UsrProbe"}"""),
			["get-column-rights"] = RequestSite("""{"entity-schema-name":"UsrProbe"}"""),
			["get-component-info"] = RequestSite("""{"component-type":"crt.Button"}"""),
			["get-component-info-to-file"] = RequestSite("""{"component-type":"crt.Button","output-file":"$TEMP/component.json"}"""),
			["get-email-template"] = RequestSite("""{"email-id":"11111111-1111-1111-1111-111111111111"}"""),
			["get-entity-connections"] = RequestSite("""{"entity-schema-name":"UsrProbe","package-name":"UsrProbe"}"""),
			["get-entity-schema-column-properties"] = RequestSite("""{"schema-name":"UsrProbe","column-name":"UsrProbe"}"""),
			["get-entity-schema-properties"] = RequestSite("""{"schema-name":"UsrProbe"}"""),
			["get-fsm-mode"] = RequestSite("""{}"""),
			["get-identity-assertion"] = RequestSite("""{}"""),
			["get-identity-public-jwk"] = RequestSite("""{}"""),
			["get-identity-service-config"] = RequestSite("""{}"""),
			["get-mobile-page-conversion-guide"] = RequestSite("""{"schema-name":"UsrProbe"}"""),
			["get-object-rights"] = RequestSite("""{"entity-schema-name":"UsrProbe"}"""),
			["get-package-file"] = RequestSite("""{"file-path":"$DIR/probe.txt","package-name":"UsrProbe"}"""),
			["get-page"] = RequestSite("""{"schema-name":"UsrProbe"}"""),
			["get-page-hierarchy"] = RequestSite("""{"schema-name":"UsrProbe"}"""),
			["get-page-modal-size"] = RequestSite("""{"page-schema-name":"UsrProbe","package-name":"UsrProbe"}"""),
			["get-process-page-facts"] = RequestSite("""{"schema-name":"UsrProbe"}"""),
			["get-process-signature"] = RequestSite("""{"process-name":"UsrProbe"}"""),
			["get-record-rights"] = RequestSite("""{"entity":"UsrProbe","record-id":"11111111-1111-1111-1111-111111111111"}"""),
			["get-related-page-addon"] = RequestSite("""{"entity-schema-name":"UsrProbe","package-name":"UsrProbe"}"""),
			["get-request-info"] = RequestSite("""{"request-type":"crt.SaveRecordRequest"}"""),
			["get-request-info-to-file"] = RequestSite("""{"request-type":"crt.SaveRecordRequest","output-file":"$TEMP/request.json"}"""),
			["get-schema"] = RequestSite("""{"schema-name":"UsrProbe"}"""),
			["get-schema-name-prefix"] = RequestSite("""{}"""),
			["get-sequence-context"] = RequestSite("""{}"""),
			["get-sql-schema"] = RequestSite("""{"schema-name":"UsrProbe"}"""),
			["get-sub-agent"] = RequestSite("""{"code":"UsrProbe"}"""),
			["get-sys-setting"] = RequestSite("""{"code":"UsrProbe"}"""),
			["get-target-package"] = RequestSite("""{}"""),
			["get-theme"] = RequestSite("""{"id":"11111111-1111-1111-1111-111111111111"}"""),
			["get-user-culture"] = RequestSite("""{}"""),
			["get-user-task-signature"] = RequestSite("""{"user-task-name":"UsrProbe"}"""),
			["import-schema"] = RequestSite("""{"path":"$DIR/probe.txt","package-name":"UsrProbe"}"""),
			["inspect-access"] = RequestSite("""{"action":"operations"}"""),
			["inspect-license"] = RequestSite("""{"action":"user-list","user-id":"11111111-1111-1111-1111-111111111111"}"""),
			["inspect-role"] = RequestSite("""{"action":"list"}"""),
			["inspect-user"] = RequestSite("""{"action":"list"}"""),
			["install-application"] = RequestSite("""{"name":"$DIR/probe.zip"}"""),
			["install-dashboards-migrator"] = RequestSite("""{}"""),
			["install-gate"] = RequestSite("""{}"""),
			["install-process-builder"] = RequestSite("""{}"""),
			["install-sql-schema"] = RequestSite("""{"schema-name":"UsrProbe"}"""),
			["last-compilation-log"] = RequestSite("""{}"""),
			["link-from-repository-by-env-package-path"] = Refusal("""{"envPkgPath":"$DIR","repoPath":"$DIR","packages":"*"}"""),
			["link-from-repository-by-environment"] = Refusal("""{"repoPath":"$DIR","packages":"*"}"""),
			["link-from-repository-unlocked"] = Refusal("""{"repoPath":"$DIR"}"""),
			["list-app-sections"] = RequestSite("""{"application-code":"UsrProbe"}"""),
			["list-apps"] = RequestSite("""{}"""),
			["list-entity-client-schemas"] = RequestSite("""{"entity-name":"UsrProbe"}"""),
			["list-entity-client-schemas-to-file"] = RequestSite("""{"entity-name":"Contact","output-file":"$TEMP/schemas.json"}"""),
			["list-package-files"] = RequestSite("""{"package-name":"UsrProbe"}"""),
			["list-packages"] = RequestSite("""{}"""),
			["list-page-templates"] = RequestSite("""{}"""),
			["list-pages"] = RequestSite("""{}"""),
			["list-printables"] = RequestSite("""{}"""),
			["list-sys-settings"] = RequestSite("""{}"""),
			["list-themes"] = RequestSite("""{}"""),
			["list-user-tasks"] = RequestSite("""{}"""),
			["list-web-services"] = RequestSite("""{}"""),
			["localize-page"] = RequestSite("""{"schema-name":"UsrProbe","culture":"UsrProbe"}"""),
			["manage-access"] = RequestSite("""{"action":"delegate","grantor-id":"11111111-1111-1111-1111-111111111111","unit-id":"11111111-1111-1111-1111-111111111111"}"""),
			["manage-license"] = RequestSite("""{"action":"user-assign","user-id":"11111111-1111-1111-1111-111111111111","package-id":"11111111-1111-1111-1111-111111111111"}"""),
			["manage-role"] = RequestSite("""{"action":"create","id":"11111111-1111-1111-1111-111111111111","name":"UsrProbe","type":0,"parent-id":"11111111-1111-1111-1111-111111111111"}"""),
			["manage-user"] = RequestSite("""{"action":"create","id":"11111111-1111-1111-1111-111111111111","user-login":"probe","contact-id":"11111111-1111-1111-1111-111111111111","password-file":"probe"}"""),
			["modify-business-process"] = RequestSite("""{"process-name":"UsrProbe","operations":[{"op":"setCaption","caption":"UsrProbe"}]}"""),
			["modify-business-process-as-new-version"] = RequestSite("""{"process-name":"UsrProbe","package-name":"UsrProbe"}"""),
			["modify-dynamic-case"] = RequestSite("""{"case-name":"UsrProbe","caption":"UsrProbe"}"""),
			["modify-dynamic-case-as-new-version"] = RequestSite("""{"case-name":"UsrProbe","package-name":"UsrProbe"}"""),
			["modify-entity-schema-column"] = RequestSite("""{"package-name":"UsrProbe","schema-name":"UsrProbe","action":"remove","column-name":"UsrA"}"""),
			["modify-sub-agent"] = RequestSite("""{"code":"UsrProbe","caption":"UsrProbe"}"""),
			["modify-user-task-parameters"] = RequestSite("""{"user-task-name":"UsrProbe","remove-parameter-names":["A"],"workspace-path":"$DIR/workspace"}"""),
			["modify-web-service"] = RequestSite("""{"code":"UsrProbe","operations":[{"op":"set-service","caption":"UsrProbe"}]}"""),
			["new-test-project"] = NoSite("""{"package-name":"UsrProbe","workspace-path":"$DIR/workspace"}""", "Writes a project into a local workspace."),
			["new-ui-project"] = NoSite("""{"workspaceDirectory":"$DIR/workspace","projectName":"usr_probe","packageName":"UsrProbe","vendorPrefix":"usr"}""", "Creates a project in a local workspace."),
			["odata-create"] = RequestSite("""{"entity":"Contact","rows":[{"Name":"A"}]}"""),
			["odata-delete"] = RequestSite("""{"entity":"Contact","id":"11111111-1111-1111-1111-111111111111","confirm":true}"""),
			["odata-read"] = RequestSite("""{"entity":"Contact"}"""),
			["odata-read-to-file"] = RequestSite("""{"entity":"Contact","output-file":"$TEMP/odata.json"}"""),
			["odata-update"] = RequestSite("""{"entity":"Contact","id":"11111111-1111-1111-1111-111111111111","data":{"Name":"A"},"confirm":true}"""),
			["page-smoke"] = RequestSite("""{"page":"UsrProbe"}"""),
			["pkg-to-db"] = RequestSite("""{}"""),
			["pkg-to-file-system"] = RequestSite("""{}"""),
			["place-section-in-workplace"] = RequestSite("""{"section-code":"UsrProbe","workplace-name":"UsrProbe"}"""),
			["push-workspace"] = RequestSite("""{"workspace-path":"$DIR/workspace"}"""),
			["read-data-binding-db"] = RequestSite("""{"package-name":"UsrProbe","binding-name":"UsrProbe"}"""),
			["read-entity-business-rules"] = RequestSite("""{"package-name":"UsrProbe","entity-schema-name":"UsrProbe"}"""),
			["read-page-business-rules"] = RequestSite("""{"package-name":"UsrProbe","page-schema-name":"UsrProbe"}"""),
			["read-wsdl"] = RequestSite("""{"wsdl-url":"https://example.com/service?wsdl","code":"UsrProbe"}"""),
			["regenerate-identity-signing-key"] = RequestSite("""{}"""),
			["register-web-service"] = RequestSite("""{"package-name":"UsrProbe","code":"UsrProbe","base-uri":"https://example.com","methods":[{"code":"UsrGet","http-method":"GET","uri":"/a"}]}"""),
			["remove-data-binding-row-db"] = RequestSite("""{"package-name":"UsrProbe","binding-name":"UsrProbe","key-value":"11111111-1111-1111-1111-111111111111"}"""),
			["remove-package-dependency"] = RequestSite("""{"package-name":"UsrProbe","dependencies":["UsrProbe"]}"""),
			["resolve-oauth-system-user"] = RequestSite("""{}"""),
			["restart-by-credentials"] = Refusal("""{"url":"http://127.0.0.1:9","userName":"a","password":"b"}"""),
			["restart-by-environment-name"] = RequestSite("""{}"""),
			["restart-status"] = NoSite("""{}""", "Answers from this process's record of the last restart."),
			["restore-db-by-environment"] = Refusal("""{}"""),
			["restore-workspace"] = RequestSite("""{"workspace-path":"$DIR/workspace"}"""),
			["run-process"] = RequestSite("""{"process-name":"UsrProbe"}"""),
			["set-active-business-process-version"] = RequestSite("""{"version-name":"UsrProbe"}"""),
			["set-active-dynamic-case-version"] = RequestSite("""{"version-name":"UsrProbe"}"""),
			["set-background-image"] = RequestSite("""{"image-id":"11111111-1111-1111-1111-111111111111"}"""),
			["set-business-process-enabled"] = RequestSite("""{"enabled":true,"process-name":"UsrProbe"}"""),
			["set-column-rights"] = RequestSite("""{"entity-schema-name":"Contact","column":"Name","grantee":"11111111-1111-1111-1111-111111111111","access":"read"}"""),
			["set-default-record-rights"] = RequestSite("""{"entity-schema-name":"Contact","author":"11111111-1111-1111-1111-111111111111","grantee":"11111111-1111-1111-1111-111111111111","operations":"read"}"""),
			["set-entity-schema-properties"] = RequestSite("""{"package-name":"UsrProbe","schema-name":"UsrProbe","is-db-view":false}"""),
			["set-fsm-mode"] = Refusal("""{"mode":"on"}"""),
			["set-logo"] = HostFile("""{"logo":"$DIR/image.png"}"""),
			["set-object-rights"] = RequestSite("""{"entity-schema-name":"Contact","grantee":"11111111-1111-1111-1111-111111111111","operations":"read"}"""),
			["set-page-modal-size"] = RequestSite("""{"page-schema-name":"UsrProbe","package-name":"UsrProbe","size":"small"}"""),
			["set-record-rights"] = RequestSite("""{"entity":"Contact","record-id":"11111111-1111-1111-1111-111111111111","grantee":"11111111-1111-1111-1111-111111111111","operation":"read"}"""),
			["set-user-theme"] = RequestSite("""{"theme":"UsrProbe"}"""),
			["start-creatio"] = Refusal("""{}"""),
			["stop-creatio"] = Refusal("""{}"""),
			["sync-pages"] = RequestSite("""{"pages":[{"schema-name":"UsrProbe","body":"define(\"UsrProbe\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });"}],"validate":false}"""),
			["sync-schemas"] = RequestSite("""{"package-name":"UsrProbe","operations":[{"type":"create-lookup","schema-name":"UsrProbe","title-localizations":{"en-US":"UsrProbe"}}]}"""),
			["test-web-service-method"] = RequestSite("""{"code":"UsrProbe","method":"UsrProbe"}"""),
			["trigger-smoke"] = RequestSite("""{"entity":"Contact","values":{"Name":"A"},"watch":["Activity"],"timeout":1}"""),
			["uninstall-creatio"] = Refusal("""{}"""),
			["uninstall-identity"] = Refusal("""{}"""),
			["unlock-for-hotfix"] = RequestSite("""{"package-name":"UsrProbe"}"""),
			["update-app-section"] = RequestSite("""{"application-code":"UsrProbe","section-code":"UsrProbe","caption":"UsrProbe"}"""),
			["update-client-unit-schema"] = RequestSite("""{"schema-name":"UsrProbe","body":"define(\"UsrProbe\", [], function() { return {}; });"}"""),
			["update-email-template"] = RequestSite("""{"email-id":"11111111-1111-1111-1111-111111111111","format":"legacy","expected-checksum":"a","subject":"A","body":"<p>A</p>","confirm":true}"""),
			["update-entity-business-rules"] = RequestSite("""{"package-name":"UsrProbe","entity-schema-name":"Contact","rules":[{"caption":"UsrProbe","condition":{"logicalOperation":"AND","conditions":[{"leftExpression":{"type":"AttributeValue","path":"Name"},"comparisonType":"is-filled-in"}]},"actions":[{"type":"make-required","items":["Name"]}]}]}"""),
			["update-entity-connections"] = RequestSite("""{"entity-schema-name":"UsrProbe","package-name":"UsrProbe","connections":["UsrProbe"]}"""),
			["update-entity-schema"] = RequestSite("""{"package-name":"UsrProbe","schema-name":"UsrProbe","operations":[{"action":"remove","column-name":"UsrA"}]}"""),
			["update-page"] = RequestSite("""{"schema-name":"UsrProbe","body":"define(\"UsrProbe\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/, handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });","validate":false}"""),
			["update-page-business-rules"] = RequestSite("""{"package-name":"UsrProbe","page-schema-name":"UsrProbe","rules":[{"caption":"UsrProbe","condition":{"logicalOperation":"AND","conditions":[{"leftExpression":{"type":"AttributeValue","path":"Name"},"comparisonType":"is-filled-in"}]},"actions":[{"type":"show-element","items":["Name"]}]}]}"""),
			["update-schema"] = RequestSite("""{"schema-name":"UsrProbe","body":"namespace A { }"}"""),
			["update-sql-schema"] = RequestSite("""{"schema-name":"UsrProbe","body":"SELECT 1"}"""),
			["update-sys-setting"] = RequestSite("""{"code":"UsrProbe","value":"A"}"""),
			["update-sys-setting-definition"] = RequestSite("""{"code":"UsrProbe","name":"UsrProbe"}"""),
			["update-theme"] = RequestSite("""{"id":"11111111-1111-1111-1111-111111111111","caption":"UsrProbe","css-class-name":"UsrProbe","css-content":".usr { color: red; }"}"""),
			["upload-file"] = HostFile("""{"file":"$DIR/probe.txt","entity":"ContactFile","parent-column":"Contact","parent-id":"11111111-1111-1111-1111-111111111111"}"""),
			["upload-image"] = HostFile("""{"file":"$DIR/image.png"}"""),
			["upload-printable-template"] = HostFile("""{"printable-id":"11111111-1111-1111-1111-111111111111","file-name":"$DIR/probe.docx"}"""),
			["upsert-data-binding-row-db"] = RequestSite("""{"package-name":"UsrProbe","binding-name":"UsrProbe","values":"{\"Name\":\"A\"}"}"""),
			["validate-process-graph"] = RequestSite("""{"nodes":[{"name":"a","type":"startEvent"},{"name":"b","type":"endEvent"}],"edges":[{"source":"a","target":"b"}]}"""),
			["verify-oauth-app"] = RequestSite("""{"client-id":"probe","client-secret":"probe"}"""),
			["watch-compilation"] = RequestSite("""{}"""),

			// Tools that take no site.
			["clio-run"] = NotCalled("Runs another tool; every row of this catalog goes through it."),
			["clio-run-destructive"] = NotCalled("Runs another tool; every row of this catalog goes through it."),
			["StopAllCreatio"] = NotCalled("Works on the Creatio installations and database servers of this machine."),
			["assert-infrastructure"] = NotCalled("Works on the Creatio installations and database servers of this machine."),
			["deploy-creatio"] = NotCalled("Works on the Creatio installations and database servers of this machine."),
			["find-empty-iis-port"] = NotCalled("Works on the Creatio installations and database servers of this machine."),
			["list-creatio-builds"] = NotCalled("Works on the Creatio installations and database servers of this machine."),
			["list-db-templates"] = NotCalled("Works on the Creatio installations and database servers of this machine."),
			["prune-db-templates"] = NotCalled("Works on the Creatio installations and database servers of this machine."),
			["restore-db-by-credentials"] = NotCalled("Works on the Creatio installations and database servers of this machine."),
			["restore-db-to-local-server"] = NotCalled("Works on the Creatio installations and database servers of this machine."),
			["show-passing-infrastructure"] = NotCalled("Works on the Creatio installations and database servers of this machine."),
			["stop-all-creatio"] = NotCalled("Works on the Creatio installations and database servers of this machine."),
			["check-settings-health"] = NotCalled("Changes or reads clio's own settings on this machine."),
			["experimental"] = NotCalled("Changes or reads clio's own settings on this machine."),
			["list-environments"] = NotCalled("Changes or reads clio's own settings on this machine."),
			["reg-web-app"] = NotCalled("Changes clio's own settings on this machine; environmentName is the name it gives there, not a site it opens."),
			["add-knowledge-source"] = NotCalled("Manages the knowledge sources installed on this machine."),
			["configure-knowledge-feedback-policy"] = NotCalled("Manages the knowledge sources installed on this machine."),
			["delete-knowledge"] = NotCalled("Manages the knowledge sources installed on this machine."),
			["disable-knowledge-source"] = NotCalled("Manages the knowledge sources installed on this machine."),
			["enable-knowledge-source"] = NotCalled("Manages the knowledge sources installed on this machine."),
			["get-knowledge-feedback-policy"] = NotCalled("Manages the knowledge sources installed on this machine."),
			["info-knowledge"] = NotCalled("Manages the knowledge sources installed on this machine."),
			["install-knowledge"] = NotCalled("Manages the knowledge sources installed on this machine."),
			["list-knowledge-examples"] = NotCalled("Manages the knowledge sources installed on this machine."),
			["list-knowledge-sources"] = NotCalled("Manages the knowledge sources installed on this machine."),
			["remove-knowledge-source"] = NotCalled("Manages the knowledge sources installed on this machine."),
			["update-knowledge"] = NotCalled("Manages the knowledge sources installed on this machine."),
			["delete-toolkit"] = NotCalled("Manages the toolkit installed on this machine."),
			["install-toolkit"] = NotCalled("Manages the toolkit installed on this machine."),
			["update-toolkit"] = NotCalled("Manages the toolkit installed on this machine."),
			["get-telemetry-consent"] = NotCalled("Collects usage events on this machine."),
			["send-telemetry"] = NotCalled("Collects usage events on this machine."),
			["withdraw-telemetry-consent"] = NotCalled("Collects usage events on this machine."),
			["add-data-binding-row"] = NotCalled("Works on files of a local workspace."),
			["create-workspace"] = NotCalled("Works on files of a local workspace."),
			["download-configuration-by-build"] = NotCalled("Works on files of a local workspace."),
			["merge-creatio-artifact"] = NotCalled("Works on files of a local workspace."),
			["new-integration-test-project"] = NotCalled("Works on files of a local workspace."),
			["register-process-element"] = NotCalled("Works on files of a local workspace."),
			["remove-data-binding-row"] = NotCalled("Works on files of a local workspace."),
			["advise-theme-palette"] = NotCalled("Answers from what ships with clio."),
			["get-guidance"] = NotCalled("Answers from what ships with clio."),
			["get-tool-contract"] = NotCalled("Answers from what ships with clio."),
			["resolve-column-types"] = NotCalled("Answers from what ships with clio."),
			["validate-page"] = NotCalled("Answers from what ships with clio."),
		};

	private static PassthroughReachCase RequestSite(string arguments) => new(PassthroughReach.RequestSite, arguments);

	private static PassthroughReachCase Refusal(string arguments) => new(PassthroughReach.Refusal, arguments);

	private static PassthroughReachCase HostFile(string arguments) =>
		new(PassthroughReach.Refusal, arguments) { WorksOnHostFile = true };

	private static PassthroughReachCase NoSite(string arguments, string reason) =>
		new(PassthroughReach.NoSite, arguments, reason);

	private static PassthroughReachCase NotCalled(string reason) => new(PassthroughReach.NotCalled, null, reason);
}
