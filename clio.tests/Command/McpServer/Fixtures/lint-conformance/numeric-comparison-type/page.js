define("UsrDemo_FormPage", [], function() {

  return {
    viewConfigDiff: [],
    viewModelConfigDiff: [],
    modelConfigDiff: [],
    handlers: [{
      request: "crt.HandleViewModelInitRequest",
      handler: async (request, next) => {
        request.$context.NameFilter = {
          filterType: 1,
          comparisonType: 3,
          leftExpression: { expressionType: 0, columnPath: "Name" }
        };
        return next?.handle(request);
      }
    }],
    converters: {},
    validators: {}
  };
});
