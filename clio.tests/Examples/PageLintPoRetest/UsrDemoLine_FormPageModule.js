/**
 * Fixture: a record page's client module, reduced to the shapes a code-standard review rejected; names, operation
 * codes and record ids are placeholders.
 * Expected: catch-discards-error x3 (readOperationRights, readFeatureState, loadLine); rights-read-not-batched x1
 * (readOperationRights called from 3 places); no finding for the catch that shows a message or the one that logs
 * the error with its fallback.
 */
define("UsrDemoLine_FormPageModule", ["@creatio-devkit/common", "UsrDemoHelper"], function(sdk, helper) {
	"use strict";

	const operations = {
		canEditAll: "UsrCanEditAllLines",
		canEditAmount: "UsrCanEditLineAmount",
		canReadLog: "UsrCanReadLineLog"
	};

	async function readOperationRights(codes) {
		try {
			const [rights] = await helper.getOperationsAndFeaturesStateRequest(codes);
			return { success: true, granted: rights.map((right) => right === true) };
		} catch (e) {
			return { success: false, granted: [] };
		}
	}

	async function readFeatureState(code) {
		try {
			const state = await new sdk.FeatureService().getFeatureState(code);
			return { success: true, enabled: state === true };
		} catch (e) {
			return { success: false, enabled: false };
		}
	}

	async function loadLine(id) {
		try {
			const model = await sdk.Model.create("UsrDemoLine");
			return await model.load({ attributes: ["UsrAmount"], parameters: [{ type: "primaryColumnValue", value: id }] });
		} catch {
			return null;
		}
	}

	async function loadLineLogged(id) {
		try {
			const model = await sdk.Model.create("UsrDemoLine");
			return await model.load({ attributes: ["UsrStatus"], parameters: [{ type: "primaryColumnValue", value: id }] });
		} catch (e) {
			console.error(e);
			return null;
		}
	}

	async function applyEditability($context) {
		const rights = await readOperationRights([operations.canEditAll]);
		$context.CanEditFields = rights.success && rights.granted[0];
	}

	async function applyAmountRight($context) {
		const rights = await readOperationRights([operations.canEditAmount]);
		$context.CanEditAmount = rights.success && rights.granted[0];
	}

	async function applyLogVisibility($context) {
		const [rights, logging] = await Promise.all([readOperationRights([operations.canReadLog]), readFeatureState("UsrLineLog")]);
		$context.IsLogVisible = rights.success && rights.granted[0] && logging.enabled;
	}

	async function reloadLine($context, request) {
		try {
			await loadLine(await $context.Id);
		} catch (e) {
			helper.showInformationDialog({ $context, scopes: request.scopes, message: await $context.UsrLineReloadFailedMessage });
		}
	}

	return { applyEditability, applyAmountRight, applyLogVisibility, reloadLine, loadLineLogged };
});
