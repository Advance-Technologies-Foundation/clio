define("UsrDemo_FormPage", [], function() {

  return {
    viewConfigDiff: [{ operation: "insert", name: "Run", values: { type: "crt.Button", clicked: { request: "usr.SentRequest" } } }],
    viewModelConfigDiff: [],
    modelConfigDiff: [],
    handlers: [{
      request: "usr.SentRequest",
      handler: async (request, next) => {

        return next?.handle(request);
      }
    },
    {
      request: "usr.OrphanRequest",
      handler: async (request, next) => {

        return next?.handle(request);
      }
    }],
    converters: {},
    validators: {}
  };
});
