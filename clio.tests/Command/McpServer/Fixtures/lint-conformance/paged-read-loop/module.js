define("UsrDemoModule", ["@creatio-devkit/common"], function(sdk) {
  async function total(model) {
    let sum = 0;
    for (let page = 0; page < 10; page++) {
      const rows = await model.load({ rowsOffset: page * 100, rowCount: 100 });
      sum += rows.length;
    }
    return sum;
  }
  return { total };
});
