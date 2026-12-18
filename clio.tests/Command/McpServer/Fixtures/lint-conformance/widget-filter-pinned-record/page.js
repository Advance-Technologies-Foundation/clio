define("UsrDemo_FormPage", [], function() {

  return {
    viewConfigDiff: [{ operation: "insert", name: "Chart", values: { type: "crt.ChartWidget", config: { filter: { filterType: 1, comparisonType: 3, leftExpression: { expressionType: 0, columnPath: "Account" }, rightExpression: { expressionType: 2, parameter: { dataValueType: 10, value: { value: "4f41bcc3-29ed-4bb8-b1a5-0c1b2c3d4e5f", displayValue: "Demo account" } } }, referenceSchemaName: "Account" } } } }],
    viewModelConfigDiff: [],
    modelConfigDiff: [{ operation: "merge", path: [], values: { dataSources: { PDS: { type: "crt.EntityDataSource", config: { entitySchemaName: "Account" } } } } }],
    handlers: [],
    converters: {},
    validators: {}
  };
});
