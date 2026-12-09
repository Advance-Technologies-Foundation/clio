define("UsrDemoModule", ["@creatio-devkit/common"], function(sdk) {
  async function persist(request) {
    await request.$context.executeRequest({ type: "crt.SaveRecordRequest" });
  }
  return { persist };
});
