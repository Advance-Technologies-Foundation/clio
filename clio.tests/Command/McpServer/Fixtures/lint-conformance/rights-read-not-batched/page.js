define("UsrDemo_FormPage", ["@creatio-devkit/common"], function(sdk) {

  return {
    viewConfigDiff: [],
    viewModelConfigDiff: [],
    modelConfigDiff: [],
    handlers: [{
      request: "crt.HandleViewModelInitRequest",
      handler: async (request, next) => {
        const rights = new sdk.RightsService();
        const canEdit = await rights.getCanExecuteOperation("CanEditOrders");
        const canDelete = await rights.getCanExecuteOperation("CanDeleteOrders");
        request.$context.CanChange = canEdit && canDelete;
        return next?.handle(request);
      }
    }],
    converters: {},
    validators: {}
  };
});
