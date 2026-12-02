define("UsrDemo_FormPage", ["@creatio-devkit/common"], function(sdk) {

  return {
    viewConfigDiff: [],
    viewModelConfigDiff: [],
    modelConfigDiff: [],
    handlers: [{
      request: "crt.HandleViewModelInitRequest",
      handler: async (request, next) => {
        const chain = sdk.HandlerChainService.instance;
        await chain.process({ type: "crt.SecretInternalRequest", $context: request.$context });
        await chain.process({ type: "crt.OpenPageRequest", $context: request.$context });
        return next?.handle(request);
      }
    }],
    converters: {},
    validators: {}
  };
});
