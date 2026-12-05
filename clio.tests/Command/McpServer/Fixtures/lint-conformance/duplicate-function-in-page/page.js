define("UsrDemo_FormPage", [], function() {

  return {
    viewConfigDiff: [],
    viewModelConfigDiff: [],
    modelConfigDiff: [],
    handlers: [{
      request: "crt.HandleViewModelInitRequest",
      handler: async (request, next) => {
        function sumOf(rows) { let total = 0; for (const row of rows) { total += row.Amount; } return total; }
        request.$context.Total = sumOf(request.rows);
        return next?.handle(request);
      }
    },
    {
      request: "crt.HandleViewModelResumeRequest",
      handler: async (request, next) => {
        function sumOf(rows) { let total = 0; for (const row of rows) { total += row.Amount; } return total; }
        request.$context.Total = sumOf(request.rows);
        return next?.handle(request);
      }
    }],
    converters: {},
    validators: {}
  };
});
