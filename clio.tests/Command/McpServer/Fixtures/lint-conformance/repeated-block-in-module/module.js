define("UsrDemoModule", ["@creatio-devkit/common"], function(sdk) {
  async function readContacts(id) {
    const model = await sdk.Model.create("Contact");
    const filter = new sdk.FilterGroup();
    await filter.addSchemaColumnFilterWithParameter(sdk.ComparisonType.Equal, "Account", id);
    const rows = await model.load({ attributes: ["Account"], parameters: [{ type: sdk.ModelParameterType.Filter, value: filter }] });
    if (!rows.length) {
      throw new Error("none");
    }
    const chain = sdk.HandlerChainService.instance;
    await chain.process({ type: "crt.ShowDialogRequest", $context: null, dialogConfig: { data: { message: rows[0].Name } } });
    return rows.map((row) => row.Id);
  }
  async function readOrders(id) {
    const model = await sdk.Model.create("Order");
    const filter = new sdk.FilterGroup();
    await filter.addSchemaColumnFilterWithParameter(sdk.ComparisonType.Equal, "Owner", id);
    const rows = await model.load({ attributes: ["Owner"], parameters: [{ type: sdk.ModelParameterType.Filter, value: filter }] });
    if (!rows.length) {
      throw new Error("none");
    }
    const chain = sdk.HandlerChainService.instance;
    await chain.process({ type: "crt.ShowDialogRequest", $context: null, dialogConfig: { data: { message: rows[0].Name } } });
    return rows.map((row) => row.Id);
  }
  return { readContacts, readOrders };
});
