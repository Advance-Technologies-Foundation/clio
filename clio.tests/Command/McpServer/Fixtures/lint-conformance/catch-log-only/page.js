define("UsrDemo_FormPage", [], function() {

  return {
    viewConfigDiff: [],
    viewModelConfigDiff: [],
    modelConfigDiff: [],
    handlers: [{
      request: "crt.HandleViewModelInitRequest",
      handler: async (request, next) => {
        try {
          await request.$context.loadData();
        } catch (error) {
          console.error(error);
        }
        return next?.handle(request);
      }
    }],
    converters: {},
    validators: {}
  };
});
