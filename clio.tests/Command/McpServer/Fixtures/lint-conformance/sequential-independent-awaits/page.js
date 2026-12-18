define("UsrDemo_FormPage", ["@creatio-devkit/common"], function(sdk) {

  return {
    viewConfigDiff: [],
    viewModelConfigDiff: [],
    modelConfigDiff: [],
    handlers: [{
      request: "crt.HandleViewModelInitRequest",
      handler: async (request, next) => {
        const contacts = await sdk.Model.create("Contact");
        const accounts = await sdk.Model.create("Account");
        const orders = await sdk.Model.create("Order");
        request.$context.Models = [contacts, accounts, orders];
        return next?.handle(request);
      }
    }],
    converters: {},
    validators: {}
  };
});
