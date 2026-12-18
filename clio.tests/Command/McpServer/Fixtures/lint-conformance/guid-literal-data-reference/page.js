define("UsrDemo_FormPage", [], function() {

  return {
    viewConfigDiff: [],
    viewModelConfigDiff: [],
    modelConfigDiff: [],
    handlers: [{
      request: "crt.HandleViewModelInitRequest",
      handler: async (request, next) => {
        request.$context.Status = { value: "4f41bcc3-29ed-4bb8-b1a5-0c1b2c3d4e5f" };
        return next?.handle(request);
      }
    }],
    converters: {},
    validators: {}
  };
});
