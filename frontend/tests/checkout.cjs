const { chromium } = require("playwright-core"),
  assert = require("node:assert/strict");
(async () => {
  const b = await chromium.launch({ channel: "chrome", headless: true });
  try {
    const p = await b.newPage({ viewport: { width: 1340, height: 900 } });
    p.setDefaultTimeout(9000);
    p.on("pageerror", (e) => console.log("error", e.message.slice(0, 130)));
    const url = "http://localhost:3000/";
    await p.goto(url);
    const pay = p.locator(".primary");
    await p.waitForSelector("button.primary:enabled");
    await p.evaluate(() => document.fonts.ready);

    await p.selectOption("#customer", "2");
    await p.selectOption("#product", "3");
    await p.waitForSelector("button.primary:enabled");
    await p.getByText("50.00", { exact: false }).waitFor();
    await p.setViewportSize({ width: 375, height: 800 });
    assert(
      await p.evaluate(
        () => document.documentElement.scrollWidth === innerWidth,
      ),
    );
    let calls = [],
      status = "Failed",
      inquiries = 0;
    await p.route("**/api/checkout", async (r) => {
      calls.push([
        r.request().headers()["idempotency-key"],
        r.request().postDataJSON(),
      ]);
      await new Promise((t) => setTimeout(t, 250));
      if (calls.length === 3)
        return r.fulfill({ status: 500, body: "Internal Server Error" });
      if (calls.length === 1)
        return r.fulfill({
          status: 409,
          json: { title: "Checkout in progress." },
        });
      return r.fulfill({
        json: { invoiceNo: "INV001", status: "Pending", redirectUrl: null },
      });
    });
    await p.route("**/api/transactions/**", (r) => {
      if (r.request().method() === "POST") inquiries++;
      return r.fulfill({
        json: {
          invoiceNo: "INV001",
          status,
          productId: 3,
          customerId: 2,
          productName: "Monthly Membership",
          amount: 50,
          currency: "SGD",
          respDesc: "Declined",
          paymentChannel: "VI",
          maskedCardNo: "411111XXXXXX1111",
        },
      });
    });
    await pay.evaluate((el) => {
      el.click();
      el.click();
    });
    await p.locator(".alert").waitFor();
    assert.equal(calls.length, 1);
    await p.reload();
    await p.waitForSelector("button.primary:enabled");
    await pay.click();
    await p.getByText("Payment failed").waitFor();
    assert.deepEqual(calls[0], calls[1]);
    assert.equal(calls[1][1].customerId, 2);
    await p.route("**/api/customers/2/cards", (r) =>
      r.fulfill({ json: [{ id: 5, maskedCardNo: "411111XXXXXX1111" }] }),
    );
    await p.getByText("Go back").click();
    await p.waitForSelector("button.primary:enabled");
    assert.equal(await p.inputValue("#customer"), "2");
    assert.equal(await p.inputValue("#product"), "3");
    await p.getByText("411111XXXXXX1111").click();
    status = "Pending";
    await pay.click();
    await p.getByText("Processing payment").waitFor();

    assert.notEqual(calls[1][0], calls[2][0]);
    assert.equal(calls[2][1].customerCardId, 5);
    assert.equal(calls.length, 4);
    assert.deepEqual(calls[2], calls[3]);
    status = "Succeeded";
    await p.getByText("Payment succeeded").waitFor();
    assert(inquiries > 0);
    const res = await p.request.post(
      url + "payment/result?invoiceNo=INV001&status=Failed",
      { maxRedirects: 0 },
    );
    assert.equal(res.status(), 303);
    assert(!res.headers().location.includes("Failed"));
    console.log(res.headers().location);
    console.log(
      "PASS: real catalog, responsive layout, double submit, refresh, retry, selection, saved card, polling, 303",
    );
  } finally {
    await b.close();
  }
})().catch((e) => {
  console.error(e);
  process.exitCode = 1;
});
