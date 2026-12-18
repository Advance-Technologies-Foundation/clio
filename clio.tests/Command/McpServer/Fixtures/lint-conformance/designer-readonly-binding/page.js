define("UsrDemo_FormPage", [], function() {

  return {
    viewConfigDiff: [{ operation: "insert", name: "Amount", values: { type: "crt.NumberInput", readonly: "$IsLocked" } }],
    viewModelConfigDiff: [],
    modelConfigDiff: [],
    handlers: [],
    converters: {},
    validators: {}
  };
});
