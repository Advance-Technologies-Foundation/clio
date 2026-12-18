define("UsrDemo_FormPage", ["UsrDemoModule"], function(UsrDemoModule) {

  return {
    viewConfigDiff: [],
    viewModelConfigDiff: [],
    modelConfigDiff: [],
    handlers: [{
      request: "crt.HandleViewModelAttributeChangeRequest",
      handler: async (request, next) => {
        if (request.attributeName === "Status") {
          await UsrDemoModule.persist(request);
        }
        return next?.handle(request);
      }
    }],
    converters: {},
    validators: {}
  };
});
