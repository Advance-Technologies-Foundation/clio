define("UsrDemo_FormPage", [], function() {

  return {
    viewConfigDiff: [],
    viewModelConfigDiff: [],
    modelConfigDiff: [],
    handlers: [{
      request: "crt.HandleViewModelInitRequest",
      handler: async (request, next) => {
        await new Promise((resolve) => setTimeout(resolve, 1500));
        await request.$context.loadData();
        return next?.handle(request);
      }
    }],
    converters: {},
    validators: {}
  };
});
