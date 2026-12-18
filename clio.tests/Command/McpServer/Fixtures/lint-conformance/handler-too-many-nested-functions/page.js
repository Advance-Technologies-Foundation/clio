define("UsrDemo_FormPage", [], function() {

  return {
    viewConfigDiff: [],
    viewModelConfigDiff: [],
    modelConfigDiff: [],
    handlers: [{
      request: "crt.HandleViewModelInitRequest",
      handler: async (request, next) => {
        const a = () => 1;
        const b = () => 2;
        const c = () => 3;
        const d = () => 4;
        request.$context.Total = a() + b() + c() + d();
        return next?.handle(request);
      }
    }],
    converters: {},
    validators: {}
  };
});
