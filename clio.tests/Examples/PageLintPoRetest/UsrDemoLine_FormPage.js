/**
 * Fixture: a record page reduced to its read-only rules; names are placeholders.
 * Expected: designer-readonly-binding x3 (UsrAmount, UsrStatus, UsrComment); the literal readonly of UsrNumber is not
 * reported.
 */
define("UsrDemoLine_FormPage", /**SCHEMA_DEPS*/["@creatio-devkit/common", "UsrDemoLine_FormPageModule"]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/(sdk, linePage)/**SCHEMA_ARGS*/ {
	return {
		viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[
			{
				"operation": "insert",
				"name": "UsrNumber",
				"values": { "type": "crt.Input", "control": "$PDS_UsrNumber", "readonly": true },
				"parentName": "SideAreaProfileContainer",
				"propertyName": "items",
				"index": 0
			},
			{
				"operation": "insert",
				"name": "UsrAmount",
				"values": { "type": "crt.NumberInput", "control": "$PDS_UsrAmount", "readonly": "$CanEditAmount | crt.InvertBooleanValue" },
				"parentName": "SideAreaProfileContainer",
				"propertyName": "items",
				"index": 1
			},
			{
				"operation": "insert",
				"name": "UsrStatus",
				"values": { "type": "crt.ComboBox", "control": "$PDS_UsrStatus", "readonly": "$CanEditFields | crt.InvertBooleanValue" },
				"parentName": "SideAreaProfileContainer",
				"propertyName": "items",
				"index": 2
			},
			{
				"operation": "merge",
				"name": "UsrComment",
				"values": { "readonly": "$IsCommentLocked" }
			}
		]/**SCHEMA_VIEW_CONFIG_DIFF*/,
		viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/,
		modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/,
		handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/,
		converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/,
		validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/
	};
});
