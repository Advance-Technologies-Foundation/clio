define("UsrDemoModule", ["@creatio-devkit/common"], function(sdk) {
  async function rename(id, name) {
    const model = await sdk.Model.create("Contact");
    try {
      await model.update({ Id: id, Name: name });
    } catch (error) {
      return false;
    }
    return true;
  }
  async function run(id) {
    await rename(id, "New name");
  }
  return { run };
});
