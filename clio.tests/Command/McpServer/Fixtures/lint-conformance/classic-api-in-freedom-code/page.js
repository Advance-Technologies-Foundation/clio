define("UsrDemo_FormPage", [], function() {

  return {
    viewConfigDiff: [],
    viewModelConfigDiff: [],
    modelConfigDiff: [],
    handlers: [{
      request: "crt.HandleViewModelInitRequest",
      handler: async (request, next) => {
        const url = Terrasoft.workspaceBaseUrl + "/DataService/json/SyncReply/SelectQuery";
        request.$context.Url = url;
        return next?.handle(request);
      }
    }],
    converters: {},
    validators: {}
  };
});
